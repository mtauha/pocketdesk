using System.Runtime.InteropServices;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.Core.Exceptions;
using FlaUI.Core.Identifiers;
using FlaUI.UIA3;

namespace Connector.Core.Windows;

/// <summary>
/// UI Automation (FlaUI UIA3) over one top-level window. A snapshot is a single cached subtree fetch (fast: one
/// cross-process round trip instead of one per property). Lists every on-screen, named control with an action pattern,
/// plus visible text — no app-specific code (SPEC › windows). Password values are never read.
/// </summary>
public sealed class UiaWindowAutomation : IWindowAutomation, IDisposable
{
    private const int MaxNodes = 4000;
    private const int MaxControls = 400;
    private const int MaxTexts = 300;
    private const int MaxNameLength = 200;
    private const int MaxValueLength = 4000;

    private readonly UIA3Automation _automation;
    private readonly Ids _ids;
    private readonly Lock _gate = new();

    private sealed record Ids(
        PropertyId InvokeAvailable, PropertyId ToggleAvailable, PropertyId ValueAvailable, PropertyId ExpandAvailable, PropertyId SelectAvailable,
        PropertyId Value, PropertyId ValueReadOnly, PropertyId ToggleState, PropertyId ExpandState, PropertyId Selected);

    public UiaWindowAutomation()
    {
        _automation = new UIA3Automation
        {
            // Some Electron apps answer the first cached subtree request slowly (Workfolio exceeded the 2 s default).
            ConnectionTimeout = TimeSpan.FromSeconds(8),
            TransactionTimeout = TimeSpan.FromSeconds(8),
        };
        var pl = _automation.PatternLibrary;
        var lib = _automation.PropertyLibrary;
        _ids = new Ids(pl.InvokePattern.AvailabilityProperty!, pl.TogglePattern.AvailabilityProperty!, pl.ValuePattern.AvailabilityProperty!,
            pl.ExpandCollapsePattern.AvailabilityProperty!, pl.SelectionItemPattern.AvailabilityProperty!,
            lib.Value.Value, lib.Value.IsReadOnly, lib.Toggle.ToggleState, lib.ExpandCollapse.ExpandCollapseState, lib.SelectionItem.IsSelected);
    }

    private sealed record Node(AutomationElement Element, ControlView View);

    public WindowSnapshot Snapshot(IntPtr window)
    {
        lock (_gate) return Build(window).Snapshot;
    }

    public ActionResult Act(IntPtr window, string controlId, string action, ActionRequest request)
    {
        lock (_gate)
        {
            var (snapshot, nodes) = Build(window);
            var resolution = ControlResolver.Resolve(nodes, n => n.View, controlId, request.Expect);
            if (resolution.Kind != ResolveKind.Found) return new ActionResult(ActionOutcome.ControlChanged, snapshot);
            var node = resolution.Match!;
            if (!node.View.Actions.Contains(action) || !node.View.Enabled) return new ActionResult(ActionOutcome.NotSupported, snapshot);
            try
            {
                Perform(node.Element, action, request.Value);
            }
            catch (Exception ex) when (ex is COMException or ElementNotAvailableException or PatternNotSupportedException or InvalidOperationException)
            {
                return new ActionResult(ActionOutcome.ControlChanged, Build(window).Snapshot);
            }
            Thread.Sleep(350); // let the app react before re-reading (SPEC: re-read after action)
            return new ActionResult(ActionOutcome.Done, Build(window).Snapshot);
        }
    }

    public void RestoreWithoutActivating(IntPtr window)
    {
        if (IsIconic(window)) ShowWindow(window, 4 /* SW_SHOWNOACTIVATE */);
    }

    public void BringToFront(IntPtr window)
    {
        ShowWindow(window, IsIconic(window) ? 9 /* SW_RESTORE */ : 5 /* SW_SHOW */);
        SetForegroundWindow(window);
    }

    private static void Perform(AutomationElement element, string action, string? value)
    {
        switch (action)
        {
            case ControlActions.Invoke: element.Patterns.Invoke.Pattern.Invoke(); break;
            case ControlActions.Toggle: element.Patterns.Toggle.Pattern.Toggle(); break;
            case ControlActions.SetValue: element.Patterns.Value.Pattern.SetValue(value ?? ""); break;
            case ControlActions.Expand: element.Patterns.ExpandCollapse.Pattern.Expand(); break;
            case ControlActions.Collapse: element.Patterns.ExpandCollapse.Pattern.Collapse(); break;
            case ControlActions.Select: element.Patterns.SelectionItem.Pattern.Select(); break;
            default: throw new InvalidOperationException("Unknown action.");
        }
    }

