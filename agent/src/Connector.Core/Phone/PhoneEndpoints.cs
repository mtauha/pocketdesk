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
        api.MapGet("/apps", (AllowlistStore allowlist, RunningApps runningApps) =>
        {
            var running = runningApps.List();
            return allowlist.Apps().Select(app =>
            {
                var windows = running.Where(r => AppMatcher.Matches(app.Identity, r.Identity))
                    .SelectMany(r => r.Windows).Select(w => new PhoneWindow(w.Handle.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture), w.Title)).ToList();
                return new PhoneApp(app.Id, app.Name, app.Sensitive, windows.Count > 0, windows);
            }).ToList();
        });

        api.MapGet("/apps/{id}", (string id, AllowlistStore allowlist, RunningApps runningApps) =>
        {
            if (allowlist.App(id) is not { } app) return Results.NotFound();
            var windows = runningApps.List().Where(r => AppMatcher.Matches(app.Identity, r.Identity))
                .SelectMany(r => r.Windows).Select(w => new PhoneWindow(w.Handle.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture), w.Title)).ToList();
            return Results.Json(new PhoneApp(app.Id, app.Name, app.Sensitive, windows.Count > 0, windows));
        });

        api.MapGet("/folders", (AllowlistStore allowlist) =>
            allowlist.Folders().Select(f => new PhoneFolder(f.Id, DisplayName(f.Path), f.Path, f.Mode, Directory.Exists(f.Path))).ToList());

        api.MapGet("/system", (AllowlistStore allowlist, LockMonitor locks, DisplayKeepAwake keepAwake) =>
            new PhoneSystem(locks.IsLocked, keepAwake.IsActive,
                allowlist.Capabilities().Where(kv => kv.Value).ToDictionary(kv => CapabilityNames.Wire(kv.Key), kv => kv.Value)));

        return api;
    }

    private static string DisplayName(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrEmpty(name) ? path : name; // drive roots like D:\
    }
}
