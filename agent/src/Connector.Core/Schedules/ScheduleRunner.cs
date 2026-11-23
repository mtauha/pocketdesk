using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Hosting;
using Microsoft.Extensions.Hosting;

namespace Connector.Core.Schedules;

/// <summary>
/// Runs due schedules (SPEC › schedules) — Connector's own timer, nothing registered with Windows. Every run goes
/// through the same rules as a tap on the phone: the permission is re-checked, app controls are found again by their
/// expectation and refused when missing or ambiguous, and every outcome is audited.
/// </summary>
public sealed class ScheduleRunner(
    ScheduleStore store, AllowlistStore allowlist, RemoteAccessState remote, AuditLog audit, TimeProvider time, LaptopActions laptop,
    WorkflowEngine engine, WorkflowStore library, ScheduleReminders reminders, ScheduleWake wake, ScheduleChains chains)
    : BackgroundService
{
    /// <summary>Clock times are the laptop's. Tests pin a zone.</summary>
    public static TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Local;

    private readonly Lock _gate = new();

    /// <summary>The windows of a running allowed app. Tests substitute this so they never touch real windows.</summary>
    internal Func<AllowedApp, IReadOnlyList<IntPtr>>? WindowsOf { get => laptop.WindowsOf; set => laptop.WindowsOf = value; }

    /// <summary>Runs everything that is due now, one at a time. Returns how many schedules were handled.</summary>
    public int RunDue()
    {
        lock (_gate)
        {
            var now = time.GetUtcNow();
            chains.PlanBefore(now);
            var handled = 0;
            foreach (var s in store.All().Where(s => s.Enabled && s.NextRun is { } next && next <= now))
            {
                var due = s.NextRun!.Value;
                var occurrence = s.RetryFrom ?? due; // a retry belongs to the run that was due then
                // Late (laptop asleep or off): missed — unless the schedule retries, then it runs now, within 24 h.
                var late = now - due > ScheduleClock.Grace && !(s.Retry && now - occurrence < ScheduleClock.RetryWindow);
                var (result, ran, steps) = late ? ("missed: the laptop was asleep or busy", false, null) : Decide(s);
                var after = time.GetUtcNow();
                var regular = ScheduleClock.After(s.Trigger, occurrence, after, Zone);
                // A workflow's result comes when it ends; the engine plans its retry then.
                var (next, retryFrom, recorded) = steps is null ? ScheduleClock.Plan(s.Retry, occurrence, regular, after, result) : (regular, null, result);
                store.Record(s.Id, after, recorded, next, ran, retryFrom, waits: s.Trigger.Chained);
                if (ran && steps is null) chains.Finished(s.Id, result, after);
                audit.Write("schedule.run", s.Label, recorded + (retryFrom is null ? "" : "; retrying in a minute"));
                if (steps is not null && engine.Start(s.Label, steps, s.Id, occurrence) is null)
                {
                    const string busy = "skipped: too many workflows running";
                    var (n2, r2, res2) = ScheduleClock.Plan(s.Retry, occurrence, regular, after, busy);
                    if (r2 is { } from && n2 is { } at) store.RetryAt(s.Id, at, from);
                    store.Finish(s.Id, res2);
                }
                handled++;
            }
            return handled;
        }
    }

    private (string Result, bool Ran, IReadOnlyList<WorkflowStep>? Steps) Decide(Schedule s)
    {
        if (remote.IsPaused) return ("skipped: remote access paused", false, null);
        if (!allowlist.IsAllowed(Capability.Schedules)) return ("skipped: schedules are turned off", false, null);
        if (s.Action.IsWorkflow)
        {
            if (engine.IsRunning(s.Id)) return ("skipped: still running", false, null);
            if (WorkflowRules.StepsOf(s.Action, library.Find) is not { } steps) return ("fail: that saved workflow was deleted", false, null);
            if (!WorkflowRules.Allowed(steps, allowlist, library.Find)) return ("skipped: no longer allowed", false, null);
            return ("running", true, steps);
        }
        if (laptop.Refusal(s.Action) is { } refused) return (refused, false, null);
        return (laptop.Execute(s.Action), true, null);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { store.EndInterruptedRuns(); } catch (Microsoft.Data.Sqlite.SqliteException) { }
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    RunDue();
                    engine.Tick();
                    wake.Update(time.GetUtcNow());
                    _ = reminders.Check(time.GetUtcNow()); // sends in the background; never delays a run
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { } // try again next second; never stop the loop
            }
        }
        catch (OperationCanceledException) { }
    }
}
