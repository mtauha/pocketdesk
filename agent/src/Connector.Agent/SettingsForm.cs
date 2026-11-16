using Connector.Core.Settings;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Connector.Agent;

/// <summary>
/// The laptop settings window: the shared web app rendered in WebView2 from local files under a private virtual host,
/// talking to the agent only through in-process web messages (SPEC › allowlist: "Admin API only", no HTTP).
/// </summary>
internal sealed class SettingsForm : Form
{
    private const string VirtualHost = "connector.settings";
    private const string Origin = "https://" + VirtualHost;

    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(15, 17, 21) };
    private readonly SettingsBridge _bridge;
    private readonly string _webRoot;
    private readonly string _userDataFolder;

    public SettingsForm(SettingsBridge bridge, string webRoot, string dataDirectory)
    {
        _bridge = bridge;
        _webRoot = webRoot;
        _userDataFolder = Path.Combine(dataDirectory, "webview2");

        Text = "Connector";
        Icon = AppIcon.Window;
        WindowChrome.Apply(this);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1040, 720);
        MinimumSize = new Size(720, 520);
        Controls.Add(_web);
        Load += async (_, _) => await InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        if (!File.Exists(Path.Combine(_webRoot, "index.html")))
        {
            MessageBox.Show(this, "The settings UI isn't built. Run the web build first (npm --prefix web run build).", "Connector",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }

        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: _userDataFolder);
        await _web.EnsureCoreWebView2Async(environment);
        var core = _web.CoreWebView2;

        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
#if !DEBUG
        core.Settings.AreDevToolsEnabled = false;
#endif
        core.SetVirtualHostNameToFolderMapping(VirtualHost, _webRoot, CoreWebView2HostResourceAccessKind.Deny);

        core.NavigationStarting += (_, e) =>
        {
            if (!IsOurs(e.Uri)) e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += OnWebMessage;

        core.Navigate(Origin + "/index.html");
    }

    private async void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // Only our own locally loaded page may talk to the agent.
        if (!IsOurs(e.Source)) return;
        string request;
        try
        {
            request = e.TryGetWebMessageAsString();
        }
        catch (ArgumentException)
        {
            return;
        }
        var response = await _bridge.DispatchAsync(request);
        if (!IsDisposed && _web.CoreWebView2 is { } core) core.PostWebMessageAsString(response);
    }

    private static bool IsOurs(string uri) =>
        uri.Equals(Origin, StringComparison.OrdinalIgnoreCase) || uri.StartsWith(Origin + "/", StringComparison.OrdinalIgnoreCase);

    protected override void Dispose(bool disposing)
    {
        if (disposing) _web.Dispose();
        base.Dispose(disposing);
    }
}
