using Connector.Core.Windows;

namespace Connector.Core.Tests.Windows;

public class ControlResolverTests
{
    private static ControlView C(string id, string type, string name, string path = "Document:Workfolio") =>
        new(id, type, name, path, [ControlActions.Invoke], true);

    private static Resolution<ControlView> Resolve(IReadOnlyList<ControlView> controls, string id, string type, string name, string path = "Document:Workfolio") =>
        ControlResolver.Resolve(controls, c => c, id, new ControlExpectation(type, name, path));

    [Fact]
    public void Same_id_with_matching_expectation_is_found()
    {
        var clockOut = C("42.1", "Button", "Clock out");

        var r = Resolve([C("42.0", "Button", "Take a break"), clockOut], "42.1", "Button", "Clock out");

        Assert.Equal(ResolveKind.Found, r.Kind);
        Assert.Same(clockOut, r.Match);
    }

    [Fact]
    public void Stale_id_reresolves_by_unique_expectation()
    {
        var clockOut = C("99.7", "Button", "Clock out");

        var r = Resolve([clockOut], "42.1", "Button", "Clock out");

        Assert.Same(clockOut, r.Match);
    }

    [Fact]
    public void Same_id_now_pointing_at_a_different_control_is_not_pressed()
    {
        // The page re-rendered and the old id now belongs to "Delete account".
        var r = Resolve([C("42.1", "Button", "Delete account")], "42.1", "Button", "Clock out");

        Assert.Equal(ResolveKind.Missing, r.Kind);
    }

    [Fact]
    public void Two_identical_controls_are_ambiguous_and_refused()
    {
        var r = Resolve([C("1", "Button", "Delete"), C("2", "Button", "Delete")], "3", "Button", "Delete");

        Assert.Equal(ResolveKind.Ambiguous, r.Kind);
    }

    [Fact]
    public void Ancestor_path_disambiguates_same_named_controls()
    {
        var inMessageA = C("1", "Button", "Delete", "List:Messages › ListItem:Message A");
        var inMessageB = C("2", "Button", "Delete", "List:Messages › ListItem:Message B");

        var r = Resolve([inMessageA, inMessageB], "stale", "Button", "Delete", "List:Messages › ListItem:Message B");

        Assert.Same(inMessageB, r.Match);
    }

    [Fact]
    public void Type_mismatch_is_not_a_match()
    {
        var r = Resolve([C("1", "Hyperlink", "Clock out")], "1", "Button", "Clock out");

        Assert.Equal(ResolveKind.Missing, r.Kind);
    }
}
