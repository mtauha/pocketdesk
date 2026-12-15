using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Connector.Core.Machine;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Connector.Core.Push;

/// <summary>
/// The phone's opt-in for schedule reminders (SPEC › schedule-reminders). The capability gates everything (off → 404).
/// No Face ID: it's the owner's own tap, and the phone asks for notification permission itself.
/// </summary>
public static class PushEndpoints
{
    public static RouteGroupBuilder MapPush(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/push");

        g.MapGet("/", (PushStore store) => Results.Json(new { publicKey = store.VapidKeys().PublicKey, subscribed = store.Subscription is not null }))
            .RequireCapability(Capability.ScheduleReminders);

        g.MapPost("/subscribe", (PushSubscription body, HttpContext http, PushStore store, AuditLog audit) =>
        {
            if (PushStore.Invalid(body) is { } error)
            {
                audit.Write("push.subscribe", null, "refused: " + error, SessionId(http));
                return Results.Json(new { error }, statusCode: StatusCodes.Status400BadRequest);
            }
            store.Save(new PushSubscription(body.Endpoint, new PushKeys(body.Keys.P256dh, body.Keys.Auth)));
            audit.Write("push.subscribe", null, "ok", SessionId(http));
            return Results.Json(new { ok = true });
        }).RequireCapability(Capability.ScheduleReminders);

        g.MapPost("/unsubscribe", (HttpContext http, PushStore store, AuditLog audit) =>
        {
            store.Delete();
            audit.Write("push.unsubscribe", null, "ok", SessionId(http));
            return Results.Json(new { ok = true });
        }).RequireCapability(Capability.ScheduleReminders);

        return api;
    }

    private static string? SessionId(HttpContext http) => SessionMiddleware.Current(http)?.Id;
}
