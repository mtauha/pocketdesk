using System.Text.Json;
using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Connector.Core.Hosting;
using Connector.Core.Security;
using Connector.Core.Settings;

namespace Connector.Core.Tests.Settings;

public sealed class SettingsApiTests : IAsyncDisposable
{
    private sealed class FakeDialogs : IHostDialogs
    {
        public string? Exe { get; set; }
        public string? Folder { get; set; }
        public bool ConfirmAnswer { get; set; }
        public int PairingShown { get; private set; }
        public Task<string?> PickExecutableAsync() => Task.FromResult(Exe);
        public Task<string?> PickFolderAsync() => Task.FromResult(Folder);
        public bool Confirm(string title, string message) => ConfirmAnswer;
        public void ShowPairing() => PairingShown++;
    }

    private readonly TestAgent _agent;
    private readonly FakeDialogs _dialogs = new();
    private readonly SettingsBridge _bridge;
    private int _nextId;

    public SettingsApiTests()
    {
        _agent = TestAgent.StartAsync().GetAwaiter().GetResult();
        var api = new SettingsApi(_agent.Service<AllowlistStore>(), _agent.Service<RunningApps>(), _agent.Service<TrustSettings>(),
            _agent.Service<PasskeyStore>(), _agent.Service<SessionStore>(), _agent.Service<RemoteAccessState>(), _agent.Service<AuditLog>(),
            _agent.Service<AgentOptions>(), _dialogs, _agent.Service<Connector.Core.Push.PushStore>());
        _bridge = api.CreateBridge();
    }

    public ValueTask DisposeAsync() => _agent.DisposeAsync();

    private async Task<JsonElement> Call(string method, object? parameters = null)
    {
        var id = ++_nextId;
        var response = await _bridge.DispatchAsync(JsonSerializer.Serialize(new { id, method, @params = parameters }));
        var root = JsonDocument.Parse(response).RootElement.Clone();
        Assert.Equal(id, root.GetProperty("id").GetInt32());
        return root;
    }

    private async Task<JsonElement> Ok(string method, object? parameters = null)
    {
        var root = await Call(method, parameters);
        Assert.False(root.TryGetProperty("error", out var error), $"{method} failed: {error}");
        return root.GetProperty("result");
    }

    private async Task<string> ErrorCode(string method, object? parameters = null) =>
        (await Call(method, parameters)).GetProperty("error").GetProperty("code").GetString()!;

