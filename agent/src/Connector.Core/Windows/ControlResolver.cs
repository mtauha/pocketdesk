namespace Connector.Core.Windows;

public enum ResolveKind { Found, Missing, Ambiguous }

public readonly record struct Resolution<T>(ResolveKind Kind, T? Match);

/// <summary>
/// Finds the control the phone meant (SPEC › windows): by runtime id first, but only if it still has the expected
/// type, name and ancestor path; otherwise by that expectation alone, and only if exactly one control matches.
/// Anything else fails closed — never press a different "Delete" than the one on screen.
/// </summary>
public static class ControlResolver
{
    public static Resolution<T> Resolve<T>(IReadOnlyList<T> controls, Func<T, ControlView> view, string controlId, ControlExpectation expect)
    {
        var byId = controls.Where(c => view(c).ControlId == controlId).ToList();
        if (byId.Count == 1 && Matches(view(byId[0]), expect)) return new(ResolveKind.Found, byId[0]);

        var byExpectation = controls.Where(c => Matches(view(c), expect)).ToList();
        return byExpectation.Count switch
        {
            1 => new(ResolveKind.Found, byExpectation[0]),
            0 => new(ResolveKind.Missing, default),
            _ => new(ResolveKind.Ambiguous, default),
        };
    }

    public static bool Matches(ControlView control, ControlExpectation expect) =>
        string.Equals(control.Type, expect.Type, StringComparison.Ordinal)
        && string.Equals(control.Name, expect.Name, StringComparison.Ordinal)
        && string.Equals(control.AncestorPath, expect.AncestorPath, StringComparison.Ordinal);
}
