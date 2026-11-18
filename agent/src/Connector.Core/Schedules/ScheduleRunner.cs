using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Hosting;
using Connector.Core.Input;
using Connector.Core.Locking;
using Connector.Core.Machine;
using Connector.Core.Power;
using Connector.Core.Windows;
using Microsoft.Extensions.Hosting;

namespace Connector.Core.Schedules;

/// <summary>
/// Runs due schedules (SPEC › schedules) — Connector's own timer, nothing registered with Windows. Every run goes
/// through the same rules as a tap on the phone: the permission is re-checked, app controls are found again by their
/// expectation and refused when missing or ambiguous, and every outcome is audited.
/// </summary>
public sealed class ScheduleRunner(
    ScheduleStore store, AllowlistStore allowlist, RunningApps running, IWindowAutomation uia, ISystemActions system,
    KeepAwake keepAwake, RemoteAccessState remote, AuditLog audit, TimeProvider time, IInputInjector input, LockMonitor locks,
    ScheduleReminders reminders)
    : BackgroundService
{
    /// <summary>Clock times are the laptop's. Tests pin a zone.</summary>
    public static TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Local;

    private readonly Lock _gate = new();

    /// <summary>The windows of a running allowed app. Tests substitute this so they never touch real windows.</summary>
    internal Func<AllowedApp, IReadOnlyList<IntPtr>>? WindowsOf { get; set; }

    private IReadOnlyList<IntPtr> Windows(AllowedApp app) => WindowsOf is { } f
        ? f(app)
        : running.List().Where(r => AppMatcher.Matches(app.Identity, r.Identity)).SelectMany(r => r.Windows).Select(w => w.Handle).ToList();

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
                var (result, ran) = Decide(s, due, now);
                var after = time.GetUtcNow();
                store.Record(s.Id, after, result, ScheduleClock.After(s.Trigger, due, after, Zone), ran);
                audit.Write("schedule.run", s.Label, result);
                handled++;
            }
            return handled;
        }
    }

    private (string Result, bool Ran) Decide(Schedule s, DateTimeOffset due, DateTimeOffset now)
    {
        if (now - due > ScheduleClock.Grace) return ("missed: the laptop was asleep or busy", false);
        if (remote.IsPaused) return ("skipped: remote access paused", false);
        if (!allowlist.IsAllowed(Capability.Schedules)) return ("skipped: schedules are turned off", false);
        if (!ScheduleRules.Allowed(s.Action, allowlist)) return ("skipped: no longer allowed", false);
        if (s.Action.IsInput && locks.IsLocked) return ("skipped: the laptop is locked", false); // input can't reach the lock screen
        try
        {
            return (Execute(s.Action), true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return ("fail: " + ex.GetType().Name, true);
        }
    }

    private string Execute(ScheduleAction action) => action.Kind switch
    {
        "control" => PressControl(action),
        "launch" => allowlist.App(action.AppId!) is { } app && WindowEndpoints.Launch(app.Identity) ? "ok" : "fail: couldn't open the app",
        "system" => RunSystem(action.Name!),
        _ when action.IsInput => input.ForegroundIsElevated() ? "fail: an admin window is in front" : InputScheduling.Run(action, input),
        _ => "fail: unknown action",
    };

    private string PressControl(ScheduleAction action)
    {
        var app = allowlist.App(action.AppId!)!;
        var expect = action.Expect!;
        var windows = Windows(app);
        if (windows.Count == 0) return "fail: app not running";

        var matches = new List<(IntPtr Window, ControlView Control)>();
        foreach (var w in windows)
        {
            var snapshot = uia.Snapshot(w);
            if (snapshot.FrameOnly)
            {
                uia.RestoreWithoutActivating(w);
                snapshot = uia.Snapshot(w);
            }
            matches.AddRange(snapshot.Controls.Where(c => ControlResolver.Matches(c, expect)).Select(c => (w, c)));
        }
        if (matches.Count == 0) return "fail: control not on screen";
        if (matches.Count > 1) return "fail: more than one matching control"; // fail closed, never guess

        var (window, control) = matches[0];
        var result = uia.Act(window, control.ControlId, action.Action!, new ActionRequest(expect, action.Value));
        return result.Outcome switch
        {
            ActionOutcome.Done => "ok",
            ActionOutcome.NotSupported => "fail: the control can't do that now",
            _ => "fail: control changed",
        };
    }

    private string RunSystem(string name)
    {
        switch (name)
        {
            case "lock":
                system.Lock();
                return "ok";
            case "sleep":
                keepAwake.ReleaseForSleep(); // our own display request would hold Modern Standby off
                if (system.Sleep()) return "ok";
                keepAwake.Apply();
                return "fail: Windows refused";
            case "restart":
                return system.Restart() ? "ok" : "fail: Windows refused";
            case "shutdown":
                return system.Shutdown() ? "ok" : "fail: Windows refused";
            case "keep-awake-on":
            case "keep-awake-off":
                keepAwake.SetWanted(name == "keep-awake-on");
                return "ok";
            default:
                return "fail: unknown action";
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    RunDue();
                    _ = reminders.Check(time.GetUtcNow()); // sends in the background; never delays a run
                }
                catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException) { } // try again next second
            }
        }
        catch (OperationCanceledException) { }
    }
}
