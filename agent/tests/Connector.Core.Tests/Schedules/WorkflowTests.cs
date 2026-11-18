using System.Net;
using System.Text;
using System.Text.Json;
using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Connector.Core.Hosting;
using Connector.Core.Input;
using Connector.Core.Machine;
using Connector.Core.Phone;
using Connector.Core.Power;
using Connector.Core.Schedules;
using Connector.Core.Tests.Input;
using Connector.Core.Tests.Machine;
using Connector.Core.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace Connector.Core.Tests.Schedules;

public class WorkflowRuleTests
{
    private static readonly Dictionary<string, Workflow> Library = [];
    private static Workflow? Find(string id) => Library.GetValueOrDefault(id);
    private static List<WorkflowStep> Parse(string json) => JsonSerializer.Deserialize<List<WorkflowStep>>(json, JsonSerializerOptions.Web)!;

    [Theory]
    [InlineData("""[{"kind":"wait","seconds":5}]""", null)]
    [InlineData("""[{"kind":"if","when":{"kind":"locked","not":true},"then":[{"kind":"do","action":{"kind":"system","name":"lock"}}]}]""", null)]
    [InlineData("""[{"kind":"repeat","times":3,"steps":[{"kind":"wait","seconds":1}],"when":{"kind":"time","from":"09:00","to":"17:00"}}]""", null)]
    [InlineData("""[{"kind":"later","trigger":{"kind":"delay","seconds":60},"steps":[{"kind":"stop"}]}]""", null)]
    [InlineData("""[]""", "bad-step")]
    [InlineData("""[{"kind":"wait","seconds":0}]""", "bad-step")]
    [InlineData("""[{"kind":"wait","seconds":90000}]""", "bad-step")]
    [InlineData("""[{"kind":"repeat","times":1001,"steps":[{"kind":"stop"}]}]""", "bad-step")]
    [InlineData("""[{"kind":"repeat","times":2,"steps":[]}]""", "bad-step")]
    [InlineData("""[{"kind":"if","when":{"kind":"weather"}}]""", "bad-step")]
    [InlineData("""[{"kind":"if","when":{"kind":"days","days":[1,1]}}]""", "bad-step")]
    [InlineData("""[{"kind":"if","when":{"kind":"control","appId":"a","expect":{"type":"Button","name":"x","ancestorPath":""},"test":"value-is"}}]""", "bad-step")]
    [InlineData("""[{"kind":"later","trigger":{"kind":"every","seconds":60},"steps":[{"kind":"stop"}]}]""", "bad-step")]
    [InlineData("""[{"kind":"later","trigger":{"kind":"at","time":"09:00","daily":true},"steps":[{"kind":"stop"}]}]""", "bad-step")]
    [InlineData("""[{"kind":"do","action":{"kind":"workflow","workflowId":"x"}}]""", "bad-step")]
    [InlineData("""[{"kind":"run","workflowId":"nope"}]""", "missing-workflow")]
    [InlineData("""[{"kind":"teleport"}]""", "bad-step")]
    public void Steps_are_checked(string json, string? expected) => Assert.Equal(expected, WorkflowRules.Invalid(Parse(json), Find));

    [Fact]
    public void Size_and_depth_are_limited()
    {
        var many = Enumerable.Repeat(new WorkflowStep("stop"), 201).ToList();
        Assert.Equal("too-big", WorkflowRules.Invalid(many, Find));

        IReadOnlyList<WorkflowStep> deep = [new WorkflowStep("stop")];
        for (var i = 0; i < 9; i++) deep = [new WorkflowStep("repeat", Times: 2, Steps: deep)];
        Assert.Equal("too-deep", WorkflowRules.Invalid(deep, Find));
    }

