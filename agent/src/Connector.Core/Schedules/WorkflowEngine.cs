using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Connector.Core.Hosting;

namespace Connector.Core.Schedules;

/// <summary>What the phone sees of a run in progress.</summary>
public sealed record WorkflowRunView(string Id, string Label, string? ScheduleId, DateTimeOffset Started, int Steps, string State, DateTimeOffset? Until);

/// <summary>
/// Runs workflows (SPEC › workflows, r7). Each run is a small state machine advanced by <see cref="Tick"/> once a
/// second: it does steps until it reaches a wait, then picks up where it left off. Nothing here sleeps, so a wait
/// of an hour holds no thread, and tests drive time by hand. Every step re-checks its permission; anything that
/// can't be done safely ends the run with a reason.
/// </summary>
public sealed class WorkflowEngine(
    WorkflowStore library, ScheduleStore schedules, LaptopActions laptop, AllowlistStore allowlist, RemoteAccessState remote,
    AuditLog audit, TimeProvider time, ScheduleChains chains)
{
    public const int MaxRuns = 5;
    public const int MaxExecuted = 10_000;
    public static readonly TimeSpan MaxDuration = TimeSpan.FromHours(24);
    /// <summary>Steps a run may take in one tick, so a tight loop can't hog the laptop.</summary>
    public const int StepsPerTick = 100;

    public event Action? Changed;

    private readonly Lock _gate = new();
    private readonly List<Run> _runs = [];

    private sealed class Frame(IReadOnlyList<WorkflowStep> steps, WorkflowStep? repeat = null, bool savedWorkflow = false)
    {
        public IReadOnlyList<WorkflowStep> Steps { get; } = steps;
        public WorkflowStep? Repeat { get; } = repeat;
        public bool SavedWorkflow { get; } = savedWorkflow;
        public int Index { get; set; }
        public int Round { get; set; }
    }

    private sealed class Run(string label, string? scheduleId, DateTimeOffset started, DateTimeOffset? occurrence)
    {
        /// <summary>For a scheduled run: the time it was due (a retry keeps the first one's).</summary>
        public DateTimeOffset? Occurrence { get; } = occurrence;
        public string Id { get; } = Base64Url.NewToken(9);
        public string Label { get; } = label;
        public string? ScheduleId { get; } = scheduleId;
        public DateTimeOffset Started { get; } = started;
        public Stack<Frame> Frames { get; } = new();
        public DateTimeOffset? WaitUntil { get; set; }
        public WorkflowStep? WaitingFor { get; set; }
        public bool LastOk { get; set; } = true;
        public int Executed { get; set; }
        public int Number { get; set; }
    }

    public IReadOnlyList<WorkflowRunView> Runs()
    {
        lock (_gate)
        {
            return _runs.Select(r => new WorkflowRunView(r.Id, r.Label, r.ScheduleId, r.Started, r.Executed,
                r.WaitingFor is not null ? "waiting-for" : r.WaitUntil is not null ? "waiting" : "running", r.WaitUntil)).ToList();
        }
    }

    public bool IsRunning(string scheduleId)
    {
        lock (_gate) return _runs.Any(r => r.ScheduleId == scheduleId);
    }

    /// <summary>Starts a run and does its first steps now. Null when too many are already running.</summary>
    public string? Start(string label, IReadOnlyList<WorkflowStep> steps, string? scheduleId, DateTimeOffset? occurrence = null)
    {
        string id;
        lock (_gate)
        {
            if (_runs.Count >= MaxRuns) return null;
            var run = new Run(label, scheduleId, time.GetUtcNow(), occurrence);
            run.Frames.Push(new Frame(steps));
            _runs.Add(run);
            id = run.Id;
            audit.Write("workflow.run", label, scheduleId is null ? "started" : "started by schedule");
            Advance(run);
        }
        Changed?.Invoke();
        return id;
    }

    public bool Stop(string runId)
    {
        lock (_gate)
        {
            if (_runs.FirstOrDefault(r => r.Id == runId) is not { } run) return false;
            End(run, "stopped: from the phone");
        }
        Changed?.Invoke();
        return true;
    }

    public void StopAll(string why)
    {
        lock (_gate)
        {
            if (_runs.Count == 0) return;
            foreach (var run in _runs.ToList()) End(run, "stopped: " + why);
        }
        Changed?.Invoke();
    }

    /// <summary>Moves every run on as far as it can go now. Called once a second.</summary>
    public void Tick()
    {
        string before, after;
        lock (_gate)
        {
            if (_runs.Count == 0) return;
            before = Signature();
            if (remote.IsPaused) { foreach (var r in _runs.ToList()) End(r, "stopped: remote access paused"); }
            else if (!allowlist.IsAllowed(Capability.Schedules)) { foreach (var r in _runs.ToList()) End(r, "stopped: schedules are turned off"); }
            else foreach (var r in _runs.ToList()) Advance(r);
            after = Signature();
        }
        if (before != after) Changed?.Invoke(); // only when the phone would see a difference
    }

    private string Signature() => string.Join('|', _runs.Select(r => $"{r.Id}:{r.Executed}:{r.WaitingFor is null}:{r.WaitUntil:O}"));

    private void Advance(Run run)
    {
        var now = time.GetUtcNow();
        if (now - run.Started > MaxDuration) { End(run, "stopped: ran for 24 hours"); return; }

        for (var budget = 0; budget < StepsPerTick; budget++)
        {
            if (!_runs.Contains(run)) return;
            if (run.WaitUntil is { } until)
            {
                if (run.WaitingFor is { } w)
                {
                    if (Answer(run, w.When!, now) is not { } holds) return;
                    if (holds) { run.WaitingFor = null; run.WaitUntil = null; run.LastOk = true; }
                    else if (now >= until)
                    {
                        run.WaitingFor = null;
                        run.WaitUntil = null;
                        if (!Failed(run, w, "fail: gave up waiting")) return;
                    }
                    else return;
                }
                else if (now < until) return;
                else run.WaitUntil = null;
            }

            if (run.Frames.Count == 0) { End(run, "ok"); return; }
            var frame = run.Frames.Peek();
            if (frame.Index >= frame.Steps.Count)
            {
                if (frame.Repeat is { } repeat && ++frame.Round < repeat.Times)
                {
                    if (repeat.When is { } c && Answer(run, c, now) is not true) { if (_runs.Contains(run)) run.Frames.Pop(); continue; }
                    frame.Index = 0;
                    continue;
                }
                run.Frames.Pop();
                continue;
            }

            if (++run.Executed > MaxExecuted) { End(run, $"stopped: more than {MaxExecuted:N0} steps"); return; }
            var step = frame.Steps[frame.Index++];
            run.Number = run.Executed;
            if (!Do(run, step, now)) return;
        }
    }

    /// <summary>Does one step. False when the run ended or must wait.</summary>
    private bool Do(Run run, WorkflowStep step, DateTimeOffset now)
    {
        switch (step.Kind)
        {
            case "do":
                var action = step.Action!;
                var result = laptop.Refusal(action) ?? laptop.Execute(action);
                run.LastOk = result == "ok";
                return run.LastOk || Failed(run, step, result);
            case "wait":
                run.WaitUntil = now.AddSeconds(step.Seconds!.Value);
                return false;
            case "wait-until":
                run.WaitingFor = step;
                run.WaitUntil = now.AddSeconds(step.Seconds!.Value);
                return true; // checked straight away on the next pass
            case "if":
                if (Answer(run, step.When!, now) is not { } yes) return false;
                run.Frames.Push(new Frame((yes ? step.Then : step.Else) ?? []));
                return true;
            case "repeat":
                if (step.When is { } c)
                {
                    if (Answer(run, c, now) is not { } go) return false;
                    if (!go) return true;
                }
                run.Frames.Push(new Frame(step.Steps!, repeat: step));
                return true;
            case "run":
                if (run.Frames.Count(f => f.SavedWorkflow) >= WorkflowRules.MaxRunDepth) return Failed(run, step, "fail: workflows nested too deep");
                if (library.Find(step.WorkflowId!) is not { } saved) return Failed(run, step, "fail: that saved workflow was deleted");
                if (!WorkflowRules.Allowed(saved.Steps, allowlist, library.Find)) return Failed(run, step, "skipped: no longer allowed");
                run.LastOk = true;
                run.Frames.Push(new Frame(saved.Steps, savedWorkflow: true));
                return true;
            case "later":
                return Later(run, step, now);
            case "stop":
                End(run, "ok");
                return false;
            default:
                return Failed(run, step, "fail: unknown step");
        }
    }

    /// <summary>A schedule inside a schedule: a one-off schedule that runs these steps on its own.</summary>
    private bool Later(Run run, WorkflowStep step, DateTimeOffset now)
    {
        if (schedules.Count() >= ScheduleRules.MaxSchedules) return Failed(run, step, "fail: too many schedules");
        if (!WorkflowRules.Allowed(step.Steps!, allowlist, library.Find)) return Failed(run, step, "skipped: no longer allowed");
        var label = $"{run.Label} → later";
        if (label.Length > ScheduleRules.MaxLabel) label = label[..ScheduleRules.MaxLabel];
        var s = schedules.Add(label, step.Trigger!, new ScheduleAction("workflow", Steps: step.Steps), now, ScheduleClock.First(step.Trigger!, now, ScheduleRunner.Zone));
        audit.Write("schedule.create", s.Label, "ok (from a workflow)");
        run.LastOk = true;
        return true;
    }

    /// <summary>The answer, or null when the run had to end because it couldn't be answered.</summary>
    private bool? Answer(Run run, WorkflowCondition c, DateTimeOffset now)
    {
        try
        {
            return laptop.Test(c, run.LastOk, now);
        }
        catch (WorkflowFailure f)
        {
            End(run, $"{f.Message} (step {run.Number})");
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            End(run, $"fail: {ex.GetType().Name} (step {run.Number})");
            return null;
        }
    }

    /// <summary>A step didn't work: the run ends, unless the step was optional. True when the run carries on.</summary>
    private bool Failed(Run run, WorkflowStep step, string result)
    {
        run.LastOk = false;
        if (step.Optional) return true;
        End(run, $"{result} (step {run.Number})");
        return false;
    }

    private void End(Run run, string result)
    {
        if (!_runs.Remove(run)) return;
        audit.Write("workflow.end", run.Label, result);
        if (run.ScheduleId is not { } id) return;
        chains.Finished(id, result, time.GetUtcNow()); // what runs after it (r10) sees the run's own result
        // A schedule that retries tries again in a minute (SPEC › schedule-options, r8), unless it was paused meanwhile.
        // (A one-off is already marked done when its run starts — no next run — but it wasn't paused.)
        if (schedules.Find(id) is { Retry: true } s && (s.Enabled || s.NextRun is null))
        {
            var now = time.GetUtcNow();
            var regular = s.RetryFrom is null ? s.NextRun : ScheduleClock.After(s.Trigger, s.RetryFrom.Value, now, ScheduleRunner.Zone);
            var (next, retryFrom, planned) = ScheduleClock.Plan(true, run.Occurrence ?? run.Started, regular, now, result);
            if (retryFrom is { } from && next is { } at) schedules.RetryAt(id, at, from);
            result = planned;
        }
        schedules.Finish(id, result);
    }
}
