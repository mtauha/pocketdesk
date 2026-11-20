using Connector.Core.Allowlist;
using Connector.Core.Hosting;
using Connector.Core.Power;

namespace Connector.Core.Schedules;

/// <summary>
/// Wakes the laptop for schedules that ask for it (SPEC › schedule-options, r8). Each second: points the one wake
/// timer at 60 s before the soonest regular run of a wake schedule (retries never wake the laptop), and holds the
/// system awake from 90 s before such a run until it has finished — a workflow until it ends, at most an hour.
/// </summary>
public sealed class ScheduleWake(ScheduleStore store, WorkflowEngine engine, AllowlistStore allowlist, RemoteAccessState remote, IWakeHardware hardware)
{
    public static readonly TimeSpan HoldBefore = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan MaxHold = TimeSpan.FromHours(1);

    private readonly Lock _gate = new();
    private DateTimeOffset? _wakeAt;
    private bool _wakeSet;
    private bool _held;

    /// <summary>The time the wake timer is set for (null = none). For the phone and tests.</summary>
    public DateTimeOffset? WakeAt { get { lock (_gate) return _wakeAt; } }

    public bool Holding { get { lock (_gate) return _held; } }

    public WakePolicy Policy() => hardware.Policy();

    public void Update(DateTimeOffset now)
    {
        lock (_gate)
        {
            var active = !remote.IsPaused && allowlist.IsAllowed(Capability.Schedules);
            var wakeSchedules = active ? store.All().Where(s => s.Wake && s.Enabled && s.NextRun is not null).ToList() : [];

            // The timer: the soonest regular run (not a retry) that's still far enough ahead to sleep before it.
            DateTimeOffset? target = wakeSchedules
                .Where(s => s.RetryFrom is null)
                .Select(s => s.NextRun!.Value - ScheduleClock.WakeLead)
                .Where(t => t > now)
                .Order()
                .Cast<DateTimeOffset?>()
                .FirstOrDefault();
            if (!_wakeSet || target != _wakeAt)
            {
                hardware.WakeAt(target);
                _wakeAt = target;
                _wakeSet = true;
            }

            // Stay awake around a wake schedule's run, and while a workflow it started is still going.
            var ids = wakeSchedules.Select(s => s.Id).ToHashSet();
            var hold = wakeSchedules.Any(s => s.RetryFrom is null && s.NextRun!.Value - now <= HoldBefore)
                || (active && engine.Runs().Any(r => r.ScheduleId is { } id && IsWake(id, ids) && now - r.Started < MaxHold));
            if (hold != _held)
            {
                hardware.HoldAwake(hold);
                _held = hold;
            }
        }

        bool IsWake(string id, HashSet<string> enabledWake) => enabledWake.Contains(id) || store.Find(id) is { Wake: true };
    }
}
