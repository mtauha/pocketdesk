using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Connector.Core.Settings;
using Connector.Core.Security;
using Connector.Core.Hosting;
using Connector.Core.Input;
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
    private readonly KeepAwake _keepAwakePolicy;
    private readonly AuditLog _audit;
    private readonly LockMonitor _locks;
    private readonly AgentOptions _options;
    private readonly AutoStart _autoStart;
    private readonly ToolStripMenuItem _autoStartItem;
    private readonly ToolStripMenuItem _stopInputItem;
    private readonly InputSessions _input;

    public TrayContext(WebApplication app)
    {
        var services = app.Services;
        _services = services;
        _remote = services.GetRequiredService<RemoteAccessState>();
        _keepAwake = services.GetRequiredService<DisplayKeepAwake>();
        _keepAwakePolicy = services.GetRequiredService<KeepAwake>();
        _audit = services.GetRequiredService<AuditLog>();
        _locks = services.GetRequiredService<LockMonitor>();
        _input = services.GetRequiredService<InputSessions>();
        var options = services.GetRequiredService<AgentOptions>();

        _options = options;
        _autoStart = new AutoStart(Environment.ProcessPath ?? Application.ExecutablePath);

        _statusItem = new ToolStripMenuItem { Enabled = false };
        _pauseItem = new ToolStripMenuItem("Pause remote access", null, (_, _) => _remote.SetPaused(!_remote.IsPaused));
        _autoStartItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleAutoStart()) { Checked = _autoStart.IsEnabled };
        _stopInputItem = new ToolStripMenuItem("Stop phone control", null, (_, _) => _input.StopAll("stopped-on-laptop")) { Visible = false };
        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(_stopInputItem);
        menu.Items.Add(new ToolStripSeparator());
        var openSettings = new ToolStripMenuItem("Open settings", null, (_, _) => ShowSettings(services)) { Font = new Font(menu.Font, FontStyle.Bold) };
        menu.Items.Add(openSettings);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_pauseItem);
        menu.Items.Add("Setup checks…", null, async (_, _) => await ShowSetupChecksAsync());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Pair phone…", null, (_, _) => ShowPairing(services));
        menu.Items.Add("End all sessions", null, (_, _) => EndAllSessions(services));
        menu.Items.Add("Revoke phone…", null, (_, _) => RevokePhone(services));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_autoStartItem);
        menu.Items.Add("Open data folder", null, (_, _) => OpenFolder(options.DataDirectory));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit Connector", null, (_, _) => ExitThread());

        _icon = new NotifyIcon
        {
            Icon = AppIcon.Notification,
            ContextMenuStrip = menu,
            Visible = true,
        };

        _icon.DoubleClick += (_, _) => ShowSettings(services);
        _sessionWatcher = new SessionWatcher(_locks);
        _remote.PausedChanged += OnPausedChanged;
        _locks.Changed += OnLockChanged;
        _input.ActiveChanged += OnInputChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;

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

    private SettingsForm? _settingsForm;
    private IServiceProvider? _services;

    public void OpenSettings() => ShowSettings(_services!);

    private void ShowSettings(IServiceProvider services)
    {
        if (_settingsForm is { IsDisposed: false })
        {
            if (_settingsForm.WindowState == FormWindowState.Minimized) _settingsForm.WindowState = FormWindowState.Normal;
            _settingsForm.Activate();
            return;
        }
        var dialogs = new WinFormsHostDialogs(() => _settingsForm, () => ShowPairing(services));
        var api = new SettingsApi(
            services.GetRequiredService<AllowlistStore>(), services.GetRequiredService<RunningApps>(),
            services.GetRequiredService<TrustSettings>(), services.GetRequiredService<PasskeyStore>(),
            services.GetRequiredService<SessionStore>(), _remote, _audit, _options, dialogs,
            services.GetRequiredService<Connector.Core.Push.PushStore>(), services.GetRequiredService<Connector.Core.Schedules.WorkflowExport>());
        _settingsForm = new SettingsForm(api.CreateBridge(), _options.WebRootPath, _options.DataDirectory);
        _settingsForm.FormClosed += (_, _) => _settingsForm = null;
        _settingsForm.Show();
        _settingsForm.Activate();
    }

    private PairingForm? _pairingForm;

    private void ShowPairing(IServiceProvider services)
    {
        if (_pairingForm is { IsDisposed: false })
        {
            _pairingForm.Activate();
            return;
        }
        if (services.GetRequiredService<TrustSettings>().Current is not { } trust)
        {
            MessageBox.Show("Connector couldn't read this laptop's Tailscale identity yet. Open Setup checks and make sure Tailscale is connected.",
                "Connector", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _pairingForm = new PairingForm(services.GetRequiredService<PairingService>(), trust, _audit);
        _pairingForm.FormClosed += (_, _) => _pairingForm = null;
        _pairingForm.Show();
        _pairingForm.Activate();
    }

    private void EndAllSessions(IServiceProvider services)
    {
        var ended = services.GetRequiredService<SessionStore>().RevokeAll();
        _audit.Write("auth.end-all-sessions", null, $"ok; {ended} ended");
        _icon.ShowBalloonTip(4000, "Connector", ended == 0 ? "No active sessions." : "Your phone has been signed out.", ToolTipIcon.Info);
    }

    private void RevokePhone(IServiceProvider services)
    {
        var answer = MessageBox.Show("Remove the paired phone? It will be signed out and its passkey will stop working here. You can pair again any time.",
            "Revoke phone", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return;
        var removed = services.GetRequiredService<PasskeyStore>().DeleteAll();
        var ended = services.GetRequiredService<SessionStore>().RevokeAll();
        var paused = services.GetRequiredService<Connector.Core.Schedules.ScheduleStore>().PauseAll(); // they were approved by that phone
        services.GetRequiredService<Connector.Core.Schedules.WorkflowEngine>().StopAll("the phone was revoked");
        services.GetRequiredService<Connector.Core.Push.PushStore>().Delete();
        _audit.Write("pairing.revoke", null, $"ok; passkeys removed: {removed}; sessions ended: {ended}; schedules paused: {paused}");
        _icon.ShowBalloonTip(4000, "Connector", "Phone removed. Delete the old passkey from your phone's password manager.", ToolTipIcon.Info);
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

    /// <summary>After a phone-triggered sleep the hold is released; take it back once the laptop is in use again.</summary>
    private void OnLockChanged(bool locked)
    {
        if (!locked) ApplyKeepAwake();
        UpdateStatus();
    }

    /// <summary>The laptop must always show when the phone has the mouse and keyboard (SPEC › input › On the laptop).</summary>
    private void OnInputChanged(bool active)
    {
        if (_icon.ContextMenuStrip?.InvokeRequired == true)
        {
            _icon.ContextMenuStrip.BeginInvoke(() => OnInputChanged(active));
            return;
        }
        if (active) _icon.ShowBalloonTip(5000, "Connector", "Your phone is controlling the mouse and keyboard. Stop it from the tray menu.", ToolTipIcon.Info);
        UpdateStatus();
    }

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume) ApplyKeepAwake();
    }

    /// <summary>Display must stay on while remote access is enabled (Slice 0 S5: display-off = Modern Standby), unless turned off from the phone.</summary>
    private void ApplyKeepAwake()
    {
        try
        {
            _keepAwakePolicy.Apply();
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
        var controlling = _input.IsActive;
        _stopInputItem.Visible = controlling;
        _icon.Text = controlling ? "Connector — phone is controlling" : $"Connector — remote access {state}";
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
            _locks.Changed -= OnLockChanged;
            _input.ActiveChanged -= OnInputChanged;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _sessionWatcher.Dispose();
            _keepAwake.Dispose();
            _icon.Dispose();
        }
        base.Dispose(disposing);
    }
}
