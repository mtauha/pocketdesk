using Connector.Core.Hosting;
using Microsoft.AspNetCore.Http;

namespace Connector.Core.Auth;

/// <summary>
/// Requires a live passkey session for the API, except the sign-in/pairing endpoints. Renews the idle window only on
/// user-initiated requests: any non-GET, or a GET carrying <c>X-User-Intent: 1</c> (SPEC › auth › Session).
/// </summary>
public sealed class SessionMiddleware(RequestDelegate next, SessionStore sessions, AgentOptions options, Connector.Core.Audit.AuditLog audit)
{
    public const string CookieName = "__Host-session";
    public const string IntentHeader = "X-User-Intent";
    private const string ItemKey = "connector.session";

    private static readonly string[] AnonymousPrefixes =
    [
        "/api/auth/pair", "/api/auth/register", "/api/auth/login", "/api/auth/session", "/api/auth/logout",
    ];

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        if (!path.StartsWithSegments("/api") || IsAnonymous(path) || IsDevLoopback(context, options))
        {
            await next(context);
            return;
        }

        var token = context.Request.Cookies[CookieName];
        var session = sessions.Validate(token);
        if (session is null)
        {
            // Sessions end silently on the laptop; record the end the first time the phone comes back after it.
            if (sessions.EndIfExpired(token) is var (ended, reason))
            {
                audit.Write("auth.session-end", $"{reason}; ended {ended.ExpiresAt:yyyy-MM-dd HH:mm:ss}Z", "ok", ended.Id);
            }
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { error = "signin-required" });
            return;
        }

        if (IsUserIntent(context.Request)) session = sessions.Touch(session);
        context.Items[ItemKey] = session;
        await next(context);
    }

    public static Session? Current(HttpContext context) => context.Items[ItemKey] as Session;

    internal static bool IsUserIntent(HttpRequest request) =>
        !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) || request.Headers[IntentHeader] == "1";

    private static bool IsAnonymous(PathString path) => AnonymousPrefixes.Any(p => path.StartsWithSegments(p));

    internal static bool IsDevLoopback(HttpContext context, AgentOptions options) =>
        options.AllowLoopbackForDevelopment && context.Request.Host.Host is "127.0.0.1" or "localhost" or "[::1]";
}
