using Connector.Core.Audit;
using Microsoft.Extensions.Hosting;

namespace Connector.Core.Auth;

/// <summary>
/// Sessions lapse silently (10 min idle, 12 h cap). Every 30 s this ends the lapsed ones and audits each end, so
/// Activity shows it close to when it happened — the phone's next call is usually the anonymous session check,
/// which never reaches the session middleware.
/// </summary>
public sealed class SessionExpirySweeper(SessionStore sessions, AuditLog audit, TimeProvider time) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    public int Sweep()
    {
        var ended = sessions.EndAllExpired();
        foreach (var (session, reason) in ended) Record(audit, session, reason);
        return ended.Count;
    }

    internal static void Record(AuditLog audit, Session session, string reason) =>
        audit.Write("auth.session-end", $"{reason}; ended {session.ExpiresAt.UtcDateTime:yyyy-MM-dd HH:mm:ss}Z", "ok", session.Id);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        try
        {
            do { Sweep(); } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }
    }
}
