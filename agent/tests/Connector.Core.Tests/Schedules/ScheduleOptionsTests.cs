using System.Net;
using System.Text;
using System.Text.Json;
using Connector.Core.Allowlist;
using Connector.Core.Auth;
using Connector.Core.Hosting;
using Connector.Core.Input;
using Connector.Core.Machine;
using Connector.Core.Power;
using Connector.Core.Schedules;
using Connector.Core.Tests.Input;
using Connector.Core.Tests.Machine;
using Connector.Core.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace Connector.Core.Tests.Schedules;

/// <summary>SPEC › schedule-options (r8): wake the laptop, keep retrying until it works.</summary>
public class ScheduleOptionsTests
{
    private sealed record Setup(TestAgent Agent, ManualTimeProvider Time, FakeSystemActions System, FakeWindows Windows, FakeWakeHardware Wake) : IAsyncDisposable
    {
        public ScheduleStore Store => Agent.Service<ScheduleStore>();
        public ScheduleRunner Runner => Agent.Service<ScheduleRunner>();
        public AllowlistStore Allowlist => Agent.Service<AllowlistStore>();
        public Schedule Find(Schedule s) => Store.Find(s.Id)!;

        /// <summary>Lets time pass a second at a time, like the real loop.</summary>
        public void Pass(int seconds)
        {
            for (var i = 0; i < seconds; i++)
            {
                Time.Advance(TimeSpan.FromSeconds(1));
                Tick();
            }
        }

        public void Tick()
        {
            Runner.RunDue();
            Agent.Service<WorkflowEngine>().Tick();
            Agent.Service<ScheduleWake>().Update(Time.GetUtcNow());
        }

        public ValueTask DisposeAsync() => Agent.DisposeAsync();
    }

    private static readonly ScheduleAction Lock = new("system", Name: "lock");

