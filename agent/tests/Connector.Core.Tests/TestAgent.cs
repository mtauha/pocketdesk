using Connector.Core.Hosting;
using Connector.Core.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Connector.Core.Tests;

/// <summary>An in-memory agent plus helpers that shape requests the way `tailscale serve` delivers them.</summary>
internal sealed class TestAgent : IAsyncDisposable
{
    public const string PublicHost = "laptop.tailnet-example.ts.net";
    public const string Owner = "owner@example.com";
    public const string Origin = "https://" + PublicHost;

    private readonly TempDir _dir;

    private TestAgent(TempDir dir, WebApplication app)
    {
        _dir = dir;
        App = app;
        Client = app.GetTestClient();
    }

    public WebApplication App { get; }
    public HttpClient Client { get; }
    public string DataDirectory => _dir.Path;

    public T Service<T>() where T : notnull => App.Services.GetRequiredService<T>();

    /// <summary>Creates a session directly in the store (bypassing passkeys) and returns its cookie token.</summary>
    public string SignInDirect() => Service<Connector.Core.Auth.SessionStore>().Create("test-credential").Token;

    public static async Task<TestAgent> StartAsync(
        bool trusted = true, bool devLoopback = false, bool locked = false, Action<string>? seedWebRoot = null,
        Action<Microsoft.AspNetCore.Routing.RouteGroupBuilder>? configureApi = null, TimeProvider? time = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var dir = new TempDir();
        var webRoot = Path.Combine(dir.Path, "wwwroot");
        Directory.CreateDirectory(webRoot);
        seedWebRoot?.Invoke(webRoot);
        var app = AgentHost.Build(
            new AgentOptions { DataDirectory = dir.Path, WebRootPath = webRoot, AllowLoopbackForDevelopment = devLoopback },
            b =>
            {
                b.WebHost.UseTestServer();
                if (time is not null) b.Services.AddSingleton(time);
                b.Services.AddSingleton<Connector.Core.Power.IWakeHardware>(new FakeWakeHardware()); // never set a real wake timer from a test
                configureServices?.Invoke(b.Services);
            },
            lockProbe: () => locked,
            configureApi: configureApi);
        if (trusted) app.Services.GetRequiredService<TrustSettings>().Save(new TrustIdentity(PublicHost, Owner));
        await app.StartAsync(TestContext.Current.CancellationToken);
        return new TestAgent(dir, app);
    }

    /// <summary>A request as forwarded by Serve from the owner's phone. Pass null to omit a header.</summary>
    public static HttpRequestMessage Remote(HttpMethod method, string path,
        string? host = PublicHost, string? login = Owner, string? origin = Origin, HttpContent? content = null,
        string? session = null, bool intent = false)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        if (host is not null) request.Headers.Host = host;
        if (login is not null) request.Headers.Add(RemoteGuardMiddleware.IdentityHeader, login);
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (session is not null) request.Headers.Add("Cookie", $"{Connector.Core.Auth.SessionMiddleware.CookieName}={session}");
        if (intent) request.Headers.Add(Connector.Core.Auth.SessionMiddleware.IntentHeader, "1");
        return request;
    }

    public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request) =>
        Client.SendAsync(request, TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        _dir.Dispose();
    }
}
