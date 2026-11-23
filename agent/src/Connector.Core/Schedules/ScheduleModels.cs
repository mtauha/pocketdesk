using System.Globalization;
using Connector.Core.Allowlist;
using Connector.Core.Windows;

namespace Connector.Core.Schedules;

/// <summary>
/// When a schedule fires (SPEC › schedules). <c>delay</c>: once, <see cref="Seconds"/> after it was created ·
/// <c>at</c>: once at the next <see cref="Time"/> (laptop local time), or every day when <see cref="Daily"/> ·
/// <c>every</c>: repeatedly, every <see cref="Seconds"/> ·
/// <c>after</c> (r10): <see cref="Seconds"/> (0 = straight away) after each run of schedule <see cref="ScheduleId"/> ends —
/// only when it worked if <see cref="OnlyIfOk"/> · <c>before</c> (r10): <see cref="Seconds"/> before each run of
/// <see cref="ScheduleId"/>.
/// </summary>
public sealed record ScheduleTrigger(
    string Kind, int? Seconds = null, string? Time = null, bool Daily = false, IReadOnlyList<int>? Days = null,
    string? ScheduleId = null, bool OnlyIfOk = false)
{
    /// <summary>Runs around another schedule's runs rather than by the clock (SPEC › schedule-chains, r10).</summary>
    public bool Chained => Kind is "after" or "before";

    /// <summary>Runs more than once — the only kind you can skip days of.</summary>
    public bool Recurs => Kind == "every" || Repeats || Chained;

    /// <summary>The days it may run on (0 = Sunday), or null for any day (SPEC › schedule-days, r9).</summary>
    public IReadOnlySet<DayOfWeek>? Allowed => Days is { Count: > 0 and < 7 } d ? d.Select(x => (DayOfWeek)x).ToHashSet() : null;

    /// <summary>An <c>at</c> trigger that repeats: every day, or on chosen days.</summary>
    public bool Repeats => Kind == "at" && (Daily || Days is { Count: > 0 });
}

/// <summary>
/// What a schedule does. <c>control</c>: an app control (<see cref="AppId"/>, <see cref="Expect"/>,
/// <see cref="Action"/>, optional <see cref="Value"/>) · <c>launch</c>: open <see cref="AppId"/> ·
/// <c>system</c>: <see cref="Name"/> = lock | sleep | restart | shutdown | keep-awake-on | keep-awake-off ·
/// keyboard and mouse (r5.1): <c>type</c> <see cref="Value"/> · <c>key</c> <see cref="Name"/> + <see cref="Mods"/> ·
/// <c>click</c> <see cref="Name"/> = left|right|middle, <see cref="Action"/> = click|double ·
/// <c>scroll</c> <see cref="Action"/> = up|down, <see cref="Amount"/> notches ·
/// <c>workflow</c> (r7): a saved workflow (<see cref="WorkflowId"/>) or throwaway <see cref="Steps"/>.
/// </summary>
public sealed record ScheduleAction(
    string Kind, string? AppId = null, ControlExpectation? Expect = null, string? Action = null, string? Value = null, string? Name = null,
    IReadOnlyList<string>? Mods = null, int? Amount = null, string? WorkflowId = null, IReadOnlyList<WorkflowStep>? Steps = null)
{
    public bool IsInput => Kind is "type" or "key" or "click" or "scroll";
    public bool IsWorkflow => Kind == "workflow";
}

/// <summary><see cref="Wake"/> and <see cref="Retry"/>: SPEC › schedule-options (r8), both off unless asked for.</summary>
public sealed record ScheduleRequest(string? Label, ScheduleTrigger Trigger, ScheduleAction Action, bool Wake = false, bool Retry = false);

public sealed record ScheduleOptions(bool Wake, bool Retry);

public sealed record Schedule(
    string Id, string Label, ScheduleTrigger Trigger, ScheduleAction Action, bool Enabled, DateTimeOffset Created,
    DateTimeOffset? NextRun, DateTimeOffset? LastRun, string? LastResult, int Runs,
    bool Wake = false, bool Retry = false, DateTimeOffset? RetryFrom = null, DateTimeOffset? SkipUntil = null);

/// <summary>Skip today and the next <see cref="Days"/> − 1 days (SPEC › schedule-skip, r10).</summary>
public sealed record ScheduleSkip(int Days);

/// <summary>Checks a schedule before it is saved, and its permission again before every run.</summary>
public static class ScheduleRules
{
    public const int MaxSchedules = 50;
    public const int MaxSeconds = 7 * 24 * 3600;
    public const int MinEverySeconds = 10;
    public const int MaxLabel = 80;
    public const int MaxValue = 10_000;
    public const int MaxScrollNotches = 50;

    public static readonly IReadOnlyDictionary<string, Capability> SystemActions = new Dictionary<string, Capability>
    {
        ["lock"] = Capability.Lock,
        ["sleep"] = Capability.Sleep,
        ["restart"] = Capability.ShutdownRestart,
        ["shutdown"] = Capability.ShutdownRestart,
        ["keep-awake-on"] = Capability.KeepAwake,
        ["keep-awake-off"] = Capability.KeepAwake,
    };

