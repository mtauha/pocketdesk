using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Connector.Core.Allowlist;
using Connector.Core.Audit;
using Connector.Core.Auth;
using Connector.Core.Hosting;
using Connector.Core.Input;
using Connector.Core.Machine;
using Connector.Core.Tests.Input;
using Connector.Core.Power;
using Connector.Core.Schedules;
using Connector.Core.Tests.Machine;
using Connector.Core.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace Connector.Core.Tests.Schedules;

/// <summary>A window with whatever controls the test puts on it. Records actions instead of pressing anything.</summary>
internal sealed class FakeWindows : IWindowAutomation
{
    public List<ControlView> Controls { get; } = [];
    public ConcurrentQueue<string> Acted { get; } = new();

    public WindowSnapshot Snapshot(IntPtr window) => new(window.ToString(), "Fake", ["text"], Controls);

    public ActionResult Act(IntPtr window, string controlId, string action, ActionRequest request)
    {
        Acted.Enqueue($"{window}:{controlId}:{action}:{request.Value}");
        return new ActionResult(ActionOutcome.Done, Snapshot(window));
    }

    public void RestoreWithoutActivating(IntPtr window) { }
    public void BringToFront(IntPtr window) { }
}

public class ScheduleClockTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly DateTimeOffset Noon = new(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Delay_and_every_start_from_now() =>
        Assert.Equal(Noon.AddSeconds(90), ScheduleClock.First(new ScheduleTrigger("delay", Seconds: 90), Noon, Utc));

    [Theory]
    [InlineData("18:30:00", "2026-11-18T18:30:00Z")]
    [InlineData("08:15", "2026-11-19T08:15:00Z")]
    [InlineData("12:00:00", "2026-11-19T12:00:00Z")] // exactly now → tomorrow
    public void A_clock_time_is_its_next_occurrence(string time, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            ScheduleClock.First(new ScheduleTrigger("at", Time: time), Noon, Utc));

    [Fact]
    public void One_shots_end_after_running()
    {
        Assert.Null(ScheduleClock.After(new ScheduleTrigger("delay", Seconds: 5), Noon, Noon, Utc));
        Assert.Null(ScheduleClock.After(new ScheduleTrigger("at", Time: "12:00"), Noon, Noon, Utc));
    }

    [Fact]
    public void Daily_moves_to_tomorrow() =>
        Assert.Equal(Noon.AddDays(1), ScheduleClock.After(new ScheduleTrigger("at", Time: "12:00:00", Daily: true), Noon, Noon.AddSeconds(2), Utc));

    [Fact]
    public void Every_keeps_its_rhythm_but_never_catches_up_in_a_burst()
    {
        var t = new ScheduleTrigger("every", Seconds: 60);
        Assert.Equal(Noon.AddSeconds(60), ScheduleClock.After(t, Noon, Noon.AddSeconds(3), Utc));
        Assert.Equal(Noon.AddHours(5).AddSeconds(60), ScheduleClock.After(t, Noon, Noon.AddHours(5), Utc));
    }

    [Theory]
    [InlineData("""{"kind":"every","seconds":5}""")]
    [InlineData("""{"kind":"delay","seconds":0}""")]
    [InlineData("""{"kind":"delay","seconds":700000}""")]
    [InlineData("""{"kind":"at","time":"25:00"}""")]
    [InlineData("""{"kind":"at"}""")]
    [InlineData("""{"kind":"cron","seconds":60}""")]
    public void Bad_triggers_are_refused(string trigger)
    {
        var t = JsonSerializer.Deserialize<ScheduleTrigger>(trigger, JsonSerializerOptions.Web)!;
        Assert.Equal("bad-trigger", ScheduleRules.Invalid(new ScheduleRequest("x", t, new ScheduleAction("system", Name: "lock"))));
    }

    [Theory]
    [InlineData("""{"kind":"system","name":"format-disk"}""")]
    [InlineData("""{"kind":"control","appId":"a","expect":{"type":"Button","name":"Go","ancestorPath":""},"action":"delete"}""")]
    [InlineData("""{"kind":"control","appId":"a","expect":{"type":"Edit","name":"Prompt","ancestorPath":""},"action":"set-value"}""")]
    [InlineData("""{"kind":"control","appId":"a","action":"invoke"}""")]
    [InlineData("""{"kind":"type-text","value":"x"}""")]
    public void Bad_actions_are_refused(string action)
    {
        var a = JsonSerializer.Deserialize<ScheduleAction>(action, JsonSerializerOptions.Web)!;
        Assert.Equal("bad-action", ScheduleRules.Invalid(new ScheduleRequest("x", new ScheduleTrigger("delay", Seconds: 5), a)));
    }
}

