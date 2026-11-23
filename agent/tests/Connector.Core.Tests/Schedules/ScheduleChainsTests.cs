using System.Net;
using System.Text;
using Connector.Core.Allowlist;
using Connector.Core.Auth;
using Connector.Core.Input;
using Connector.Core.Machine;
using Connector.Core.Power;
using Connector.Core.Schedules;
using Connector.Core.Tests.Input;
using Connector.Core.Tests.Machine;
using Connector.Core.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace Connector.Core.Tests.Schedules;

/// <summary>SPEC › schedule-chains and schedule-skip (r10): before / after another schedule, skipping days.</summary>
public class ScheduleChainsTests
{
    private sealed record Setup(TestAgent Agent, ManualTimeProvider Time, FakeSystemActions System) : IAsyncDisposable
    {
        public ScheduleStore Store => Agent.Service<ScheduleStore>();
        public Schedule Find(Schedule s) => Store.Find(s.Id)!;
        public int Count(string call) => System.Calls.Count(c => c == call);

        public void Pass(int seconds)
        {
            for (var i = 0; i < seconds; i++)
            {
                Time.Advance(TimeSpan.FromSeconds(1));
                Agent.Service<ScheduleRunner>().RunDue();
                Agent.Service<WorkflowEngine>().Tick();
            }
        }

        public Schedule Add(ScheduleTrigger trigger, ScheduleAction action, string label = "Test") =>
            Store.Add(label, trigger, action, Time.GetUtcNow(), ScheduleClock.Start(trigger, Time.GetUtcNow(), TimeZoneInfo.Utc));

        public ValueTask DisposeAsync() => Agent.DisposeAsync();
    }

