using System.Text.Json;
using System.Text.Json.Serialization;
using Connector.Core.Allowlist;
using Connector.Core.Input;
using Connector.Core.Windows;

namespace Connector.Core.Schedules;

/// <summary>
/// "Export for workflows" in the laptop settings (SPEC › workflows, r7.1): everything someone (or Claude) needs to write
/// workflow JSON for this laptop — allowed apps with the controls on their open windows, what's switched on, saved
/// workflows and schedules, key names and limits. Read-only, built on request, never served over HTTP. No secrets:
/// control values, window texts and Face ID apps' controls are left out, and text typed or set by steps is hidden
/// unless the owner ticks "include typed text".
/// </summary>
public sealed class WorkflowExport(
    AllowlistStore allowlist, RunningApps running, IWindowAutomation uia, WorkflowStore workflows, ScheduleStore schedules, TimeProvider time)
{
    public const int MaxWindowsPerApp = 5;
    public const int MaxControlsPerWindow = 300;
    public const string Hidden = "<hidden>";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // readable quotes; it's a file, not HTML
    };

    /// <summary>The open windows of an allowed app. Tests substitute this so they never read real windows.</summary>
    internal Func<AllowedApp, IReadOnlyList<(IntPtr Handle, string Title)>>? WindowsOf { get; set; }

    private IReadOnlyList<(IntPtr Handle, string Title)> Windows(AllowedApp app, IReadOnlyList<RunningApp>? list) => WindowsOf is { } f
        ? f(app)
        : (list ?? []).Where(r => AppMatcher.Matches(app.Identity, r.Identity)).SelectMany(r => r.Windows).Select(w => (w.Handle, w.Title)).ToList();

    public string Build(bool includeTypedText)
    {
        var list = WindowsOf is null ? running.List() : null;
        IReadOnlyList<WorkflowStep> Steps(IReadOnlyList<WorkflowStep> steps) => includeTypedText ? steps : Redact(steps);

        var export = new
        {
            format = "connector-workflow-context/1",
            note = "Context for writing Connector workflow JSON (syntax: docs/workflow-json.md). Refer to apps as \"app\": \"<name>\" and to saved "
                + "workflows as \"workflow\": \"<name>\". Only what is listed as allowed here can be used. Control steps and conditions copy an "
                + "\"expect\" object from apps[].windows[].controls[].",
            exported = time.GetUtcNow(),
            laptopTimeZone = ScheduleRunner.Zone.Id,
            capabilities = allowlist.Capabilities().ToDictionary(kv => CapabilityNames.Wire(kv.Key), kv => kv.Value),
            allowed = new
            {
                schedulesAndWorkflows = allowlist.IsAllowed(Capability.Schedules),
                systemActions = ScheduleRules.SystemActions.Where(kv => allowlist.IsAllowed(kv.Value)).Select(kv => kv.Key).ToList(),
                keyboardAndMouse = allowlist.IsAllowed(Capability.RemoteInput),
                windowTitleCondition = allowlist.IsAllowed(Capability.RemoteInput),
            },
            apps = allowlist.Apps().Select(a => App(a, list)).ToList(),
            workflows = workflows.All().Select(w => new { id = w.Id, name = w.Name, steps = Steps(w.Steps) }).ToList(),
            schedules = schedules.All().Select(s => new
            {
                label = s.Label,
                trigger = s.Trigger,
                enabled = s.Enabled,
                wake = s.Wake,
                retry = s.Retry,
                nextRun = s.NextRun,
                action = s.Action.IsWorkflow
                    ? new { kind = "workflow", workflow = s.Action.WorkflowId is { } id ? workflows.Find(id)?.Name ?? id : null, steps = s.Action.Steps is { } st ? Steps(st) : null }
                    : (object)(includeTypedText ? s.Action : RedactAction(s.Action)),
            }).ToList(),
            keys = new { named = InputKeys.NamedKeys.ToList(), modifiers = new[] { "ctrl", "alt", "shift", "win" }, note = "Any single character also works as a key name." },
            limits = new
            {
                workflows = WorkflowRules.MaxWorkflows,
                stepsPerWorkflow = WorkflowRules.MaxSteps,
                nesting = WorkflowRules.MaxDepth,
                waitSeconds = WorkflowRules.MaxWaitSeconds,
                repeatTimes = WorkflowRules.MaxTimes,
                schedules = ScheduleRules.MaxSchedules,
                everyAtLeastSeconds = ScheduleRules.MinEverySeconds,
                scheduleAtMostSeconds = ScheduleRules.MaxSeconds,
                runsAtOnce = WorkflowEngine.MaxRuns,
            },
        };
        return JsonSerializer.Serialize(export, Json);
    }

    private object App(AllowedApp app, IReadOnlyList<RunningApp>? list)
    {
        var windows = Windows(app, list);
        return new
        {
            id = app.Id,
            name = app.Name,
            running = windows.Count > 0,
            faceId = app.Sensitive ? true : (bool?)null,
            note = app.Sensitive ? "Face ID app: its controls are not exported."
                : windows.Count == 0 ? "Not running: open it on the laptop and export again to list its controls." : null,
            windows = app.Sensitive ? null : windows.Take(MaxWindowsPerApp).Select(w => Window(w.Handle, w.Title)).ToList(),
        };
    }

    private object Window(IntPtr handle, string title)
    {
        try
        {
            var snapshot = uia.Snapshot(handle);
            var controls = snapshot.Controls.Where(c => !string.IsNullOrWhiteSpace(c.Name)).Take(MaxControlsPerWindow)
                .Select(c => new { expect = new { type = c.Type, name = c.Name, ancestorPath = c.AncestorPath }, actions = c.Actions, enabled = c.Enabled ? (bool?)null : false })
                .ToList();
            return new { title, controls, note = snapshot.FrameOnly ? "Only the window frame was readable (minimised or in the background). Restore it and export again." : null };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new { title, controls = Array.Empty<object>(), note = (string?)"Couldn't read this window." };
        }
    }

    internal static IReadOnlyList<WorkflowStep> Redact(IReadOnlyList<WorkflowStep> steps) => steps.Select(s => s with
    {
        Action = s.Action is { } a ? RedactAction(a) : null,
        Then = s.Then is { } t ? Redact(t) : null,
        Else = s.Else is { } e ? Redact(e) : null,
        Steps = s.Steps is { } inner ? Redact(inner) : null,
    }).ToList();

    private static ScheduleAction RedactAction(ScheduleAction a) => a.Value is null ? a : a with { Value = Hidden };
}
