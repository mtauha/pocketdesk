using System.Threading.Channels;
using Connector.Core.Allowlist;
using Connector.Core.Auth;
using Connector.Core.Hosting;
using Connector.Core.Locking;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Connector.Core.Phone;

/// <summary>
/// <c>GET /api/events</c> — Server-Sent Events telling the phone that something it shows has changed, so it stays in
/// sync without polling: <c>event: changed</c> with data <c>allowlist</c> (apps, folders, capabilities edited in
/// settings) or <c>system</c> (laptop locked / unlocked). Only a nudge, never the data itself; the phone re-reads the
/// usual endpoints. Like any GET without <c>X-User-Intent</c> it never renews the session, and the stream ends when
/// the session does or remote access is paused.
/// </summary>
public static class LiveEvents
{
    /// <summary>Keep-alive comment interval; also how often the session is re-checked.</summary>
    public static TimeSpan Heartbeat { get; set; } = TimeSpan.FromSeconds(25);

    public static RouteGroupBuilder MapLiveEvents(this RouteGroupBuilder api)
    {
        api.MapGet("/events", (HttpContext http, AllowlistStore allowlist, LockMonitor locks, SessionStore sessions, RemoteAccessState remote) =>
            StreamAsync(http, allowlist, locks, sessions, remote));
        return api;
    }

    private static async Task<IResult> StreamAsync(HttpContext http, AllowlistStore allowlist, LockMonitor locks, SessionStore sessions, RemoteAccessState remote)
    {
        if (SessionMiddleware.Current(http) is null) return Results.Json(new { error = "signin-required" }, statusCode: StatusCodes.Status401Unauthorized);
        var cookie = http.Request.Cookies[SessionMiddleware.CookieName];
        var ct = http.RequestAborted;

        var changes = Channel.CreateBounded<string>(new BoundedChannelOptions(16) { FullMode = BoundedChannelFullMode.DropOldest });
        void OnAllowlist() => changes.Writer.TryWrite("allowlist");
        void OnLock(bool _) => changes.Writer.TryWrite("system");
        void OnPause(bool paused) { if (paused) changes.Writer.TryComplete(); }
        allowlist.Changed += OnAllowlist;
        locks.Changed += OnLock;
        remote.PausedChanged += OnPause;
        try
        {
            http.Response.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache";
            await WriteAsync(http, ": connected\n\n", ct);

            while (!ct.IsCancellationRequested)
            {
                string? what = null;
                using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    wait.CancelAfter(Heartbeat);
                    try
                    {
                        what = await changes.Reader.ReadAsync(wait.Token);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { } // heartbeat due
                    catch (ChannelClosedException) { break; } // paused
                }
                if (sessions.Validate(cookie) is null || remote.IsPaused) break;
                await WriteAsync(http, what is null ? ": ping\n\n" : $"event: changed\ndata: {what}\n\n", ct);
            }
        }
        catch (OperationCanceledException) { } // the phone went away
        finally
        {
            allowlist.Changed -= OnAllowlist;
            locks.Changed -= OnLock;
            remote.PausedChanged -= OnPause;
        }
        return Results.Empty;
    }

    private static async Task WriteAsync(HttpContext http, string text, CancellationToken ct)
    {
        await http.Response.WriteAsync(text, ct);
        await http.Response.Body.FlushAsync(ct);
    }
}
