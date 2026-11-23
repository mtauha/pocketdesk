using System.Net;
using System.Text;
using Connector.Core.Audit;
using Connector.Core.Hosting;

namespace Connector.Core.Tests;

/// <summary>SPEC › Success criteria 4, 6, 7 and 9 — the parts that can be checked without the phone.</summary>
public class AcceptanceTests
{
    private static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    /// <summary>Criterion 4: with nothing allowed, every per-item endpoint is a 404 — not visible and not callable.</summary>
    [Theory]
    [InlineData("GET", "/api/apps/workfolio")]
    [InlineData("POST", "/api/apps/workfolio/launch")]
    [InlineData("POST", "/api/apps/workfolio/unlock")]
    [InlineData("GET", "/api/apps/workfolio/windows/1/snapshot")]
    [InlineData("POST", "/api/apps/workfolio/windows/1/controls/1/invoke")]
    [InlineData("POST", "/api/apps/workfolio/windows/1/focus")]
    [InlineData("GET", "/api/files?root=docs&path=")]
    [InlineData("GET", "/api/files/content?root=docs&path=a.txt")]
    [InlineData("POST", "/api/files/upload/start")]
    [InlineData("POST", "/api/files/delete")]
    [InlineData("POST", "/api/system/lock")]
    [InlineData("POST", "/api/system/sleep")]
    [InlineData("POST", "/api/system/shutdown")]
    [InlineData("POST", "/api/system/restart")]
    [InlineData("PUT", "/api/system/keep-awake")]
    [InlineData("POST", "/api/clipboard/read")]
    [InlineData("PUT", "/api/clipboard")]
    [InlineData("POST", "/api/input/start")]
    [InlineData("GET", "/api/input/live")]
    [InlineData("GET", "/api/schedules")]
    [InlineData("POST", "/api/schedules")]
    [InlineData("POST", "/api/schedules/x/delete")]
    public async Task Nothing_that_isnt_allowed_is_reachable(string method, string path)
    {
        await using var agent = await TestAgent.StartAsync();

        using var response = await agent.SendAsync(TestAgent.Remote(new HttpMethod(method), path, session: agent.SignInDirect(),
            origin: method == "GET" ? null : TestAgent.Origin,
            content: method == "GET" ? null : Body("""{"root":"docs","path":"a.txt","name":"a.txt","size":1,"on":true,"text":"x","expect":{"type":"Button","name":"x","ancestorPath":""}}""")));

        // Step-up endpoints can't even be approved for something that doesn't exist; for those 403 (no approval) is
        // also "not callable", but capabilities and roots are checked first wherever the order allows.
        Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, $"{method} {path} → {(int)response.StatusCode}");
        if (!path.Contains("/unlock") && !path.Contains("/upload/start") && !path.Contains("/files/delete"))
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task Lists_mention_nothing_until_allowed()
    {
        await using var agent = await TestAgent.StartAsync();
        var session = agent.SignInDirect();

        foreach (var path in new[] { "/api/apps", "/api/folders" })
        {
            using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, path, origin: null, session: session));
            Assert.Equal("[]", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
        using var system = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/system", origin: null, session: session));
        Assert.Contains("\"capabilities\":{}", await system.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>Criteria 6 + 9: an idle session ends at 10 min and the end is audited once.</summary>
    [Fact]
    public async Task An_idle_session_end_is_audited_once()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 11, 17, 9, 0, 0, TimeSpan.Zero));
        await using var agent = await TestAgent.StartAsync(time: time);
        var session = agent.SignInDirect();

        time.Advance(TimeSpan.FromMinutes(10));
        using var first = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/apps", origin: null, session: session));
        using var second = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/apps", origin: null, session: session));

        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
        var end = Assert.Single(agent.Service<AuditLog>().Recent(20), e => e.Action == "auth.session-end");
        Assert.Equal("idle 10 min; ended 2026-11-17 09:10:00Z", end.Target);
    }

    [Fact]
    public async Task Session_ends_are_audited_even_if_the_phone_only_checks_its_session()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 11, 17, 9, 0, 0, TimeSpan.Zero));
        await using var agent = await TestAgent.StartAsync(time: time);
        var session = agent.SignInDirect();
        var sweeper = agent.Service<Connector.Core.Auth.SessionExpirySweeper>();

        time.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal(0, sweeper.Sweep());
        time.Advance(TimeSpan.FromMinutes(1));
        using var check = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/auth/session", origin: null, session: session));
        // The agent's own sweep loop runs on a thread-pool task (and a real 30 s timer), so it may claim the lapsed
        // session before this call does. Either way the session ends once and is audited once.
        sweeper.Sweep();
        Assert.Equal(0, sweeper.Sweep());

        Assert.Contains("\"signedIn\":false", await check.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Single(agent.Service<AuditLog>().Recent(20), e => e.Action == "auth.session-end" && e.Target == "idle 10 min; ended 2026-11-17 09:10:00Z");
    }

    [Fact]
    public async Task The_12_hour_cap_is_named_as_the_reason()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 11, 17, 9, 0, 0, TimeSpan.Zero));
        await using var agent = await TestAgent.StartAsync(time: time);
        var session = agent.SignInDirect();
        for (var i = 0; i < 80; i++)
        {
            time.Advance(TimeSpan.FromMinutes(9));
            using var keepAlive = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/apps", origin: null, session: session, intent: true));
        }

        Assert.Contains(agent.Service<AuditLog>().Recent(20), e => e.Action == "auth.session-end" && e.Target!.StartsWith("12 h limit", StringComparison.Ordinal));
    }

    /// <summary>Criterion 7: every API request is timed by route template — without ids, paths or query strings.</summary>
    [Fact]
    public async Task Requests_are_timed_by_route_template_only()
    {
        await using var agent = await TestAgent.StartAsync();
        var session = agent.SignInDirect();

        using var _ = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/apps/secret-app-id/windows/123/snapshot", origin: null, session: session));
        using var __ = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/files?root=r&path=Resumes/private.pdf", origin: null, session: session));

        var log = await File.ReadAllLinesAsync(agent.Service<RequestLog>().FilePath, TestContext.Current.CancellationToken);
        Assert.Equal("timestamp,method,route,status,ms", log[0]);
        Assert.Contains(log, l => l.Contains(",GET,/api/apps/{appId}/windows/{windowId}/snapshot,404,", StringComparison.Ordinal));
        Assert.DoesNotContain(log, l => l.Contains("secret-app-id", StringComparison.Ordinal) || l.Contains("private.pdf", StringComparison.Ordinal));
    }
}
