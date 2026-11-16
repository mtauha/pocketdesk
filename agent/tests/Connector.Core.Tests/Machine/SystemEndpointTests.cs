using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Connector.Core.Machine;
using Connector.Core.Power;
using Microsoft.Extensions.DependencyInjection;

namespace Connector.Core.Tests.Machine;

/// <summary>Records calls instead of locking or powering off the machine running the tests.</summary>
internal sealed class FakeSystemActions : ISystemActions
{
    public ConcurrentQueue<string> Calls { get; } = new();
    public string? Clipboard { get; set; } = "secret clipboard text";

    public void Lock() => Calls.Enqueue("lock");
    public bool Sleep() { Calls.Enqueue("sleep"); return true; }
    public bool Shutdown() { Calls.Enqueue("shutdown"); return true; }
    public bool Restart() { Calls.Enqueue("restart"); return true; }
    public string? GetClipboardText() { Calls.Enqueue("clipboard.read"); return Clipboard; }
    public bool SetClipboardText(string text) { Calls.Enqueue("clipboard.write"); Clipboard = text; return true; }

    public async Task WaitForAsync(string call)
    {
        for (var i = 0; i < 100 && !Calls.Contains(call); i++) await Task.Delay(20, TestContext.Current.CancellationToken);
    }
}

internal sealed class FakePowerRequest : IPowerRequest
{
    public bool IsActive { get; private set; }
    public void Enable() => IsActive = true;
    public void Disable() => IsActive = false;
}

public class SystemEndpointTests
{
    private static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    private static async Task<(TestAgent Agent, FakeSystemActions Actions, FakePowerRequest Power)> StartAsync(params Capability[] allowed)
    {
        SystemEndpoints.PowerActionDelay = TimeSpan.Zero;
        var actions = new FakeSystemActions();
        var power = new FakePowerRequest();
        var agent = await TestAgent.StartAsync(configureServices: s =>
        {
            s.AddSingleton<ISystemActions>(actions);
            s.AddSingleton<IPowerRequest>(power);
        });
        foreach (var c in allowed) agent.Service<AllowlistStore>().SetCapability(c, true);
        return (agent, actions, power);
    }

    /// <summary>Issues a step-up approval for exactly this request, as /api/auth/step-up would after Face ID.</summary>
    private static string StepUp(TestAgent agent, string session, string method, string path, string body)
    {
        var id = agent.Service<SessionStore>().Validate(session)!.Id;
        return agent.Service<StepUpGrants>().Issue(new StepUpBinding(id, method, path, StepUpGrants.BodyHash(Encoding.UTF8.GetBytes(body))));
    }

    [Theory]
    [InlineData("POST", "/api/system/lock")]
    [InlineData("POST", "/api/system/sleep")]
    [InlineData("POST", "/api/system/shutdown")]
    [InlineData("POST", "/api/system/restart")]
    [InlineData("PUT", "/api/system/keep-awake")]
    [InlineData("POST", "/api/clipboard/read")]
    [InlineData("PUT", "/api/clipboard")]
    public async Task Every_action_is_404_while_its_capability_is_off(string method, string path)
    {
        var (agent, actions, _) = await StartAsync();
        await using var _ = agent;

        using var response = await agent.SendAsync(TestAgent.Remote(new HttpMethod(method), path, session: agent.SignInDirect(), content: Body("""{"on":true,"text":"x"}""")));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(actions.Calls);
    }