    [Fact]
    public void A_workflow_cant_run_itself()
    {
        var now = DateTimeOffset.UnixEpoch;
        var lib = new Dictionary<string, Workflow>
        {
            ["a"] = new("a", "A", [new WorkflowStep("run", WorkflowId: "b")], now, now),
            ["b"] = new("b", "B", [new WorkflowStep("wait", Seconds: 1)], now, now),
        };
        // b → a while a → b already: a loop.
        Assert.Equal("loop", WorkflowRules.Invalid([new WorkflowStep("run", WorkflowId: "a")], lib.GetValueOrDefault, selfId: "b"));
        Assert.Equal("loop", WorkflowRules.Invalid([new WorkflowStep("run", WorkflowId: "a")], lib.GetValueOrDefault, selfId: "a"));
        Assert.Null(WorkflowRules.Invalid([new WorkflowStep("run", WorkflowId: "a"), new WorkflowStep("run", WorkflowId: "b")], lib.GetValueOrDefault));
    }

    [Theory]
    [InlineData(9, true)]
    [InlineData(17, false)]
    [InlineData(23, true)]
    [InlineData(3, true)]
    [InlineData(6, false)]
    public void Time_windows_can_wrap_midnight(int hour, bool inside)
    {
        var night = LaptopActions.InWindow(TimeSpan.FromHours(hour), TimeSpan.FromHours(22), TimeSpan.FromHours(6));
        var day = LaptopActions.InWindow(TimeSpan.FromHours(hour), TimeSpan.FromHours(8), TimeSpan.FromHours(10));
        Assert.Equal(inside, night || day);
    }
}

public class WorkflowRunTests
{
    private static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    private sealed record Setup(TestAgent Agent, ManualTimeProvider Time, FakeSystemActions System, FakeWindows Windows, FakeInjector Input) : IAsyncDisposable
    {
        public WorkflowEngine Engine => Agent.Service<WorkflowEngine>();
        public WorkflowStore Library => Agent.Service<WorkflowStore>();
        public ScheduleStore Schedules => Agent.Service<ScheduleStore>();
        public ScheduleRunner Runner => Agent.Service<ScheduleRunner>();
        public AllowlistStore Allowlist => Agent.Service<AllowlistStore>();

        /// <summary>Lets <paramref name="seconds"/> pass, one tick a second, like the real loop.</summary>
        public void Pass(int seconds)
        {
            for (var i = 0; i < seconds; i++)
            {
                Time.Advance(TimeSpan.FromSeconds(1));
                Runner.RunDue();
                Engine.Tick();
            }
        }

        public ValueTask DisposeAsync() => Agent.DisposeAsync();
    }

