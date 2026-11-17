using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Connector.Core.Hosting;
using Connector.Core.Input;
using Connector.Core.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Connector.Core.Tests.Input;

public class InputEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    static InputEndpointTests()
    {
        InputConnection.CheckInterval = TimeSpan.FromMilliseconds(50);
        InputConnection.AuthTimeout = TimeSpan.FromSeconds(2);
    }

    private static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    private static async Task<(TestAgent Agent, FakeInjector Injector)> StartAsync(bool allowed = true, bool locked = false)
    {
        var injector = new FakeInjector();
        var agent = await TestAgent.StartAsync(locked: locked, configureServices: s => s.AddSingleton<IInputInjector>(injector));
        agent.Service<AllowlistStore>().SetCapability(Capability.RemoteInput, allowed);
        return (agent, injector);
    }

    private static async Task<string> TicketAsync(TestAgent agent, string session)
    {
        var id = agent.Service<SessionStore>().Validate(session)!.Id;
        var approval = agent.Service<StepUpGrants>().Issue(new StepUpBinding(id, "POST", "/api/input/start", StepUpGrants.BodyHash("{}"u8)));
        var request = TestAgent.Remote(HttpMethod.Post, "/api/input/start", session: session, content: Body("{}"));
        request.Headers.Add(StepUpGrants.Header, approval);
        using var response = await agent.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return doc.RootElement.GetProperty("ticket").GetString()!;
    }

    private static Task<WebSocket> ConnectAsync(TestAgent agent, string session, string? origin = TestAgent.Origin)
    {
        var client = agent.App.GetTestServer().CreateWebSocketClient();
        client.ConfigureRequest = r =>
        {
            r.Host = new HostString(TestAgent.PublicHost);
            r.Headers[RemoteGuardMiddleware.IdentityHeader] = TestAgent.Owner;
            if (origin is not null) r.Headers.Origin = origin;
            r.Headers.Cookie = $"{SessionMiddleware.CookieName}={session}";
        };
        return client.ConnectAsync(new Uri("ws://localhost/api/input/live"), Ct);
    }

    private static Task SendAsync(WebSocket socket, string json) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, Ct);

    /// <summary>Next message as JSON, or null once the agent closes.</summary>
    private static async Task<JsonElement?> ReceiveAsync(WebSocket socket)
    {
        var buffer = new byte[4096];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var result = await socket.ReceiveAsync(buffer, timeout.Token);
        if (result.MessageType == WebSocketMessageType.Close) return null;
        return JsonDocument.Parse(buffer.AsMemory(0, result.Count)).RootElement.Clone();
    }

    private static async Task<JsonElement> ReceiveTypeAsync(WebSocket socket, string type)
    {
        while (true)
        {
            var message = await ReceiveAsync(socket) ?? throw new InvalidOperationException($"closed before '{type}'");
            if (message.GetProperty("t").GetString() == type) return message;
        }
    }

    private static async Task<WebSocket> OpenAsync(TestAgent agent, string session)
    {
        var socket = await ConnectAsync(agent, session);
        await SendAsync(socket, $$"""{"t":"auth","ticket":"{{await TicketAsync(agent, session)}}"}""");
        await ReceiveTypeAsync(socket, "ready");
        return socket;
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(20, Ct);
        Assert.True(condition());
    }

    private static IReadOnlyList<AuditEntry> Audit(TestAgent agent) => agent.Service<AuditLog>().Recent(100);

    [Fact]
    public async Task Start_and_live_are_404_while_the_capability_is_off()
    {
        var (agent, _) = await StartAsync(allowed: false);
        await using var _ = agent;
        var session = agent.SignInDirect();

        using var start = await agent.SendAsync(TestAgent.Remote(HttpMethod.Post, "/api/input/start", session: session, content: Body("{}")));
        using var live = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/input/live", session: session));

        Assert.Equal(HttpStatusCode.NotFound, start.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, live.StatusCode);
    }

    [Fact]
    public async Task Start_needs_face_id()
    {
        var (agent, _) = await StartAsync();
        await using var _ = agent;

        using var start = await agent.SendAsync(TestAgent.Remote(HttpMethod.Post, "/api/input/start", session: agent.SignInDirect(), content: Body("{}")));

        Assert.Equal(HttpStatusCode.Forbidden, start.StatusCode);
    }

    [Fact]
    public async Task Live_is_not_a_plain_request()
    {
        var (agent, _) = await StartAsync();
        await using var _ = agent;

        using var live = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/input/live", session: agent.SignInDirect()));

        Assert.Equal(HttpStatusCode.BadRequest, live.StatusCode);
    }

    [Fact]
    public async Task The_upgrade_needs_the_exact_origin_and_a_session()
    {
        var (agent, _) = await StartAsync();
        await using var _ = agent;

        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync(agent, agent.SignInDirect(), origin: "https://evil.example"));
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync(agent, agent.SignInDirect(), origin: null));
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync(agent, "not-a-session"));
    }

    [Fact]
    public async Task Input_reaches_the_injector_and_only_start_and_stop_are_audited()
    {
        var (agent, injector) = await StartAsync();
        await using var _ = agent;
        var session = agent.SignInDirect();
        using var socket = await OpenAsync(agent, session);

        var state = await ReceiveTypeAsync(socket, "state");
        Assert.False(state.GetProperty("locked").GetBoolean());
        await SendAsync(socket, """{"t":"move","dx":5,"dy":-3}""");
        await SendAsync(socket, """{"t":"text","s":"hunter2"}""");
        await WaitForAsync(() => injector.Sent.Count >= 15);
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, Ct);

        Assert.Equal(new PointerMove(5, -3), injector.Sent.First());
        await WaitForAsync(() => Audit(agent).Any(e => e.Action == "input.stop"));
        var entries = Audit(agent).Where(e => e.Action.StartsWith("input.", StringComparison.Ordinal)).ToList();
        Assert.Equal(["input.stop", "input.start"], entries.Select(e => e.Action));
        Assert.StartsWith("phone;", entries[0].Target);
        Assert.DoesNotContain(Audit(agent), e => $"{e.Target}{e.Result}".Contains("hunter2", StringComparison.Ordinal));
        Assert.False(agent.Service<InputSessions>().IsActive);
    }

    [Fact]
    public async Task A_bad_ticket_closes_the_socket()
    {
        var (agent, injector) = await StartAsync();
        await using var _ = agent;
        using var socket = await ConnectAsync(agent, agent.SignInDirect());

        await SendAsync(socket, """{"t":"auth","ticket":"made-up"}""");

        Assert.Null(await ReceiveAsync(socket));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, socket.CloseStatus);
        Assert.Contains(Audit(agent), e => e.Action == "input.start" && e.Result.StartsWith("fail", StringComparison.Ordinal));
        Assert.Empty(injector.Sent);
    }

    [Fact]
    public async Task A_ticket_works_once_and_only_for_its_session()
    {
        var (agent, _) = await StartAsync();
        await using var _ = agent;
        var mine = agent.SignInDirect();
        var other = agent.SignInDirect();
        var ticket = await TicketAsync(agent, mine);

        using (var foreign = await ConnectAsync(agent, other))
        {
            await SendAsync(foreign, $$"""{"t":"auth","ticket":"{{ticket}}"}""");
            Assert.Null(await ReceiveAsync(foreign));
        }
        using var reused = await ConnectAsync(agent, mine);
        await SendAsync(reused, $$"""{"t":"auth","ticket":"{{ticket}}"}""");
        Assert.Null(await ReceiveAsync(reused)); // consumed by the failed attempt above
    }

    [Fact]
    public async Task Silence_instead_of_a_ticket_closes_the_socket()
    {
        var (agent, _) = await StartAsync();
        await using var _ = agent;
        using var socket = await ConnectAsync(agent, agent.SignInDirect());

        Assert.Null(await ReceiveAsync(socket));
    }

    [Fact]
    public async Task Pausing_remote_access_ends_control_and_releases_held_buttons()
    {
        var (agent, injector) = await StartAsync();
        await using var _ = agent;
        using var socket = await OpenAsync(agent, agent.SignInDirect());
        await SendAsync(socket, """{"t":"button","b":"left","a":"down"}""");
        await WaitForAsync(() => injector.Sent.Contains(new PointerButton(MouseButton.Left, true)));

        agent.Service<RemoteAccessState>().SetPaused(true);

        var bye = await ReceiveTypeAsync(socket, "bye");
        Assert.Equal("paused", bye.GetProperty("reason").GetString());
        await WaitForAsync(() => injector.Sent.Contains(new PointerButton(MouseButton.Left, false)));
        await WaitForAsync(() => !agent.Service<InputSessions>().IsActive);
    }

    [Theory]
    [InlineData("turned-off")]
    [InlineData("session-ended")]
    [InlineData("stopped-on-laptop")]
    public async Task Control_ends_when_the_laptop_says_so(string reason)
    {
        var (agent, _) = await StartAsync();
        await using var _ = agent;
        var session = agent.SignInDirect();
        using var socket = await OpenAsync(agent, session);

        switch (reason)
        {
            case "turned-off": agent.Service<AllowlistStore>().SetCapability(Capability.RemoteInput, false); break;
            case "session-ended": agent.Service<SessionStore>().RevokeAll(); break;
            default: agent.Service<InputSessions>().StopAll(reason); break;
        }

        Assert.Equal(reason, (await ReceiveTypeAsync(socket, "bye")).GetProperty("reason").GetString());
        await WaitForAsync(() => Audit(agent).Any(e => e.Action == "input.stop" && e.Target!.StartsWith(reason, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_new_start_replaces_the_old_controller()
    {
        var (agent, _) = await StartAsync();
        await using var _ = agent;
        var session = agent.SignInDirect();
        using var first = await OpenAsync(agent, session);
        using var second = await OpenAsync(agent, session);

        Assert.Equal("replaced", (await ReceiveTypeAsync(first, "bye")).GetProperty("reason").GetString());
        Assert.True(agent.Service<InputSessions>().IsActive);
    }

    [Fact]
    public async Task Idle_control_ends_on_its_own()
    {
        var idle = InputConnection.IdleTimeout;
        InputConnection.IdleTimeout = TimeSpan.FromMilliseconds(300);
        try
        {
            var (agent, _) = await StartAsync();
            await using var _ = agent;
            using var socket = await OpenAsync(agent, agent.SignInDirect());

            Assert.Equal("idle", (await ReceiveTypeAsync(socket, "bye")).GetProperty("reason").GetString());
        }
        finally
        {
            InputConnection.IdleTimeout = idle;
        }
    }

    [Fact]
    public async Task While_locked_input_is_dropped_and_the_phone_is_told()
    {
        var (agent, injector) = await StartAsync(locked: true);
        await using var _ = agent;
        using var socket = await OpenAsync(agent, agent.SignInDirect());

        Assert.True((await ReceiveTypeAsync(socket, "state")).GetProperty("locked").GetBoolean());
        await SendAsync(socket, """{"t":"text","s":"password"}""");
        await Task.Delay(200, Ct);

        Assert.Empty(injector.Sent);
    }

    [Fact]
    public async Task An_elevated_window_in_front_is_reported()
    {
        var (agent, injector) = await StartAsync();
        await using var _ = agent;
        using var socket = await OpenAsync(agent, agent.SignInDirect());
        Assert.False((await ReceiveTypeAsync(socket, "state")).GetProperty("elevated").GetBoolean());

        injector.Elevated = true;

        Assert.True((await ReceiveTypeAsync(socket, "state")).GetProperty("elevated").GetBoolean());
    }

    [Fact]
    public async Task The_window_in_front_is_reported_when_it_changes()
    {
        var (agent, injector) = await StartAsync();
        await using var _ = agent;
        using var socket = await OpenAsync(agent, agent.SignInDirect());
        Assert.Equal("Notepad", (await ReceiveTypeAsync(socket, "state")).GetProperty("window").GetString());

        injector.Title = "Claude — " + new string('x', 300);

        var title = (await ReceiveTypeAsync(socket, "state")).GetProperty("window").GetString()!;
        Assert.StartsWith("Claude — ", title, StringComparison.Ordinal);
        Assert.Equal(120, title.Length);
        Assert.DoesNotContain(Audit(agent), e => $"{e.Target}".Contains("Claude", StringComparison.Ordinal));
    }

    [Fact]
    public async Task While_locked_no_window_is_reported()
    {
        var (agent, _) = await StartAsync(locked: true);
        await using var _ = agent;
        using var socket = await OpenAsync(agent, agent.SignInDirect());

        Assert.Equal(System.Text.Json.JsonValueKind.Null, (await ReceiveTypeAsync(socket, "state")).GetProperty("window").ValueKind);
    }

    [Fact]
    public async Task Input_renews_the_session()
    {
        var time = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var injector = new FakeInjector();
        var agent = await TestAgent.StartAsync(time: time, configureServices: s => s.AddSingleton<IInputInjector>(injector));
        await using var _ = agent;
        agent.Service<AllowlistStore>().SetCapability(Capability.RemoteInput, true);
        var session = agent.SignInDirect();
        using var socket = await OpenAsync(agent, session);

        var signedIn = time.GetUtcNow();
        time.Advance(TimeSpan.FromMinutes(4));
        await SendAsync(socket, """{"t":"move","dx":1}""");
        await WaitForAsync(() => agent.Service<SessionStore>().Validate(session)?.LastActivity > signedIn);
        time.Advance(TimeSpan.FromMinutes(7)); // 11 min after sign-in, 7 after the last input

        Assert.NotNull(agent.Service<SessionStore>().Validate(session));
    }
}
