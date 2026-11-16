using System.Net.Http.Json;
using Connector.Core.Hosting;
using Connector.Core.Status;

namespace Connector.Core.Tests.Hosting;

public class StatusEndpointTests
{
    private static async Task<StatusDto?> GetStatus(TestAgent agent)
    {
        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/status", origin: null, session: agent.SignInDirect()));
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<StatusDto>(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Status_reports_lock_state(bool locked)
    {
        await using var agent = await TestAgent.StartAsync(locked: locked);

        var status = await GetStatus(agent);

        Assert.NotNull(status);
        Assert.Equal(locked, status.Locked);
        Assert.False(status.RemotePaused);
        Assert.Equal(StatusEndpoints.AgentVersion, status.AgentVersion);
    }

    [Fact]
    public async Task Status_reflects_pause()
    {
        await using var agent = await TestAgent.StartAsync();

        agent.Service<RemoteAccessState>().SetPaused(true);

        Assert.True((await GetStatus(agent))!.RemotePaused);
    }

    [Fact]
    public async Task Status_uses_camelCase_json()
    {
        await using var agent = await TestAgent.StartAsync();

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/status", origin: null, session: agent.SignInDirect()));
        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Contains("\"remotePaused\"", json);
        Assert.Contains("\"agentVersion\"", json);
    }
}
