using Connector.Core.Allowlist;
using Connector.Core.Locking;
using Connector.Core.Power;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Connector.Core.Phone;

public sealed record PhoneWindow(string Id, string Title);
public sealed record PhoneApp(string Id, string Name, bool Sensitive, bool Running, IReadOnlyList<PhoneWindow> Windows);
public sealed record PhoneFolder(string Id, string Name, string Path, FolderMode Mode, bool Available);
public sealed record PhoneSystem(bool Locked, bool KeepAwake, IReadOnlyDictionary<string, bool> Capabilities);

/// <summary>
/// Read-only views for the phone shell (M6). Everything is filtered through the allowlist — an app, folder or
/// capability that isn't allowed is never mentioned (SPEC › Success criterion 4).
/// </summary>
public static class PhoneEndpoints
{
    public static RouteGroupBuilder MapPhone(this RouteGroupBuilder api)
    {
        api.MapGet("/apps", (AllowlistStore allowlist, RunningApps running) => PhoneViews.Apps(allowlist, running));

        api.MapGet("/apps/{id}", (string id, AllowlistStore allowlist, RunningApps running) =>
            PhoneViews.App(id, allowlist, running) is { } app ? Results.Json(app) : Results.NotFound());

        api.MapGet("/folders", (AllowlistStore allowlist) => PhoneViews.Folders(allowlist));

        api.MapGet("/system", (AllowlistStore allowlist, LockMonitor locks, KeepAwake keepAwake) => PhoneViews.System(allowlist, locks, keepAwake));

        return api;
    }
}

/// <summary>The phone's lists, built one way for both the REST endpoints and the sync socket.</summary>
public static class PhoneViews
{
    public static List<PhoneApp> Apps(AllowlistStore allowlist, RunningApps runningApps)
    {
        var running = runningApps.List();
        return allowlist.Apps().Select(app => ToPhone(app, running)).ToList();
    }

    public static PhoneApp? App(string id, AllowlistStore allowlist, RunningApps runningApps) =>
        allowlist.App(id) is { } app ? ToPhone(app, runningApps.List()) : null;

    public static List<PhoneFolder> Folders(AllowlistStore allowlist) =>
        allowlist.Folders().Select(f => new PhoneFolder(f.Id, DisplayName(f.Path), f.Path, f.Mode, Directory.Exists(f.Path))).ToList();

    public static PhoneSystem System(AllowlistStore allowlist, LockMonitor locks, KeepAwake keepAwake) =>
        new(locks.IsLocked, keepAwake.IsActive,
            allowlist.Capabilities().Where(kv => kv.Value).ToDictionary(kv => CapabilityNames.Wire(kv.Key), kv => kv.Value));

    private static PhoneApp ToPhone(AllowedApp app, IReadOnlyList<RunningApp> running)
    {
        var windows = running.Where(r => AppMatcher.Matches(app.Identity, r.Identity))
            .SelectMany(r => r.Windows).Select(w => new PhoneWindow(w.Handle.ToInt64().ToString(global::System.Globalization.CultureInfo.InvariantCulture), w.Title)).ToList();
        return new PhoneApp(app.Id, app.Name, app.Sensitive, windows.Count > 0, windows);
    }

    private static string DisplayName(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrEmpty(name) ? path : name; // drive roots like D:\
    }
}
