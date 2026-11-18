using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Connector.Core.Allowlist;
using Connector.Core.Auth;
using Connector.Core.Hosting;
using Connector.Core.Locking;
using Connector.Core.Phone;
using Connector.Core.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace Connector.Core.Tests.Phone;

public class PhoneSyncTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    static PhoneSyncTests() => PhoneSync.CheckInterval = TimeSpan.FromMilliseconds(50);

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
        return client.ConnectAsync(new Uri("ws://localhost/api/sync"), Ct);
    }

    /// <summary>Next state message, or null once the laptop closes (CloseStatusDescription then holds the reason).</summary>
    private static async Task<JsonElement?> NextAsync(WebSocket socket)
    {
        var buffer = new byte[64 * 1024];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var result = await socket.ReceiveAsync(buffer, timeout.Token);
        if (result.MessageType == WebSocketMessageType.Close) return null;
        return JsonDocument.Parse(buffer.AsMemory(0, result.Count)).RootElement.Clone();
    }

    private static string Mode(JsonElement state) => state.GetProperty("folders")[0].GetProperty("mode").GetString()!;

    [Fact]
    public async Task Connecting_sends_the_whole_picture()
    {
        await using var agent = await TestAgent.StartAsync();
        using var dir = new TempDir();
        agent.Service<AllowlistStore>().AddFolder(dir.Path);
        agent.Service<AllowlistStore>().SetCapability(Capability.Lock, true);
        using var socket = await ConnectAsync(agent, agent.SignInDirect());

        var state = (await NextAsync(socket))!.Value;

        Assert.Equal("state", state.GetProperty("t").GetString());
        Assert.Equal(JsonValueKind.Array, state.GetProperty("apps").ValueKind);
        Assert.Equal("read", Mode(state));
        Assert.True(state.GetProperty("system").GetProperty("capabilities").GetProperty("lock").GetBoolean());
    }

    [Fact]
    public async Task Every_change_is_pushed_in_order_and_the_last_one_wins()
    {
        await using var agent = await TestAgent.StartAsync();
        using var dir = new TempDir();
        var store = agent.Service<AllowlistStore>();
        var folder = store.AddFolder(dir.Path);
        using var socket = await ConnectAsync(agent, agent.SignInDirect());
        await NextAsync(socket);

        store.SetFolderMode(folder.Id, FolderMode.ReadWrite); // t
        store.SetFolderMode(folder.Id, FolderMode.Read);      // t + 1

        long seq = 0;
        string mode;
        do
        {
            var state = (await NextAsync(socket))!.Value;
            Assert.True(state.GetProperty("seq").GetInt64() > seq);
            seq = state.GetProperty("seq").GetInt64();
            mode = Mode(state);
        } while (mode != "read");
        Assert.Equal("read", mode);
    }

    [Fact]
    public async Task Schedule_changes_are_pushed_only_while_schedules_are_allowed()
    {
        await using var agent = await TestAgent.StartAsync();
        var store = agent.Service<Connector.Core.Schedules.ScheduleStore>();
        using var socket = await ConnectAsync(agent, agent.SignInDirect());
        Assert.Equal(0, (await NextAsync(socket))!.Value.GetProperty("schedules").GetArrayLength());

        agent.Service<AllowlistStore>().SetCapability(Capability.Schedules, true);
        await NextAsync(socket);
        store.Add("Lock", new("delay", Seconds: 60), new("system", Name: "lock"), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(1));

        var state = (await NextAsync(socket))!.Value;
        Assert.Equal("Lock", state.GetProperty("schedules")[0].GetProperty("label").GetString());
    }

    [Fact]
    public async Task Locking_pushes_the_system_state()
    {
        await using var agent = await TestAgent.StartAsync();
        using var socket = await ConnectAsync(agent, agent.SignInDirect());
        await NextAsync(socket);

        agent.Service<LockMonitor>().OnSessionLocked();

        var state = (await NextAsync(socket))!.Value;
        Assert.True(state.GetProperty("system").GetProperty("locked").GetBoolean());
        Assert.False(state.TryGetProperty("folders", out _));
    }

    [Theory]
    [InlineData("session-ended")]
    [InlineData("paused")]
    public async Task The_socket_closes_with_the_reason(string reason)
    {
        await using var agent = await TestAgent.StartAsync();
        using var socket = await ConnectAsync(agent, agent.SignInDirect());
        await NextAsync(socket);

        if (reason == "paused") agent.Service<RemoteAccessState>().SetPaused(true);
        else agent.Service<SessionStore>().RevokeAll();

        Assert.Null(await NextAsync(socket));
        Assert.Equal(reason, socket.CloseStatusDescription);
    }

    [Fact]
    public async Task Syncing_never_keeps_the_session_alive()
    {
        await using var agent = await TestAgent.StartAsync();
        var session = agent.SignInDirect();
        var before = agent.Service<SessionStore>().Validate(session)!.LastActivity;
        using var socket = await ConnectAsync(agent, session);
        await NextAsync(socket);

        agent.Service<AllowlistStore>().SetCapability(Capability.Sleep, true);
        await NextAsync(socket);

        Assert.Equal(before, agent.Service<SessionStore>().Validate(session)!.LastActivity);
    }

    [Fact]
    public async Task The_upgrade_needs_the_origin_and_a_session()
    {
        await using var agent = await TestAgent.StartAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync(agent, agent.SignInDirect(), origin: null));
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync(agent, "not-a-session"));
        using var plain = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/sync", origin: null, session: agent.SignInDirect()));
        Assert.Equal(HttpStatusCode.BadRequest, plain.StatusCode);
    }
}
