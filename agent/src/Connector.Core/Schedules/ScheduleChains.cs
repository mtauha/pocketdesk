namespace Connector.Core.Schedules;

/// <summary>
/// Schedules that run around another schedule's runs (SPEC › schedule-chains, r10). <c>after</c>: once the other
/// schedule's run ends (a workflow when it finishes), optionally only when it worked. <c>before</c>: the given time
/// ahead of each of the other schedule's runs, as long as that run is known far enough ahead.
/// </summary>
public sealed class ScheduleChains(ScheduleStore store)
{
    /// <summary>Schedule <paramref name="id"/>'s run ended with <paramref name="result"/> at <paramref name="at"/>.</summary>
    public void Finished(string id, string result, DateTimeOffset at)
    {
        foreach (var s in store.ChainedTo(id).Where(s => s.Enabled && s.Trigger.Kind == "after"))
        {
            if (s.Trigger.OnlyIfOk && result != "ok") continue;
            var when = at.AddSeconds(s.Trigger.Seconds ?? 0);
            if (s.SkipUntil is { } skip && when < skip) continue;
            store.SetNext(s.Id, when);
        }
    }

    /// <summary>Points every <c>before</c> schedule at its target's next run (or makes it wait when there is none).</summary>
    public void PlanBefore(DateTimeOffset now)
    {
        var all = store.All();
        foreach (var s in all.Where(s => s.Enabled && s.Trigger.Kind == "before" && s.RetryFrom is null))
        {
            var target = all.FirstOrDefault(x => x.Id == s.Trigger.ScheduleId);
            DateTimeOffset? want = target is { Enabled: true, NextRun: { } run, RetryFrom: null } ? run.AddSeconds(-s.Trigger.Seconds!.Value) : null;
            if (want is { } w)
            {
                var handled = s.LastRun is { } last && last > s.Created ? last : s.Created;
                if (w <= handled) want = null; // already ran for this one, or it was set too late for it
                else if (s.SkipUntil is { } skip && w < skip) want = null;
                // Newly found and already well past: it was never possible (the other run was set too close), not missed.
                else if (w < now - ScheduleClock.Grace && s.NextRun != w) want = null;
            }
            if (want != s.NextRun) store.SetNext(s.Id, want);
        }
    }
}