    [Fact]
    public async Task Unknown_methods_and_bad_json_return_errors_not_exceptions()
    {
        Assert.Equal("unknown-method", await ErrorCode("format.disk"));
        var malformed = JsonDocument.Parse(await _bridge.DispatchAsync("{not json")).RootElement;
        Assert.Equal("bad-request", malformed.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Overview_reports_trust_and_no_phone()
    {
        var overview = await Ok("overview");

        Assert.Equal(TestAgent.PublicHost, overview.GetProperty("publicHost").GetString());
        Assert.Equal(TestAgent.Owner, overview.GetProperty("owner").GetString());
        Assert.Equal(JsonValueKind.Null, overview.GetProperty("phone").GetProperty("device").ValueKind);
    }

    [Fact]
    public async Task Capabilities_start_off_and_toggle()
    {
        Assert.All((await Ok("capabilities.list")).EnumerateObject(), p => Assert.False(p.Value.GetBoolean()));

        await Ok("capabilities.set", new { name = "lock", allowed = true });

        Assert.True((await Ok("capabilities.list")).GetProperty("lock").GetBoolean());
        Assert.Equal("bad-params", await ErrorCode("capabilities.set", new { name = "format-disk", allowed = true }));
        Assert.Equal("bad-params", await ErrorCode("capabilities.set", new { name = "lock" }));
    }

    [Fact]
    public async Task Folders_are_added_through_the_native_picker_only()
    {
        using var dir = new TempDir();
        _dialogs.Folder = dir.Path;

        var folder = await Ok("folders.add", new { mode = "read-write" });
        await Ok("folders.setMode", new { id = folder.GetProperty("id").GetString(), mode = "read" });

        var list = await Ok("folders.list");
        Assert.Equal("read", list[0].GetProperty("mode").GetString());
        Assert.Equal(dir.Path, list[0].GetProperty("path").GetString(), ignoreCase: true);
    }

    [Fact]
    public async Task Cancelled_picker_adds_nothing()
    {
        _dialogs.Folder = null;
        _dialogs.Exe = null;

        Assert.Equal(JsonValueKind.Null, (await Ok("folders.add")).ValueKind);
        Assert.Equal(JsonValueKind.Null, (await Ok("apps.addFromFile")).ValueKind);
        Assert.Equal(0, (await Ok("folders.list")).GetArrayLength());
        Assert.Equal(0, (await Ok("apps.list")).GetArrayLength());
    }

    [Fact]
    public async Task App_added_from_file_can_be_flagged_renamed_and_removed()
    {
        using var dir = new TempDir();
        _dialogs.Exe = dir.File("tool.exe");
        File.WriteAllBytes(_dialogs.Exe, [0x4D, 0x5A, 9]);

        var app = await Ok("apps.addFromFile");
        var id = app.GetProperty("id").GetString()!;
        var updated = await Ok("apps.update", new { id, sensitive = true, name = "My tool" });
        await Ok("apps.remove", new { id });

        Assert.StartsWith("Unsigned", app.GetProperty("detail").GetString());
        Assert.True(updated.GetProperty("sensitive").GetBoolean());
        Assert.Equal("My tool", updated.GetProperty("name").GetString());
        Assert.Equal(0, (await Ok("apps.list")).GetArrayLength());
    }

    [Fact]
    public async Task Page_cannot_add_an_app_it_did_not_get_from_the_agent()
    {
        Assert.Equal("stale", await ErrorCode("apps.add", new { key = "forged-key" }));
    }

    [Fact]
    public async Task Running_apps_can_be_added_by_their_key()
    {
        var running = await Ok("apps.running");
        Assert.SkipWhen(running.GetArrayLength() == 0, "No app windows on this desktop");
        var first = running[0];

        var added = await Ok("apps.add", new { key = first.GetProperty("key").GetString(), sensitive = true });

        Assert.Equal(first.GetProperty("name").GetString(), added.GetProperty("name").GetString());
        Assert.True(added.GetProperty("sensitive").GetBoolean());
        Assert.True((await Ok("apps.running")).EnumerateArray().First(a => a.GetProperty("name").GetString() == first.GetProperty("name").GetString()).GetProperty("allowed").GetBoolean());
    }

    [Fact]
    public async Task Revoke_requires_native_confirmation()
    {
        var session = _agent.SignInDirect();
        var push = _agent.Service<Connector.Core.Push.PushStore>();
        push.Save(new Connector.Core.Push.PushSubscription("https://web.push.apple.com/x", new("p", "a")));
        _dialogs.ConfirmAnswer = false;
        Assert.False((await Ok("phone.revoke")).GetBoolean());
        Assert.NotNull(_agent.Service<SessionStore>().Validate(session));

        _dialogs.ConfirmAnswer = true;
        Assert.True((await Ok("phone.revoke")).GetBoolean());
        Assert.Null(_agent.Service<SessionStore>().Validate(session));
        Assert.Null(push.Subscription); // no reminders to a removed phone
    }

    [Fact]
    public async Task Pause_and_pairing_go_through_the_host()
    {
        await Ok("remote.setPaused", new { paused = true });
        await Ok("phone.pair");

        Assert.True(_agent.Service<RemoteAccessState>().IsPaused);
        Assert.Equal(1, _dialogs.PairingShown);
    }

    [Fact]
    public async Task Mutations_are_audited_and_activity_is_readable()
    {
        await Ok("capabilities.set", new { name = "sleep", allowed = true });

        var activity = await Ok("activity.recent", new { limit = 5 });

        Assert.Contains(activity.EnumerateArray(), e => e.GetProperty("action").GetString() == "settings.capabilities.set"
            && e.GetProperty("target").GetString() == "sleep = True");
    }

    [Fact]
    public async Task Enums_use_kebab_case_on_the_wire()
    {
        using var dir = new TempDir();
        _dialogs.Folder = dir.Path;

        var folder = await Ok("folders.add", new { mode = "read-write" });

        Assert.Equal("read-write", folder.GetProperty("mode").GetString());
    }
}
