namespace Connector.Core.Windows;

/// <summary>What the phone believes it is pressing. Must still match at action time or the action is refused.</summary>
public sealed record ControlExpectation(string Type, string Name, string AncestorPath);

public sealed record ControlView(
    string ControlId,
    string Type,
    string Name,
    string AncestorPath,
    IReadOnlyList<string> Actions,
    bool Enabled,
    string? Value = null,
    bool? Toggled = null,
    bool? Expanded = null,
    bool? Selected = null);

/// <summary>
/// One thing on screen, in reading order: a piece of text, or a control (by <see cref="ControlId"/>, listed in
/// <see cref="WindowSnapshot.Controls"/>). <see cref="Section"/> is the named containers it sits in (like a control's
/// ancestor path); X/Y/W/H are its position in the window, in pixels, so the phone can rebuild rows and columns.
/// </summary>
public sealed record ScreenItem(string Kind, string Section, int X, int Y, int W, int H, string? Text = null, string? ControlId = null);

public sealed record WindowSnapshot(string WindowId, string Title, IReadOnlyList<string> Texts, IReadOnlyList<ControlView> Controls,
    IReadOnlyList<ScreenItem>? Layout = null)
{
    /// <summary>Only a window frame came back (e.g. WebView2 apps without focus, suspended UWP apps).</summary>
    public bool FrameOnly => Controls.Count <= 3 && Texts.Count == 0;
}

public sealed record ActionRequest(ControlExpectation Expect, string? Value);

public enum ActionOutcome { Done, ControlChanged, NotSupported }

public sealed record ActionResult(ActionOutcome Outcome, WindowSnapshot Snapshot);

public static class ControlActions
{
    public const string Invoke = "invoke";
    public const string Toggle = "toggle";
    public const string SetValue = "set-value";
    public const string Expand = "expand";
    public const string Collapse = "collapse";
    public const string Select = "select";

    public static readonly IReadOnlySet<string> All = new HashSet<string>([Invoke, Toggle, SetValue, Expand, Collapse, Select]);

    /// <summary>Which pattern an action needs.</summary>
    public static string PatternFor(string action) => action switch
    {
        Invoke => "invoke",
        Toggle => "toggle",
        SetValue => "value",
        Expand or Collapse => "expand-collapse",
        Select => "select",
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };
}

/// <summary>Reads and operates top-level windows via UI Automation. Abstracted so endpoints are testable.</summary>
public interface IWindowAutomation
{
    WindowSnapshot Snapshot(IntPtr window);
    ActionResult Act(IntPtr window, string controlId, string action, ActionRequest request);
    void RestoreWithoutActivating(IntPtr window);
    void BringToFront(IntPtr window);
}
