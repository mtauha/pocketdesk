using System.Net;
using System.Text;
using Connector.Core.Audit;
using Connector.Core.Hosting;
using Connector.Core.Security;

namespace Connector.Core.Tests.Security;

/// <summary>SPEC › Testing Strategy › Security tests, for the M3 request guard.</summary>
public class RemoteGuardTests
{
    private static HttpContent Json(string body = "{}") => new StringContent(body, Encoding.UTF8, "application/json");

    // ---- 1. Host --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("127.0.0.1:47821")]
    [InlineData("localhost")]
    [InlineData("evil.example.com")]
    [InlineData("laptop.tailnet-example.ts.net.evil.com")]
    [InlineData("laptop.tailnet-example.ts.net:8443")]
    public async Task Wrong_host_is_forbidden_for_api_and_app(string host)
    {
        await using var agent = await TestAgent.StartAsync();

        using var api = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/status", host: host, origin: null));
        using var page = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/", host: host, login: null, origin: null));

        Assert.Equal(HttpStatusCode.Forbidden, api.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
    }

    [Theory]
    [InlineData("laptop.tailnet-example.ts.net")]
    [InlineData("LAPTOP.tailnet-example.TS.NET")]
    [InlineData("laptop.tailnet-example.ts.net:443")]
    public async Task Correct_host_is_accepted(string host)
    {
        await using var agent = await TestAgent.StartAsync();

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/status", host: host, origin: null, session: agent.SignInDirect()));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ---- 2. Trust configured ------------------------------------------------------------------------------

    [Fact]
    public async Task Api_fails_closed_until_trust_is_configured()
    {
        await using var agent = await TestAgent.StartAsync(trusted: false);

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/status", origin: null));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("setup-required", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    // ---- 3. Owner identity --------------------------------------------------------------------------------

    [Fact]
    public async Task Missing_identity_is_unauthorized()
    {
        await using var agent = await TestAgent.StartAsync();

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/status", login: null, origin: null));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Foreign_identity_is_unauthorized()
    {
        await using var agent = await TestAgent.StartAsync();

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/status", login: "someone-else@example.com", origin: null));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Identity_comparison_ignores_case()
    {
        await using var agent = await TestAgent.StartAsync();

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/status", login: "OWNER@example.com", origin: null, session: agent.SignInDirect()));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ---- 4. Origin ----------------------------------------------------------------------------------------

    [Fact]
    public async Task Mutating_request_without_origin_is_forbidden()
    {
        await using var agent = await TestAgent.StartAsync();

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Post, "/api/status", origin: null, content: Json()));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("https://evil.example.com")]
    [InlineData("http://laptop.tailnet-example.ts.net")]
    [InlineData("https://laptop.tailnet-example.ts.net:8443")]
    [InlineData("null")]
    public async Task Mutating_request_from_other_origin_is_forbidden(string origin)
    {
        await using var agent = await TestAgent.StartAsync();

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Post, "/api/status", origin: origin, content: Json()));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Get_with_foreign_origin_is_forbidden_too()
    {
        await using var agent = await TestAgent.StartAsync();

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/status", origin: "https://evil.example.com"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Mutating_request_with_correct_origin_reaches_routing()
    {
        await using var agent = await TestAgent.StartAsync();

        // No POST /api/status endpoint exists, so passing the guard ends in routing's 405/404, not 401/403.
        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Post, "/api/status", content: Json(), session: agent.SignInDirect()));

        Assert.True(response.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound, $"got {(int)response.StatusCode}");
    }

    // ---- 5. Pause -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Paused_agent_rejects_api_but_still_reports_status()
    {
        await using var agent = await TestAgent.StartAsync();
        agent.Service<RemoteAccessState>().SetPaused(true);

        var session = agent.SignInDirect();
        using var other = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/anything", origin: null, session: session));
        using var status = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/status", origin: null, session: session));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, other.StatusCode);
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
    }

    // ---- Development loopback -----------------------------------------------------------------------------

    [Fact]
    public async Task Loopback_bypass_is_off_by_default()
    {
        await using var agent = await TestAgent.StartAsync();

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/status", host: "127.0.0.1:47821", login: null, origin: null));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Loopback_bypass_when_enabled_skips_identity_checks_but_not_pause()
    {
        await using var agent = await TestAgent.StartAsync(trusted: false, devLoopback: true);

        using var ok = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/status", host: "127.0.0.1:47821", login: null, origin: null));
        agent.Service<RemoteAccessState>().SetPaused(true);
        using var paused = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/x", host: "localhost:5173", login: null, origin: null));

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, paused.StatusCode);
    }

    [Fact]
    public async Task Loopback_bypass_does_not_relax_requests_to_the_public_host()
    {
        await using var agent = await TestAgent.StartAsync(devLoopback: true);

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/status", login: "intruder@example.com", origin: null));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Dev_preview_session_is_only_reported_on_loopback_with_the_flag()
    {
        await using var dev = await TestAgent.StartAsync(devLoopback: true);
        await using var normal = await TestAgent.StartAsync();

        using var devLoop = await dev.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/auth/session", host: "127.0.0.1:47821", login: null, origin: null));
        using var devPublic = await dev.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/auth/session", origin: null));
        using var normalPublic = await normal.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/auth/session", origin: null));

        Assert.Contains("\"signedIn\":true", await devLoop.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Contains("\"signedIn\":false", await devPublic.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Contains("\"signedIn\":false", await normalPublic.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    // ---- Audit --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Rejections_are_audited_with_reason()
    {
        await using var agent = await TestAgent.StartAsync();

        using var _ = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/status", login: "someone-else@example.com", origin: null));

        var entry = Assert.Single(agent.Service<AuditLog>().Recent(), e => e.Action == "guard.reject");
        Assert.Equal("foreign-identity", entry.Result);
        Assert.Equal("GET /api/status", entry.Target);
        Assert.Equal("someone-else@example.com", entry.TailscaleLogin);
    }

    // ---- Trust settings -----------------------------------------------------------------------------------

    [Fact]
    public async Task Trust_identity_is_normalized_and_persisted()
    {
        await using var agent = await TestAgent.StartAsync(trusted: false);
        var trust = agent.Service<TrustSettings>();

        trust.Save(new TrustIdentity(" Laptop.Tailnet-Example.TS.NET. ", " owner@example.com "));

        var reloaded = new TrustSettings(agent.Service<Connector.Core.Storage.SettingsStore>()).Current;
        Assert.Equal(new TrustIdentity("laptop.tailnet-example.ts.net", "owner@example.com"), reloaded);
        Assert.Equal("https://laptop.tailnet-example.ts.net", reloaded!.Origin);
    }
}