    private static readonly ScheduleAction Lock = new("system", Name: "lock");
    private static readonly ScheduleAction Sleep = new("system", Name: "sleep");
    private static DateTimeOffset T(string iso) => DateTimeOffset.Parse(iso, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Friday 2026-11-20, 12:00 UTC.</summary>
    private static async Task<Setup> StartAsync()
    {
        ScheduleRunner.Zone = TimeZoneInfo.Utc;
        var time = new ManualTimeProvider(T("2026-11-20T12:00:00Z"));
        var system = new FakeSystemActions();
        var agent = await TestAgent.StartAsync(time: time, configureServices: s =>
        {
            s.AddSingleton<ISystemActions>(system);
            s.AddSingleton<IPowerRequest>(new FakePowerRequest());
            s.AddSingleton<IWindowAutomation>(new FakeWindows());
            s.AddSingleton<IInputInjector>(new FakeInjector());
        });
        var allowlist = agent.Service<AllowlistStore>();
        foreach (var c in new[] { Capability.Schedules, Capability.Lock, Capability.Sleep }) allowlist.SetCapability(c, true);
        return new Setup(agent, time, system);
    }

    // ---- after ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task After_runs_each_time_the_other_schedule_has_run_and_waits_in_between()
    {
        await using var s = await StartAsync();
        var a = s.Add(new ScheduleTrigger("every", Seconds: 60), Lock);
        var b = s.Add(new ScheduleTrigger("after", Seconds: 30, ScheduleId: a.Id), Sleep);
        Assert.Null(b.NextRun);

        s.Pass(60);
        Assert.Equal(1, s.Count("lock"));
        Assert.Equal(T("2026-11-20T12:01:30Z"), s.Find(b).NextRun);
        s.Pass(30);
        Assert.Equal(1, s.Count("sleep"));
        Assert.True(s.Find(b).Enabled); // waits for the next one rather than ending
        Assert.Null(s.Find(b).NextRun);

        s.Pass(60);
        Assert.Equal(2, s.Count("sleep"));
    }

    [Fact]
    public async Task Only_if_it_worked_ignores_a_failed_run()
    {
        await using var s = await StartAsync();
        var a = s.Add(new ScheduleTrigger("every", Seconds: 60), Lock);
        var b = s.Add(new ScheduleTrigger("after", ScheduleId: a.Id, OnlyIfOk: true), Sleep);
        var chains = s.Agent.Service<ScheduleChains>();

        chains.Finished(a.Id, "fail: control not on screen (step 2)", s.Time.GetUtcNow());
        Assert.Null(s.Find(b).NextRun);
        chains.Finished(a.Id, "ok", s.Time.GetUtcNow());
        Assert.Equal(s.Time.GetUtcNow(), s.Find(b).NextRun);
    }

    [Fact]
    public async Task A_workflow_counts_as_run_when_it_finishes()
    {
        await using var s = await StartAsync();
        var steps = new[] { new WorkflowStep("wait", Seconds: 20), new WorkflowStep("do", Action: Lock) };
        var a = s.Add(new ScheduleTrigger("delay", Seconds: 10), new ScheduleAction("workflow", Steps: steps));
        var b = s.Add(new ScheduleTrigger("after", ScheduleId: a.Id), Sleep);

        s.Pass(15); // started, still waiting
        Assert.Null(s.Find(b).NextRun);
        s.Pass(20);
        Assert.Equal(1, s.Count("lock"));
        s.Pass(2);
        Assert.Equal(1, s.Count("sleep"));
    }

    // ---- before ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Before_runs_ahead_of_each_run_of_the_other_schedule()
    {
        await using var s = await StartAsync();
        var a = s.Add(new ScheduleTrigger("at", Time: "13:00", Daily: true), Lock);
        var b = s.Add(new ScheduleTrigger("before", Seconds: 300, ScheduleId: a.Id), Sleep);

        s.Pass(1);
        Assert.Equal(T("2026-11-20T12:55:00Z"), s.Find(b).NextRun);
        s.Pass(55 * 60);
        Assert.Equal(1, s.Count("sleep"));
        Assert.Equal(0, s.Count("lock"));
        s.Pass(5 * 60);
        Assert.Equal(1, s.Count("lock"));
        s.Pass(1);
        Assert.Equal(T("2026-11-21T12:55:00Z"), s.Find(b).NextRun);
        Assert.Equal(1, s.Count("sleep"));
    }

    [Fact]
    public async Task Before_waits_when_the_other_run_is_too_close_or_paused()
    {
        await using var s = await StartAsync();
        var a = s.Add(new ScheduleTrigger("at", Time: "12:03", Daily: true), Lock);
        var b = s.Add(new ScheduleTrigger("before", Seconds: 300, ScheduleId: a.Id), Sleep);
        s.Pass(1);
        Assert.Null(s.Find(b).NextRun); // 12:58 isn't possible any more
        Assert.True(s.Find(b).Enabled);
        s.Pass(200);
        Assert.Equal(0, s.Count("sleep"));
        Assert.Equal(T("2026-11-21T11:58:00Z"), s.Find(b).NextRun); // tomorrow's is far enough ahead

        s.Store.Pause(a.Id);
        s.Pass(1);
        Assert.Null(s.Find(b).NextRun);
    }

    // ---- skip -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Skipping_moves_the_next_run_past_the_skipped_days()
    {
        await using var s = await StartAsync();
        var every = s.Add(new ScheduleTrigger("every", Seconds: 600), Lock);
        var daily = s.Add(new ScheduleTrigger("at", Time: "09:00", Days: [1, 2, 3, 4, 5]), Lock); // weekdays
        var session = s.Agent.SignInDirect();

        using var today = await s.Agent.SendAsync(Post(s, session, $"/api/schedules/{every.Id}/skip", """{"days":1}""", approved: false));
        Assert.Equal(HttpStatusCode.OK, today.StatusCode);
        Assert.Equal(T("2026-11-21T00:00:00Z"), s.Find(every).SkipUntil);
        Assert.Equal(T("2026-11-21T00:00:00Z"), s.Find(every).NextRun);

        using var monday = await s.Agent.SendAsync(Post(s, session, $"/api/schedules/{daily.Id}/skip", """{"days":4}""", approved: false));
        Assert.Equal(T("2026-11-24T09:00:00Z"), s.Find(daily).NextRun); // Tuesday: Monday skipped too

        // Stopping a skip puts runs back, so it needs Face ID.
        using var refused = await s.Agent.SendAsync(Post(s, session, $"/api/schedules/{daily.Id}/unskip", "{}", approved: false));
        using var undone = await s.Agent.SendAsync(Post(s, session, $"/api/schedules/{daily.Id}/unskip", "{}", approved: true));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, undone.StatusCode);
        Assert.Null(s.Find(daily).SkipUntil);
        Assert.Equal(T("2026-11-23T09:00:00Z"), s.Find(daily).NextRun);
    }

