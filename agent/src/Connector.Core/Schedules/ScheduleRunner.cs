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
    WorkflowEngine engine, WorkflowStore library, ScheduleReminders reminders)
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
            var handled = 0;
            foreach (var s in store.All().Where(s => s.Enabled && s.NextRun is { } next && next <= now))
            {
                var due = s.NextRun!.Value;
                var (result, ran, steps) = Decide(s, due, now);
                var after = time.GetUtcNow();
                store.Record(s.Id, after, result, ScheduleClock.After(s.Trigger, due, after, Zone), ran);
                audit.Write("schedule.run", s.Label, result);
                // A workflow keeps going after this second; the engine writes its final result over "running".
                if (steps is not null && engine.Start(s.Label, steps, s.Id) is null) store.Finish(s.Id, "skipped: too many workflows running");
                handled++;
            }
            return handled;
        }
    }

    private (string Result, bool Ran, IReadOnlyList<WorkflowStep>? Steps) Decide(Schedule s, DateTimeOffset due, DateTimeOffset now)
    {
        if (now - due > ScheduleClock.Grace) return ("missed: the laptop was asleep or busy", false, null);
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
                    _ = reminders.Check(time.GetUtcNow()); // sends in the background; never delays a run
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { } // try again next second; never stop the loop
            }
        }
        catch (OperationCanceledException) { }
    }
}
