using Connector.Core.Audit;
using Connector.Core.Hosting;
using Microsoft.AspNetCore.Http;

namespace Connector.Core.Security;

/// <summary>
/// First gate for every request (SPEC › Network & trust layout). In order:
/// 1. Host must be exactly the laptop's Tailscale name (all requests)          → 403
/// 2. Trust identity must be configured (API)                                    → 503
/// 3. Tailscale-User-Login must be the owner (API; defence in depth)            → 401
/// 4. Origin must be exactly https://&lt;host&gt; for changes and WebSockets (API)   → 403
/// 5. Remote access must not be paused (API, except /api/status)                → 503
/// The passkey session (M4) is the real gate; this layer rejects anything that didn't come through `tailscale serve`
/// from the owner's tailnet, and cross-site requests.
/// </summary>
public sealed class RemoteGuardMiddleware(
    RequestDelegate next, TrustSettings trust, RemoteAccessState remote, AuditLog audit, AgentOptions options)
{
    public const string IdentityHeader = "Tailscale-User-Login";

    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        var isApi = request.Path.StartsWithSegments("/api");
        var isStatus = request.Path.Equals("/api/status", StringComparison.OrdinalIgnoreCase);

        if (options.AllowLoopbackForDevelopment && IsLoopbackHost(request.Host.Host))
        {
            if (isApi && !isStatus && remote.IsPaused) { await Reject(context, StatusCodes.Status503ServiceUnavailable, "paused"); return; }
            await next(context);
            return;
        }

        var identity = trust.Current;
        if (identity is null)
        {
            if (isApi) { await Reject(context, StatusCodes.Status503ServiceUnavailable, "setup-required"); return; }
            await next(context); // static app shell carries nothing sensitive
            return;
        }

        if (!HostMatches(request.Host, identity.PublicHost))
        {
            await Reject(context, StatusCodes.Status403Forbidden, "bad-host");
            return;
        }

        if (!isApi)
        {
            await next(context);
            return;
        }

        var login = request.Headers[IdentityHeader].ToString();
        if (!string.Equals(login, identity.OwnerLogin, StringComparison.OrdinalIgnoreCase))
        {
            await Reject(context, StatusCodes.Status401Unauthorized, login.Length == 0 ? "missing-identity" : "foreign-identity");
            return;
        }

        var origin = request.Headers.Origin.ToString();
        var needsOrigin = !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) || context.WebSockets.IsWebSocketRequest;
        if ((needsOrigin || origin.Length > 0) && !string.Equals(origin, identity.Origin, StringComparison.OrdinalIgnoreCase))
        {
            await Reject(context, StatusCodes.Status403Forbidden, origin.Length == 0 ? "missing-origin" : "bad-origin");
            return;
        }

        if (remote.IsPaused && !isStatus)
        {
            await Reject(context, StatusCodes.Status503ServiceUnavailable, "paused");
            return;
        }

        await next(context);
    }

    internal static bool HostMatches(HostString host, string publicHost) =>
        string.Equals(host.Host, publicHost, StringComparison.OrdinalIgnoreCase) && (host.Port is null or 443);

    private static bool IsLoopbackHost(string host) =>
        host is "127.0.0.1" or "[::1]" or "::1" || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase);

    private async Task Reject(HttpContext context, int status, string reason)
    {
        audit.Write("guard.reject", $"{context.Request.Method} {context.Request.Path}", reason,
            tailscaleLogin: NullIfEmpty(context.Request.Headers[IdentityHeader].ToString()));
        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(new { error = reason });
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;
}
