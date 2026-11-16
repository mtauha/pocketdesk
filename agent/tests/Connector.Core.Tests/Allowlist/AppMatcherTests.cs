using Connector.Core.Allowlist;

namespace Connector.Core.Tests.Allowlist;

public class AppMatcherTests
{
    private static readonly AppIdentity Claude = new(AppKind.Packaged, "Claude",
        @"C:\Program Files\WindowsApps\Claude_5.11492.5.0_x64__pzs8sxrjxfjjc\app\claude.exe", "Claude_pzs8sxrjxfjjc", "Claude_pzs8sxrjxfjjc!Claude");

    private static readonly AppIdentity Workfolio = new(AppKind.Unpackaged, "Workfolio",
        @"C:\Users\me\AppData\Local\Programs\@workfoliodesktop\Workfolio.exe", Publisher: "Arun Karthik Nagappan");

    private static readonly AppIdentity Unsigned = new(AppKind.Unpackaged, "Tool", @"C:\Tools\tool.exe", ExeSha256: "aa11");

    [Fact]
    public void Packaged_app_still_matches_after_an_update_moves_its_install_folder()
    {
        var updated = Claude with { ExePath = @"C:\Program Files\WindowsApps\Claude_5.12000.1.0_x64__pzs8sxrjxfjjc\app\claude.exe" };

        Assert.True(AppMatcher.Matches(Claude, updated));
    }

    [Fact]
    public void Packaged_app_with_another_package_family_does_not_match()
    {
        Assert.False(AppMatcher.Matches(Claude, Claude with { PackageFamilyName = "Evil_pzs8sxrjxfjjc" }));
    }

    [Fact]
    public void Unpackaged_exe_at_the_same_path_reimplemented_by_another_publisher_does_not_match()
    {
        Assert.False(AppMatcher.Matches(Workfolio, Workfolio with { Publisher = "Someone Else" }));
        Assert.False(AppMatcher.Matches(Workfolio, Workfolio with { Publisher = null, ExeSha256 = "ff" }));
    }

    [Fact]
    public void Same_publisher_in_another_folder_does_not_match()
    {
        Assert.False(AppMatcher.Matches(Workfolio, Workfolio with { ExePath = @"C:\Temp\Workfolio.exe" }));
    }

    [Fact]
    public void Signed_app_matches_across_updates_with_same_path_and_publisher()
    {
        Assert.True(AppMatcher.Matches(Workfolio, Workfolio with { DisplayName = "Workfolio 2" }));
    }

    [Fact]
    public void Path_comparison_ignores_case()
    {
        Assert.True(AppMatcher.Matches(Workfolio, Workfolio with { ExePath = Workfolio.ExePath.ToUpperInvariant() }));
    }

    [Fact]
    public void Unsigned_app_must_keep_its_hash()
    {
        Assert.True(AppMatcher.Matches(Unsigned, Unsigned));
        Assert.False(AppMatcher.Matches(Unsigned, Unsigned with { ExeSha256 = "bb22" }));
    }

    [Fact]
    public void Packaged_and_unpackaged_never_match_each_other()
    {
        Assert.False(AppMatcher.Matches(Claude, Claude with { Kind = AppKind.Unpackaged }));
    }

    [Fact]
    public void Match_returns_the_allowed_entry()
    {
        var allowed = new AllowedApp("a1", "Claude", Claude, null, Sensitive: true, DateTimeOffset.UnixEpoch);

        Assert.Same(allowed, AppMatcher.Match([allowed], Claude));
        Assert.Null(AppMatcher.Match([allowed], Workfolio));
    }
}