public class ScheduleRunTests
{
    private static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    private sealed record Setup(TestAgent Agent, ManualTimeProvider Time, FakeSystemActions System, FakeWindows Windows, FakeInjector Input) : IAsyncDisposable
    {
        public ScheduleStore Store => Agent.Service<ScheduleStore>();
        public ScheduleRunner Runner => Agent.Service<ScheduleRunner>();
        public ValueTask DisposeAsync() => Agent.DisposeAsync();
    }

    private static async Task<Setup> StartAsync(params Capability[] allowed) => await StartAsync(locked: false, allowed);

    private static async Task<Setup> StartAsync(bool locked, params Capability[] allowed)
    {
        ScheduleRunner.Zone = TimeZoneInfo.Utc;
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero));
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

    private static Schedule Add(Setup s, ScheduleTrigger trigger, ScheduleAction action, string label = "Test") =>
        s.Store.Add(label, trigger, action, s.Time.GetUtcNow(), ScheduleClock.First(trigger, s.Time.GetUtcNow(), TimeZoneInfo.Utc));

    private static readonly ScheduleAction Lock = new("system", Name: "lock");

    [Fact]
    public async Task A_delayed_action_runs_once_when_due()
    {
        await using var s = await StartAsync(Capability.Lock);
        var schedule = Add(s, new ScheduleTrigger("delay", Seconds: 30), Lock);

        s.Time.Advance(TimeSpan.FromSeconds(29));
        s.Runner.RunDue();
        Assert.Empty(s.System.Calls);

        s.Time.Advance(TimeSpan.FromSeconds(1));
        s.Runner.RunDue();
        s.Time.Advance(TimeSpan.FromSeconds(30));
        s.Runner.RunDue();

        Assert.Equal(["lock"], s.System.Calls);
        var after = s.Store.Find(schedule.Id)!;
        Assert.False(after.Enabled);
        Assert.Null(after.NextRun);
        Assert.Equal("ok", after.LastResult);
        Assert.Equal(1, after.Runs);
        Assert.Contains(s.Agent.Service<AuditLog>().Recent(), e => e.Action == "schedule.run" && e.Target == "Test" && e.Result == "ok");
    }

    [Fact]
    public async Task Every_repeats()
    {
        await using var s = await StartAsync(Capability.Lock);
        var schedule = Add(s, new ScheduleTrigger("every", Seconds: 10), Lock);

        for (var i = 0; i < 3; i++)
        {
            s.Time.Advance(TimeSpan.FromSeconds(10));
            s.Runner.RunDue();
        }

        Assert.Equal(3, s.System.Calls.Count);
        Assert.True(s.Store.Find(schedule.Id)!.Enabled);
    }

    [Fact]
    public async Task A_run_more_than_a_minute_late_is_missed_not_run()
    {
        await using var s = await StartAsync(Capability.Lock);
        var schedule = Add(s, new ScheduleTrigger("delay", Seconds: 10), Lock);

        s.Time.Advance(TimeSpan.FromMinutes(5)); // laptop was asleep
        s.Runner.RunDue();

        Assert.Empty(s.System.Calls);
        Assert.StartsWith("missed", s.Store.Find(schedule.Id)!.LastResult);
        Assert.Equal(0, s.Store.Find(schedule.Id)!.Runs);
    }

    [Theory]
    [InlineData("paused")]
    [InlineData("capability-off")]
    [InlineData("schedules-off")]
    public async Task Nothing_runs_without_permission(string why)
    {
        await using var s = await StartAsync(Capability.Lock);
        var schedule = Add(s, new ScheduleTrigger("delay", Seconds: 10), Lock);
        switch (why)
        {
            case "paused": s.Agent.Service<RemoteAccessState>().SetPaused(true); break;
            case "capability-off": s.Agent.Service<AllowlistStore>().SetCapability(Capability.Lock, false); break;
            default: s.Agent.Service<AllowlistStore>().SetCapability(Capability.Schedules, false); break;
        }

        s.Time.Advance(TimeSpan.FromSeconds(10));
        s.Runner.RunDue();

        Assert.Empty(s.System.Calls);
        Assert.StartsWith("skipped", s.Store.Find(schedule.Id)!.LastResult);
    }

    [Fact]
    public async Task An_app_control_is_found_again_by_its_expectation()
    {
        await using var s = await StartAsync();
        var app = s.Agent.Service<AllowlistStore>().AddApp(new AppIdentity(AppKind.Unpackaged, "Fake", @"C:\fake\fake.exe"));
        s.Runner.WindowsOf = _ => [new IntPtr(42)];
        s.Windows.Controls.Add(new ControlView("new-runtime-id", "Edit", "Prompt", "Main", ["set-value"], true, ""));
        var expect = new ControlExpectation("Edit", "Prompt", "Main");
        var schedule = Add(s, new ScheduleTrigger("delay", Seconds: 5), new ScheduleAction("control", app.Id, expect, "set-value", "secret prompt"));

        s.Time.Advance(TimeSpan.FromSeconds(5));
        s.Runner.RunDue();

        Assert.Equal(["42:new-runtime-id:set-value:secret prompt"], s.Windows.Acted);
        Assert.Equal("ok", s.Store.Find(schedule.Id)!.LastResult);
        Assert.DoesNotContain(s.Agent.Service<AuditLog>().Recent(), e => $"{e.Target}{e.Result}".Contains("secret", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, "fail: control not on screen")]
    [InlineData(2, "fail: more than one matching control")]
    public async Task A_missing_or_ambiguous_control_is_never_pressed(int copies, string result)
    {
        await using var s = await StartAsync();
        var app = s.Agent.Service<AllowlistStore>().AddApp(new AppIdentity(AppKind.Unpackaged, "Fake", @"C:\fake\fake.exe"));
        s.Runner.WindowsOf = _ => [new IntPtr(42)];
        for (var i = 0; i < copies; i++) s.Windows.Controls.Add(new ControlView($"id{i}", "Button", "Delete", "Main", ["invoke"], true));
        var schedule = Add(s, new ScheduleTrigger("delay", Seconds: 5),
            new ScheduleAction("control", app.Id, new ControlExpectation("Button", "Delete", "Main"), "invoke"));

        s.Time.Advance(TimeSpan.FromSeconds(5));
        s.Runner.RunDue();

        Assert.Empty(s.Windows.Acted);
        Assert.Equal(result, s.Store.Find(schedule.Id)!.LastResult);
    }

    // ---- keyboard and mouse (r5.1) ---------------------------------------------------------------------------

    private async Task<string?> RunOnceAsync(Setup s, ScheduleAction action)
    {
        var schedule = Add(s, new ScheduleTrigger("delay", Seconds: 5), action);
        s.Time.Advance(TimeSpan.FromSeconds(5));
        s.Runner.RunDue();
        await Task.CompletedTask;
        return s.Store.Find(schedule.Id)!.LastResult;
    }

    [Fact]
    public async Task Typing_runs_through_the_trackpad_keyboard_and_is_never_logged()
    {
        await using var s = await StartAsync(Capability.RemoteInput);

        var result = await RunOnceAsync(s, new ScheduleAction("type", Value: "hi\nthere"));

        Assert.Equal("ok", result);
        Assert.Equal(new UnicodeUnit('h', true), s.Input.Sent.First());
        Assert.Contains(new VirtualKey(InputKeys.Enter, true), s.Input.Sent);
        Assert.DoesNotContain(s.Agent.Service<AuditLog>().Recent(), e => $"{e.Target}{e.Result}".Contains("there", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Long_text_is_typed_in_full()
    {
        await using var s = await StartAsync(Capability.RemoteInput);

        await RunOnceAsync(s, new ScheduleAction("type", Value: new string('a', 1200)));

        Assert.Equal(2400, s.Input.Sent.Count(e => e is UnicodeUnit));
    }

    [Fact]
    public async Task Shortcuts_clicks_and_scrolls()
    {
        await using var s = await StartAsync(Capability.RemoteInput);

        await RunOnceAsync(s, new ScheduleAction("key", Name: "c", Mods: ["ctrl"]));
        Assert.Equal(
            [new VirtualKey(InputKeys.Control, true), new VirtualKey('C', true), new VirtualKey('C', false), new VirtualKey(InputKeys.Control, false)],
            s.Input.Sent.ToArray());

        while (s.Input.Sent.TryDequeue(out _)) { }
        await RunOnceAsync(s, new ScheduleAction("click", Action: "double", Name: "left"));
        Assert.Equal(4, s.Input.Sent.Count(e => e is PointerButton { Button: MouseButton.Left }));

        while (s.Input.Sent.TryDequeue(out _)) { }
        await RunOnceAsync(s, new ScheduleAction("scroll", Action: "down", Amount: 15));
        Assert.Equal([new WheelTurn(-1200, false), new WheelTurn(-600, false)], s.Input.Sent.ToArray());
    }

    [Fact]
    public async Task Input_is_skipped_while_locked_and_fails_into_an_admin_window()
    {
        await using (var locked = await StartAsync(locked: true, Capability.RemoteInput))
        {
            Assert.Equal("skipped: the laptop is locked", await RunOnceAsync(locked, new ScheduleAction("key", Name: "Enter")));
            Assert.Empty(locked.Input.Sent);
        }

        await using var s = await StartAsync(Capability.RemoteInput);
        s.Input.Elevated = true;
        Assert.Equal("fail: an admin window is in front", await RunOnceAsync(s, new ScheduleAction("key", Name: "Enter")));
        Assert.Empty(s.Input.Sent);
    }

    [Fact]
    public async Task Input_needs_mouse_and_keyboard_allowed_at_run_time()
    {
        await using var s = await StartAsync(); // remote-input off
        Assert.Equal("skipped: no longer allowed", await RunOnceAsync(s, new ScheduleAction("type", Value: "x")));
        Assert.Empty(s.Input.Sent);
    }

    [Theory]
    [InlineData("""{"label":"k","trigger":{"kind":"delay","seconds":5},"action":{"kind":"key","name":"Hyper"}}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"label":"k","trigger":{"kind":"delay","seconds":5},"action":{"kind":"key","name":"Delete","mods":["meta"]}}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"label":"k","trigger":{"kind":"delay","seconds":5},"action":{"kind":"scroll","action":"down","amount":500}}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"label":"k","trigger":{"kind":"delay","seconds":5},"action":{"kind":"click","name":"thumb","action":"click"}}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"label":"k","trigger":{"kind":"delay","seconds":5},"action":{"kind":"key","name":"Tab","mods":["alt"]}}""", HttpStatusCode.OK)]
    public async Task Input_schedules_are_checked_like_the_trackpad(string body, HttpStatusCode expected)
    {
        await using var s = await StartAsync(Capability.RemoteInput);
        using var response = await s.Agent.SendAsync(Create(s, s.Agent.SignInDirect(), body, approved: true));
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Input_cant_be_scheduled_without_mouse_and_keyboard()
    {
        await using var s = await StartAsync();
        const string body = """{"label":"t","trigger":{"kind":"delay","seconds":5},"action":{"kind":"type","value":"x"}}""";
        using var response = await s.Agent.SendAsync(Create(s, s.Agent.SignInDirect(), body, approved: true));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---- API ----------------------------------------------------------------------------------------------

    private const string LockIn30 = """{"label":"Lock","trigger":{"kind":"delay","seconds":30},"action":{"kind":"system","name":"lock"}}""";

    private static HttpRequestMessage Create(Setup s, string session, string body, bool approved)
    {
        var request = TestAgent.Remote(HttpMethod.Post, "/api/schedules", session: session, content: Body(body));
        if (approved)
        {
            var id = s.Agent.Service<SessionStore>().Validate(session)!.Id;
            request.Headers.Add(StepUpGrants.Header, s.Agent.Service<StepUpGrants>().Issue(
                new StepUpBinding(id, "POST", "/api/schedules", StepUpGrants.BodyHash(Encoding.UTF8.GetBytes(body)))));
        }
        return request;
    }

    [Fact]
    public async Task Creating_needs_face_id_and_sets_the_first_run()
    {
        await using var s = await StartAsync(Capability.Lock);
        var session = s.Agent.SignInDirect();

        using var refused = await s.Agent.SendAsync(Create(s, session, LockIn30, approved: false));
        using var created = await s.Agent.SendAsync(Create(s, session, LockIn30, approved: true));

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var schedule = Assert.Single(s.Store.All());
        Assert.Equal(s.Time.GetUtcNow().AddSeconds(30), schedule.NextRun);
        Assert.Contains(s.Agent.Service<AuditLog>().Recent(), e => e.Action == "schedule.create");
    }

    [Fact]
    public async Task An_action_that_isnt_allowed_cant_be_scheduled()
    {
        await using var s = await StartAsync(); // lock capability off
        using var response = await s.Agent.SendAsync(Create(s, s.Agent.SignInDirect(), LockIn30, approved: true));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(s.Store.All());
    }

    [Theory]
    [InlineData("GET", "/api/schedules")]
    [InlineData("POST", "/api/schedules")]
    [InlineData("POST", "/api/schedules/x/pause")]
    [InlineData("POST", "/api/schedules/x/resume")]
    [InlineData("POST", "/api/schedules/x/delete")]
    public async Task Everything_is_404_while_schedules_are_off(string method, string path)
    {
        await using var s = await StartAsync(Capability.Lock);
        s.Agent.Service<AllowlistStore>().SetCapability(Capability.Schedules, false);

        using var response = await s.Agent.SendAsync(TestAgent.Remote(new HttpMethod(method), path, session: s.Agent.SignInDirect(),
            origin: method == "GET" ? null : TestAgent.Origin, content: method == "GET" ? null : Body(LockIn30)));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Pause_and_delete_need_no_face_id_but_resume_does()
    {
        await using var s = await StartAsync(Capability.Lock);
        var session = s.Agent.SignInDirect();
        var schedule = Add(s, new ScheduleTrigger("every", Seconds: 60), Lock);

        using (var r = await s.Agent.SendAsync(TestAgent.Remote(HttpMethod.Post, $"/api/schedules/{schedule.Id}/pause", session: session, content: Body("{}"))))
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.False(s.Store.Find(schedule.Id)!.Enabled);

        using (var r = await s.Agent.SendAsync(TestAgent.Remote(HttpMethod.Post, $"/api/schedules/{schedule.Id}/resume", session: session, content: Body("{}"))))
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);

        using (var r = await s.Agent.SendAsync(TestAgent.Remote(HttpMethod.Post, $"/api/schedules/{schedule.Id}/delete", session: session, content: Body("{}"))))
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Empty(s.Store.All());
    }

    [Fact]
    public async Task Listing_shows_the_schedules()
    {
        await using var s = await StartAsync(Capability.Lock);
        Add(s, new ScheduleTrigger("at", Time: "18:30", Daily: true), Lock, "Evening lock");

        using var response = await s.Agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/schedules", origin: null, session: s.Agent.SignInDirect()));
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var item = doc.RootElement[0];
        Assert.Equal("Evening lock", item.GetProperty("label").GetString());
        Assert.Equal(new DateTimeOffset(2026, 11, 18, 18, 30, 0, TimeSpan.Zero), item.GetProperty("nextRun").GetDateTimeOffset());
        Assert.True(item.GetProperty("trigger").GetProperty("daily").GetBoolean());
    }
}
