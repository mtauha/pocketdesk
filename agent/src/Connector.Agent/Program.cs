using Connector.Core.Audit;
using Connector.Core.Hosting;
using Connector.Core.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Connector.Agent;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        using var singleInstance = new Mutex(initiallyOwned: true, @"Local\Connector.Agent", out var isFirst);
        if (!isFirst)
        {
            MessageBox.Show("Connector is already running. Look for its icon in the system tray.",
                "Connector", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 1;
        }

        ApplicationConfiguration.Initialize();

        var options = new AgentOptions
        {
            AllowLoopbackForDevelopment = Environment.GetEnvironmentVariable("CONNECTOR_DEV") == "1",
        };
        var app = AgentHost.Build(options);
        TrustInitializer.EnsureAsync(app.Services.GetRequiredService<TrustSettings>(), app.Services.GetRequiredService<AuditLog>())
            .GetAwaiter().GetResult();
        app.StartAsync().GetAwaiter().GetResult();

        using (var tray = new TrayContext(app))
        {
            if (args.Contains("--settings", StringComparer.OrdinalIgnoreCase)) tray.OpenSettings();
            Application.Run(tray);
        }

        app.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        return 0;
    }
}
