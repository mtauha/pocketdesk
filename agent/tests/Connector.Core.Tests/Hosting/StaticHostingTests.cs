using System.Net;
using Connector.Core.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;

namespace Connector.Core.Tests.Hosting;

public class StaticHostingTests
{
    private static async Task<(WebApplication App, HttpClient Client)> StartAsync(TempDir dir)
    {
        var webRoot = Path.Combine(dir.Path, "wwwroot");
        Directory.CreateDirectory(Path.Combine(webRoot, "assets"));
        File.WriteAllText(Path.Combine(webRoot, "index.html"), "<!doctype html><title>Connector</title>");
        File.WriteAllText(Path.Combine(webRoot, "assets", "app-abc123.js"), "console.log(1)");

        var app = AgentHost.Build(
            new AgentOptions { DataDirectory = dir.Path, WebRootPath = webRoot },
            b => b.WebHost.UseTestServer(),
            lockProbe: () => false);
        await app.StartAsync(TestContext.Current.CancellationToken);
        return (app, app.GetTestClient());
    }

    [Fact]
    public async Task Root_serves_app_shell_without_caching()
    {
        using var dir = new TempDir();
        var (app, client) = await StartAsync(dir);
        await using var _ = app;

        var response = await client.GetAsync("/", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<title>Connector</title>", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Client_routes_fall_back_to_app_shell()
    {
        using var dir = new TempDir();
        var (app, client) = await StartAsync(dir);
        await using var _ = app;

        var response = await client.GetAsync("/apps/workfolio", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<title>Connector</title>", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Unknown_api_paths_are_404_not_app_shell()
    {
        using var dir = new TempDir();
        var (app, client) = await StartAsync(dir);
        await using var _ = app;

        var response = await client.GetAsync("/api/does-not-exist", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("<title>", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Hashed_assets_are_immutable()
    {
        using var dir = new TempDir();
        var (app, client) = await StartAsync(dir);
        await using var _ = app;

        var response = await client.GetAsync("/assets/app-abc123.js", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("immutable", response.Headers.CacheControl?.ToString());
    }
}
