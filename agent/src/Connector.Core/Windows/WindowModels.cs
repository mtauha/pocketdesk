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
/// The window as the app builds it (SPEC › windows, r7.3): <c>text</c> and <c>control</c> leaves (a control by
/// <see cref="ControlId"/>, listed in <see cref="WindowSnapshot.Controls"/>) inside <c>group</c> boxes — the app's own
/// containers, kept only where they hold more than one thing. X/Y/W/H are pixels from the window's top-left corner, so
/// the phone can tell side-by-side from stacked, and big text from small. Same visibility rules as texts and controls.
/// </summary>
public sealed record ScreenNode(string Kind, int X, int Y, int W, int H, string? Text = null, string? ControlId = null,
    string? Type = null, string? Name = null, IReadOnlyList<ScreenNode>? Children = null);

public sealed record WindowSnapshot(string WindowId, string Title, IReadOnlyList<string> Texts, IReadOnlyList<ControlView> Controls,
    ScreenNode? Screen = null)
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
