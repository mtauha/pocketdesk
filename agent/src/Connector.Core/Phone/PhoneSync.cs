using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using Connector.Core.Allowlist;
using Connector.Core.Auth;
using Connector.Core.Hosting;
using Connector.Core.Locking;
using Connector.Core.Power;
using Connector.Core.Schedules;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Connector.Core.Phone;

public static class PhoneSyncEndpoints
{
    public static RouteGroupBuilder MapPhoneSync(this RouteGroupBuilder api)
    {
        api.MapGet("/sync", (HttpContext http, PhoneSync sync) => sync.RunAsync(http));
        return api;
    }
}

/// <summary>
/// <c>WS /api/sync</c> — push sync for the phone (SPEC r4.2). On connect, and right after every change, the laptop sends
/// the phone's lists themselves: <c>{"t":"state","seq":n,"apps"?,"folders"?,"system"?}</c>. Allowlist edits in
/// settings send all three; lock / unlock sends <c>system</c>. One connection delivers messages in order, so a newer
/// state can never be overtaken by an older one. The phone sends nothing. Traffic here never renews the session; the
/// socket closes with reason <c>session-ended</c> or <c>paused</c>.
/// </summary>
public sealed class PhoneSync(AllowlistStore allowlist, RunningApps running, LockMonitor locks, KeepAwake keepAwake,
    SessionStore sessions, RemoteAccessState remote, ScheduleStore schedules, WorkflowStore workflows, WorkflowEngine engine)
{
    /// <summary>How often the session and pause state are re-checked.</summary>
    public static TimeSpan CheckInterval { get; set; } = TimeSpan.FromSeconds(5);

    [Flags]
    private enum Part { None = 0, Apps = 1, Folders = 2, System = 4, Schedules = 8, Workflows = 16, Runs = 32, All = Apps | Folders | System | Schedules | Workflows | Runs }

    public async Task<IResult> RunAsync(HttpContext http)
    {
        if (!http.WebSockets.IsWebSocketRequest) return Results.Json(new { error = "websocket-required" }, statusCode: StatusCodes.Status400BadRequest);
        if (SessionMiddleware.Current(http) is null) return Results.Json(new { error = "signin-required" }, statusCode: StatusCodes.Status401Unauthorized);
        var cookie = http.Request.Cookies[SessionMiddleware.CookieName];

        using var socket = await http.WebSockets.AcceptWebSocketAsync();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        var changes = Channel.CreateUnbounded<Part>();
        void OnAllowlist() => changes.Writer.TryWrite(Part.All);
        void OnLock(bool _) => changes.Writer.TryWrite(Part.System);
        void OnSchedules() => changes.Writer.TryWrite(Part.Schedules);
        void OnWorkflows() => changes.Writer.TryWrite(Part.Workflows);
        void OnRuns() => changes.Writer.TryWrite(Part.Runs);
        allowlist.Changed += OnAllowlist;
        locks.Changed += OnLock;
        schedules.Changed += OnSchedules;
        workflows.Changed += OnWorkflows;
        engine.Changed += OnRuns;
        changes.Writer.TryWrite(Part.All); // the full picture first

        string? reason = null;
        try
        {
            var send = SendLoopAsync(socket, changes.Reader, stop.Token);
            var watch = WatchAsync(cookie, r => { reason = r; changes.Writer.TryComplete(); }, stop.Token);
            var listen = DrainAsync(socket, stop.Token);
            await Task.WhenAny(send, listen);
            stop.Cancel();
            await Task.WhenAll(Quiet(send), Quiet(watch), Quiet(listen));
        }
        finally
        {
            allowlist.Changed -= OnAllowlist;
            locks.Changed -= OnLock;
            schedules.Changed -= OnSchedules;
            workflows.Changed -= OnWorkflows;
            engine.Changed -= OnRuns;
        }

        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, reason ?? "closing", timeout.Token); }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
        }
        return Results.Empty;
    }

    /// <summary>Sends one message per batch of changes — several quick edits become one up-to-date state.</summary>
    private async Task SendLoopAsync(WebSocket socket, ChannelReader<Part> changes, CancellationToken ct)
    {
        var seq = 0L;
        while (await changes.WaitToReadAsync(ct))
        {
            var parts = Part.None;
            while (changes.TryRead(out var part)) parts |= part;
            var message = new Dictionary<string, object> { ["t"] = "state", ["seq"] = ++seq };
            if (parts.HasFlag(Part.Apps)) message["apps"] = PhoneViews.Apps(allowlist, running);
            if (parts.HasFlag(Part.Folders)) message["folders"] = PhoneViews.Folders(allowlist);
            if (parts.HasFlag(Part.System)) message["system"] = PhoneViews.System(allowlist, locks, keepAwake);
            // Schedules only exist for the phone while the capability is on (otherwise they're 404 too).
            if (parts.HasFlag(Part.Schedules)) message["schedules"] = allowlist.IsAllowed(Capability.Schedules) ? schedules.All() : [];
            if (parts.HasFlag(Part.Workflows)) message["workflows"] = allowlist.IsAllowed(Capability.Schedules) ? workflows.All() : [];
            if (parts.HasFlag(Part.Runs)) message["runs"] = allowlist.IsAllowed(Capability.Schedules) ? engine.Runs() : [];
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message, JsonSerializerOptions.Web);
            await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
        }
    }

    private async Task WatchAsync(string? cookie, Action<string> end, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(CheckInterval);
        while (await timer.WaitForNextTickAsync(ct))
        {
            if (sessions.Validate(cookie) is null) { end("session-ended"); return; }
            if (remote.IsPaused) { end("paused"); return; }
        }
    }

    /// <summary>The phone sends nothing; reading only notices when it goes away.</summary>
    private static async Task DrainAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[256];
        while (socket.State == WebSocketState.Open)
        {
            var result = await socket.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close) return;
        }
    }

    private static async Task Quiet(Task task)
    {
        try { await task; }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ChannelClosedException) { }
    }
}
