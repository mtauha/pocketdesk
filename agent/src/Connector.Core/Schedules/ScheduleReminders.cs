using Connector.Core.Allowlist;
using Connector.Core.Hosting;
using Connector.Core.Locking;
using Connector.Core.Push;

namespace Connector.Core.Schedules;

/// <summary>
/// A push notification on the phone about 15 s before a schedule runs (SPEC › schedule-reminders, amendment r6).
/// At most once per occurrence; never for a run that would be skipped; never for fast repeating schedules.
/// Delivery is the push service's (Apple's or Google's) and best effort — the run itself never waits for it.
/// </summary>
public sealed class ScheduleReminders(ScheduleStore store, AllowlistStore allowlist, RemoteAccessState remote, LockMonitor locks, PushSender sender, PushStore push)
{
    public static readonly TimeSpan Lead = TimeSpan.FromSeconds(15);
    /// <summary>Too close to the run to be useful (e.g. created 3 s before it).</summary>
    public static readonly TimeSpan MinNotice = TimeSpan.FromSeconds(5);
    /// <summary>`every` schedules shorter than this would buzz the phone constantly.</summary>
    public const int MinEverySeconds = 300;

    public const string Path = "/system/schedules";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _reminded = [];

    /// <summary>Starts a send for each schedule now inside its reminder window. Returns the sends, so tests can await them.</summary>
    public Task Check(DateTimeOffset now)
    {
        if (!allowlist.IsAllowed(Capability.ScheduleReminders) || !allowlist.IsAllowed(Capability.Schedules) || remote.IsPaused) return Task.CompletedTask;
        if (push.Subscription is null) return Task.CompletedTask;

        var sends = new List<Task>();
        lock (_gate)
        {
            var schedules = store.All();
            foreach (var id in _reminded.Keys.Where(id => schedules.All(s => s.Id != id)).ToList()) _reminded.Remove(id);

            foreach (var s in schedules)
            {
                if (!s.Enabled || s.NextRun is not { } next) continue;
                var left = next - now;
                if (left > Lead || left < MinNotice) continue;
                if (_reminded.TryGetValue(s.Id, out var done) && done == next) continue;
                _reminded[s.Id] = next; // once per occurrence, even if the send fails
                if (s.Trigger.Kind == "every" && s.Trigger.Seconds < MinEverySeconds) continue;
                if (!ScheduleRules.Allowed(s.Action, allowlist)) continue;
                if (s.Action.IsInput && locks.IsLocked) continue;

                var at = TimeZoneInfo.ConvertTime(next, ScheduleRunner.Zone);
                sends.Add(Task.Run(() => sender.SendAsync(s.Label, $"Runs at {at:HH:mm:ss}", Path)));
            }
        }
        return Task.WhenAll(sends);
    }
}
