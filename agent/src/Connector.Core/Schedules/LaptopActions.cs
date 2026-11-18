using Connector.Core.Allowlist;
using Connector.Core.Hosting;
using Connector.Core.Input;
using Connector.Core.Locking;
using Connector.Core.Machine;
using Connector.Core.Power;
using Connector.Core.Windows;

namespace Connector.Core.Schedules;

/// <summary>A condition that can't be answered safely (e.g. two matching controls). Ends the run.</summary>
public sealed class WorkflowFailure(string message) : Exception(message);

/// <summary>
/// Does one scheduled action, or answers one workflow condition, on the laptop — with the same rules as a tap on the
/// phone: app controls are found again by their expectation and refused when missing or ambiguous.
/// Shared by <see cref="ScheduleRunner"/> and <see cref="WorkflowEngine"/>.
/// </summary>
public sealed class LaptopActions(
    AllowlistStore allowlist, RunningApps running, IWindowAutomation uia, ISystemActions system, KeepAwake keepAwake,
    IInputInjector input, LockMonitor locks)
{
    /// <summary>The windows of a running allowed app. Tests substitute this so they never touch real windows.</summary>
    internal Func<AllowedApp, IReadOnlyList<IntPtr>>? WindowsOf { get; set; }

    private IReadOnlyList<IntPtr> Windows(AllowedApp app) => WindowsOf is { } f
        ? f(app)
        : running.List().Where(r => AppMatcher.Matches(app.Identity, r.Identity)).SelectMany(r => r.Windows).Select(w => w.Handle).ToList();

    /// <summary>Why the action can't run right now (it is then skipped, not attempted), or null.</summary>
    public string? Refusal(ScheduleAction action)
    {
        if (!ScheduleRules.Allowed(action, allowlist)) return "skipped: no longer allowed";
        if (action.IsInput && locks.IsLocked) return "skipped: the laptop is locked"; // input can't reach the lock screen
        return null;
    }

    /// <summary>Does the action. Returns "ok" or "fail: …".</summary>
    public string Execute(ScheduleAction action)
    {
        try
        {
            return action.Kind switch
            {
                "control" => PressControl(action),
                "launch" => allowlist.App(action.AppId!) is { } app && WindowEndpoints.Launch(app.Identity) ? "ok" : "fail: couldn't open the app",
                "system" => RunSystem(action.Name!),
                _ when action.IsInput => input.ForegroundIsElevated() ? "fail: an admin window is in front" : InputScheduling.Run(action, input),
                _ => "fail: unknown action",
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return "fail: " + ex.GetType().Name;
        }
    }

    /// <summary>Answers a condition. Throws <see cref="WorkflowFailure"/> when it can't be answered safely.</summary>
    public bool Test(WorkflowCondition c, bool lastOk, DateTimeOffset now)
    {
        if (!WorkflowRules.ConditionAllowed(c, allowlist)) throw new WorkflowFailure("skipped: no longer allowed");
        var answer = c.Kind switch
        {
            "app-running" => Windows(allowlist.App(c.AppId!)!).Count > 0,
            "control" => TestControl(c),
            "locked" => locks.IsLocked,
            "window" => input.ForegroundTitle() is { } title && title.Contains(c.Text!, StringComparison.CurrentCultureIgnoreCase),
            "time" => InWindow(TimeZoneInfo.ConvertTime(now, ScheduleRunner.Zone).TimeOfDay, ScheduleRules.ParseTime(c.From)!.Value, ScheduleRules.ParseTime(c.To)!.Value),
            "days" => c.Days!.Contains((int)TimeZoneInfo.ConvertTime(now, ScheduleRunner.Zone).DayOfWeek),
            "last-ok" => lastOk,
            _ => throw new WorkflowFailure("fail: unknown condition"),
        };
        return answer != c.Not;
    }

    /// <summary>From–to on the clock; a window like 22:00–06:00 wraps past midnight.</summary>
    internal static bool InWindow(TimeSpan t, TimeSpan from, TimeSpan to) =>
        from <= to ? t >= from && t < to : t >= from || t < to;

    private bool TestControl(WorkflowCondition c)
    {
        var matches = Find(allowlist.App(c.AppId!)!, c.Expect!);
        if (c.Test == "exists") return matches.Count > 0;
        if (matches.Count == 0) return false;
        if (matches.Count > 1) throw new WorkflowFailure("fail: more than one matching control"); // never guess
        var control = matches[0].Control;
        return c.Test switch
        {
            "enabled" => control.Enabled,
            "on" => control.Toggled == true,
            "off" => control.Toggled == false,
            "value-is" => string.Equals(control.Value ?? "", c.Text, StringComparison.CurrentCultureIgnoreCase),
            "value-has" => (control.Value ?? "").Contains(c.Text!, StringComparison.CurrentCultureIgnoreCase),
            _ => false,
        };
    }

    private List<(IntPtr Window, ControlView Control)> Find(AllowedApp app, ControlExpectation expect)
    {
        var matches = new List<(IntPtr Window, ControlView Control)>();
        foreach (var w in Windows(app))
        {
            var snapshot = uia.Snapshot(w);
            if (snapshot.FrameOnly)
            {
                uia.RestoreWithoutActivating(w);
                snapshot = uia.Snapshot(w);
            }
            matches.AddRange(snapshot.Controls.Where(c => ControlResolver.Matches(c, expect)).Select(c => (w, c)));
        }
        return matches;
    }

    private string PressControl(ScheduleAction action)
    {
        var app = allowlist.App(action.AppId!)!;
        var expect = action.Expect!;
        if (Windows(app).Count == 0) return "fail: app not running";

        var matches = Find(app, expect);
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
}