    /// <summary>Electron/Chromium windows can return only their frame on the first query; retry briefly (spike finding).</summary>
    private (WindowSnapshot Snapshot, List<Node> Nodes) Build(IntPtr window)
    {
        var result = (Empty(window), new List<Node>());
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                result = Capture(window);
            }
            catch (Exception ex) when (ex is TimeoutException or COMException or ElementNotAvailableException)
            {
                result = (Empty(window), []); // unreadable right now; retry, then report as frame-only
            }
            if (!result.Item1.FrameOnly) return result;
            Thread.Sleep(500);
        }
        return result;
    }

    private (WindowSnapshot, List<Node>) Capture(IntPtr window)
    {
        var lib = _automation.PropertyLibrary;
        var patterns = _automation.PatternLibrary;
        var cache = new CacheRequest { TreeScope = TreeScope.Subtree, AutomationElementMode = AutomationElementMode.Full };
        foreach (var p in new[]
        {
            lib.Element.Name, lib.Element.ControlType, lib.Element.IsOffscreen, lib.Element.IsPassword, lib.Element.RuntimeId, lib.Element.BoundingRectangle,
            lib.Element.IsEnabled, patterns.InvokePattern.AvailabilityProperty, patterns.TogglePattern.AvailabilityProperty,
            patterns.ValuePattern.AvailabilityProperty, patterns.ExpandCollapsePattern.AvailabilityProperty,
            patterns.SelectionItemPattern.AvailabilityProperty,
            lib.Value.Value, lib.Value.IsReadOnly, lib.Toggle.ToggleState, lib.ExpandCollapse.ExpandCollapseState, lib.SelectionItem.IsSelected,
        })
        {
            if (p is not null) cache.Add(p);
        }

        var nodes = new List<Node>();
        var texts = new List<string>();
        var layout = new List<ScreenItem>();
        string title;
        using (cache.Activate())
        {
            var root = _automation.FromHandle(window).FindFirst(TreeScope.Element, TrueCondition.Default)
                ?? throw new ElementNotAvailableException();
            title = root.Properties.Name.ValueOrDefault ?? "";
            var origin = root.Properties.BoundingRectangle.ValueOrDefault;
            var visited = 0;
            Walk(root, [], new Walker(nodes, texts, layout, origin.X, origin.Y), ref visited);
        }
        var snapshot = new WindowSnapshot(window.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture), title,
            texts, nodes.Select(n => n.View).ToList(), layout);
        return (snapshot, nodes);
    }

    private static WindowSnapshot Empty(IntPtr window) =>
        new(window.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture), "", [], []);

    private static T? Cached<T>(FrameworkAutomationElementBase element, PropertyId id) =>
        element.TryGetPropertyValue<T>(id, out var value) ? value : default;

    /// <summary>What one walk collects. Positions are made relative to the window's top-left corner.</summary>
    private sealed record Walker(List<Node> Nodes, List<string> Texts, List<ScreenItem> Layout, int OriginX, int OriginY)
    {
        public void Place(string kind, IReadOnlyList<string> ancestors, System.Drawing.Rectangle r, string? text = null, string? controlId = null) =>
            Layout.Add(new ScreenItem(kind, string.Join(" › ", ancestors), r.X - OriginX, r.Y - OriginY, r.Width, r.Height, text, controlId));
    }

    private void Walk(AutomationElement element, List<string> ancestors, Walker w, ref int visited)
    {
        var nodes = w.Nodes;
        var texts = w.Texts;
        AutomationElement[] children;
        try { children = element.CachedChildren; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { return; }

        foreach (var child in children)
        {
            if (++visited > MaxNodes) return;
            var p = child.Properties;
            var name = Clip(p.Name.ValueOrDefault, MaxNameLength);
            var type = p.ControlType.ValueOrDefault.ToString();
            var visible = !p.IsOffscreen.ValueOrDefault;

            if (visible && name.Length > 0)
            {
                var e = child.FrameworkAutomationElement;
                var canInvoke = Cached<bool>(e, _ids.InvokeAvailable);
                var canToggle = Cached<bool>(e, _ids.ToggleAvailable);
                var hasValue = Cached<bool>(e, _ids.ValueAvailable);
                var canExpand = Cached<bool>(e, _ids.ExpandAvailable);
                var canSelect = Cached<bool>(e, _ids.SelectAvailable);

                var actions = new List<string>(2);
                if (canInvoke) actions.Add(ControlActions.Invoke);
                if (canToggle) actions.Add(ControlActions.Toggle);
                var readOnly = hasValue && Cached<bool>(e, _ids.ValueReadOnly);
                if (hasValue && !readOnly) actions.Add(ControlActions.SetValue);
                if (canExpand) { actions.Add(ControlActions.Expand); actions.Add(ControlActions.Collapse); }
                if (canSelect) actions.Add(ControlActions.Select);

                if (actions.Count > 0 && nodes.Count < MaxControls)
                {
                    var isPassword = p.IsPassword.ValueOrDefault;
                    string? value = hasValue && !isPassword ? Clip(Cached<string>(e, _ids.Value), MaxValueLength) : null;
                    bool? toggled = canToggle ? Cached<ToggleState>(e, _ids.ToggleState) == ToggleState.On : null;
                    bool? expanded = canExpand ? Cached<ExpandCollapseState>(e, _ids.ExpandState) is ExpandCollapseState.Expanded or ExpandCollapseState.PartiallyExpanded : null;
                    bool? selected = canSelect ? Cached<bool>(e, _ids.Selected) : null;
                    var id = string.Join('.', p.RuntimeId.ValueOrDefault ?? []);
                    nodes.Add(new Node(child, new ControlView(id, type, name, string.Join(" › ", ancestors), actions, p.IsEnabled.ValueOrDefault,
                        value, toggled, expanded, selected)));
                    w.Place("control", ancestors, p.BoundingRectangle.ValueOrDefault, controlId: id);
                }
                else if (actions.Count == 0 && type == nameof(ControlType.Text) && texts.Count < MaxTexts)
                {
                    texts.Add(name);
                    w.Place("text", ancestors, p.BoundingRectangle.ValueOrDefault, text: name);
                }
            }

            var path = name.Length > 0 && type != nameof(ControlType.Text) ? [.. ancestors, $"{type}:{Clip(name, 60)}"] : ancestors;
            Walk(child, path, w, ref visited);
        }
    }

    private static string Clip(string? value, int max)
    {
        var s = (value ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        return s.Length <= max ? s : s[..max] + "…";
    }

    public void Dispose() => _automation.Dispose();

    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
}
