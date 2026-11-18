using System.Text.Json;
using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Connector.Core.Hosting;
using Connector.Core.Schedules;
using Connector.Core.Security;
using Connector.Core.Settings;
using Connector.Core.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace Connector.Core.Tests.Schedules;

public class WorkflowExportTests
{
    private sealed class NoDialogs : IHostDialogs
    {
        public Task<string?> PickExecutableAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
        public bool Confirm(string title, string message) => false;
        public void ShowPairing() { }
    }

    private static async Task<(TestAgent Agent, SettingsBridge Bridge, FakeWindows Windows)> StartAsync()
    {
        var windows = new FakeWindows();
        var agent = await TestAgent.StartAsync(configureServices: s => s.AddSingleton<IWindowAutomation>(windows));
        var api = new SettingsApi(agent.Service<AllowlistStore>(), agent.Service<RunningApps>(), agent.Service<TrustSettings>(),
            agent.Service<PasskeyStore>(), agent.Service<SessionStore>(), agent.Service<RemoteAccessState>(), agent.Service<AuditLog>(),
            agent.Service<AgentOptions>(), new NoDialogs(), agent.Service<Connector.Core.Push.PushStore>(), agent.Service<WorkflowExport>());
        return (agent, api.CreateBridge(), windows);
    }

    private static async Task<JsonElement> Export(SettingsBridge bridge, bool includeTypedText = false)
    {
        var response = await bridge.DispatchAsync(JsonSerializer.Serialize(new { id = 1, method = "workflows.export", @params = new { includeTypedText } }));
        var json = JsonDocument.Parse(response).RootElement.GetProperty("result").GetString()!;
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    [Fact]
    public async Task Lists_apps_with_their_controls_and_whats_allowed()
    {
        var (agent, bridge, windows) = await StartAsync();
        await using var owner = agent;
        var allowlist = agent.Service<AllowlistStore>();
        allowlist.SetCapability(Capability.Schedules, true);
        allowlist.SetCapability(Capability.Lock, true);
        var app = allowlist.AddApp(new AppIdentity(AppKind.Unpackaged, "Workfolio", @"C:\wf\wf.exe"));
        var secret = allowlist.AddApp(new AppIdentity(AppKind.Unpackaged, "Bank", @"C:\bank\bank.exe"), sensitive: true);
        windows.Controls.Add(new ControlView("1", "Button", "Clock out", "Main", ["invoke"], true));
        windows.Controls.Add(new ControlView("2", "Edit", "Note", "Main", ["set-value"], true, Value: "private note"));
        agent.Service<WorkflowExport>().WindowsOf = a => [(new IntPtr(7), $"{a.Name} window")];

        var export = await Export(bridge);

        Assert.Equal(["lock"], export.GetProperty("allowed").GetProperty("systemActions").EnumerateArray().Select(e => e.GetString()));
        var apps = export.GetProperty("apps").EnumerateArray().ToList();
        var wf = apps.Single(a => a.GetProperty("name").GetString() == "Workfolio");
        var control = wf.GetProperty("windows")[0].GetProperty("controls")[0];
        Assert.Equal("Clock out", control.GetProperty("expect").GetProperty("name").GetString());
        Assert.Equal("Main", control.GetProperty("expect").GetProperty("ancestorPath").GetString());
        Assert.DoesNotContain("private note", export.GetRawText(), StringComparison.Ordinal); // values are never exported
        var bank = apps.Single(a => a.GetProperty("id").GetString() == secret.Id);
        Assert.False(bank.TryGetProperty("windows", out _)); // Face ID app: no controls
        Assert.Contains("Enter", export.GetProperty("keys").GetProperty("named").EnumerateArray().Select(e => e.GetString()));
        Assert.NotNull(app);
    }

    [Fact]
    public async Task Typed_text_is_hidden_unless_asked_for()
    {
        var (agent, bridge, _) = await StartAsync();
        await using var __ = agent;
        agent.Service<WorkflowStore>().Add("Sign in", [new WorkflowStep("if", When: new WorkflowCondition("locked", Not: true),
            Then: [new WorkflowStep("do", new ScheduleAction("type", Value: "hunter2"))])], DateTimeOffset.UtcNow);

        var hidden = await Export(bridge);
        var shown = await Export(bridge, includeTypedText: true);

        Assert.DoesNotContain("hunter2", hidden.GetRawText(), StringComparison.Ordinal);
        Assert.Contains(WorkflowExport.Hidden, hidden.GetProperty("workflows")[0].GetRawText(), StringComparison.Ordinal);
        Assert.Contains("hunter2", shown.GetRawText(), StringComparison.Ordinal);
        Assert.Contains(agent.Service<AuditLog>().Recent(), e => e.Action == "settings.workflows.export");
    }
}
