using Connector.Core.Allowlist;
using Connector.Core.Windows;

namespace Connector.Core.Schedules;

/// <summary>
/// One step of a workflow (SPEC › workflows, amendment r7). <c>do</c> <see cref="Action"/> (+ <see cref="Optional"/>) ·
/// <c>wait</c> <see cref="Seconds"/> · <c>wait-until</c> <see cref="When"/> for at most <see cref="Seconds"/> ·
/// <c>if</c> <see cref="When"/> <see cref="Then"/> / <see cref="Else"/> · <c>repeat</c> <see cref="Times"/> (while
/// <see cref="When"/>, if set) <see cref="Steps"/> · <c>run</c> <see cref="WorkflowId"/> · <c>later</c>
/// <see cref="Trigger"/> <see cref="Steps"/> (a schedule inside a schedule) · <c>stop</c>.
/// </summary>
public sealed record WorkflowStep(
    string Kind, ScheduleAction? Action = null, bool Optional = false, int? Seconds = null, WorkflowCondition? When = null,
    IReadOnlyList<WorkflowStep>? Then = null, IReadOnlyList<WorkflowStep>? Else = null, IReadOnlyList<WorkflowStep>? Steps = null,
    int? Times = null, string? WorkflowId = null, ScheduleTrigger? Trigger = null);

/// <summary>
/// A yes/no question asked on the laptop. <c>app-running</c> <see cref="AppId"/> · <c>control</c> <see cref="AppId"/>
/// <see cref="Expect"/> <see cref="Test"/> (exists | enabled | on | off | value-is | value-has, with <see cref="Text"/>) ·
/// <c>locked</c> · <c>window</c> front title contains <see cref="Text"/> · <c>time</c> <see cref="From"/>–<see cref="To"/> ·
/// <c>days</c> <see cref="Days"/> (0 = Sunday) · <c>last-ok</c>. <see cref="Not"/> turns the answer around.
/// </summary>
public sealed record WorkflowCondition(
    string Kind, bool Not = false, string? AppId = null, ControlExpectation? Expect = null, string? Test = null, string? Text = null,
    string? From = null, string? To = null, IReadOnlyList<int>? Days = null);

public sealed record Workflow(string Id, string Name, IReadOnlyList<WorkflowStep> Steps, DateTimeOffset Created, DateTimeOffset Updated);

public sealed record WorkflowRequest(string? Name, IReadOnlyList<WorkflowStep>? Steps);

public sealed record WorkflowRunRequest(string? Label, string? WorkflowId, IReadOnlyList<WorkflowStep>? Steps);

/// <summary>Checks a workflow before it is saved, scheduled or run — and its permissions again before every step.</summary>
public static class WorkflowRules
{
    public const int MaxWorkflows = 50;
    public const int MaxSteps = 200;
    public const int MaxDepth = 8;
    public const int MaxWaitSeconds = 24 * 3600;
    public const int MaxTimes = 1000;
    public const int MaxText = 1000;
    /// <summary>How many saved workflows may run inside each other at run time.</summary>
    public const int MaxRunDepth = 4;

    public static readonly IReadOnlySet<string> ControlTests = new HashSet<string>(["exists", "enabled", "on", "off", "value-is", "value-has"]);

    /// <summary>Null when valid, else an error code: bad-step · too-big · too-deep · missing-workflow · loop.</summary>
    public static string? Invalid(IReadOnlyList<WorkflowStep>? steps, Func<string, Workflow?> library, string? selfId = null)
    {
        if (steps is null || steps.Count == 0) return "bad-step";
        var count = 0;
        var error = Check(steps, 1, ref count, library);
        if (error is not null) return error;
        if (count > MaxSteps) return "too-big";
        return Loops(steps, library, selfId) ? "loop" : null;
    }

    private static string? Check(IReadOnlyList<WorkflowStep> steps, int depth, ref int count, Func<string, Workflow?> library)
    {
        if (depth > MaxDepth) return "too-deep";
        foreach (var s in steps)
        {
            if (s is null) return "bad-step";
            if (++count > MaxSteps) return "too-big";
            var ok = s.Kind switch
            {
                "do" => s.Action is { IsWorkflow: false } a && ScheduleRules.InvalidAction(a) is null,
                "wait" => s.Seconds is >= 1 and <= MaxWaitSeconds,
                "wait-until" => s.Seconds is >= 1 and <= MaxWaitSeconds && ValidCondition(s.When),
                "if" => ValidCondition(s.When),
                "repeat" => s.Times is >= 1 and <= MaxTimes && s.Steps is { Count: > 0 } && (s.When is null || ValidCondition(s.When)),
                "run" => !string.IsNullOrEmpty(s.WorkflowId),
                "later" => s.Steps is { Count: > 0 } && s.Trigger is { } t
                    && ((t.Kind == "delay" && t.Seconds is >= 1 and <= ScheduleRules.MaxSeconds)
                        || (t.Kind == "at" && !t.Daily && ScheduleRules.ParseTime(t.Time) is not null))
                    && t.Days is null, // a later step runs once
                "stop" => true,
                _ => false,
            };
            if (!ok) return "bad-step";
            if (s.Kind == "run" && library(s.WorkflowId!) is null) return "missing-workflow";
            foreach (var child in Children(s))
            {
                var error = Check(child, depth + 1, ref count, library);
                if (error is not null) return error;
            }
        }
        return null;
    }

