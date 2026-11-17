using System.Net.WebSockets;
using System.Text.Json;
using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Connector.Core.Hosting;
using Connector.Core.Locking;
using Connector.Core.Machine;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Connector.Core.Input;

/// <summary>Phone as mouse and keyboard (SPEC › input): Face ID buys a ticket, the ticket opens one WebSocket.</summary>
public static class InputEndpoints
{
    public static RouteGroupBuilder MapInput(this RouteGroupBuilder api)
    {
        var input = api.MapGroup("/input");

        input.MapPost("/start", (HttpContext http, InputSessions inputs) =>
            Results.Json(new { ticket = inputs.IssueTicket(SessionMiddleware.Current(http)!.Id) }))
            .RequireCapability(Capability.RemoteInput).RequireStepUp();

        input.MapGet("/live", (HttpContext http, InputConnection connection) => connection.RunAsync(http))
            .RequireCapability(Capability.RemoteInput);

        return api;
    }
}

/// <summary>
/// Runs one phone connection: ticket check, then input messages in, state changes out, until something ends it
/// (SPEC › input › Ends when). Held buttons are always released on the way out. Only start and stop are audited —
/// never what was typed or where the pointer went.
/// </summary>
public sealed class InputConnection(
    InputSessions inputs, IInputInjector injector, SessionStore sessions, RemoteAccessState remote,
    AllowlistStore allowlist, LockMonitor locks, AuditLog audit, TimeProvider time)
{
    public static TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(5);
    public static TimeSpan CheckInterval { get; set; } = TimeSpan.FromSeconds(1);
    public static TimeSpan AuthTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan TouchInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CloseGrace = TimeSpan.FromSeconds(2);
    internal const int MaxMessageBytes = 8 * 1024;

    public async Task<IResult> RunAsync(HttpContext http)
    {
        if (!http.WebSockets.IsWebSocketRequest) return Results.Json(new { error = "websocket-required" }, statusCode: StatusCodes.Status400BadRequest);
        if (SessionMiddleware.Current(http) is not { } session) return Results.Json(new { error = "signin-required" }, statusCode: StatusCodes.Status401Unauthorized);
        var cookie = http.Request.Cookies[SessionMiddleware.CookieName];

        using var socket = await http.WebSockets.AcceptWebSocketAsync();
        var buffer = new byte[MaxMessageBytes];

        string? ticket = null;
        using (var authWait = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted))
        {
            authWait.CancelAfter(AuthTimeout);
            try
            {
                var first = await ReceiveAsync(socket, buffer, authWait.Token);
                if (first.Kind == MessageKind.Text) ticket = ReadTicket(buffer.AsSpan(0, first.Length));
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException) { }
        }
        if (!inputs.TryRedeem(ticket, session.Id))
        {
            audit.Write("input.start", null, "fail: no valid ticket", session.Id);
            await CloseAsync(socket, null, WebSocketCloseStatus.PolicyViolation, "bad-ticket");
            return Results.Empty;
        }

        using var lease = inputs.Begin(session.Id);
        var controller = new InputController(injector);
        using var sendGate = new SemaphoreSlim(1, 1);
        using var receiving = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        var started = time.GetUtcNow();
        var lastInput = started.UtcTicks;
        audit.Write("input.start", null, "ok", session.Id);
        await SendAsync(socket, sendGate, new { t = "ready" });

        var monitor = MonitorAsync(socket, sendGate, lease, cookie, () => Interlocked.Read(ref lastInput), receiving);
        var closedByPhone = false;
        try
        {
            var lastTouch = started;
            while (socket.State == WebSocketState.Open)
            {
                var message = await ReceiveAsync(socket, buffer, receiving.Token);
                if (message.Kind == MessageKind.Close)
                {
                    closedByPhone = lease.StopReason is null;
                    break;
                }
                if (message.Kind != MessageKind.Text || lease.StopReason is not null) continue;

                InputOutcome outcome;
                if (locks.IsLocked) outcome = InputOutcome.Refused; // the lock screen gets nothing from us
                else outcome = controller.Handle(buffer.AsSpan(0, message.Length));
                if (outcome == InputOutcome.Ignored) continue;

                var now = time.GetUtcNow();
                Interlocked.Exchange(ref lastInput, now.UtcTicks);
                if (now - lastTouch >= TouchInterval)
                {
                    session = sessions.Touch(session); // input is user-initiated (SPEC › input › Session activity)
                    lastTouch = now;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException) { }
        finally
        {
            controller.ReleaseAll();
            lease.Stop(closedByPhone ? "phone" : "disconnected");
            try { await monitor; } catch (Exception ex) when (ex is OperationCanceledException or WebSocketException) { }
            await CloseAsync(socket, null, WebSocketCloseStatus.NormalClosure, lease.StopReason);
            var minutes = (time.GetUtcNow() - started).TotalMinutes;
            audit.Write("input.stop", $"{lease.StopReason}; {minutes:0.#} min", "ok", session.Id);
        }
        return Results.Empty;
    }

    /// <summary>Every <see cref="CheckInterval"/>: should this connection end, and has the laptop's state changed?</summary>
    private async Task MonitorAsync(WebSocket socket, SemaphoreSlim sendGate, InputLease lease, string? cookie, Func<long> lastInput, CancellationTokenSource receiving)
    {
        bool? wasLocked = null, wasElevated = null;
        string? wasWindow = null;
        using var timer = new PeriodicTimer(CheckInterval);
        while (socket.State == WebSocketState.Open)
        {
            var reason = lease.StopReason ?? EndReason(cookie, lastInput());
            if (reason is not null)
            {
                lease.Stop(reason);
                await SendAsync(socket, sendGate, new { t = "bye", reason = lease.StopReason });
                await CloseAsync(socket, sendGate, WebSocketCloseStatus.NormalClosure, lease.StopReason);
                receiving.CancelAfter(CloseGrace); // the phone should answer the close; don't wait for ever
                return;
            }

            var locked = locks.IsLocked;
            var elevated = !locked && injector.ForegroundIsElevated();
            var window = locked ? null : Shorten(injector.ForegroundTitle());
            if (locked != wasLocked || elevated != wasElevated || window != wasWindow)
            {
                await SendAsync(socket, sendGate, new { t = "state", locked, elevated, window });
                (wasLocked, wasElevated, wasWindow) = (locked, elevated, window);
            }

            try { await timer.WaitForNextTickAsync(lease.Stopping); }
            catch (OperationCanceledException) { } // stopped: the next pass sends the reason
        }
    }

    /// <summary>Titles can be long (browser tabs, documents); the phone shows one line. Never audited.</summary>
    internal static string? Shorten(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        title = title.Trim();
        return title.Length <= 120 ? title : title[..119] + "…";
    }

    private string? EndReason(string? cookie, long lastInputTicks)
    {
        if (sessions.Validate(cookie) is null) return "session-ended";
        if (remote.IsPaused) return "paused";
        if (!allowlist.IsAllowed(Capability.RemoteInput)) return "turned-off";
        if (time.GetUtcNow().UtcTicks - lastInputTicks > IdleTimeout.Ticks) return "idle";
        return null;
    }

    private enum MessageKind { Text, Binary, TooBig, Close }

    private readonly record struct Message(MessageKind Kind, int Length);

    /// <summary>Reads one whole message. Messages over the buffer are drained and reported as too big.</summary>
    private static async Task<Message> ReceiveAsync(WebSocket socket, byte[] buffer, CancellationToken ct)
    {
        var length = 0;
        var tooBig = false;
        while (true)
        {
            var segment = tooBig || length == buffer.Length ? new ArraySegment<byte>(new byte[1024]) : new ArraySegment<byte>(buffer, length, buffer.Length - length);
            var result = await socket.ReceiveAsync(segment, ct);
            if (result.MessageType == WebSocketMessageType.Close) return new Message(MessageKind.Close, 0);
            if (segment.Array == buffer) length += result.Count; else tooBig = true;
            if (!result.EndOfMessage) continue;
            if (tooBig) return new Message(MessageKind.TooBig, 0);
            return new Message(result.MessageType == WebSocketMessageType.Text ? MessageKind.Text : MessageKind.Binary, length);
        }
    }

    private static string? ReadTicket(ReadOnlySpan<byte> json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json.ToArray());
            var root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("t", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() == "auth"
                && root.TryGetProperty("ticket", out var ticket) && ticket.ValueKind == JsonValueKind.String
                ? ticket.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task SendAsync(WebSocket socket, SemaphoreSlim gate, object message)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
        await gate.WaitAsync();
        try
        {
            if (socket.State == WebSocketState.Open) await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException) { }
        finally
        {
            gate.Release();
        }
    }

    private static async Task CloseAsync(WebSocket socket, SemaphoreSlim? gate, WebSocketCloseStatus status, string? reason)
    {
        if (gate is not null) await gate.WaitAsync();
        try
        {
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var timeout = new CancellationTokenSource(CloseGrace);
                await socket.CloseOutputAsync(status, reason, timeout.Token);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or OperationCanceledException) { }
        finally
        {
            gate?.Release();
        }
    }
}
