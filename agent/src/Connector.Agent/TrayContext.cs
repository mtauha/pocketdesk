using Connector.Core.Audit;
using Connector.Core.Hosting;
using Connector.Core.Locking;
using Connector.Core.Power;
using Connector.Core.Setup;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Connector.Agent;

/// <summary>Tray icon and menu: status line, Pause remote access, Open data folder, Quit.</summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly SessionWatcher _sessionWatcher;
    private readonly RemoteAccessState _remote;
    private readonly DisplayKeepAwake _keepAwake;
    private readonly AuditLog _audit;
    private readonly LockMonitor _locks;
    private readonly AgentOptions _options;
    private readonly AutoStart _autoStart;
    private readonly ToolStripMenuItem _autoStartItem;

    public TrayContext(WebApplication app)
    {
        var services = app.Services;
        _remote = services.GetRequiredService<RemoteAccessState>();
        _keepAwake = services.GetRequiredService<DisplayKeepAwake>();
        _audit = services.GetRequiredService<AuditLog>();
        _locks = services.GetRequiredService<LockMonitor>();
        var options = services.GetRequiredService<AgentOptions>();

        _options = options;
        _autoStart = new AutoStart(Environment.ProcessPath ?? Application.ExecutablePath);

        _statusItem = new ToolStripMenuItem { Enabled = false };
        _pauseItem = new ToolStripMenuItem("Pause remote access", null, (_, _) => _remote.SetPaused(!_remote.IsPaused));
        _autoStartItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleAutoStart()) { Checked = _autoStart.IsEnabled };
        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_pauseItem);
        menu.Items.Add("Setup checks…", null, async (_, _) => await ShowSetupChecksAsync());
        menu.Items.Add(_autoStartItem);
        menu.Items.Add("Open data folder", null, (_, _) => OpenFolder(options.DataDirectory));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit Connector", null, (_, _) => ExitThread());

        _icon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true,
        };

        _sessionWatcher = new SessionWatcher(_locks);
        _remote.PausedChanged += OnPausedChanged;
        _locks.Changed += _ => UpdateStatus();

        _audit.Write("agent.start", null, "ok");
        _audit.Prune();
        ApplyKeepAwake();
        UpdateStatus();
        _ = NotifyIfSetupIncompleteAsync();
    }

    private async Task<IReadOnlyList<CheckResult>> RunSetupChecksAsync() =>
        SetupEvaluator.Evaluate(await SetupProbe.CaptureAsync(_options.Port).ConfigureAwait(true));

    private async Task ShowSetupChecksAsync()
    {
        var results = await RunSetupChecksAsync();
        using var form = new SetupChecksForm(results);
        form.ShowDialog();
    }

    private async Task NotifyIfSetupIncompleteAsync()
    {
        var results = await RunSetupChecksAsync();
        var failing = results.Count(r => r.Status == CheckStatus.Fail);
        if (failing == 0) return;
        _icon.BalloonTipTitle = "Connector setup isn't complete";
        _icon.BalloonTipText = $"{failing} thing(s) stop your phone from connecting. Click to see what to fix.";
        _icon.BalloonTipClicked += async (_, _) => await ShowSetupChecksAsync();
        _icon.ShowBalloonTip(10_000);
    }

    private void ToggleAutoStart()
    {
        if (_autoStart.IsEnabled) _autoStart.Disable(); else _autoStart.Enable();
        _autoStartItem.Checked = _autoStart.IsEnabled;
        _audit.Write(_autoStartItem.Checked ? "autostart.enable" : "autostart.disable", null, "ok");
    }

    private void OnPausedChanged(bool paused)
    {
        _audit.Write(paused ? "remote.pause" : "remote.resume", null, "ok");
        ApplyKeepAwake();
        UpdateStatus();
    }

    /// <summary>Display must stay on while remote access is enabled (Slice 0 S5: display-off = Modern Standby).</summary>
    private void ApplyKeepAwake()
    {
        try
        {
            if (_remote.IsPaused) _keepAwake.Disable(); else _keepAwake.Enable();
        }
        catch (InvalidOperationException ex)
        {
            _audit.Write("power.keep-awake", null, "error: " + ex.Message);
        }
    }

    private void UpdateStatus()
    {
        if (_icon.ContextMenuStrip?.InvokeRequired == true)
        {
            _icon.ContextMenuStrip.BeginInvoke(UpdateStatus);
            return;
        }
        var state = _remote.IsPaused ? "paused" : "on";
        _statusItem.Text = $"Remote access: {state}";
        _pauseItem.Checked = _remote.IsPaused;
        _icon.Text = $"Connector — remote access {state}";
    }

    private static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    protected override void ExitThreadCore()
    {
        _audit.Write("agent.stop", null, "ok");
        _icon.Visible = false;
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _remote.PausedChanged -= OnPausedChanged;
            _sessionWatcher.Dispose();
            _keepAwake.Dispose();
            _icon.Dispose();
        }
        base.Dispose(disposing);
    }
}
