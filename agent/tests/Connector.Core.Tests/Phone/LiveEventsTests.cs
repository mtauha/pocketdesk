using System.Net;
using Connector.Core.Allowlist;
using Connector.Core.Auth;
using Connector.Core.Hosting;
using Connector.Core.Locking;
using Connector.Core.Phone;

namespace Connector.Core.Tests.Phone;

public class LiveEventsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    static LiveEventsTests() => LiveEvents.Heartbeat = TimeSpan.FromMilliseconds(200);

    private static async Task<(HttpResponseMessage Response, StreamReader Reader)> OpenAsync(TestAgent agent, string session)
    {
        var response = await agent.Client.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/events", origin: null, session: session),
            HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        return (response, new StreamReader(await response.Content.ReadAsStreamAsync(Ct)));
    }

    /// <summary>Reads lines until an event's data line, skipping comments; null when the stream ends.</summary>
    private static async Task<string?> NextEventAsync(StreamReader reader)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (await reader.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line.StartsWith("data: ", StringComparison.Ordinal)) return line["data: ".Length..];
        }
        return null;
    }

    [Fact]
    public async Task Needs_a_session()
    {
        await using var agent = await TestAgent.StartAsync();
        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/events", origin: null));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Settings_changes_reach_the_phone_right_away()
    {
        await using var agent = await TestAgent.StartAsync();
        using var dir = new TempDir();
        var folder = agent.Service<AllowlistStore>().AddFolder(dir.Path);
        var (response, reader) = await OpenAsync(agent, agent.SignInDirect());
        using var _ = response;

        agent.Service<AllowlistStore>().SetFolderMode(folder.Id, FolderMode.ReadWrite);

        Assert.Equal("allowlist", await NextEventAsync(reader));
    }

    [Fact]
    public async Task Locking_the_laptop_is_announced()
    {
        await using var agent = await TestAgent.StartAsync();
        var (response, reader) = await OpenAsync(agent, agent.SignInDirect());
        using var _ = response;

        agent.Service<LockMonitor>().OnSessionLocked();

        Assert.Equal("system", await NextEventAsync(reader));
    }

    [Fact]
    public async Task Listening_never_keeps_the_session_alive()
    {
        await using var agent = await TestAgent.StartAsync();
        var session = agent.SignInDirect();
        var before = agent.Service<SessionStore>().Validate(session)!.LastActivity;
        var (response, reader) = await OpenAsync(agent, session);
        using var _ = response;

        agent.Service<AllowlistStore>().SetCapability(Capability.Lock, true);
        await NextEventAsync(reader);

        Assert.Equal(before, agent.Service<SessionStore>().Validate(session)!.LastActivity);
    }

    [Fact]
    public async Task The_stream_ends_with_the_session()
    {
        await using var agent = await TestAgent.StartAsync();
        var (response, reader) = await OpenAsync(agent, agent.SignInDirect());
        using var _ = response;

        agent.Service<SessionStore>().RevokeAll();

        Assert.Null(await NextEventAsync(reader));
    }

    [Fact]
    public async Task The_stream_ends_when_remote_access_is_paused()
    {
        await using var agent = await TestAgent.StartAsync();
        var (response, reader) = await OpenAsync(agent, agent.SignInDirect());
        using var _ = response;

        agent.Service<RemoteAccessState>().SetPaused(true);

        Assert.Null(await NextEventAsync(reader));
    }
}