    private static async Task<Setup> StartAsync(bool locked = false, params Capability[] allowed)
    {
        ScheduleRunner.Zone = TimeZoneInfo.Utc;
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero)); // a Wednesday
        var system = new FakeSystemActions();
        var windows = new FakeWindows();
        var input = new FakeInjector(); // never type or click on the machine running the tests
        var agent = await TestAgent.StartAsync(time: time, locked: locked, configureServices: s =>
        {
            s.AddSingleton<ISystemActions>(system);
            s.AddSingleton<IPowerRequest>(new FakePowerRequest());
            s.AddSingleton<IWindowAutomation>(windows);
            s.AddSingleton<IInputInjector>(input);
        });
        var allowlist = agent.Service<AllowlistStore>();
        allowlist.SetCapability(Capability.Schedules, true);
        foreach (var c in allowed) allowlist.SetCapability(c, true);
        return new Setup(agent, time, system, windows, input);
    }

    private static List<WorkflowStep> Steps(string json) => JsonSerializer.Deserialize<List<WorkflowStep>>(json, JsonSerializerOptions.Web)!;

    private static string LastEnd(Setup s) => s.Agent.Service<AuditLog>().Recent().First(e => e.Action == "workflow.end").Result;

    [Fact]
    public async Task Steps_run_in_order_with_waits_between()
    {
        await using var s = await StartAsync(allowed: [Capability.KeepAwake, Capability.Lock]);
        s.Engine.Start("Morning", Steps("""
            [{"kind":"do","action":{"kind":"system","name":"keep-awake-on"}},
             {"kind":"wait","seconds":10},
             {"kind":"do","action":{"kind":"system","name":"lock"}}]
            """), null);

        Assert.Empty(s.System.Calls); // keep awake isn't a system call; the lock waits 10 s
        s.Pass(9);
        Assert.Empty(s.System.Calls);
        Assert.Single(s.Engine.Runs());
        Assert.Equal("waiting", s.Engine.Runs()[0].State);
        s.Pass(1);
        Assert.Equal(["lock"], s.System.Calls);
        Assert.Empty(s.Engine.Runs());
        Assert.Equal("ok", LastEnd(s));
    }

    [Fact]
    public async Task If_else_and_repeat_with_a_condition()
    {
        await using var s = await StartAsync(allowed: Capability.Lock);
        s.Engine.Start("Branch", Steps("""
            [{"kind":"if","when":{"kind":"days","days":[3]},
              "then":[{"kind":"repeat","times":3,"steps":[{"kind":"do","action":{"kind":"system","name":"lock"}}]}],
              "else":[{"kind":"do","action":{"kind":"system","name":"sleep"}}]}]
            """), null);

        Assert.Equal(["lock", "lock", "lock"], s.System.Calls);
    }

    [Fact]
    public async Task Repeat_while_stops_when_the_condition_ends()
    {
        await using var s = await StartAsync(allowed: Capability.Lock);
        // Every 30 min while it's before 13:00 → at 12:00, 12:30 (13:00 is outside).
        s.Engine.Start("Until one", Steps("""
            [{"kind":"repeat","times":100,"when":{"kind":"time","from":"00:00","to":"13:00"},
              "steps":[{"kind":"do","action":{"kind":"system","name":"lock"}},{"kind":"wait","seconds":1800}]}]
            """), null);

        s.Pass(3700);
        Assert.Equal(2, s.System.Calls.Count);
        Assert.Empty(s.Engine.Runs());
    }

    [Fact]
    public async Task A_failing_step_ends_the_run_unless_optional_and_last_ok_sees_it()
    {
        await using var s = await StartAsync(allowed: Capability.Lock);
        var app = s.Allowlist.AddApp(new AppIdentity(AppKind.Unpackaged, "Fake", @"C:\fake\fake.exe"));
        s.Runner.WindowsOf = _ => [new IntPtr(42)];
        var press = $$$"""{"kind":"control","appId":"{{{app.Id}}}","expect":{"type":"Button","name":"Go","ancestorPath":"Main"},"action":"invoke"}""";

        s.Engine.Start("Hard", Steps($$$"""[{"kind":"do","action":{{{press}}}},{"kind":"do","action":{"kind":"system","name":"lock"}}]"""), null);
        Assert.Empty(s.System.Calls);
        Assert.Equal("fail: control not on screen (step 1)", LastEnd(s));

        s.Engine.Start("Soft", Steps($$$"""
            [{"kind":"do","optional":true,"action":{{{press}}}},
             {"kind":"if","when":{"kind":"last-ok","not":true},"then":[{"kind":"do","action":{"kind":"system","name":"lock"}}]}]
            """), null);
        Assert.Equal(["lock"], s.System.Calls);
        Assert.Equal("ok", LastEnd(s));
    }

    [Fact]
    public async Task Wait_until_a_control_appears_then_press_it()
    {
        await using var s = await StartAsync();
        var app = s.Allowlist.AddApp(new AppIdentity(AppKind.Unpackaged, "Fake", @"C:\fake\fake.exe"));
        s.Runner.WindowsOf = _ => [new IntPtr(42)];
        var expect = """{"type":"Button","name":"Clock out","ancestorPath":"Main"}""";

        s.Engine.Start("Clock out", Steps($$$"""
            [{"kind":"wait-until","seconds":60,"when":{"kind":"control","appId":"{{{app.Id}}}","expect":{{{expect}}},"test":"enabled"}},
             {"kind":"do","action":{"kind":"control","appId":"{{{app.Id}}}","expect":{{{expect}}},"action":"invoke"}}]
            """), null);
        s.Pass(5);
        Assert.Empty(s.Windows.Acted);
        Assert.Equal("waiting-for", s.Engine.Runs()[0].State);

        s.Windows.Controls.Add(new ControlView("b1", "Button", "Clock out", "Main", ["invoke"], true));
        s.Pass(1);
        Assert.Equal(["42:b1:invoke:"], s.Windows.Acted);
        Assert.Empty(s.Engine.Runs());
    }

    [Fact]
    public async Task Waiting_gives_up_and_two_matches_are_never_guessed()
    {
        await using var s = await StartAsync();
        var app = s.Allowlist.AddApp(new AppIdentity(AppKind.Unpackaged, "Fake", @"C:\fake\fake.exe"));
        s.Runner.WindowsOf = _ => [new IntPtr(42)];
        s.Engine.Start("Give up", Steps($$$"""[{"kind":"wait-until","seconds":3,"when":{"kind":"app-running","appId":"{{{app.Id}}}","not":true}}]"""), null);
        s.Pass(3);
        Assert.Equal("fail: gave up waiting (step 1)", LastEnd(s));

        s.Windows.Controls.Add(new ControlView("a", "CheckBox", "Sync", "Main", ["toggle"], true, Toggled: true));
        s.Windows.Controls.Add(new ControlView("b", "CheckBox", "Sync", "Main", ["toggle"], true, Toggled: false));
        s.Engine.Start("Ambiguous", Steps($$$"""
            [{"kind":"if","when":{"kind":"control","appId":"{{{app.Id}}}","expect":{"type":"CheckBox","name":"Sync","ancestorPath":"Main"},"test":"on"}}]
            """), null);
        Assert.Equal("fail: more than one matching control (step 1)", LastEnd(s));
    }

    [Fact]
    public async Task Saved_workflows_run_inside_others()
    {
        await using var s = await StartAsync(allowed: Capability.Lock);
        var inner = s.Library.Add("Lock twice", Steps("""[{"kind":"do","action":{"kind":"system","name":"lock"}},{"kind":"do","action":{"kind":"system","name":"lock"}}]"""), s.Time.GetUtcNow());
        s.Engine.Start("Outer", Steps($$$"""[{"kind":"run","workflowId":"{{{inner.Id}}}"},{"kind":"run","workflowId":"{{{inner.Id}}}"}]"""), null);
        Assert.Equal(4, s.System.Calls.Count);
    }

    [Fact]
    public async Task A_schedule_inside_a_schedule()
    {
        await using var s = await StartAsync(allowed: Capability.Lock);
        s.Engine.Start("Parent", Steps("""
            [{"kind":"later","trigger":{"kind":"delay","seconds":60},"steps":[{"kind":"do","action":{"kind":"system","name":"lock"}}]},
             {"kind":"do","action":{"kind":"system","name":"keep-awake-on"}}]
            """), null);

        var child = Assert.Single(s.Schedules.All());
        Assert.Equal("Parent → later", child.Label);
        Assert.Empty(s.System.Calls);

        s.Pass(60);
        Assert.Equal(["lock"], s.System.Calls);
        Assert.Equal("ok", s.Schedules.Find(child.Id)!.LastResult); // "running" was replaced by the result
    }

    [Fact]
    public async Task A_scheduled_workflow_is_skipped_while_its_last_run_is_still_going()
    {
        await using var s = await StartAsync(allowed: Capability.Lock);
        var trigger = new ScheduleTrigger("every", Seconds: 10);
        var schedule = s.Schedules.Add("Slow", trigger,
            new ScheduleAction("workflow", Steps: Steps("""[{"kind":"do","action":{"kind":"system","name":"lock"}},{"kind":"wait","seconds":25}]""")),
            s.Time.GetUtcNow(), s.Time.GetUtcNow().AddSeconds(10));

        s.Pass(10);
        Assert.Equal("running", s.Schedules.Find(schedule.Id)!.LastResult);
        s.Pass(10);
        Assert.Equal("skipped: still running", s.Schedules.Find(schedule.Id)!.LastResult);
        Assert.Single(s.System.Calls);
    }

    [Theory]
    [InlineData("paused")]
    [InlineData("schedules-off")]
    [InlineData("permission-gone")]
    public async Task Runs_stop_when_permission_goes(string why)
    {
        await using var s = await StartAsync(allowed: Capability.Lock);
        s.Engine.Start("Later lock", Steps("""[{"kind":"wait","seconds":5},{"kind":"do","action":{"kind":"system","name":"lock"}}]"""), null);
        switch (why)
        {
            case "paused": s.Agent.Service<RemoteAccessState>().SetPaused(true); break;
            case "schedules-off": s.Allowlist.SetCapability(Capability.Schedules, false); break;
            default: s.Allowlist.SetCapability(Capability.Lock, false); break;
        }
        s.Pass(5);
        Assert.Empty(s.System.Calls);
        Assert.Empty(s.Engine.Runs());
        Assert.StartsWith(why == "permission-gone" ? "skipped: no longer allowed" : "stopped", LastEnd(s));
    }

    [Fact]
    public async Task Endless_loops_end_and_at_most_five_run_at_once()
    {
        await using var s = await StartAsync();
        var spin = Steps("""[{"kind":"repeat","times":1000,"steps":[{"kind":"repeat","times":1000,"steps":[{"kind":"if","when":{"kind":"locked"}}]}]}]""");
        for (var i = 0; i < WorkflowEngine.MaxRuns; i++) Assert.NotNull(s.Engine.Start("Spin", spin, null));
        Assert.Null(s.Engine.Start("One too many", spin, null));

        s.Pass(1000);
        Assert.Empty(s.Engine.Runs());
        Assert.Contains("more than", LastEnd(s));
    }

    [Fact]
    public async Task Typed_text_in_a_workflow_is_never_logged()
    {
        await using var s = await StartAsync(allowed: Capability.RemoteInput);
        s.Engine.Start("Type", Steps("""[{"kind":"do","action":{"kind":"type","value":"hunter2"}}]"""), null);
        Assert.NotEmpty(s.Input.Sent);
        Assert.DoesNotContain(s.Agent.Service<AuditLog>().Recent(), e => $"{e.Target}{e.Result}".Contains("hunter2", StringComparison.Ordinal));
    }

    // ---- API ----------------------------------------------------------------------------------------------

    private static HttpRequestMessage Post(Setup s, string session, string path, string body, bool approved)
    {
        var request = TestAgent.Remote(HttpMethod.Post, path, session: session, content: Body(body));
        if (approved)
        {
            var id = s.Agent.Service<SessionStore>().Validate(session)!.Id;
            request.Headers.Add(StepUpGrants.Header, s.Agent.Service<StepUpGrants>().Issue(
                new StepUpBinding(id, "POST", path, StepUpGrants.BodyHash(Encoding.UTF8.GetBytes(body)))));
        }
        return request;
    }

    private const string LockFlow = """{"name":"Lock","steps":[{"kind":"do","action":{"kind":"system","name":"lock"}}]}""";

    [Fact]
    public async Task Saving_needs_face_id_and_allowed_actions()
    {
        await using var s = await StartAsync();
        var session = s.Agent.SignInDirect();

        using var notAllowed = await s.Agent.SendAsync(Post(s, session, "/api/workflows", LockFlow, approved: true));
        Assert.Equal(HttpStatusCode.NotFound, notAllowed.StatusCode);

        s.Allowlist.SetCapability(Capability.Lock, true);
        using var noFaceId = await s.Agent.SendAsync(Post(s, session, "/api/workflows", LockFlow, approved: false));
        using var saved = await s.Agent.SendAsync(Post(s, session, "/api/workflows", LockFlow, approved: true));
        Assert.Equal(HttpStatusCode.Forbidden, noFaceId.StatusCode);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal("Lock", Assert.Single(s.Library.All()).Name);
    }

    [Fact]
    public async Task Bad_keys_inside_a_workflow_are_refused()
    {
        await using var s = await StartAsync(allowed: Capability.RemoteInput);
        const string body = """{"name":"K","steps":[{"kind":"do","action":{"kind":"key","name":"Hyper"}}]}""";
        using var response = await s.Agent.SendAsync(Post(s, s.Agent.SignInDirect(), "/api/workflows", body, approved: true));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Run_now_and_stop()
    {
        await using var s = await StartAsync(allowed: Capability.Lock);
        var session = s.Agent.SignInDirect();
        const string body = """{"label":"Soon","steps":[{"kind":"wait","seconds":30},{"kind":"do","action":{"kind":"system","name":"lock"}}]}""";

        using var started = await s.Agent.SendAsync(Post(s, session, "/api/workflows/run", body, approved: true));
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var runId = JsonDocument.Parse(await started.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.GetProperty("runId").GetString()!;

        using var stopped = await s.Agent.SendAsync(TestAgent.Remote(HttpMethod.Post, $"/api/workflows/runs/{runId}/stop", session: session, content: Body("{}")));
        Assert.Equal(HttpStatusCode.OK, stopped.StatusCode);
        s.Pass(30);
        Assert.Empty(s.System.Calls);
        Assert.Equal("stopped: from the phone", LastEnd(s));
    }

    [Fact]
    public async Task A_workflow_in_use_cant_be_deleted()
    {
        await using var s = await StartAsync(allowed: Capability.Lock);
        var w = s.Library.Add("Lock", Steps("""[{"kind":"do","action":{"kind":"system","name":"lock"}}]"""), s.Time.GetUtcNow());
        s.Schedules.Add("Nightly", new ScheduleTrigger("at", Time: "23:00", Daily: true), new ScheduleAction("workflow", WorkflowId: w.Id), s.Time.GetUtcNow(), s.Time.GetUtcNow().AddHours(11));
        var session = s.Agent.SignInDirect();

        using var refused = await s.Agent.SendAsync(TestAgent.Remote(HttpMethod.Post, $"/api/workflows/{w.Id}/delete", session: session, content: Body("{}")));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("Nightly", await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_workflow_schedule_is_checked_deeply()
    {
        await using var s = await StartAsync(); // lock not allowed
        const string body = """{"label":"W","trigger":{"kind":"delay","seconds":5},"action":{"kind":"workflow","steps":[{"kind":"do","action":{"kind":"system","name":"lock"}}]}}""";
        using var response = await s.Agent.SendAsync(Post(s, s.Agent.SignInDirect(), "/api/schedules", body, approved: true));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("GET", "/api/workflows")]
    [InlineData("GET", "/api/workflows/runs")]
    [InlineData("POST", "/api/workflows")]
    [InlineData("POST", "/api/workflows/x")]
    [InlineData("POST", "/api/workflows/x/delete")]
    [InlineData("POST", "/api/workflows/run")]
    [InlineData("POST", "/api/workflows/runs/x/stop")]
    public async Task Everything_is_404_while_schedules_are_off(string method, string path)
    {
        await using var s = await StartAsync();
        s.Allowlist.SetCapability(Capability.Schedules, false);
        using var response = await s.Agent.SendAsync(TestAgent.Remote(new HttpMethod(method), path, session: s.Agent.SignInDirect(),
            content: method == "POST" ? Body("{}") : null));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
