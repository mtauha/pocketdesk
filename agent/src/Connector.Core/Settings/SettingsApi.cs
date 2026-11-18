using System.Collections.Concurrent;
using System.Text.Json;
using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Connector.Core.Hosting;
using Connector.Core.Security;
using Connector.Core.Setup;
using Connector.Core.Status;
using static Connector.Core.Settings.SettingsBridge;

namespace Connector.Core.Settings;

public sealed record AppView(string Id, string Name, AppKind Kind, string Detail, bool Sensitive, bool Running);
public sealed record RunningAppView(string Key, string Name, AppKind Kind, string Detail, IReadOnlyList<string> Windows, bool Allowed);
public sealed record FolderView(string Id, string Path, FolderMode Mode, bool Exists);
public sealed record PhoneView(string? Device, DateTimeOffset? PairedAt, int ActiveSessions);
public sealed record OverviewView(string? PublicHost, string? Owner, PhoneView Phone, bool RemotePaused, string AgentVersion);

/// <summary>Every method the settings window can call. Mutations are audited as settings.*.</summary>
public sealed class SettingsApi(
    AllowlistStore allowlist,
    RunningApps runningApps,
    TrustSettings trust,
    PasskeyStore passkeys,
    SessionStore sessions,
    RemoteAccessState remote,
    AuditLog audit,
    AgentOptions options,
    IHostDialogs dialogs,
    Push.PushStore? push = null,
    Schedules.WorkflowExport? export = null)
{
    // Identities from the last running-apps listing, keyed by an opaque token. The page can only add apps the agent
    // itself discovered — it never supplies an identity.
    private readonly ConcurrentDictionary<string, AppIdentity> _discovered = new(StringComparer.Ordinal);

    public SettingsBridge CreateBridge()
    {
        var bridge = new SettingsBridge();

        bridge.Register("overview", _ => Overview());
        bridge.Register("setup.checks", async _ => (object?)SetupEvaluator.Evaluate(await SetupProbe.CaptureAsync(options.Port).ConfigureAwait(true)));

        bridge.Register("apps.list", _ => AllowedApps());
        bridge.Register("apps.running", _ => Running());
        bridge.Register("apps.add", p =>
        {
            var key = RequireString(p, "key");
            if (!_discovered.TryGetValue(key, out var identity)) throw new BridgeException("stale", "That app list is out of date. Refresh and try again.");
            var app = allowlist.AddApp(identity, sensitive: OptionalBool(p, "sensitive") ?? false);
            Audit("apps.add", $"{app.Name} [{Detail(app.Identity)}]");
            return ToView(app, running: true);
        });
        bridge.Register("apps.addFromFile", async _ =>
        {
            var path = await dialogs.PickExecutableAsync().ConfigureAwait(true);
            if (path is null) return null;
            var app = allowlist.AddApp(AppIdentityResolver.FromExecutable(path));
            Audit("apps.add", $"{app.Name} [{Detail(app.Identity)}]");
            return ToView(app, running: false);
        });
        bridge.Register("apps.update", p =>
        {
            var id = RequireString(p, "id");
            var app = allowlist.App(id) ?? throw new BridgeException("not-found", "App not found.");
            if (OptionalBool(p, "sensitive") is { } sensitive && allowlist.SetSensitive(id, sensitive)) Audit("apps.sensitive", $"{app.Name} = {sensitive}");
            if (p.TryGetProperty("name", out var n) && n.GetString() is { } name && allowlist.RenameApp(id, name)) Audit("apps.rename", $"{app.Name} -> {name.Trim()}");
            return ToView(allowlist.App(id)!, IsRunning(allowlist.App(id)!));
        });
        bridge.Register("apps.remove", p =>
        {
            var app = allowlist.App(RequireString(p, "id")) ?? throw new BridgeException("not-found", "App not found.");
            allowlist.RemoveApp(app.Id);
            Audit("apps.remove", app.Name);
            return true;
        });

        bridge.Register("folders.list", _ => Folders());
        bridge.Register("folders.add", async p =>
        {
            var path = await dialogs.PickFolderAsync().ConfigureAwait(true);
            if (path is null) return null;
            var mode = ParseMode(p.ValueKind == JsonValueKind.Object && p.TryGetProperty("mode", out var m) ? m.GetString() : null);
            var folder = allowlist.AddFolder(path, mode);
            Audit("folders.add", $"{folder.Path} ({AllowlistStore.Wire(folder.Mode)})");
            return new FolderView(folder.Id, folder.Path, folder.Mode, true);
        });
        bridge.Register("folders.setMode", p =>
        {
            var id = RequireString(p, "id");
            var mode = ParseMode(RequireString(p, "mode"));
            if (!allowlist.SetFolderMode(id, mode)) throw new BridgeException("not-found", "Folder not found.");
            Audit("folders.mode", $"{allowlist.Folders().First(f => f.Id == id).Path} = {AllowlistStore.Wire(mode)}");
            return true;
        });
        bridge.Register("folders.remove", p =>
        {
            var folder = allowlist.Folders().FirstOrDefault(f => f.Id == RequireString(p, "id")) ?? throw new BridgeException("not-found", "Folder not found.");
            allowlist.RemoveFolder(folder.Id);
            Audit("folders.remove", folder.Path);
            return true;
        });

        // Read-only context for writing workflow JSON elsewhere (e.g. a Claude project). Reads windows, so off the UI thread.
        bridge.Register("workflows.export", async p =>
        {
            if (export is null) throw new BridgeException("unavailable", "Export isn't available.");
            var includeText = OptionalBool(p, "includeTypedText") ?? false;
            var json = await Task.Run(() => export.Build(includeText)).ConfigureAwait(true);
            Audit("workflows.export", includeText ? "with typed text" : "typed text hidden");
            return json;
        });

        bridge.Register("capabilities.list", _ => allowlist.Capabilities().ToDictionary(kv => CapabilityNames.Wire(kv.Key), kv => kv.Value));
        bridge.Register("capabilities.set", p =>
        {
            if (!CapabilityNames.TryParse(RequireString(p, "name"), out var capability)) throw new BridgeException("bad-params", "Unknown capability.");
            var allowed = RequireBool(p, "allowed");
            allowlist.SetCapability(capability, allowed);
            Audit("capabilities.set", $"{CapabilityNames.Wire(capability)} = {allowed}");
            return true;
        });

        bridge.Register("phone.pair", _ => { dialogs.ShowPairing(); return true; });
        bridge.Register("phone.endSessions", _ =>
        {
            var ended = sessions.RevokeAll();
            Audit("phone.end-sessions", $"{ended} ended");
            return ended;
        });
        bridge.Register("phone.revoke", _ =>
        {
            if (!dialogs.Confirm("Revoke phone", "Remove the paired phone? It will be signed out and its passkey will stop working here. You can pair again any time."))
            {
                return false;
            }
            var removed = passkeys.DeleteAll();
            var ended = sessions.RevokeAll();
            push?.Delete(); // no reminders to a phone that's gone
            Audit("phone.revoke", $"passkeys removed: {removed}; sessions ended: {ended}");
            return true;
        });

        bridge.Register("remote.setPaused", p =>
        {
            var paused = RequireBool(p, "paused");
            remote.SetPaused(paused);
            return paused;
        });

        bridge.Register("activity.recent", p => audit.Recent(Math.Clamp(OptionalInt(p, "limit", 100), 1, 500)));
        return bridge;
    }

    private OverviewView Overview()
    {
        var phone = passkeys.All().FirstOrDefault();
        return new OverviewView(trust.Current?.PublicHost, trust.Current?.OwnerLogin,
            new PhoneView(phone?.Device, phone?.Created, sessions.CountActive()), remote.IsPaused, StatusEndpoints.AgentVersion);
    }

    private IReadOnlyList<AppView> AllowedApps()
    {
        var running = runningApps.List();
        return allowlist.Apps().Select(a => ToView(a, running.Any(r => AppMatcher.Matches(a.Identity, r.Identity)))).ToList();
    }

    private IReadOnlyList<RunningAppView> Running()
    {
        _discovered.Clear();
        var allowed = allowlist.Apps();
        return runningApps.List().Select(r =>
        {
            var key = Base64Url.NewToken(12);
            _discovered[key] = r.Identity;
            return new RunningAppView(key, r.Identity.DisplayName, r.Identity.Kind, Detail(r.Identity),
                r.Windows.Select(w => w.Title).Distinct().Take(5).ToList(), AppMatcher.Match(allowed, r.Identity) is not null);
        }).ToList();
    }

    private IReadOnlyList<FolderView> Folders() =>
        allowlist.Folders().Select(f => new FolderView(f.Id, f.Path, f.Mode, Directory.Exists(f.Path))).ToList();

    private bool IsRunning(AllowedApp app) => runningApps.List().Any(r => AppMatcher.Matches(app.Identity, r.Identity));

    private static AppView ToView(AllowedApp app, bool running) =>
        new(app.Id, app.Name, app.Identity.Kind, Detail(app.Identity), app.Sensitive, running);

    private static string Detail(AppIdentity identity) => identity switch
    {
        { Kind: AppKind.Packaged } => $"Store app · {identity.PackageFamilyName}",
        { Publisher: { } publisher } => $"Signed by {publisher} · {identity.ExePath}",
        _ => $"Unsigned · {identity.ExePath}",
    };

    private static FolderMode ParseMode(string? mode) => mode switch
    {
        null or "read" => FolderMode.Read,
        "read-write" => FolderMode.ReadWrite,
        _ => throw new BridgeException("bad-params", "Mode must be 'read' or 'read-write'."),
    };

    private void Audit(string action, string target) => audit.Write("settings." + action, target, "ok");
}