    /// <summary>Null when valid, else an error code for the phone.</summary>
    public static string? Invalid(ScheduleRequest request)
    {
        if (request.Label is { Length: > MaxLabel }) return "bad-label";
        var t = request.Trigger;
        if (t is null) return "bad-trigger";
        var triggerOk = (t.Chained ? !string.IsNullOrEmpty(t.ScheduleId) : t.ScheduleId is null) && t.Kind switch
        {
            "delay" => t.Seconds is >= 1 and <= MaxSeconds && t.Days is null, // runs once
            "every" => t.Seconds is >= MinEverySeconds and <= MaxSeconds && ValidDays(t.Days),
            "at" => ParseTime(t.Time) is not null && ValidDays(t.Days),
            "after" => t.Seconds is null or (>= 0 and <= MaxSeconds) && t.Days is null && t.Time is null,
            "before" => t.Seconds is >= MinEverySeconds and <= MaxSeconds && t.Days is null && t.Time is null,
            _ => false,
        };
        if (!triggerOk) return "bad-trigger";

        var a = request.Action;
        if (a is null) return "bad-action";
        // A workflow's steps are checked by WorkflowRules (they need the library); here only its shape.
        if (a.IsWorkflow) return (a.WorkflowId is null) == (a.Steps is null) ? "bad-action" : null;
        return InvalidAction(a);
    }

    /// <summary>No days (any day), or 1–7 distinct days 0–6.</summary>
    public static bool ValidDays(IReadOnlyList<int>? days) =>
        days is null || (days.Count is > 0 and <= 7 && days.All(d => d is >= 0 and <= 6) && days.Distinct().Count() == days.Count);

    /// <summary>Null when a single action (not a workflow) is valid.</summary>
    public static string? InvalidAction(ScheduleAction a) =>
        a.Kind switch
        {
            "control" when string.IsNullOrEmpty(a.AppId) || a.Expect is null || a.Action is null || !ControlActions.All.Contains(a.Action) => "bad-action",
            "control" when a.Expect is { Type: null } or { Name: null } or { AncestorPath: null } => "bad-action",
            "control" when a.Action == ControlActions.SetValue && (a.Value is null || a.Value.Length > MaxValue) => "bad-action",
            "control" => null,
            "launch" => string.IsNullOrEmpty(a.AppId) ? "bad-action" : null,
            "system" => a.Name is not null && SystemActions.ContainsKey(a.Name) ? null : "bad-action",
            "type" => a.Value is { Length: > 0 and <= MaxValue } ? null : "bad-action",
            "key" => a.Name is { Length: > 0 and <= 20 } && a.Mods is null or { Count: <= 4 } ? null : "bad-action",
            "click" => a.Name is "left" or "right" or "middle" && a.Action is "click" or "double" ? null : "bad-action",
            "scroll" => a.Action is "up" or "down" && a.Amount is >= 1 and <= MaxScrollNotches ? null : "bad-action",
            _ => "bad-action",
        };

    /// <summary>Is the action still allowed right now? (App on the allowlist, or the system capability on.)</summary>
    public static bool Allowed(ScheduleAction action, AllowlistStore allowlist) => action.Kind switch
    {
        "control" or "launch" => action.AppId is not null && allowlist.App(action.AppId) is not null,
        "system" => action.Name is not null && SystemActions.TryGetValue(action.Name, out var c) && allowlist.IsAllowed(c),
        _ when action.IsInput => allowlist.IsAllowed(Capability.RemoteInput),
        _ when action.IsWorkflow => allowlist.IsAllowed(Capability.Schedules), // each step is checked by WorkflowRules and again as it runs
        _ => false,
    };

    /// <summary>
    /// Worth trying again (r8): failures, misses, a locked laptop, a run still going. Not the owner's own off
    /// switches (paused, schedules off, permission removed) and not a run stopped from the phone.
    /// </summary>
    public static bool Retryable(string result) =>
        result.StartsWith("fail:", StringComparison.Ordinal)
        || result.StartsWith("missed", StringComparison.Ordinal)
        || result.StartsWith("skipped: the laptop is locked", StringComparison.Ordinal)
        || result.StartsWith("skipped: still running", StringComparison.Ordinal)
        || result.StartsWith("skipped: too many workflows running", StringComparison.Ordinal);

    public static TimeSpan? ParseTime(string? time) =>
        time is not null && TimeSpan.TryParseExact(time, ["hh\\:mm\\:ss", "hh\\:mm"], CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1)
            ? t
            : null;
}

/// <summary>When schedules fire next. Clock times use the laptop's time zone.</summary>
public static class ScheduleClock
{
    /// <summary>A run this late (laptop was asleep) is missed rather than run late — unless the schedule retries.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(60);

    /// <summary>Retrying schedules: how often, and for how long after the occurrence's own time.</summary>
    public static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan RetryWindow = TimeSpan.FromHours(24);

    /// <summary>Wake schedules: the wake timer fires this long before the run.</summary>
    public static readonly TimeSpan WakeLead = TimeSpan.FromSeconds(60);

