using Connector.Core.Hosting;

namespace Connector.Agent;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        using var singleInstance = new Mutex(initiallyOwned: true, @"Local\Connector.Agent", out var isFirst);
        if (!isFirst)
        {
            MessageBox.Show("Connector is already running. Look for its icon in the system tray.",
                "Connector", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 1;
        }

        ApplicationConfiguration.Initialize();

        var options = new AgentOptions();
        var app = AgentHost.Build(options);
        app.StartAsync().GetAwaiter().GetResult();

        using (var tray = new TrayContext(app))
        {
            Application.Run(tray);
        }

        app.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        return 0;
    }
}