    [Fact]
    public async Task One_offs_and_paused_schedules_cannot_be_skipped()
    {
        await using var s = await StartAsync();
        var once = s.Add(new ScheduleTrigger("delay", Seconds: 600), Lock);
        var paused = s.Add(new ScheduleTrigger("every", Seconds: 600), Lock);
        s.Store.Pause(paused.Id);
        var session = s.Agent.SignInDirect();
        using var a = await s.Agent.SendAsync(Post(s, session, $"/api/schedules/{once.Id}/skip", """{"days":1}""", approved: false));
        using var b = await s.Agent.SendAsync(Post(s, session, $"/api/schedules/{paused.Id}/skip", """{"days":1}""", approved: false));
        using var c = await s.Agent.SendAsync(Post(s, session, $"/api/schedules/{once.Id}/skip", """{"days":9}""", approved: false));
        Assert.Equal(HttpStatusCode.Conflict, a.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, b.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, c.StatusCode);
    }

    [Fact]
    public async Task A_skipped_chained_schedule_ignores_runs_until_the_skip_ends()
    {
        await using var s = await StartAsync();
        var a = s.Add(new ScheduleTrigger("every", Seconds: 60), Lock);
        var b = s.Add(new ScheduleTrigger("after", ScheduleId: a.Id), Sleep);
        s.Store.Skip(b.Id, T("2026-11-21T00:00:00Z"), null);
        s.Pass(180);
        Assert.Equal(3, s.Count("lock"));
        Assert.Equal(0, s.Count("sleep"));
    }

    // ---- API ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Chains_must_point_at_a_schedule_and_keep_it_from_being_deleted()
    {
        await using var s = await StartAsync();
        var session = s.Agent.SignInDirect();
        const string missing = """{"label":"B","trigger":{"kind":"after","scheduleId":"nope"},"action":{"kind":"system","name":"sleep"}}""";
        using var bad = await s.Agent.SendAsync(Post(s, session, "/api/schedules", missing, approved: true));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var a = s.Add(new ScheduleTrigger("every", Seconds: 60), Lock, "A");
        var good = $$$"""{"label":"B","trigger":{"kind":"before","seconds":60,"scheduleId":"{{{a.Id}}}"},"action":{"kind":"system","name":"sleep"}}""";
        using var created = await s.Agent.SendAsync(Post(s, session, "/api/schedules", good, approved: true));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.Null(s.Store.All().Single(x => x.Label == "B").NextRun);

        using var blocked = await s.Agent.SendAsync(Post(s, session, $"/api/schedules/{a.Id}/delete", "{}", approved: false));
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("\"B\"", await blocked.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Chained_triggers_are_checked()
    {
        ScheduleAction a = new("system", Name: "lock");
        string? Check(ScheduleTrigger t) => ScheduleRules.Invalid(new ScheduleRequest("x", t, a));
        Assert.Null(Check(new ScheduleTrigger("after", ScheduleId: "a")));
        Assert.Null(Check(new ScheduleTrigger("before", Seconds: 60, ScheduleId: "a")));
        Assert.NotNull(Check(new ScheduleTrigger("after")));
        Assert.NotNull(Check(new ScheduleTrigger("before", ScheduleId: "a"))); // needs how long before
        Assert.NotNull(Check(new ScheduleTrigger("after", ScheduleId: "a", Days: [1])));
        Assert.NotNull(Check(new ScheduleTrigger("every", Seconds: 60, ScheduleId: "a")));
    }

    private static HttpRequestMessage Post(Setup s, string session, string path, string body, bool approved)
    {
        var request = TestAgent.Remote(HttpMethod.Post, path, session: session, content: new StringContent(body, Encoding.UTF8, "application/json"));
        if (approved)
        {
            var id = s.Agent.Service<SessionStore>().Validate(session)!.Id;
            request.Headers.Add(StepUpGrants.Header, s.Agent.Service<StepUpGrants>().Issue(
                new StepUpBinding(id, "POST", path, StepUpGrants.BodyHash(Encoding.UTF8.GetBytes(body)))));
        }
        return request;
    }
}
