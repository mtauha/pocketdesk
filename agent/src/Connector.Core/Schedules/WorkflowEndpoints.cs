using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Connector.Core.Input;
using Connector.Core.Machine;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Connector.Core.Schedules;

/// <summary>
/// The workflow library and runs (SPEC › workflows, r7). All behind the <c>schedules</c> capability. Saving, changing
/// and running need Face ID (they decide what will run unattended); stopping and deleting only take power away.
/// </summary>
public static class WorkflowEndpoints
{
    public static RouteGroupBuilder MapWorkflows(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/workflows");

        g.MapGet("/", (WorkflowStore library) => library.All()).RequireCapability(Capability.Schedules);
        g.MapGet("/runs", (WorkflowEngine engine) => engine.Runs()).RequireCapability(Capability.Schedules);

        g.MapPost("/", (WorkflowRequest body, HttpContext http, WorkflowStore library, AllowlistStore allowlist, IInputInjector input, AuditLog audit, TimeProvider time) =>
        {
            if (BadName(body.Name)) return Error("bad-name");
            if (Problem(body.Steps, library, allowlist, input, null) is { } problem) return problem;
            if (library.All().Count >= WorkflowRules.MaxWorkflows) return Results.Json(new { error = "too-many" }, statusCode: StatusCodes.Status409Conflict);
            var w = library.Add(body.Name!.Trim(), body.Steps!, time.GetUtcNow());
            audit.Write("workflow.save", w.Name, "created", SessionId(http));
            return Results.Json(w);
        }).RequireCapability(Capability.Schedules).RequireStepUp();

        // Changing a saved workflow changes what its schedules do, so it needs the same approval as creating.
        g.MapPost("/{id}", (string id, WorkflowRequest body, HttpContext http, WorkflowStore library, AllowlistStore allowlist, IInputInjector input, AuditLog audit, TimeProvider time) =>
        {
            if (library.Find(id) is null) return Results.NotFound();
            if (BadName(body.Name)) return Error("bad-name");
            if (Problem(body.Steps, library, allowlist, input, id) is { } problem) return problem;
            library.Update(id, body.Name!.Trim(), body.Steps!, time.GetUtcNow());
            audit.Write("workflow.save", body.Name!.Trim(), "changed", SessionId(http));
            return Results.Json(library.Find(id));
        }).RequireCapability(Capability.Schedules).RequireStepUp();

        g.MapPost("/{id}/delete", (string id, HttpContext http, WorkflowStore library, ScheduleStore schedules, AuditLog audit) =>
        {
            if (library.Find(id) is not { } w) return Results.NotFound();
            var usedBy = schedules.All().Where(s => Uses(s.Action, id)).Select(s => s.Label)
                .Concat(library.All().Where(o => o.Id != id && WorkflowRules.Uses(o.Steps).Contains(id)).Select(o => o.Name))
                .ToList();
            if (usedBy.Count > 0) return Results.Json(new { error = "in-use", usedBy }, statusCode: StatusCodes.Status409Conflict);
            library.Delete(id);
            audit.Write("workflow.delete", w.Name, "ok", SessionId(http));
            return Results.Json(new { ok = true });
        }).RequireCapability(Capability.Schedules);

        g.MapPost("/run", (WorkflowRunRequest body, HttpContext http, WorkflowStore library, WorkflowEngine engine, AllowlistStore allowlist, IInputInjector input) =>
        {
            if (body.Label is { Length: > ScheduleRules.MaxLabel }) return Error("bad-label");
            if ((body.WorkflowId is null) == (body.Steps is null)) return Error("bad-step");
            IReadOnlyList<WorkflowStep> steps;
            string label;
            if (body.WorkflowId is { } id)
            {
                if (library.Find(id) is not { } w) return Results.NotFound();
                if (!WorkflowRules.Allowed(w.Steps, allowlist, library.Find)) return Results.NotFound();
                (steps, label) = (w.Steps, w.Name);
            }
            else
            {
                if (Problem(body.Steps, library, allowlist, input, null) is { } problem) return problem;
                (steps, label) = (body.Steps!, string.IsNullOrWhiteSpace(body.Label) ? "Workflow" : body.Label.Trim());
            }
            if (engine.Start(label, steps, null) is not { } runId) return Results.Json(new { error = "too-many-running" }, statusCode: StatusCodes.Status409Conflict);
            return Results.Json(new { runId });
        }).RequireCapability(Capability.Schedules).RequireStepUp();

        g.MapPost("/runs/{runId}/stop", (string runId, WorkflowEngine engine) =>
            engine.Stop(runId) ? Results.Json(new { ok = true }) : Results.NotFound()).RequireCapability(Capability.Schedules);

        return api;
    }

    /// <summary>Why these steps can't be saved, scheduled or run — or null. Shared with the schedules endpoint.</summary>
    internal static IResult? Problem(IReadOnlyList<WorkflowStep>? steps, WorkflowStore library, AllowlistStore allowlist, IInputInjector input, string? selfId)
    {
        if (WorkflowRules.Invalid(steps, library.Find, selfId) is { } error) return Error(error);
        // Keyboard and mouse use the trackpad's own parser, so an unknown key is refused now, not at run time.
        if (WorkflowRules.All(steps!).Any(s => s.Action is { IsInput: true } a && !InputScheduling.IsValid(a, input))) return Error("bad-step");
        if (!WorkflowRules.Allowed(steps!, allowlist, library.Find)) return Results.NotFound(); // same as the action's own endpoint
        return null;
    }

    private static bool Uses(ScheduleAction action, string id) =>
        action.WorkflowId == id || (action.Steps is { } steps && WorkflowRules.Uses(steps).Contains(id));

    private static bool BadName(string? name) => string.IsNullOrWhiteSpace(name) || name.Trim().Length > ScheduleRules.MaxLabel;

    private static IResult Error(string error) => Results.Json(new { error }, statusCode: StatusCodes.Status400BadRequest);

    private static string? SessionId(HttpContext http) => SessionMiddleware.Current(http)?.Id;
}
