using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Connector.Core.Machine;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Connector.Core.Schedules;

/// <summary>Phone-side management of schedules (SPEC › schedules). Creating and resuming need Face ID; pausing and deleting only take power away.</summary>
public static class ScheduleEndpoints
{
    public static RouteGroupBuilder MapSchedules(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/schedules");

        g.MapGet("/", (ScheduleStore store) => store.All()).RequireCapability(Capability.Schedules);

        g.MapPost("/", (ScheduleRequest body, HttpContext http, ScheduleStore store, AllowlistStore allowlist, AuditLog audit, TimeProvider time,
            Connector.Core.Input.IInputInjector input, WorkflowStore library) =>
        {
            if (ScheduleRules.Invalid(body) is { } error) return Results.Json(new { error }, statusCode: StatusCodes.Status400BadRequest);
            if (body.Action.Steps is { } steps && WorkflowEndpoints.Problem(steps, library, allowlist, input, null) is { } problem) return problem;
            if (body.Action.WorkflowId is { } wid && (library.Find(wid) is not { } saved || !WorkflowRules.Allowed(saved.Steps, allowlist, library.Find)))
            {
                return Results.NotFound();
            }
            if (!ScheduleRules.Allowed(body.Action, allowlist)) return Results.NotFound(); // same as the action's own endpoint
            // Keyboard and mouse use the trackpad's own parser, so an unknown key is refused now, not at run time.
            if (body.Action.IsInput && !InputScheduling.IsValid(body.Action, input))
            {
                return Results.Json(new { error = "bad-action" }, statusCode: StatusCodes.Status400BadRequest);
            }
            if (store.Count() >= ScheduleRules.MaxSchedules) return Results.Json(new { error = "too-many" }, statusCode: StatusCodes.Status409Conflict);
            if (body.Trigger.Chained && store.Find(body.Trigger.ScheduleId!) is null)
            {
                return Results.Json(new { error = "no-such-schedule" }, statusCode: StatusCodes.Status400BadRequest);
            }
            var now = time.GetUtcNow();
            var label = string.IsNullOrWhiteSpace(body.Label) ? "Schedule" : body.Label.Trim();
            var schedule = store.Add(label, body.Trigger, body.Action, now, ScheduleClock.Start(body.Trigger, now, ScheduleRunner.Zone), body.Wake, body.Retry);
            audit.Write("schedule.create", label, Options("ok", body.Wake, body.Retry), SessionId(http));
            return Results.Json(schedule);
        }).RequireCapability(Capability.Schedules).RequireStepUp();

        // Waking the laptop and retrying both let a schedule do more while you're away: Face ID, like resuming.
        g.MapPost("/{id}/options", (string id, ScheduleOptions body, HttpContext http, ScheduleStore store, AuditLog audit) =>
        {
            if (store.Find(id) is not { } s) return Results.NotFound();
            store.SetOptions(id, body.Wake, body.Retry);
            audit.Write("schedule.options", s.Label, Options("ok", body.Wake, body.Retry), SessionId(http));
            return Results.Json(new { ok = true });
        }).RequireCapability(Capability.Schedules).RequireStepUp();

        // Read-only: whether Windows will honour a wake timer (the power plan's "Allow wake timers").
        g.MapGet("/wake", (ScheduleWake wake) => wake.Policy()).RequireCapability(Capability.Schedules);

        g.MapPost("/{id}/pause", (string id, HttpContext http, ScheduleStore store, AuditLog audit) =>
        {
            if (store.Find(id) is not { } s) return Results.NotFound();
            store.Pause(id);
            audit.Write("schedule.pause", s.Label, "ok", SessionId(http));
            return Results.Json(new { ok = true });
        }).RequireCapability(Capability.Schedules);

        // Resuming switches unattended runs back on, so it needs the same approval as creating.
        g.MapPost("/{id}/resume", (string id, HttpContext http, ScheduleStore store, AllowlistStore allowlist, AuditLog audit, TimeProvider time,
            WorkflowStore library) =>
        {
            if (store.Find(id) is not { } s) return Results.NotFound();
            var stepsOk = !s.Action.IsWorkflow || (WorkflowRules.StepsOf(s.Action, library.Find) is { } steps && WorkflowRules.Allowed(steps, allowlist, library.Find));
            if (!ScheduleRules.Allowed(s.Action, allowlist) || !stepsOk) return Results.Json(new { error = "not-allowed" }, statusCode: StatusCodes.Status409Conflict);
            store.Resume(id, ScheduleClock.Start(s.Trigger, time.GetUtcNow(), ScheduleRunner.Zone));
            audit.Write("schedule.resume", s.Label, "ok", SessionId(http));
            return Results.Json(new { ok = true });
        }).RequireCapability(Capability.Schedules).RequireStepUp();

        // Skipping only takes runs away, so it needs no Face ID (SPEC › schedule-skip, r10).
        g.MapPost("/{id}/skip", (string id, ScheduleSkip body, HttpContext http, ScheduleStore store, AuditLog audit, TimeProvider time) =>
        {
            if (store.Find(id) is not { } s) return Results.NotFound();
            if (body.Days is < 1 or > 7) return Results.Json(new { error = "bad-days" }, statusCode: StatusCodes.Status400BadRequest);
            if (!s.Enabled || !s.Trigger.Recurs) return Results.Json(new { error = "cannot-skip" }, statusCode: StatusCodes.Status409Conflict);
            var until = ScheduleClock.SkipEnd(time.GetUtcNow(), body.Days, ScheduleRunner.Zone);
            // A chained schedule keeps a run already planned after the skip; the rest wait for the next one.
            var next = s.Trigger.Chained ? (s.NextRun is { } n && n >= until ? n : null) : ScheduleClock.FirstFrom(s.Trigger, until, ScheduleRunner.Zone);
            store.Skip(id, until, next);
            audit.Write("schedule.skip", s.Label, $"ok; until {until:yyyy-MM-dd HH:mm zzz}", SessionId(http));
            return Results.Json(new { ok = true, until });
        }).RequireCapability(Capability.Schedules);

        // Stopping a skip puts runs back: Face ID, like resuming.
        g.MapPost("/{id}/unskip", (string id, HttpContext http, ScheduleStore store, AuditLog audit, TimeProvider time) =>
        {
            if (store.Find(id) is not { } s) return Results.NotFound();
            if (s.SkipUntil is null) return Results.Json(new { ok = true });
            var next = s.Trigger.Chained ? s.NextRun : ScheduleClock.Start(s.Trigger, time.GetUtcNow(), ScheduleRunner.Zone);
            store.Skip(id, null, s.Enabled ? next : s.NextRun);
            audit.Write("schedule.unskip", s.Label, "ok", SessionId(http));
            return Results.Json(new { ok = true });
        }).RequireCapability(Capability.Schedules).RequireStepUp();

        g.MapPost("/{id}/delete", (string id, HttpContext http, ScheduleStore store, AuditLog audit) =>
        {
            if (store.Find(id) is not { } s) return Results.NotFound();
            // Schedules that run before or after it would wait forever: delete those first.
            if (store.ChainedTo(id).Count > 0) return Results.Json(new { error = "in-use", by = store.ChainedTo(id).Select(x => x.Label) }, statusCode: StatusCodes.Status409Conflict);
            store.Delete(id);
            audit.Write("schedule.delete", s.Label, "ok", SessionId(http));
            return Results.Json(new { ok = true });
        }).RequireCapability(Capability.Schedules);

        return api;
    }

    private static string? SessionId(HttpContext http) => SessionMiddleware.Current(http)?.Id;

    private static string Options(string result, bool wake, bool retry) =>
        result + (wake ? "; wakes the laptop" : "") + (retry ? "; retries until it works" : "");
}
