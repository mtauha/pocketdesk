using System.Security.Cryptography;
using System.Text.Json;
using Connector.Core.Audit;
using Connector.Core.Security;
using Connector.Core.Tailscale;
using Fido2NetLib;
using Fido2NetLib.Objects;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Connector.Core.Auth;

public sealed record PairTokenRequest(string Token);
public sealed record StepUpOptionsRequest(string Method, string Path, string BodySha256);
public sealed record SessionInfo(bool SignedIn, bool Paired, DateTimeOffset? ExpiresAt);

/// <summary>Pairing, passkey sign-in, session and step-up endpoints (SPEC › auth).</summary>
public static class AuthEndpoints
{
    private const string LoginPurpose = "login";
    private static readonly TimeSpan CeremonyLifetime = TimeSpan.FromMinutes(5);

    private sealed record PendingStepUp(AssertionOptions Options, string SessionId, string Method, string Path, string BodySha256);

    public static RouteGroupBuilder MapAuth(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth");

        // ---- Pairing (anonymous; Host/Origin/owner already enforced by RemoteGuardMiddleware) ----
        auth.MapPost("/pair/request", async (PairTokenRequest body, HttpContext http, PairingService pairing, AuditLog audit) =>
        {
            var ip = http.Connection.RemoteIpAddress?.ToString();
            var name = ip is null ? null : await TailscaleCli.DeviceNameAsync(ip, http.RequestAborted);
            var label = name is null ? (ip ?? "unknown device") : $"{name} ({ip})";
            var state = pairing.Request(body.Token, label);
            audit.Write("pairing.request", label, Wire(state), tailscaleLogin: Login(http));
            return Results.Json(new { state = Wire(state), device = label });
        });

        auth.MapPost("/pair/state", (PairTokenRequest body, PairingService pairing) =>
            Results.Json(new { state = Wire(pairing.State(body.Token)) }));

        auth.MapPost("/register/options", (PairTokenRequest body, PairingService pairing, TrustSettings trust, ChallengeCache cache) =>
        {
            if (pairing.State(body.Token) != PairingState.Confirmed) return Results.Json(new { error = "pairing-not-confirmed" }, statusCode: 409);
            if (Fido(trust) is not { } fido) return SetupRequired();
            var options = fido.RequestNewCredential(new RequestNewCredentialParams
            {
                User = new Fido2User { Id = RandomNumberGenerator.GetBytes(16), Name = "owner", DisplayName = "Laptop owner" },
                ExcludeCredentials = [],
                AuthenticatorSelection = new AuthenticatorSelection
                {
                    ResidentKey = ResidentKeyRequirement.Required,
                    UserVerification = UserVerificationRequirement.Required,
                },
                AttestationPreference = AttestationConveyancePreference.None,
                PubKeyCredParams = [PubKeyCredParam.ES256, PubKeyCredParam.RS256],
            });
            cache.Put(options.Challenge, RegisterPurpose(body.Token), options, CeremonyLifetime);
            return JsonOf(options);
        });

        auth.MapPost("/register", async (JsonElement body, HttpContext http, PairingService pairing, TrustSettings trust, ChallengeCache cache,
            PasskeyStore passkeys, SessionStore sessions, AuditLog audit, TimeProvider time, Push.PushStore push) =>
        {
            var token = body.TryGetProperty("token", out var t) ? t.GetString() ?? "" : "";
            if (pairing.State(token) != PairingState.Confirmed) return Results.Json(new { error = "pairing-not-confirmed" }, statusCode: 409);
            if (Fido(trust) is not { } fido) return SetupRequired();
            var raw = Deserialize<AuthenticatorAttestationRawResponse>(body, "credential");
            var options = raw is null ? null : cache.Take<CredentialCreateOptions>(ChallengeOf(raw.Response.ClientDataJson), RegisterPurpose(token));
            if (raw is null || options is null) return Fail(audit, http, "passkey.register", "bad-or-expired-challenge");
            try
            {
                var credential = await fido.MakeNewCredentialAsync(new MakeNewCredentialParams
                {
                    AttestationResponse = raw,
                    OriginalOptions = options,
                    IsCredentialIdUniqueToUserCallback = (p, _) => Task.FromResult(passkeys.Find(Base64Url.Encode(p.CredentialId)) is null),
                }, http.RequestAborted);

                var device = pairing.Device(token);
                var credentialId = Base64Url.Encode(credential.Id);
                passkeys.ReplaceAll(new StoredPasskey(credentialId, credential.PublicKey, credential.User.Id, credential.SignCount, device, time.GetUtcNow()));
                var revoked = sessions.RevokeAll();
                push.Delete(); // the old phone's reminders stop with its passkey
                pairing.Complete(token);
                audit.Write("pairing.complete", device, $"ok; previous sessions revoked: {revoked}", tailscaleLogin: Login(http));
                StartSession(http, sessions, credentialId, audit);
                return Results.Json(new { ok = true });
            }
            catch (Fido2VerificationException ex)
            {
                return Fail(audit, http, "passkey.register", "verification-failed: " + ex.Message);
            }
        });

        // ---- Sign-in (anonymous) ----
        auth.MapPost("/login/options", (TrustSettings trust, ChallengeCache cache, PasskeyStore passkeys) =>
        {
            if (Fido(trust) is not { } fido) return SetupRequired();
            if (!passkeys.HasAny()) return Results.Json(new { error = "not-paired" }, statusCode: 409);
            var options = fido.GetAssertionOptions(new GetAssertionOptionsParams
            {
                AllowedCredentials = [],
                UserVerification = UserVerificationRequirement.Required,
            });
            cache.Put(options.Challenge, LoginPurpose, options, CeremonyLifetime);
            return JsonOf(options);
        });

        auth.MapPost("/login", async (JsonElement body, HttpContext http, TrustSettings trust, ChallengeCache cache,
            PasskeyStore passkeys, SessionStore sessions, AuditLog audit) =>
        {
            if (Fido(trust) is not { } fido) return SetupRequired();
            var raw = Deserialize<AuthenticatorAssertionRawResponse>(body, "credential");
            var options = raw is null ? null : cache.Take<AssertionOptions>(ChallengeOf(raw.Response.ClientDataJson), LoginPurpose);
            if (raw is null || options is null) return Fail(audit, http, "auth.login", "bad-or-expired-challenge");
            var verified = await VerifyAssertion(fido, raw, options, passkeys, http.RequestAborted);
            if (verified is null) return Fail(audit, http, "auth.login", "verification-failed");
            StartSession(http, sessions, verified, audit);
            return Results.Json(new { ok = true });
        });

        auth.MapGet("/session", (HttpContext http, SessionStore sessions, PasskeyStore passkeys, Hosting.AgentOptions options) =>
        {
            // Development loopback (CONNECTOR_DEV=1, 127.0.0.1/localhost only): the API already skips sessions, so report
            // signed in to let the phone UI be previewed in a desktop browser. Never true via tailscale serve.
            if (SessionMiddleware.IsDevLoopback(http, options)) return Results.Json(new SessionInfo(true, true, null));
            var session = sessions.Validate(http.Request.Cookies[SessionMiddleware.CookieName]);
            return Results.Json(new SessionInfo(session is not null, passkeys.HasAny(), session?.ExpiresAt));
        });

        auth.MapPost("/logout", (HttpContext http, SessionStore sessions, AuditLog audit) =>
        {
            if (sessions.Validate(http.Request.Cookies[SessionMiddleware.CookieName]) is { } session)
            {
                sessions.Revoke(session.Id);
                audit.Write("auth.logout", null, "ok", session.Id, Login(http));
            }
            http.Response.Cookies.Delete(SessionMiddleware.CookieName, CookieOptions(null));
            return Results.Json(new { ok = true });
        });

        // ---- Step-up (session required: not in SessionMiddleware's anonymous list) ----
        auth.MapPost("/step-up/options", (StepUpOptionsRequest body, HttpContext http, TrustSettings trust, ChallengeCache cache, PasskeyStore passkeys) =>
        {
            var session = SessionMiddleware.Current(http)!;
            if (Fido(trust) is not { } fido) return SetupRequired();
            var options = fido.GetAssertionOptions(new GetAssertionOptionsParams
            {
                AllowedCredentials = passkeys.All().Select(p => new PublicKeyCredentialDescriptor(Base64Url.Decode(p.CredentialId))).ToArray(),
                UserVerification = UserVerificationRequirement.Required,
            });
            cache.Put(options.Challenge, "step-up", new PendingStepUp(options, session.Id, StepUpGrants.NormalizeMethod(body.Method), body.Path, body.BodySha256.ToLowerInvariant()), StepUpGrants.Lifetime);
            return JsonOf(options);
        });

        auth.MapPost("/step-up", async (JsonElement body, HttpContext http, TrustSettings trust, ChallengeCache cache,
            PasskeyStore passkeys, StepUpGrants grants, AuditLog audit) =>
        {
            var session = SessionMiddleware.Current(http)!;
            if (Fido(trust) is not { } fido) return SetupRequired();
            var raw = Deserialize<AuthenticatorAssertionRawResponse>(body, "credential");
            var pending = raw is null ? null : cache.Take<PendingStepUp>(ChallengeOf(raw.Response.ClientDataJson), "step-up");
            if (raw is null || pending is null || pending.SessionId != session.Id) return Fail(audit, http, "auth.step-up", "bad-or-expired-challenge");
            if (await VerifyAssertion(fido, raw, pending.Options, passkeys, http.RequestAborted) is null) return Fail(audit, http, "auth.step-up", "verification-failed");
            var token = grants.Issue(new StepUpBinding(session.Id, pending.Method, pending.Path, pending.BodySha256));
            audit.Write("auth.step-up", $"{pending.Method} {pending.Path}", "granted", session.Id, Login(http));
            return Results.Json(new { stepUpToken = token });
        });

        return api;
    }

