using System.Globalization;
using System.Text.Json;
using Connector.Core.Schedules;

namespace Connector.Core.Tests.Schedules;

/// <summary>SPEC › schedule-days (r9): run only on chosen days.</summary>
public class ScheduleDaysTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static DateTimeOffset T(string iso) => DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture);
    private static readonly int[] Weekdays = [1, 2, 3, 4, 5];
    private static readonly int[] Weekends = [0, 6];

    [Fact]
    public void Weekdays_skip_the_weekend()
    {
        var t = new ScheduleTrigger("at", Time: "09:00", Days: Weekdays);
        Assert.Equal(T("2026-11-23T09:00:00Z"), ScheduleClock.First(t, T("2026-11-20T12:00:00Z"), Utc)); // Friday noon → Monday
        Assert.Equal(T("2026-11-24T09:00:00Z"), ScheduleClock.After(t, T("2026-11-23T09:00:00Z"), T("2026-11-23T09:00:01Z"), Utc));
    }

    [Fact]
    public void Weekends_repeat_on_saturday_and_sunday()
    {
        var t = new ScheduleTrigger("at", Time: "18:00", Days: Weekends);
        var sat = ScheduleClock.First(t, T("2026-11-18T12:00:00Z"), Utc); // Wednesday
        Assert.Equal(T("2026-11-21T18:00:00Z"), sat);
        var sun = ScheduleClock.After(t, sat, sat.AddSeconds(1), Utc);
        Assert.Equal(T("2026-11-22T18:00:00Z"), sun);
        Assert.Equal(T("2026-11-28T18:00:00Z"), ScheduleClock.After(t, sun!.Value, sun.Value.AddSeconds(1), Utc));
    }

    [Fact]
    public void Later_today_counts_when_today_is_chosen()
    {
        var t = new ScheduleTrigger("at", Time: "18:00", Days: [3]);
        Assert.Equal(T("2026-11-18T18:00:00Z"), ScheduleClock.First(t, T("2026-11-18T12:00:00Z"), Utc));
    }

    [Fact]
    public void All_seven_days_is_every_day()
    {
        var t = new ScheduleTrigger("at", Time: "08:00", Days: [0, 1, 2, 3, 4, 5, 6]);
        Assert.True(t.Repeats);
        Assert.Null(t.Allowed);
        Assert.Equal(T("2026-11-22T08:00:00Z"), ScheduleClock.After(t, T("2026-11-21T08:00:00Z"), T("2026-11-21T08:00:01Z"), Utc));
    }

    [Fact]
    public void An_interval_jumps_over_days_that_arent_chosen()
    {
        var t = new ScheduleTrigger("every", Seconds: 600, Days: Weekdays);
        // Friday 23:55 → 00:05 is Saturday → Monday 00:00, then every 10 minutes from there.
        var monday = ScheduleClock.After(t, T("2026-11-20T23:55:00Z"), T("2026-11-20T23:55:01Z"), Utc);
        Assert.Equal(T("2026-11-23T00:00:00Z"), monday);
        Assert.Equal(T("2026-11-23T00:10:00Z"), ScheduleClock.After(t, monday!.Value, monday.Value.AddSeconds(1), Utc));
        Assert.Equal(T("2026-11-23T00:00:00Z"), ScheduleClock.First(t, T("2026-11-21T10:00:00Z"), Utc)); // set on a Saturday
    }

    [Theory]
    [InlineData("""{"kind":"at","time":"09:00","days":[7]}""")]
    [InlineData("""{"kind":"at","time":"09:00","days":[1,1]}""")]
    [InlineData("""{"kind":"at","time":"09:00","days":[]}""")]
    [InlineData("""{"kind":"delay","seconds":60,"days":[1]}""")]
    public void Bad_days_are_refused(string trigger)
    {
        var t = JsonSerializer.Deserialize<ScheduleTrigger>(trigger, JsonSerializerOptions.Web)!;
        Assert.Equal("bad-trigger", ScheduleRules.Invalid(new ScheduleRequest("x", t, new ScheduleAction("system", Name: "lock"))));
    }

    [Fact]
    public void A_later_step_in_a_workflow_takes_no_days()
    {
        var steps = new List<WorkflowStep> { new("later", Trigger: new ScheduleTrigger("at", Time: "09:00", Days: Weekdays), Steps: [new("stop")]) };
        Assert.Equal("bad-step", WorkflowRules.Invalid(steps, _ => null));
    }
}
