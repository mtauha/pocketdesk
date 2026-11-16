using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Connector.Core.Power;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Connector.Core.Machine;

public sealed record KeepAwakeRequest(bool On);
public sealed record ClipboardWrite(string Text);

/// <summary>Lock, sleep, shut down / restart, keep-awake and clipboard (SPEC › system). Each is gated by its capability toggle.</summary>
public static class SystemEndpoints
{
    /// <summary>Clipboard text either way is capped (well under the step-up body limit).</summary>
    public const int MaxClipboardChars = 256 * 1024;

    /// <summary>Power actions run just after the response, so the phone hears back before access is lost.</summary>
    public static TimeSpan PowerActionDelay { get; set; } = TimeSpan.FromSeconds(1);

    public static RouteGroupBuilder MapSystem(this RouteGroupBuilder api)
    {
        var system = api.MapGroup("/system");

        system.MapPost("/lock", (HttpContext http, ISystemActions actions, AuditLog audit) =>
        {
            actions.Lock();
            audit.Write("system.lock", null, "ok", SessionId(http));
            return Results.Json(new { ok = true });
        }).RequireCapability(Capability.Lock);

        system.MapPost("/sleep", (HttpContext http, ISystemActions actions, KeepAwake keepAwake, AuditLog audit) =>
        {
            audit.Write("system.sleep", null, "ok", SessionId(http));
            AfterResponse(http, () =>
            {
                keepAwake.ReleaseForSleep(); // our own display request would hold Modern Standby off
                if (!actions.Sleep()) keepAwake.Apply();
            });
            return Results.Json(new { ok = true });
        }).RequireCapability(Capability.Sleep);

        system.MapPost("/shutdown", (HttpContext http, ISystemActions actions, AuditLog audit) =>
        {
            audit.Write("system.shutdown", null, "ok", SessionId(http));
            AfterResponse(http, () => actions.Shutdown());
            return Results.Json(new { ok = true });
        }).RequireCapability(Capability.ShutdownRestart).RequireStepUp();

        system.MapPost("/restart", (HttpContext http, ISystemActions actions, AuditLog audit) =>
        {
            audit.Write("system.restart", null, "ok", SessionId(http));
            AfterResponse(http, () => actions.Restart());
            return Results.Json(new { ok = true });
        }).RequireCapability(Capability.ShutdownRestart).RequireStepUp();

        system.MapPut("/keep-awake", (KeepAwakeRequest body, HttpContext http, KeepAwake keepAwake, AuditLog audit) =>
        {
            try
            {
                keepAwake.SetWanted(body.On);
            }
            catch (InvalidOperationException ex)
            {
                audit.Write("system.keep-awake", body.On ? "on" : "off", "error: " + ex.Message, SessionId(http));
                return Results.Json(new { error = "power-request-failed" }, statusCode: StatusCodes.Status500InternalServerError);
            }
            audit.Write("system.keep-awake", body.On ? "on" : "off", "ok", SessionId(http));
            return Results.Json(new { keepAwake = keepAwake.IsActive });
        }).RequireCapability(Capability.KeepAwake);

        var clipboard = api.MapGroup("/clipboard");

        // POST (not GET) so the Face ID approval binds to an exact request body like every other step-up.
        clipboard.MapPost("/read", (HttpContext http, ISystemActions actions, AuditLog audit) =>
        {
            string? text;
            try
            {
                text = actions.GetClipboardText();
            }
            catch (IOException)
            {
                audit.Write("clipboard.read", null, "fail: busy", SessionId(http));
                return Results.Json(new { error = "clipboard-busy" }, statusCode: StatusCodes.Status409Conflict);
            }
            var truncated = text is { Length: > MaxClipboardChars };
            if (truncated) text = text![..MaxClipboardChars];
            // Only the size is audited — never the content.
            audit.Write("clipboard.read", text is null ? "no text" : $"{text.Length} chars", "ok", SessionId(http));
            return Results.Json(new { text, truncated });
        }).RequireCapability(Capability.ClipboardRead).RequireStepUp();

        clipboard.MapPut("/", (ClipboardWrite body, HttpContext http, ISystemActions actions, AuditLog audit) =>
        {
            if (body.Text is null || body.Text.Length > MaxClipboardChars)
            {
                return Results.Json(new { error = "too-long" }, statusCode: StatusCodes.Status400BadRequest);
            }
            var ok = actions.SetClipboardText(body.Text);
            audit.Write("clipboard.write", $"{body.Text.Length} chars", ok ? "ok" : "fail: busy", SessionId(http));
            return ok ? Results.Json(new { ok = true }) : Results.Json(new { error = "clipboard-busy" }, statusCode: StatusCodes.Status409Conflict);
        }).RequireCapability(Capability.ClipboardWrite);

        return api;
    }

    /// <summary>
    /// A capability that's off is a 404 — as if the endpoint didn't exist (SPEC › Success criterion 4). Added before
    /// <c>RequireStepUp</c> so a disabled action never asks for Face ID.
    /// </summary>
    public static TBuilder RequireCapability<TBuilder>(this TBuilder builder, Capability capability) where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter(async (context, next) =>
            context.HttpContext.RequestServices.GetRequiredService<AllowlistStore>().IsAllowed(capability)
                ? await next(context)
                : Results.NotFound());
        return builder;
    }

    private static string? SessionId(HttpContext http) => SessionMiddleware.Current(http)?.Id;

    private static void AfterResponse(HttpContext http, Action action)
    {
        http.Response.OnCompleted(() =>
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(PowerActionDelay);
                action();
            });
            return Task.CompletedTask;
        });
    }
}