    private static async Task<string?> VerifyAssertion(IFido2 fido, AuthenticatorAssertionRawResponse raw, AssertionOptions options,
        PasskeyStore passkeys, CancellationToken ct)
    {
        var stored = passkeys.Find(raw.Id);
        if (stored is null) return null;
        try
        {
            var result = await fido.MakeAssertionAsync(new MakeAssertionParams
            {
                AssertionResponse = raw,
                OriginalOptions = options,
                StoredPublicKey = stored.PublicKey,
                StoredSignatureCounter = stored.SignCount,
                IsUserHandleOwnerOfCredentialIdCallback = (p, _) => Task.FromResult(p.UserHandle.AsSpan().SequenceEqual(stored.UserHandle)),
            }, ct);
            passkeys.RecordUse(stored.CredentialId, result.SignCount);
            return stored.CredentialId;
        }
        catch (Fido2VerificationException)
        {
            return null;
        }
    }

    private static void StartSession(HttpContext http, SessionStore sessions, string credentialId, AuditLog audit)
    {
        var (session, token) = sessions.Create(credentialId);
        http.Response.Cookies.Append(SessionMiddleware.CookieName, token, CookieOptions(session.Created + SessionStore.AbsoluteLifetime));
        audit.Write("auth.login", null, "ok", session.Id, Login(http));
    }

