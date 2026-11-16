using System.Net;
using System.Text;
using Connector.Core.Allowlist;
using Connector.Core.Windows;

namespace Connector.Core.Tests.Windows;

public class WindowEndpointTests
{
    private static readonly AppIdentity Claude = new(AppKind.Packaged, "Claude", @"C:\x\claude.exe", "Claude_test", "Claude_test!App");

    private static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    private const string Expect = """{"expect":{"type":"Button","name":"Send","ancestorPath":""}}""";

    [Fact]
    public async Task Window_not_owned_by_the_allowed_app_is_404()
    {
        await using var agent = await TestAgent.StartAsync();
        var app = agent.Service<AllowlistStore>().AddApp(Claude);
        var session = agent.SignInDirect();

        // Any handle — including the desktop or another app's window — is refused unless that app owns it.
        using var snapshot = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, $"/api/apps/{app.Id}/windows/65552/snapshot", origin: null, session: session));
        using var act = await agent.SendAsync(TestAgent.Remote(HttpMethod.Post, $"/api/apps/{app.Id}/windows/65552/controls/1/invoke", session: session, content: Body(Expect)));

        Assert.Equal(HttpStatusCode.NotFound, snapshot.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, act.StatusCode);
    }

    [Theory]
    [InlineData("not-a-number")]
    [InlineData("-5")]
    [InlineData("1e9")]
    public async Task Malformed_window_ids_are_404(string windowId)
    {
        await using var agent = await TestAgent.StartAsync();
        var app = agent.Service<AllowlistStore>().AddApp(Claude);

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, $"/api/apps/{app.Id}/windows/{windowId}/snapshot", origin: null, session: agent.SignInDirect()));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_action_name_is_404()
    {
        await using var agent = await TestAgent.StartAsync();
        var app = agent.Service<AllowlistStore>().AddApp(Claude);

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Post, $"/api/apps/{app.Id}/windows/1/controls/1/format-disk",
            session: agent.SignInDirect(), content: Body(Expect)));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Non_allowed_app_is_404()
    {
        await using var agent = await TestAgent.StartAsync();

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Post, "/api/apps/not-allowed/launch", session: agent.SignInDirect(), content: Body("{}")));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Sensitive_app_needs_face_id_before_launch()
    {
        await using var agent = await TestAgent.StartAsync();
        var app = agent.Service<AllowlistStore>().AddApp(Claude, sensitive: true);

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Post, $"/api/apps/{app.Id}/launch", session: agent.SignInDirect(), content: Body("{}")));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("face-id-required", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Unlock_itself_requires_a_step_up()
    {
        await using var agent = await TestAgent.StartAsync();
        var app = agent.Service<AllowlistStore>().AddApp(Claude, sensitive: true);

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Post, $"/api/apps/{app.Id}/unlock", session: agent.SignInDirect(), content: Body("{}")));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("step-up-required", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Elevation_is_per_session_and_per_app()
    {
        var elevations = new AppElevations();
        elevations.Grant("s1", "claude");

        Assert.True(elevations.IsGranted("s1", "claude"));
        Assert.False(elevations.IsGranted("s2", "claude"));
        Assert.False(elevations.IsGranted("s1", "terminal"));
        Assert.False(elevations.IsGranted(null, "claude"));
    }
}