    private static async Task<Setup> StartAsync(params Capability[] allowed)
    {
        ScheduleRunner.Zone = TimeZoneInfo.Utc;
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero));
        var system = new FakeSystemActions();
        var windows = new FakeWindows();
        var wake = new FakeWakeHardware();
        var agent = await TestAgent.StartAsync(time: time, configureServices: s =>
        {
            s.AddSingleton<ISystemActions>(system);
            s.AddSingleton<IPowerRequest>(new FakePowerRequest());
            s.AddSingleton<IWindowAutomation>(windows);
            s.AddSingleton<IInputInjector>(new FakeInjector());
            s.AddSingleton<IWakeHardware>(wake);
        });
        var allowlist = agent.Service<AllowlistStore>();
        allowlist.SetCapability(Capability.Schedules, true);
        foreach (var c in allowed) allowlist.SetCapability(c, true);
        return new Setup(agent, time, system, windows, wake);
    }

    private static Schedule Add(Setup s, ScheduleTrigger trigger, ScheduleAction action, bool wake = false, bool retry = false) =>
        s.Store.Add("Test", trigger, action, s.Time.GetUtcNow(), ScheduleClock.First(trigger, s.Time.GetUtcNow(), TimeZoneInfo.Utc), wake, retry);

    private static ScheduleAction Press(AllowedApp app) => new("control", app.Id, new ControlExpectation("Button", "Clock out", "Main"), "invoke");

    // ---- retry ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_late_run_happens_when_the_laptop_is_back_if_it_retries()
    {
        await using var s = await StartAsync(Capability.Lock);
        var missed = Add(s, new ScheduleTrigger("delay", Seconds: 10), Lock);
        var retried = Add(s, new ScheduleTrigger("delay", Seconds: 10), Lock, retry: true);

        s.Time.Advance(TimeSpan.FromHours(3)); // asleep
        s.Tick();

        Assert.StartsWith("missed", s.Find(missed).LastResult);
        Assert.Equal("ok", s.Find(retried).LastResult);
        Assert.Single(s.System.Calls);
    }

    [Fact]
    public async Task A_late_run_is_still_missed_after_24_hours()
    {
        await using var s = await StartAsync(Capability.Lock);
        var schedule = Add(s, new ScheduleTrigger("delay", Seconds: 10), Lock, retry: true);

        s.Time.Advance(TimeSpan.FromHours(25));
        s.Tick();

        Assert.Empty(s.System.Calls);
        Assert.StartsWith("missed", s.Find(schedule).LastResult);
        Assert.Contains("gave up", s.Find(schedule).LastResult);
        Assert.False(s.Find(schedule).Enabled);
    }

    [Fact]
    public async Task A_failure_is_tried_again_every_minute_until_it_works()
    {
        await using var s = await StartAsync();
        var app = s.Allowlist.AddApp(new AppIdentity(AppKind.Unpackaged, "Fake", @"C:\fake\fake.exe"));
        s.Runner.WindowsOf = _ => [new IntPtr(42)];
        var schedule = Add(s, new ScheduleTrigger("delay", Seconds: 5), Press(app), retry: true);

        s.Pass(5);
        Assert.Equal("fail: control not on screen", s.Find(schedule).LastResult);
        Assert.True(s.Find(schedule).Enabled);
        Assert.NotNull(s.Find(schedule).RetryFrom);

        s.Pass(60);
        Assert.Empty(s.Windows.Acted); // second try, still not there

        s.Windows.Controls.Add(new ControlView("b", "Button", "Clock out", "Main", ["invoke"], true));
        s.Pass(60);
        Assert.Single(s.Windows.Acted);
        Assert.Equal("ok", s.Find(schedule).LastResult);
        Assert.False(s.Find(schedule).Enabled); // a one-off: done
        Assert.Null(s.Find(schedule).RetryFrom);

        s.Pass(180);
        Assert.Single(s.Windows.Acted); // never again
    }

    [Fact]
    public async Task Without_retry_a_failure_just_ends()
    {
        await using var s = await StartAsync();
        var app = s.Allowlist.AddApp(new AppIdentity(AppKind.Unpackaged, "Fake", @"C:\fake\fake.exe"));
        s.Runner.WindowsOf = _ => [new IntPtr(42)];
        var schedule = Add(s, new ScheduleTrigger("delay", Seconds: 5), Press(app));

        s.Pass(5);
        Assert.False(s.Find(schedule).Enabled);
        Assert.Null(s.Find(schedule).NextRun);
    }

    [Fact]
    public async Task Retrying_a_repeating_schedule_stops_at_its_next_regular_run()
    {
        await using var s = await StartAsync();
        var app = s.Allowlist.AddApp(new AppIdentity(AppKind.Unpackaged, "Fake", @"C:\fake\fake.exe"));
        s.Runner.WindowsOf = _ => [new IntPtr(42)];
        var schedule = Add(s, new ScheduleTrigger("every", Seconds: 150), Press(app), retry: true);
        var first = s.Find(schedule).NextRun!.Value;

        s.Pass(150); // fails at +150; retries at +210 and +270; the next regular run is +300
        Assert.NotNull(s.Find(schedule).RetryFrom);
        s.Pass(130); // +280: the retry at +270 failed, and +330 would be after the regular run

        Assert.Equal(first.AddSeconds(150), s.Find(schedule).NextRun); // +300: back on the regular rhythm
        Assert.Null(s.Find(schedule).RetryFrom);
    }

    [Theory]
    [InlineData("paused")]
    [InlineData("permission")]
    public async Task What_you_switched_off_yourself_is_not_retried(string why)
    {
        await using var s = await StartAsync(Capability.Lock);
        var schedule = Add(s, new ScheduleTrigger("delay", Seconds: 5), Lock, retry: true);
        if (why == "paused") s.Agent.Service<RemoteAccessState>().SetPaused(true);
        else s.Allowlist.SetCapability(Capability.Lock, false);

        s.Pass(5);
        Assert.False(s.Find(schedule).Enabled);
        Assert.StartsWith("skipped", s.Find(schedule).LastResult);
    }

    [Fact]
    public async Task A_failed_workflow_is_retried_too()
    {
        await using var s = await StartAsync(Capability.Lock);
        var app = s.Allowlist.AddApp(new AppIdentity(AppKind.Unpackaged, "Fake", @"C:\fake\fake.exe"));
        s.Runner.WindowsOf = _ => [new IntPtr(42)];
        var steps = new List<WorkflowStep> { new("do", Press(app)), new("do", Lock) };
        var schedule = Add(s, new ScheduleTrigger("delay", Seconds: 5), new ScheduleAction("workflow", Steps: steps), retry: true);

        s.Pass(5);
        Assert.Equal("fail: control not on screen (step 1)", s.Find(schedule).LastResult);
        Assert.True(s.Find(schedule).Enabled);

        s.Windows.Controls.Add(new ControlView("b", "Button", "Clock out", "Main", ["invoke"], true));
        s.Pass(60);
        Assert.Equal("ok", s.Find(schedule).LastResult);
        Assert.Equal(["lock"], s.System.Calls);
    }

    // ---- wake ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_wake_timer_points_at_a_minute_before_the_next_wake_schedule()
    {
        await using var s = await StartAsync(Capability.Lock);
        Add(s, new ScheduleTrigger("delay", Seconds: 600), Lock); // doesn't wake
        var wake = Add(s, new ScheduleTrigger("delay", Seconds: 3600), Lock, wake: true);

        s.Tick();
        Assert.Equal(s.Find(wake).NextRun!.Value.AddSeconds(-60), s.Agent.Service<ScheduleWake>().WakeAt);
        Assert.Equal(s.Find(wake).NextRun!.Value.AddSeconds(-60), s.Wake.WakeTimes.Last());
        Assert.False(s.Wake.Held);

        s.Store.Delete(wake.Id);
        s.Tick();
        Assert.Null(s.Wake.WakeTimes.Last()); // cancelled
    }

    [Fact]
    public async Task The_laptop_is_held_awake_around_a_wake_run_and_released_after()
    {
        await using var s = await StartAsync(Capability.Lock);
        Add(s, new ScheduleTrigger("delay", Seconds: 300), Lock, wake: true);

        s.Pass(200);
        Assert.False(s.Wake.Held);
        s.Pass(20); // 80 s before
        Assert.True(s.Wake.Held);
        s.Pass(80);
        Assert.Equal(["lock"], s.System.Calls);
        Assert.False(s.Wake.Held);
    }

    [Fact]
    public async Task A_wake_workflow_keeps_the_laptop_awake_until_it_ends()
    {
        await using var s = await StartAsync(Capability.Lock);
        var steps = new List<WorkflowStep> { new("wait", Seconds: 120), new("do", Lock) };
        Add(s, new ScheduleTrigger("delay", Seconds: 10), new ScheduleAction("workflow", Steps: steps), wake: true);

        s.Pass(10);
        s.Pass(60);
        Assert.True(s.Wake.Held);
        s.Pass(61);
        Assert.Equal(["lock"], s.System.Calls);
        Assert.False(s.Wake.Held);
    }

    [Fact]
    public async Task Retries_never_wake_the_laptop()
    {
        await using var s = await StartAsync();
        var app = s.Allowlist.AddApp(new AppIdentity(AppKind.Unpackaged, "Fake", @"C:\fake\fake.exe"));
        s.Runner.WindowsOf = _ => [new IntPtr(42)];
        Add(s, new ScheduleTrigger("delay", Seconds: 5), Press(app), wake: true, retry: true);

        s.Pass(10); // failed once, now retrying
        Assert.Null(s.Agent.Service<ScheduleWake>().WakeAt);
        Assert.False(s.Wake.Held);
    }

    // ---- API ----------------------------------------------------------------------------------------------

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

    [Fact]
    public async Task Options_are_set_when_scheduling_and_changed_with_face_id()
    {
        await using var s = await StartAsync(Capability.Lock);
        var session = s.Agent.SignInDirect();
        const string create = """{"label":"L","trigger":{"kind":"delay","seconds":60},"action":{"kind":"system","name":"lock"},"wake":true}""";
        using var created = await s.Agent.SendAsync(Post(s, session, "/api/schedules", create, approved: true));
        var schedule = Assert.Single(s.Store.All());
        Assert.True(schedule.Wake);
        Assert.False(schedule.Retry);

        var path = $"/api/schedules/{schedule.Id}/options";
        const string options = """{"wake":false,"retry":true}""";
        using var refused = await s.Agent.SendAsync(Post(s, session, path, options, approved: false));
        using var changed = await s.Agent.SendAsync(Post(s, session, path, options, approved: true));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.False(s.Find(schedule).Wake);
        Assert.True(s.Find(schedule).Retry);
    }

    [Fact]
    public async Task The_phone_can_read_whether_windows_allows_wake_timers()
    {
        await using var s = await StartAsync();
        s.Wake.Current = new WakePolicy("on", "important");
        using var response = await s.Agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/schedules/wake", session: s.Agent.SignInDirect()));
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
        Assert.Equal("on", json.GetProperty("ac").GetString());
        Assert.Equal("important", json.GetProperty("dc").GetString());

        s.Allowlist.SetCapability(Capability.Schedules, false);
        using var off = await s.Agent.SendAsync(TestAgent.Remote(HttpMethod.Get, "/api/schedules/wake", session: s.Agent.SignInDirect()));
        Assert.Equal(HttpStatusCode.NotFound, off.StatusCode);
    }
}
