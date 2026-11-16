using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Connector.Core.Allowlist;
using Connector.Core.Phone;

namespace Connector.Core.Tests.Phone;

public class PhoneEndpointTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    private static async Task<T> Get<T>(TestAgent agent, string path)
    {
        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, path, origin: null, session: agent.SignInDirect()));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(Json, TestContext.Current.CancellationToken))!;
    }

    [Theory]
    [InlineData("/api/apps")]
    [InlineData("/api/folders")]
    [InlineData("/api/system")]
    public async Task Phone_views_require_a_session(string path)
    {
        await using var agent = await TestAgent.StartAsync();

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, path, origin: null));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Nothing_is_listed_until_allowed()
    {
        await using var agent = await TestAgent.StartAsync();

        Assert.Empty(await Get<List<PhoneApp>>(agent, "/api/apps"));
        Assert.Empty(await Get<List<PhoneFolder>>(agent, "/api/folders"));
        Assert.Empty((await Get<PhoneSystem>(agent, "/api/system")).Capabilities);
    }

    [Fact]
    public async Task Only_allowed_apps_are_listed_with_their_flags()
    {
        await using var agent = await TestAgent.StartAsync();
        var allowlist = agent.Service<AllowlistStore>();
        allowlist.AddApp(new AppIdentity(AppKind.Packaged, "Claude", @"C:\x\claude.exe", "Claude_test", "Claude_test!App"), sensitive: true);

        var apps = await Get<List<PhoneApp>>(agent, "/api/apps");

        var app = Assert.Single(apps);
        Assert.Equal("Claude", app.Name);
        Assert.True(app.Sensitive);
        Assert.False(app.Running); // no such package is running in the test environment
    }

    [Fact]
    public async Task Unknown_app_id_is_404()
    {
        await using var agent = await TestAgent.StartAsync();

        using var response = await agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/apps/not-allowed", origin: null, session: agent.SignInDirect()));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Folders_show_name_mode_and_availability()
    {
        await using var agent = await TestAgent.StartAsync();
        var folder = Directory.CreateDirectory(Path.Combine(agent.DataDirectory, "Reports")).FullName;
        agent.Service<AllowlistStore>().AddFolder(folder, FolderMode.ReadWrite);

        var listed = Assert.Single(await Get<List<PhoneFolder>>(agent, "/api/folders"));

        Assert.Equal("Reports", listed.Name);
        Assert.Equal(FolderMode.ReadWrite, listed.Mode);
        Assert.True(listed.Available);
    }

    [Fact]
    public async Task System_lists_only_allowed_capabilities()
    {
        await using var agent = await TestAgent.StartAsync(locked: true);
        agent.Service<AllowlistStore>().SetCapability(Capability.Lock, true);
        agent.Service<AllowlistStore>().SetCapability(Capability.ClipboardRead, false);

        var system = await Get<PhoneSystem>(agent, "/api/system");

        Assert.True(system.Locked);
        Assert.Equal(["lock"], system.Capabilities.Keys);
    }
}