    [Fact]
    public async Task System_actions_need_a_session()
    {
        var (agent, actions, _) = await StartAsync(Capability.Lock);
        await using var _ = agent;

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Post, "/api/system/lock", content: Body("{}")));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(actions.Calls);
    }

    [Fact]
    public async Task Lock_locks_and_is_audited()
    {
        var (agent, actions, _) = await StartAsync(Capability.Lock);
        await using var _ = agent;

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Post, "/api/system/lock", session: agent.SignInDirect(), content: Body("{}")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["lock"], actions.Calls);
        Assert.Contains(agent.Service<AuditLog>().Recent(10), e => e.Action == "system.lock" && e.Result == "ok");
    }

    [Fact]
    public async Task Sleep_answers_first_then_releases_keep_awake_and_sleeps()
    {
        var (agent, actions, power) = await StartAsync(Capability.Sleep);
        await using var _ = agent;
        agent.Service<KeepAwake>().Apply();
        Assert.True(power.IsActive);

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Post, "/api/system/sleep", session: agent.SignInDirect(), content: Body("{}")));
        await actions.WaitForAsync("sleep");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["sleep"], actions.Calls);
        Assert.False(power.IsActive);
    }

    [Theory]
    [InlineData("shutdown")]
    [InlineData("restart")]
    public async Task Shutdown_and_restart_need_face_id(string action)
    {
        var (agent, actions, _) = await StartAsync(Capability.ShutdownRestart);
        await using var _ = agent;

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Post, $"/api/system/{action}", session: agent.SignInDirect(), content: Body("{}")));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("step-up-required", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Empty(actions.Calls);
    }

    [Theory]
    [InlineData("shutdown")]
    [InlineData("restart")]
    public async Task Shutdown_and_restart_run_with_a_matching_approval(string action)
    {
        var (agent, actions, _) = await StartAsync(Capability.ShutdownRestart);
        await using var _ = agent;
        var session = agent.SignInDirect();
        var request = TestAgent.Remote(HttpMethod.Post, $"/api/system/{action}", session: session, content: Body("{}"));
        request.Headers.Add(StepUpGrants.Header, StepUp(agent, session, "POST", $"/api/system/{action}", "{}"));

        using var response = await agent.SendAsync(request);
        await actions.WaitForAsync(action);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([action], actions.Calls);
        Assert.Contains(agent.Service<AuditLog>().Recent(10), e => e.Action == "system." + action);
    }

    [Fact]
    public async Task An_approval_for_restart_does_not_shut_down()
    {
        var (agent, actions, _) = await StartAsync(Capability.ShutdownRestart);
        await using var _ = agent;
        var session = agent.SignInDirect();
        var request = TestAgent.Remote(HttpMethod.Post, "/api/system/shutdown", session: session, content: Body("{}"));
        request.Headers.Add(StepUpGrants.Header, StepUp(agent, session, "POST", "/api/system/restart", "{}"));

        using var response = await agent.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(actions.Calls);
    }

    [Fact]
    public async Task Keep_awake_off_releases_the_hold_and_is_remembered()
    {
        var (agent, _, power) = await StartAsync(Capability.KeepAwake);
        await using var _ = agent;
        var keepAwake = agent.Service<KeepAwake>();
        keepAwake.Apply();

        using var off = await agent.SendAsync(TestAgent.Remote(HttpMethod.Put, "/api/system/keep-awake", session: agent.SignInDirect(), content: Body("""{"on":false}""")));
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.False(power.IsActive);

        keepAwake.Apply(); // e.g. after unpause or unlock — the owner's choice sticks
        Assert.False(power.IsActive);

        using var on = await agent.SendAsync(TestAgent.Remote(HttpMethod.Put, "/api/system/keep-awake", session: agent.SignInDirect(), content: Body("""{"on":true}""")));
        Assert.True(power.IsActive);
        Assert.Contains("\"keepAwake\":true", await on.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Keep_awake_is_never_held_while_remote_access_is_paused()
    {
        var (agent, _, power) = await StartAsync();
        await using var _ = agent;
        agent.Service<Connector.Core.Hosting.RemoteAccessState>().SetPaused(true);

        agent.Service<KeepAwake>().Apply();

        Assert.False(power.IsActive);
    }

    [Fact]
    public async Task Clipboard_read_needs_face_id_and_audits_only_the_size()
    {
        var (agent, actions, _) = await StartAsync(Capability.ClipboardRead);
        await using var _ = agent;
        var session = agent.SignInDirect();

        using var denied = await agent.SendAsync(TestAgent.Remote(HttpMethod.Post, "/api/clipboard/read", session: session, content: Body("{}")));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Empty(actions.Calls);

        var request = TestAgent.Remote(HttpMethod.Post, "/api/clipboard/read", session: session, content: Body("{}"));
        request.Headers.Add(StepUpGrants.Header, StepUp(agent, session, "POST", "/api/clipboard/read", "{}"));
        using var response = await agent.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("secret clipboard text", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var entry = Assert.Single(agent.Service<AuditLog>().Recent(10), e => e.Action == "clipboard.read");
        Assert.Equal("21 chars", entry.Target);
    }

    [Fact]
    public async Task Clipboard_write_sets_text_without_logging_it()
    {
        var (agent, actions, _) = await StartAsync(Capability.ClipboardWrite);
        await using var _ = agent;

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Put, "/api/clipboard", session: agent.SignInDirect(), content: Body("""{"text":"hello laptop"}""")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("hello laptop", actions.Clipboard);
        Assert.DoesNotContain(agent.Service<AuditLog>().Recent(10), e => (e.Target ?? "").Contains("hello"));
    }

    [Fact]
    public async Task Clipboard_write_rejects_oversized_text()
    {
        var (agent, actions, _) = await StartAsync(Capability.ClipboardWrite);
        await using var _ = agent;
        var huge = new string('x', SystemEndpoints.MaxClipboardChars + 1);

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Put, "/api/clipboard", session: agent.SignInDirect(), content: Body($$"""{"text":"{{huge}}"}""")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(actions.Calls);
    }

    [Fact]
    public async Task Phone_system_view_reports_the_keep_awake_hold()
    {
        var (agent, _, _) = await StartAsync(Capability.KeepAwake);
        await using var _ = agent;
        agent.Service<KeepAwake>().Apply();

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/system", origin: null, session: agent.SignInDirect()));

        Assert.Contains("\"keepAwake\":true", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
}
