using System.Net.Http.Json;
using Connector.Core.Hosting;
using Connector.Core.Status;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Connector.Core.Tests.Hosting;

public class StatusEndpointTests
{
    private static async Task<(WebApplication App, HttpClient Client)> StartAsync(TempDir dir, bool locked)
    {
        var app = AgentHost.Build(
            new AgentOptions { DataDirectory = dir.Path },
            b => b.WebHost.UseTestServer(),
            lockProbe: () => locked);
        await app.StartAsync(TestContext.Current.CancellationToken);
        return (app, app.GetTestClient());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Status_reports_lock_state(bool locked)
    {
        using var dir = new TempDir();
        var (app, client) = await StartAsync(dir, locked);
        await using var _ = app;

        var status = await client.GetFromJsonAsync<StatusDto>("/api/status", TestContext.Current.CancellationToken);

        Assert.NotNull(status);
        Assert.Equal(locked, status.Locked);
        Assert.False(status.RemotePaused);
        Assert.Equal(StatusEndpoints.AgentVersion, status.AgentVersion);
    }

    [Fact]
    public async Task Status_reflects_pause()
    {
        using var dir = new TempDir();
        var (app, client) = await StartAsync(dir, locked: false);
        await using var _ = app;

        app.Services.GetRequiredService<RemoteAccessState>().SetPaused(true);
        var status = await client.GetFromJsonAsync<StatusDto>("/api/status", TestContext.Current.CancellationToken);

        Assert.True(status!.RemotePaused);
    }

    [Fact]
    public async Task Status_uses_camelCase_json()
    {
        using var dir = new TempDir();
        var (app, client) = await StartAsync(dir, locked: false);
        await using var _ = app;

        var json = await client.GetStringAsync("/api/status", TestContext.Current.CancellationToken);

        Assert.Contains("\"remotePaused\"", json);
        Assert.Contains("\"agentVersion\"", json);
    }
}