    /// <summary>When a new (or resumed) schedule runs first; null for one that waits for another schedule.</summary>
    public static DateTimeOffset? Start(ScheduleTrigger trigger, DateTimeOffset now, TimeZoneInfo zone) =>
        trigger.Chained ? null : First(trigger, now, zone);

    /// <summary>Midnight (laptop time) <paramref name="days"/> days after today's: when a skip ends.</summary>
    public static DateTimeOffset SkipEnd(DateTimeOffset now, int days, TimeZoneInfo zone) =>
        Local(TimeZoneInfo.ConvertTime(now, zone).Date.AddDays(days), zone);

    /// <summary>The first run at or after <paramref name="skipUntil"/> for a clock schedule; null for a chained one.</summary>
    public static DateTimeOffset? FirstFrom(ScheduleTrigger trigger, DateTimeOffset skipUntil, TimeZoneInfo zone) => trigger.Kind switch
    {
        "every" => OnAllowedDay(skipUntil, trigger.Allowed, zone),
        "at" => NextAt(ScheduleRules.ParseTime(trigger.Time)!.Value, skipUntil.AddTicks(-1), zone, trigger.Allowed),
        _ => null,
    };

    public static DateTimeOffset First(ScheduleTrigger trigger, DateTimeOffset now, TimeZoneInfo zone) => trigger.Kind switch
    {
        "delay" => now.AddSeconds(trigger.Seconds!.Value),
        "every" => OnAllowedDay(now.AddSeconds(trigger.Seconds!.Value), trigger.Allowed, zone),
        _ => NextAt(ScheduleRules.ParseTime(trigger.Time)!.Value, now, zone, trigger.Allowed),
    };

    /// <summary>After a run (or a missed run) that was due at <paramref name="due"/>: the next time, or null when done.</summary>
    public static DateTimeOffset? After(ScheduleTrigger trigger, DateTimeOffset due, DateTimeOffset now, TimeZoneInfo zone)
    {
        switch (trigger.Kind)
        {
            case "every":
                var next = due.AddSeconds(trigger.Seconds!.Value);
                next = next > now ? next : now.AddSeconds(trigger.Seconds!.Value); // never catch up in a burst
                return OnAllowedDay(next, trigger.Allowed, zone);
            case "at" when trigger.Repeats:
                return NextAt(ScheduleRules.ParseTime(trigger.Time)!.Value, now > due ? now : due, zone, trigger.Allowed);
            default:
                return null;
        }
    }

    /// <summary>
    /// What happens after a run of the occurrence due at <paramref name="occurrence"/> ended with <paramref name="result"/>
    /// (SPEC › schedule-options, r8): the schedule's regular next time — or, when it retries and this is worth retrying,
    /// another try in a minute, unless the next regular run comes first or the 24 h are up.
    /// </summary>
    public static (DateTimeOffset? Next, DateTimeOffset? RetryFrom, string Result) Plan(
        bool retry, DateTimeOffset occurrence, DateTimeOffset? regular, DateTimeOffset now, string result)
    {
        if (!retry || !ScheduleRules.Retryable(result)) return (regular, null, result);
        if (now - occurrence >= RetryWindow) return (regular, null, result + " (gave up retrying after 24 h)");
        var retryAt = now + RetryEvery;
        if (regular is { } r && r <= retryAt) return (regular, null, result);
        return (retryAt, occurrence, result);
    }

    /// <summary>
    /// The next moment after <paramref name="after"/> when the local clock shows <paramref name="time"/>, on one of
    /// <paramref name="days"/> (any day when null).
    /// </summary>
    public static DateTimeOffset NextAt(TimeSpan time, DateTimeOffset after, TimeZoneInfo zone, IReadOnlySet<DayOfWeek>? days = null)
    {
        var date = TimeZoneInfo.ConvertTime(after, zone).Date;
        for (var day = 0; day < 9; day++)
        {
            var wall = date.AddDays(day) + time;
            if (days is not null && !days.Contains(wall.DayOfWeek)) continue;
            var candidate = Local(wall, zone);
            if (candidate > after) return candidate;
        }
        throw new InvalidOperationException("No next occurrence.");
    }

    /// <summary><paramref name="at"/> if it falls on an allowed day (laptop time), else 00:00 of the next allowed day.</summary>
    public static DateTimeOffset OnAllowedDay(DateTimeOffset at, IReadOnlySet<DayOfWeek>? days, TimeZoneInfo zone)
    {
        if (days is null) return at;
        var local = TimeZoneInfo.ConvertTime(at, zone);
        if (days.Contains(local.DayOfWeek)) return at;
        for (var day = 1; day < 8; day++)
        {
            var date = local.Date.AddDays(day);
            if (days.Contains(date.DayOfWeek)) return Local(date, zone);
        }
        throw new InvalidOperationException("No allowed day.");
    }

    private static DateTimeOffset Local(DateTime wall, TimeZoneInfo zone)
    {
        if (zone.IsInvalidTime(wall)) wall = wall.AddHours(1); // skipped by a daylight-saving jump
        return new DateTimeOffset(wall, zone.GetUtcOffset(wall));
    }
}
