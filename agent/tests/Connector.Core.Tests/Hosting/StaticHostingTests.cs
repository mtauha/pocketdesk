using System.Net;

namespace Connector.Core.Tests.Hosting;

public class StaticHostingTests
{
    private static void Seed(string webRoot)
    {
        Directory.CreateDirectory(Path.Combine(webRoot, "assets"));
        File.WriteAllText(Path.Combine(webRoot, "index.html"), "<!doctype html><title>Connector</title>");
        File.WriteAllText(Path.Combine(webRoot, "assets", "app-abc123.js"), "console.log(1)");
    }

    private static Task<TestAgent> Start() => TestAgent.StartAsync(seedWebRoot: Seed);

    [Fact]
    public async Task Root_serves_app_shell_without_caching()
    {
        await using var agent = await Start();

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/", login: null, origin: null));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<title>Connector</title>", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Client_routes_fall_back_to_app_shell()
    {
        await using var agent = await Start();

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/apps/workfolio", login: null, origin: null));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<title>Connector</title>", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Unknown_api_paths_are_404_not_app_shell()
    {
        await using var agent = await Start();

        using var signedOut = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/does-not-exist", origin: null));
        using var signedIn = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/does-not-exist", origin: null, session: agent.SignInDirect()));

        // Signed out: 401 before routing, so the API's shape isn't revealed. Signed in: a real 404, never the app shell.
        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, signedIn.StatusCode);
        Assert.DoesNotContain("<title>", await signedIn.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Hashed_assets_are_immutable()
    {
        await using var agent = await Start();

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/assets/app-abc123.js", login: null, origin: null));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("immutable", response.Headers.CacheControl?.ToString());
    }
}
