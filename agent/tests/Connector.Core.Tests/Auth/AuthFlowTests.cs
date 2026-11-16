using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Connector.Core.Tests.Auth;

/// <summary>End-to-end auth through real Fido2NetLib verification, driven by a software authenticator.</summary>
public class AuthFlowTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);

    // ---- helpers -------------------------------------------------------------------------------------------

    private static StringContent Body(object value) =>
        new(value is JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.Clone();

    private static string? SessionCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.Select(v => v.Split(';')[0]).FirstOrDefault(v => v.StartsWith(SessionMiddleware.CookieName + "=", StringComparison.Ordinal))?
                .Substring(SessionMiddleware.CookieName.Length + 1)
            : null;

    private static Task<HttpResponseMessage> Post(TestAgent agent, string path, object body, string? session = null) =>
        agent.SendAsync(TestAgent.Remote(HttpMethod.Post, path, content: Body(body), session: session));

    /// <summary>Pairs the authenticator. The laptop auto-confirms unless <paramref name="confirm"/> is false.</summary>
    private static async Task<(string Token, HttpResponseMessage Register)> PairAsync(TestAgent agent, SoftwareAuthenticator authenticator, bool confirm = true)
    {
        var pairing = agent.Service<PairingService>();
        var token = pairing.Begin();
        if (confirm) pairing.ConfirmationRequested += r => pairing.Confirm(r.Token);

        using var request = await Post(agent, "/api/auth/pair/request", new { token });
        Assert.Equal(HttpStatusCode.OK, request.StatusCode);

        using var optionsResponse = await Post(agent, "/api/auth/register/options", new { token });
        if (!optionsResponse.IsSuccessStatusCode) return (token, optionsResponse);
        var options = await Json(optionsResponse);
        var credential = authenticator.Create(options);
        return (token, await Post(agent, "/api/auth/register", new JsonObject { ["token"] = token, ["credential"] = credential }));
    }

    private static async Task<HttpResponseMessage> LoginAsync(TestAgent agent, SoftwareAuthenticator authenticator)
    {
        using var optionsResponse = await Post(agent, "/api/auth/login/options", new { });
        optionsResponse.EnsureSuccessStatusCode();
        var assertion = authenticator.Get(await Json(optionsResponse));
        return await Post(agent, "/api/auth/login", new JsonObject { ["credential"] = assertion });
    }

    private static async Task<HttpStatusCode> StatusWith(TestAgent agent, string? session, bool intent = false)
    {
        using var r = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/status", origin: null, session: session, intent: intent));
        return r.StatusCode;
    }

    // ---- pairing + registration ----------------------------------------------------------------------------

    [Fact]
    public async Task Pairing_registers_passkey_and_starts_a_session()
    {
        await using var agent = await TestAgent.StartAsync();
        using var phone = new SoftwareAuthenticator();

        var (_, register) = await PairAsync(agent, phone);

        Assert.Equal(HttpStatusCode.OK, register.StatusCode);
        var session = SessionCookie(register);
        Assert.NotNull(session);
        Assert.Equal(HttpStatusCode.OK, await StatusWith(agent, session));
        Assert.Equal(phone.CredentialIdB64, Assert.Single(agent.Service<PasskeyStore>().All()).CredentialId);
    }

    [Fact]
    public async Task Session_cookie_has_host_prefix_and_strict_flags()
    {
        await using var agent = await TestAgent.StartAsync();
        using var phone = new SoftwareAuthenticator();

        var (_, register) = await PairAsync(agent, phone);

        var cookie = register.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-session=", StringComparison.Ordinal)).ToLowerInvariant();
        Assert.Contains("secure", cookie);
        Assert.Contains("httponly", cookie);
        Assert.Contains("samesite=strict", cookie);
        Assert.Contains("path=/", cookie);
        Assert.DoesNotContain("domain=", cookie);
    }

    [Fact]
    public async Task Registration_needs_laptop_confirmation()
    {
        await using var agent = await TestAgent.StartAsync();
        using var phone = new SoftwareAuthenticator();

        var (_, response) = await PairAsync(agent, phone, confirm: false);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.False(agent.Service<PasskeyStore>().HasAny());
    }

    [Fact]
    public async Task Denied_pairing_cannot_register()
    {
        await using var agent = await TestAgent.StartAsync();
        var pairing = agent.Service<PairingService>();
        var token = pairing.Begin();
        pairing.ConfirmationRequested += r => pairing.Deny(r.Token);

        using var request = await Post(agent, "/api/auth/pair/request", new { token });
        using var options = await Post(agent, "/api/auth/register/options", new { token });
        using var state = await Post(agent, "/api/auth/pair/state", new { token });

        Assert.Equal(HttpStatusCode.Conflict, options.StatusCode);
        Assert.Equal("denied", (await Json(state)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task Pairing_token_is_single_use()
    {
        await using var agent = await TestAgent.StartAsync();
        using var phone = new SoftwareAuthenticator();
        var (token, register) = await PairAsync(agent, phone);
        register.Dispose();

        using var again = await Post(agent, "/api/auth/pair/request", new { token });
        using var options = await Post(agent, "/api/auth/register/options", new { token });

        Assert.Equal("completed", (await Json(again)).GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.Conflict, options.StatusCode);
    }

    [Fact]
    public async Task Pairing_token_expires_after_five_minutes()
    {
        var clock = new ManualTimeProvider(T0);
        await using var agent = await TestAgent.StartAsync(time: clock);
        var token = agent.Service<PairingService>().Begin();

        clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        using var request = await Post(agent, "/api/auth/pair/request", new { token });

        Assert.Equal("expired", (await Json(request)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task Wrong_pairing_token_is_expired_and_never_asks_the_laptop()
    {
        await using var agent = await TestAgent.StartAsync();
        var pairing = agent.Service<PairingService>();
        pairing.Begin();
        var asked = false;
        pairing.ConfirmationRequested += _ => asked = true;

        using var request = await Post(agent, "/api/auth/pair/request", new { token = "guess" });

        Assert.Equal("expired", (await Json(request)).GetProperty("state").GetString());
        Assert.False(asked);
    }

    [Fact]
    public async Task Repairing_replaces_the_passkey_and_revokes_old_sessions()
    {
        await using var agent = await TestAgent.StartAsync();
        using var oldPhone = new SoftwareAuthenticator();
        using var newPhone = new SoftwareAuthenticator();
        var (_, first) = await PairAsync(agent, oldPhone);
        var oldSession = SessionCookie(first);

        var (_, second) = await PairAsync(agent, newPhone);

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusWith(agent, oldSession));
        Assert.Equal(HttpStatusCode.OK, await StatusWith(agent, SessionCookie(second)));
        using var oldLogin = await LoginAsync(agent, oldPhone);
        Assert.Equal(HttpStatusCode.Unauthorized, oldLogin.StatusCode);
    }

    // ---- sign-in -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Paired_phone_can_sign_in_again()
    {
        await using var agent = await TestAgent.StartAsync();
        using var phone = new SoftwareAuthenticator();
        (await PairAsync(agent, phone)).Register.Dispose();

        using var login = await LoginAsync(agent, phone);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await StatusWith(agent, SessionCookie(login)));
    }

    [Fact]
    public async Task Sign_in_without_user_verification_is_refused()
    {
        await using var agent = await TestAgent.StartAsync();
        using var phone = new SoftwareAuthenticator();
        (await PairAsync(agent, phone)).Register.Dispose();
        phone.UserVerified = false;

        using var login = await LoginAsync(agent, phone);

        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.Null(SessionCookie(login));
    }

    [Fact]
    public async Task Sign_in_from_another_origin_is_refused()
    {
        await using var agent = await TestAgent.StartAsync();
        using var phone = new SoftwareAuthenticator();
        (await PairAsync(agent, phone)).Register.Dispose();
        phone.Origin = "https://evil.example.com";

        using var login = await LoginAsync(agent, phone);

        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }

    [Fact]
    public async Task Sign_in_challenge_cannot_be_replayed()
    {
        await using var agent = await TestAgent.StartAsync();
        using var phone = new SoftwareAuthenticator();
        (await PairAsync(agent, phone)).Register.Dispose();
        using var optionsResponse = await Post(agent, "/api/auth/login/options", new { });
        var assertion = phone.Get(await Json(optionsResponse));

        using var first = await Post(agent, "/api/auth/login", new JsonObject { ["credential"] = assertion.DeepClone() });
        using var replay = await Post(agent, "/api/auth/login", new JsonObject { ["credential"] = assertion.DeepClone() });

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
    }

    [Fact]
    public async Task Sign_in_before_pairing_is_refused()
    {
        await using var agent = await TestAgent.StartAsync();

        using var options = await Post(agent, "/api/auth/login/options", new { });

        Assert.Equal(HttpStatusCode.Conflict, options.StatusCode);
    }

    [Fact]
    public async Task Failed_sign_in_is_audited()
    {
        await using var agent = await TestAgent.StartAsync();
        using var phone = new SoftwareAuthenticator();
        (await PairAsync(agent, phone)).Register.Dispose();
        phone.UserVerified = false;

        (await LoginAsync(agent, phone)).Dispose();

        Assert.Contains(agent.Service<AuditLog>().Recent(), e => e.Action == "auth.login" && e.Result.StartsWith("fail", StringComparison.Ordinal));
    }

    // ---- sessions ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Api_requires_a_session()
    {
        await using var agent = await TestAgent.StartAsync();

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/status", origin: null));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("signin-required", (await Json(response)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Session_expires_ten_minutes_after_last_user_action()
    {
        var clock = new ManualTimeProvider(T0);
        await using var agent = await TestAgent.StartAsync(time: clock);
        var session = agent.SignInDirect();

        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal(HttpStatusCode.OK, await StatusWith(agent, session, intent: true)); // renews at 9 min
        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal(HttpStatusCode.OK, await StatusWith(agent, session));               // 18 min total, 9 since activity
        clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusWith(agent, session));      // >10 min idle
    }

    [Fact]
    public async Task Background_reads_do_not_renew_the_session()
    {
        var clock = new ManualTimeProvider(T0);
        await using var agent = await TestAgent.StartAsync(time: clock);
        var session = agent.SignInDirect();

        for (var i = 0; i < 5; i++)
        {
            clock.Advance(TimeSpan.FromMinutes(3));
            await StatusWith(agent, session); // GET without X-User-Intent
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusWith(agent, session));
    }

    [Fact]
    public async Task Session_ends_after_twelve_hours_even_when_active()
    {
        var clock = new ManualTimeProvider(T0);
        await using var agent = await TestAgent.StartAsync(time: clock);
        var session = agent.SignInDirect();

        for (var minutes = 0; minutes < 12 * 60 - 5; minutes += 5)
        {
            clock.Advance(TimeSpan.FromMinutes(5));
            Assert.Equal(HttpStatusCode.OK, await StatusWith(agent, session, intent: true));
        }
        clock.Advance(TimeSpan.FromMinutes(6));

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusWith(agent, session, intent: true));
    }

    [Fact]
    public async Task Logout_revokes_the_session()
    {
        await using var agent = await TestAgent.StartAsync();
        var session = agent.SignInDirect();

        (await Post(agent, "/api/auth/logout", new { }, session)).Dispose();

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusWith(agent, session));
    }

    [Fact]
    public async Task Session_info_reports_pairing_and_sign_in()
    {
        await using var agent = await TestAgent.StartAsync();
        using var phone = new SoftwareAuthenticator();

        using var before = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/auth/session", origin: null));
        var (_, register) = await PairAsync(agent, phone);
        using var after = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/auth/session", origin: null, session: SessionCookie(register)));

        var b = await Json(before);
        var a = await Json(after);
        Assert.False(b.GetProperty("paired").GetBoolean());
        Assert.False(b.GetProperty("signedIn").GetBoolean());
        Assert.True(a.GetProperty("paired").GetBoolean());
        Assert.True(a.GetProperty("signedIn").GetBoolean());
    }

    // ---- step-up -------------------------------------------------------------------------------------------

    private static void MapDanger(Microsoft.AspNetCore.Routing.RouteGroupBuilder api) =>
        api.MapPost("/test/danger", () => Results.Json(new { done = true })).RequireStepUp();

    private static async Task<string> StepUpAsync(TestAgent agent, SoftwareAuthenticator phone, string session, string method, string path, string body)
    {
        var hash = StepUpGrants.BodyHash(Encoding.UTF8.GetBytes(body));
        using var optionsResponse = await Post(agent, "/api/auth/step-up/options", new { method, path, bodySha256 = hash }, session);
        optionsResponse.EnsureSuccessStatusCode();
        var assertion = phone.Get(await Json(optionsResponse));
        using var grant = await Post(agent, "/api/auth/step-up", new JsonObject { ["credential"] = assertion }, session);
        grant.EnsureSuccessStatusCode();
        return (await Json(grant)).GetProperty("stepUpToken").GetString()!;
    }

    private static Task<HttpResponseMessage> Danger(TestAgent agent, string session, string body, string? stepUp)
    {
        var request = TestAgent.Remote(HttpMethod.Post, "/api/test/danger", session: session,
            content: new StringContent(body, Encoding.UTF8, "application/json"));
        if (stepUp is not null) request.Headers.Add(StepUpGrants.Header, stepUp);
        return agent.SendAsync(request);
    }

    private static async Task<(TestAgent Agent, SoftwareAuthenticator Phone, string Session)> PairedWithDanger(ManualTimeProvider? clock = null)
    {
        var agent = await TestAgent.StartAsync(configureApi: MapDanger, time: clock);
        var phone = new SoftwareAuthenticator();
        var (_, register) = await PairAsync(agent, phone);
        return (agent, phone, SessionCookie(register)!);
    }

    [Fact]
    public async Task Protected_action_without_step_up_is_forbidden()
    {
        var (agent, phone, session) = await PairedWithDanger();
        await using var _ = agent; using var __ = phone;

        using var response = await Danger(agent, session, """{"x":1}""", stepUp: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Step_up_allows_exactly_one_matching_request()
    {
        var (agent, phone, session) = await PairedWithDanger();
        await using var _ = agent; using var __ = phone;
        const string body = """{"file":"report.pdf"}""";
        var token = await StepUpAsync(agent, phone, session, "POST", "/api/test/danger", body);

        using var first = await Danger(agent, session, body, token);
        using var reuse = await Danger(agent, session, body, token);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, reuse.StatusCode);
    }

    [Fact]
    public async Task Step_up_for_one_body_does_not_authorize_another()
    {
        var (agent, phone, session) = await PairedWithDanger();
        await using var _ = agent; using var __ = phone;
        var token = await StepUpAsync(agent, phone, session, "POST", "/api/test/danger", """{"file":"a.txt"}""");

        using var response = await Danger(agent, session, """{"file":"everything"}""", token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Step_up_for_another_path_does_not_authorize_this_one()
    {
        var (agent, phone, session) = await PairedWithDanger();
        await using var _ = agent; using var __ = phone;
        const string body = "{}";
        var token = await StepUpAsync(agent, phone, session, "POST", "/api/test/other", body);

        using var response = await Danger(agent, session, body, token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Step_up_expires_after_sixty_seconds()
    {
        var clock = new ManualTimeProvider(T0);
        var (agent, phone, session) = await PairedWithDanger(clock);
        await using var _ = agent; using var __ = phone;
        const string body = "{}";
        var token = await StepUpAsync(agent, phone, session, "POST", "/api/test/danger", body);

        clock.Advance(TimeSpan.FromSeconds(61));
        using var response = await Danger(agent, session, body, token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Step_up_token_is_bound_to_its_session()
    {
        var (agent, phone, session) = await PairedWithDanger();
        await using var _ = agent; using var __ = phone;
        const string body = "{}";
        var token = await StepUpAsync(agent, phone, session, "POST", "/api/test/danger", body);
        var otherSession = agent.SignInDirect();

        using var response = await Danger(agent, otherSession, body, token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Step_up_requires_user_verification()
    {
        var (agent, phone, session) = await PairedWithDanger();
        await using var _ = agent; using var __ = phone;
        phone.UserVerified = false;
        var hash = StepUpGrants.BodyHash("{}"u8);

        using var optionsResponse = await Post(agent, "/api/auth/step-up/options", new { method = "POST", path = "/api/test/danger", bodySha256 = hash }, session);
        var assertion = phone.Get(await Json(optionsResponse));
        using var grant = await Post(agent, "/api/auth/step-up", new JsonObject { ["credential"] = assertion }, session);

        Assert.Equal(HttpStatusCode.Unauthorized, grant.StatusCode);
    }
}