    private static CookieOptions CookieOptions(DateTimeOffset? expires) => new()
    {
        HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", Expires = expires, IsEssential = true,
    };

    private static IFido2? Fido(TrustSettings trust) => trust.Current is { } id
        ? new Fido2(new Fido2Configuration
        {
            RPID = id.PublicHost,
            RPName = "Connector",
            Origins = new HashSet<string>(StringComparer.Ordinal) { id.Origin },
            TimestampDriftTolerance = 300_000,
        })
        : null;

    private static string ChallengeOf(byte[] clientDataJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(clientDataJson);
            return doc.RootElement.TryGetProperty("challenge", out var c) ? c.GetString() ?? "" : "";
        }
        catch (JsonException) { return ""; }
    }

    private static T? Deserialize<T>(JsonElement body, string property) where T : class
    {
        try
        {
            return body.TryGetProperty(property, out var el) ? el.Deserialize<T>() : null;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or NotSupportedException)
        {
            return null;
        }
    }

    private static IResult JsonOf<T>(T value) => Results.Content(JsonSerializer.Serialize(value), "application/json");

    private static IResult SetupRequired() => Results.Json(new { error = "setup-required" }, statusCode: StatusCodes.Status503ServiceUnavailable);

    private static IResult Fail(AuditLog audit, HttpContext http, string action, string reason)
    {
        audit.Write(action, null, "fail: " + reason, tailscaleLogin: Login(http));
        return Results.Json(new { error = "passkey-check-failed" }, statusCode: StatusCodes.Status401Unauthorized);
    }

    private static string RegisterPurpose(string token) => "register:" + token;

    private static string? Login(HttpContext http) =>
        http.Request.Headers[RemoteGuardMiddleware.IdentityHeader].ToString() is { Length: > 0 } v ? v : null;

    private static string Wire(PairingState state) => state switch
    {
        PairingState.WaitingForPhone => "waiting",
        PairingState.AwaitingConfirmation => "awaiting-confirmation",
        PairingState.Confirmed => "confirmed",
        PairingState.Denied => "denied",
        PairingState.Completed => "completed",
        _ => "expired",
    };
}
