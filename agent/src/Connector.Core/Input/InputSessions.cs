using System.Collections.Concurrent;
using Connector.Core.Auth;

namespace Connector.Core.Input;

/// <summary>
/// Who is controlling the mouse and keyboard (SPEC › input). Issues the single-use tickets that a Face ID approval
/// buys, and holds the one active <see cref="InputLease"/> — a new one ends the old. The tray watches
/// <see cref="ActiveChanged"/> to show the laptop that the phone is in control.
/// </summary>
public sealed class InputSessions(TimeProvider time)
{
    public static readonly TimeSpan TicketLifetime = TimeSpan.FromSeconds(30);

    private sealed record Ticket(string SessionId, DateTimeOffset Expires);

    private readonly ConcurrentDictionary<string, Ticket> _tickets = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private InputLease? _active;

    /// <summary>Raised with true when control starts and false when it ends. May fire on any thread.</summary>
    public event Action<bool>? ActiveChanged;

    public bool IsActive
    {
        get { lock (_gate) return _active is not null; }
    }

    public string IssueTicket(string sessionId)
    {
        var now = time.GetUtcNow();
        foreach (var (key, stale) in _tickets)
        {
            if (stale.Expires <= now) _tickets.TryRemove(key, out _);
        }
        var token = Base64Url.NewToken();
        _tickets[token] = new Ticket(sessionId, now + TicketLifetime);
        return token;
    }

    /// <summary>Consumes the ticket (always) and reports whether it was issued to this session and is still fresh.</summary>
    public bool TryRedeem(string? ticket, string sessionId)
    {
        if (string.IsNullOrEmpty(ticket) || ticket.Length > 128 || !_tickets.TryRemove(ticket, out var issued)) return false;
        return issued.SessionId == sessionId && time.GetUtcNow() < issued.Expires;
    }

    /// <summary>Takes control, ending whoever had it.</summary>
    public InputLease Begin(string sessionId)
    {
        InputLease? previous;
        var lease = new InputLease(this, sessionId);
        lock (_gate)
        {
            previous = _active;
            _active = lease;
        }
        previous?.Stop("replaced");
        if (previous is null) ActiveChanged?.Invoke(true);
        return lease;
    }

    /// <summary>Ends any active control, e.g. from the tray's "Stop phone control".</summary>
    public void StopAll(string reason)
    {
        InputLease? active;
        lock (_gate) active = _active;
        active?.Stop(reason);
    }

    internal void End(InputLease lease)
    {
        bool ended;
        lock (_gate)
        {
            ended = ReferenceEquals(_active, lease);
            if (ended) _active = null;
        }
        if (ended) ActiveChanged?.Invoke(false);
    }
}

/// <summary>One phone connection's hold on the mouse and keyboard. Stopping it asks the connection to close.</summary>
public sealed class InputLease : IDisposable
{
    private readonly InputSessions _owner;
    private readonly CancellationTokenSource _stopping = new();
    private string? _reason;

    internal InputLease(InputSessions owner, string sessionId)
    {
        _owner = owner;
        SessionId = sessionId;
    }

    public string SessionId { get; }

    public CancellationToken Stopping => _stopping.Token;

    /// <summary>Why it was stopped (first reason wins), or null while it runs.</summary>
    public string? StopReason => Volatile.Read(ref _reason);

    public void Stop(string reason)
    {
        if (Interlocked.CompareExchange(ref _reason, reason, null) is null)
        {
            try { _stopping.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    public void Dispose()
    {
        _owner.End(this);
        _stopping.Dispose();
    }
}