    private static bool ValidCondition(WorkflowCondition? c) => c is not null && c.Kind switch
    {
        "app-running" => !string.IsNullOrEmpty(c.AppId),
        "control" => !string.IsNullOrEmpty(c.AppId) && c.Expect is { Type: not null, Name: not null, AncestorPath: not null }
            && c.Test is not null && ControlTests.Contains(c.Test)
            && (c.Test is not ("value-is" or "value-has") || c.Text is { Length: <= MaxText }),
        "locked" or "last-ok" => true,
        "window" => c.Text is { Length: > 0 and <= MaxText },
        "time" => ScheduleRules.ParseTime(c.From) is not null && ScheduleRules.ParseTime(c.To) is not null,
        "days" => c.Days is { Count: > 0 and <= 7 } d && d.All(x => x is >= 0 and <= 6) && d.Distinct().Count() == d.Count,
        _ => false,
    };

    /// <summary>The nested step lists of a step.</summary>
    public static IEnumerable<IReadOnlyList<WorkflowStep>> Children(WorkflowStep s)
    {
        if (s.Then is { } then) yield return then;
        if (s.Else is { } otherwise) yield return otherwise;
        if (s.Steps is { } steps) yield return steps;
    }

    /// <summary>Every step, depth first (not following <c>run</c> into other workflows).</summary>
    public static IEnumerable<WorkflowStep> All(IReadOnlyList<WorkflowStep> steps)
    {
        foreach (var s in steps)
        {
            yield return s;
            foreach (var child in Children(s))
            foreach (var inner in All(child)) yield return inner;
        }
    }

    /// <summary>Saved workflows these steps run directly.</summary>
    public static IEnumerable<string> Uses(IReadOnlyList<WorkflowStep> steps) =>
        All(steps).Where(s => s.Kind == "run" && s.WorkflowId is not null).Select(s => s.WorkflowId!).Distinct();

    /// <summary>Would saving these steps as <paramref name="selfId"/> make a workflow that runs itself?</summary>
    private static bool Loops(IReadOnlyList<WorkflowStep> steps, Func<string, Workflow?> library, string? selfId)
    {
        var path = new HashSet<string>();
        if (selfId is not null) path.Add(selfId);
        return Visit(steps);

        bool Visit(IReadOnlyList<WorkflowStep> list)
        {
            foreach (var id in Uses(list))
            {
                if (!path.Add(id)) return true;
                if (library(id) is { } w && Visit(w.Steps)) return true;
                path.Remove(id);
            }
            return false;
        }
    }

    /// <summary>Is every action and condition allowed right now, including inside saved workflows these steps run?</summary>
    public static bool Allowed(IReadOnlyList<WorkflowStep> steps, AllowlistStore allowlist, Func<string, Workflow?> library)
    {
        var seen = new HashSet<string>();
        return Check(steps);

        bool Check(IReadOnlyList<WorkflowStep> list)
        {
            foreach (var s in All(list))
            {
                if (s.Action is { } a && !ScheduleRules.Allowed(a, allowlist)) return false;
                if (s.When is { } c && !ConditionAllowed(c, allowlist)) return false;
                if (s.Kind == "run" && s.WorkflowId is { } id && seen.Add(id))
                {
                    if (library(id) is not { } w || !Check(w.Steps)) return false;
                }
            }
            return true;
        }
    }

    public static bool ConditionAllowed(WorkflowCondition c, AllowlistStore allowlist) => c.Kind switch
    {
        "app-running" or "control" => c.AppId is not null && allowlist.App(c.AppId) is not null,
        "window" => allowlist.IsAllowed(Capability.RemoteInput),
        _ => true,
    };

    /// <summary>The steps a schedule action stands for, or null when it isn't a workflow.</summary>
    public static IReadOnlyList<WorkflowStep>? StepsOf(ScheduleAction action, Func<string, Workflow?> library) =>
        !action.IsWorkflow ? null : action.Steps ?? (action.WorkflowId is { } id ? library(id)?.Steps : null);
}
