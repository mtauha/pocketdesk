using Connector.Core.Audit;
using Connector.Core.Hosting;
using Connector.Core.Security;
using Connector.Core.Storage;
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
        if (!DataIsSafe(options)) return 2;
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

    /// <summary>See <see cref="DataLocation"/>: never run on a redirected data folder; offer a fresh start if the database is damaged.</summary>
    private static bool DataIsSafe(AgentOptions options)
    {
        if (DataLocation.RedirectedTo(options.DataDirectory) is { } actual)
        {
            MessageBox.Show(
                "Connector was started from inside another app, so Windows is redirecting its data to:\n\n" + actual +
                "\n\nYour paired phone and settings wouldn't be found there, and the database could be damaged.\n\n" +
                "Start Connector from the Start menu, File Explorer or a normal terminal instead (not from a terminal or Run button inside another app).",
                "Connector", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        if (DataLocation.DatabaseProblem(options.DatabasePath) is not { } problem) return true;
        var answer = MessageBox.Show(
            "Connector's database is damaged:\n\n" + problem +
            "\n\nStart fresh? The damaged files are kept (renamed to connector.db.damaged-…), never deleted. " +
            "You'll need to pair your phone and choose the allowed apps, folders and capabilities again.\n\n" +
            "Choose No to quit and leave everything as it is.",
            "Connector", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return false;
        DataLocation.SetAside(options.DatabasePath, DateTimeOffset.Now);
        return true;
    }
}
