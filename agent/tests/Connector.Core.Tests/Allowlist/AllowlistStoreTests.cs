using Connector.Core.Allowlist;
using Connector.Core.Storage;

namespace Connector.Core.Tests.Allowlist;

public sealed class AllowlistStoreTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly AllowlistStore _store;
    private int _changes;

    public AllowlistStoreTests()
    {
        var db = new Database(_dir.File("allow.db"));
        db.Migrate();
        _store = new AllowlistStore(db, new SettingsStore(db), TimeProvider.System);
        _store.Changed += () => _changes++;
    }

    public void Dispose() => _dir.Dispose();

    private static readonly AppIdentity Claude = new(AppKind.Packaged, "Claude", @"C:\x\claude.exe", "Claude_pzs8sxrjxfjjc", "Claude_pzs8sxrjxfjjc!Claude");

    [Fact]
    public void Everything_is_denied_by_default()
    {
        Assert.Empty(_store.Apps());
        Assert.Empty(_store.Folders());
        Assert.All(_store.Capabilities().Values, Assert.False);
    }

    [Fact]
    public void Apps_round_trip_with_identity_and_flags()
    {
        var added = _store.AddApp(Claude, sensitive: true);

        var app = Assert.Single(_store.Apps());
        Assert.Equal(added.Id, app.Id);
        Assert.Equal("Claude", app.Name);
        Assert.True(app.Sensitive);
        Assert.Equal(AppKind.Packaged, app.Identity.Kind);
        Assert.Equal("Claude_pzs8sxrjxfjjc", app.Identity.PackageFamilyName);
        Assert.Equal("Claude_pzs8sxrjxfjjc!Claude", app.Identity.Aumid);
    }

    [Fact]
    public void Adding_the_same_app_twice_returns_the_existing_entry()
    {
        var first = _store.AddApp(Claude);
        var second = _store.AddApp(Claude with { ExePath = @"C:\other\claude.exe" });

        Assert.Equal(first.Id, second.Id);
        Assert.Single(_store.Apps());
    }

    [Fact]
    public void Apps_can_be_renamed_flagged_and_removed()
    {
        var app = _store.AddApp(Claude);

        Assert.True(_store.RenameApp(app.Id, "  Claude Desktop "));
        Assert.True(_store.SetSensitive(app.Id, true));
        Assert.Equal("Claude Desktop", _store.App(app.Id)!.Name);
        Assert.True(_store.App(app.Id)!.Sensitive);
        Assert.False(_store.RenameApp(app.Id, "   "));
        Assert.True(_store.RemoveApp(app.Id));
        Assert.Empty(_store.Apps());
        Assert.False(_store.RemoveApp(app.Id));
    }

    [Fact]
    public void Folders_are_canonicalized_and_deduplicated()
    {
        var target = Directory.CreateDirectory(Path.Combine(_dir.Path, "Docs")).FullName;

        var first = _store.AddFolder(Path.Combine(_dir.Path, "Docs", "..", "Docs") + Path.DirectorySeparatorChar);
        var second = _store.AddFolder(target.ToUpperInvariant(), FolderMode.ReadWrite);

        Assert.Equal(target, first.Path);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(FolderMode.Read, Assert.Single(_store.Folders()).Mode);
    }

    [Fact]
    public void Folder_mode_can_change()
    {
        var folder = _store.AddFolder(_dir.Path);

        _store.SetFolderMode(folder.Id, FolderMode.ReadWrite);

        Assert.Equal(FolderMode.ReadWrite, Assert.Single(_store.Folders()).Mode);
    }

    [Fact]
    public void Missing_and_network_folders_are_refused()
    {
        Assert.Throws<DirectoryNotFoundException>(() => _store.AddFolder(Path.Combine(_dir.Path, "nope")));
        Assert.Throws<ArgumentException>(() => _store.AddFolder(@"\\server\share"));
    }

    [Fact]
    public void Capabilities_toggle_individually()
    {
        _store.SetCapability(Capability.Lock, true);
        _store.SetCapability(Capability.ClipboardRead, true);
        _store.SetCapability(Capability.ClipboardRead, false);

        Assert.True(_store.IsAllowed(Capability.Lock));
        Assert.False(_store.IsAllowed(Capability.ClipboardRead));
        Assert.False(_store.IsAllowed(Capability.ShutdownRestart));
    }

    [Fact]
    public void Changes_raise_the_changed_event()
    {
        var app = _store.AddApp(Claude);
        _store.SetCapability(Capability.Sleep, true);
        _store.RemoveApp(app.Id);

        Assert.Equal(3, _changes);
    }

    [Theory]
    [InlineData("lock", Capability.Lock)]
    [InlineData("keep-awake", Capability.KeepAwake)]
    [InlineData("shutdown-restart", Capability.ShutdownRestart)]
    [InlineData("clipboard-write", Capability.ClipboardWrite)]
    public void Capability_wire_names_round_trip(string wire, Capability capability)
    {
        Assert.Equal(wire, CapabilityNames.Wire(capability));
        Assert.True(CapabilityNames.TryParse(wire, out var parsed));
        Assert.Equal(capability, parsed);
    }

    [Fact]
    public void Unknown_capability_names_are_rejected()
    {
        Assert.False(CapabilityNames.TryParse("format-disk", out _));
    }
}
