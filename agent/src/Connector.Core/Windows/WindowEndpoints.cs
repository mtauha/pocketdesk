using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Connector.Core.Windows;

/// <summary>Sensitive apps unlocked with Face ID, per session (SPEC › auth › Step-up: "grants elevation for that app for the rest of the session").</summary>
public sealed class AppElevations
{
    private readonly ConcurrentDictionary<(string Session, string App), byte> _granted = new();

    public void Grant(string sessionId, string appId) => _granted[(sessionId, appId)] = 0;

    public bool IsGranted(string? sessionId, string appId) => sessionId is not null && _granted.ContainsKey((sessionId, appId));
}

/// <summary>Allowed apps' windows: snapshot, act, unlock (Face ID), launch, bring to front (SPEC › windows).</summary>
public static class WindowEndpoints
{
    public static RouteGroupBuilder MapWindows(this RouteGroupBuilder api)
    {
        var apps = api.MapGroup("/apps/{appId}");

        apps.MapPost("/unlock", (string appId, HttpContext http, AllowlistStore allowlist, AppElevations elevations, AuditLog audit) =>
        {
            if (allowlist.App(appId) is not { } app) return Results.NotFound();
            var session = SessionMiddleware.Current(http)!;
            elevations.Grant(session.Id, app.Id);
            audit.Write("windows.unlock", app.Name, "ok", session.Id);
            return Results.Json(new { ok = true });
        }).RequireStepUp();

        apps.MapPost("/launch", (string appId, HttpContext http, AllowlistStore allowlist, AuditLog audit) =>
        {
            if (allowlist.App(appId) is not { } app) return Results.NotFound();
            if (Gate(http, app) is { } denied) return denied;
            var started = Launch(app.Identity);
            audit.Write("windows.launch", app.Name, started ? "ok" : "fail", SessionMiddleware.Current(http)?.Id);
            return started ? Results.Json(new { ok = true }) : Results.Json(new { error = "launch-failed" }, statusCode: 500);
        });

        apps.MapGet("/windows/{windowId}/snapshot", (string appId, string windowId, HttpContext http, AllowlistStore allowlist,
            RunningApps running, IWindowAutomation uia) =>
        {
            if (Resolve(appId, windowId, allowlist, running) is not var (app, hwnd)) return Results.NotFound();
            if (Gate(http, app) is { } denied) return denied;
            var snapshot = uia.Snapshot(hwnd);
            if (snapshot.FrameOnly)
            {
                uia.RestoreWithoutActivating(hwnd); // minimized/suspended apps often expose nothing until shown (spike S2)
                snapshot = uia.Snapshot(hwnd);
            }
            return Results.Json(snapshot);
        });

        apps.MapPost("/windows/{windowId}/controls/{controlId}/{action}", (string appId, string windowId, string controlId, string action,
            ActionRequest body, HttpContext http, AllowlistStore allowlist, RunningApps running, IWindowAutomation uia, AuditLog audit) =>
        {
            if (!ControlActions.All.Contains(action)) return Results.NotFound();
            if (Resolve(appId, windowId, allowlist, running) is not var (app, hwnd)) return Results.NotFound();
            if (Gate(http, app) is { } denied) return denied;
            var result = uia.Act(hwnd, controlId, action, body);
            var target = $"{app.Name}: {body.Expect.Type} '{body.Expect.Name}'";
            var session = SessionMiddleware.Current(http)?.Id;
            switch (result.Outcome)
            {
                case ActionOutcome.Done:
                    // Typed text is never written to the audit log.
                    audit.Write("windows." + action, target, "ok", session);
                    return Results.Json(new { ok = true, snapshot = result.Snapshot });
                case ActionOutcome.NotSupported:
                    audit.Write("windows." + action, target, "fail: not supported", session);
                    return Results.Json(new { error = "not-supported", snapshot = result.Snapshot }, statusCode: StatusCodes.Status409Conflict);
                default:
                    audit.Write("windows." + action, target, "fail: control changed", session);
                    return Results.Json(new { error = "control-changed", snapshot = result.Snapshot }, statusCode: StatusCodes.Status409Conflict);
            }
        });

        apps.MapPost("/windows/{windowId}/focus", (string appId, string windowId, HttpContext http, AllowlistStore allowlist,
            RunningApps running, IWindowAutomation uia, AuditLog audit) =>
        {
            if (Resolve(appId, windowId, allowlist, running) is not var (app, hwnd)) return Results.NotFound();
            if (Gate(http, app) is { } denied) return denied;
            uia.BringToFront(hwnd);
            audit.Write("windows.focus", app.Name, "ok", SessionMiddleware.Current(http)?.Id);
            return Results.Json(new { ok = true });
        });

        return api;
    }

    /// <summary>Sensitive apps need a Face ID unlock in this session (dev loopback has no session and is exempt).</summary>
    private static IResult? Gate(HttpContext http, AllowedApp app)
    {
        if (!app.Sensitive) return null;
        var session = SessionMiddleware.Current(http);
        if (session is null) return null;
        return http.RequestServices.GetService(typeof(AppElevations)) is AppElevations e && e.IsGranted(session.Id, app.Id)
            ? null
            : Results.Json(new { error = "face-id-required" }, statusCode: StatusCodes.Status403Forbidden);
    }

    /// <summary>The window must currently belong to a running process of this allowed app — otherwise it's 404.</summary>
    internal static (AllowedApp App, IntPtr Window)? Resolve(string appId, string windowId, AllowlistStore allowlist, RunningApps running)
    {
        if (allowlist.App(appId) is not { } app) return null;
        if (!long.TryParse(windowId, NumberStyles.None, CultureInfo.InvariantCulture, out var raw)) return null;
        var hwnd = new IntPtr(raw);
        var owns = running.List().Any(r => AppMatcher.Matches(app.Identity, r.Identity) && r.Windows.Any(w => w.Handle == hwnd));
        return owns ? (app, hwnd) : null;
    }

    internal static bool Launch(AppIdentity identity)
    {
        try
        {
            var psi = identity.Kind == AppKind.Packaged && identity.Aumid is { } aumid
                ? new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{aumid}") { UseShellExecute = true }
                : new ProcessStartInfo(identity.ExePath) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(identity.ExePath) ?? "" };
            using var _ = Process.Start(psi);
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException or InvalidOperationException)
        {
            return false;
        }
    }
}
