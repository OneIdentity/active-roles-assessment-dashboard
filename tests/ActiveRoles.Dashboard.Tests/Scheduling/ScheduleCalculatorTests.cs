using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Scheduling;
using ActiveRoles.Dashboard.Services.Scheduling;

namespace ActiveRoles.Dashboard.Tests.Scheduling;

public class ScheduleCalculatorTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    private static DateTimeOffset At(int y, int m, int d, int h = 0, int min = 0) => new(y, m, d, h, min, 0, TimeSpan.Zero);

    private static DateTimeOffset? Next(ScheduleDefinition s, DateTimeOffset after, TimeZoneInfo? tz = null)
        => ScheduleCalculator.NextOccurrence(s, after, tz ?? Utc);

    [Theory]
    [InlineData("02:00", true)]
    [InlineData("2:05", true)]
    [InlineData("23:59", true)]
    [InlineData("24:00", false)]
    [InlineData("25:00", false)]
    [InlineData("", false)]
    [InlineData("noon", false)]
    public void TryParseTimeOfDay_validates_24h_format(string value, bool expected)
        => Assert.Equal(expected, ScheduleCalculator.TryParseTimeOfDay(value, out _));

    [Fact]
    public void Daily_later_today()
        => Assert.Equal(At(2026, 1, 15, 10), Next(new() { TimeOfDay = "10:00" }, At(2026, 1, 15, 9)));

    [Fact]
    public void Daily_at_exact_time_moves_to_tomorrow()
        => Assert.Equal(At(2026, 1, 16, 9), Next(new() { TimeOfDay = "09:00" }, At(2026, 1, 15, 9)));

    [Fact]
    public void Hourly_every_four_hours_at_minute()
    {
        var s = new ScheduleDefinition { Frequency = ScheduleFrequency.Hourly, IntervalHours = 4, TimeOfDay = "00:15" };
        Assert.Equal(At(2026, 1, 15, 12, 15), Next(s, At(2026, 1, 15, 9)));
        Assert.Equal(At(2026, 1, 16, 0, 15), Next(s, At(2026, 1, 15, 20, 15)));
    }

    [Fact]
    public void Weekly_multiple_weekdays()
    {
        // 2026-01-15 is a Thursday.
        var s = new ScheduleDefinition
        {
            Frequency = ScheduleFrequency.Weekly, TimeOfDay = "08:00",
            Weekdays = [DayOfWeek.Monday, DayOfWeek.Friday]
        };
        Assert.Equal(At(2026, 1, 16, 8), Next(s, At(2026, 1, 15, 9)));
        Assert.Equal(At(2026, 1, 19, 8), Next(s, At(2026, 1, 16, 8)));
    }

    [Fact]
    public void Monthly_day_31_clamps_to_month_end()
    {
        var s = new ScheduleDefinition { Frequency = ScheduleFrequency.Monthly, DayOfMonth = 31, TimeOfDay = "01:00" };
        Assert.Equal(At(2026, 2, 28, 1), Next(s, At(2026, 2, 1)));
        Assert.Equal(At(2026, 4, 30, 1), Next(s, At(2026, 4, 1)));
    }

    [Fact]
    public void Monthly_day_29_in_leap_and_non_leap_february()
    {
        var s = new ScheduleDefinition { Frequency = ScheduleFrequency.Monthly, DayOfMonth = 29, TimeOfDay = "01:00" };
        Assert.Equal(At(2028, 2, 29, 1), Next(s, At(2028, 2, 1)));
        Assert.Equal(At(2027, 2, 28, 1), Next(s, At(2027, 2, 1)));
    }

    [Theory]
    [InlineData(WeekdayOccurrence.First, 2)]   // 2026-03-02 first Monday
    [InlineData(WeekdayOccurrence.Second, 9)]
    [InlineData(WeekdayOccurrence.Fourth, 23)]
    [InlineData(WeekdayOccurrence.Last, 30)]   // 2026-03-30 last Monday
    public void Monthly_weekday_occurrence(WeekdayOccurrence occurrence, int expectedDay)
    {
        var s = new ScheduleDefinition
        {
            Frequency = ScheduleFrequency.Monthly, DayOfMonth = null,
            Occurrence = occurrence, Weekday = DayOfWeek.Monday, TimeOfDay = "06:00"
        };
        Assert.Equal(At(2026, 3, expectedDay, 6), Next(s, At(2026, 3, 1)));
    }

    [Fact]
    public void Last_weekday_in_month_with_five_occurrences()
    {
        // January 2026 has five Fridays; the last is the 30th.
        var s = new ScheduleDefinition
        {
            Frequency = ScheduleFrequency.Monthly, DayOfMonth = null,
            Occurrence = WeekdayOccurrence.Last, Weekday = DayOfWeek.Friday, TimeOfDay = "06:00"
        };
        Assert.Equal(At(2026, 1, 30, 6), Next(s, At(2026, 1, 24)));
    }

    [Fact]
    public void Quarterly_uses_month_of_quarter()
    {
        var s = new ScheduleDefinition { Frequency = ScheduleFrequency.Quarterly, MonthOfQuarter = 2, DayOfMonth = 10, TimeOfDay = "03:00" };
        Assert.Equal(At(2026, 2, 10, 3), Next(s, At(2026, 1, 15)));
        Assert.Equal(At(2026, 5, 10, 3), Next(s, At(2026, 2, 10, 3)));
        Assert.Equal(At(2027, 2, 10, 3), Next(s, At(2026, 11, 10, 3)));
    }

    [Fact]
    public void Annually_feb_29_falls_back_to_feb_28_in_non_leap_years()
    {
        var s = new ScheduleDefinition { Frequency = ScheduleFrequency.Annually, Month = 2, DayOfMonth = 29, TimeOfDay = "00:00" };
        Assert.Equal(At(2027, 2, 28), Next(s, At(2026, 3, 1)));
        Assert.Equal(At(2028, 2, 29), Next(s, At(2027, 3, 1)));
    }

    [Fact]
    public void Invalid_schedules_return_null()
    {
        Assert.Null(Next(new() { TimeOfDay = "25:00" }, At(2026, 1, 1)));
        Assert.Null(Next(new() { Frequency = ScheduleFrequency.Weekly, Weekdays = [] }, At(2026, 1, 1)));
        Assert.Null(Next(new() { Frequency = ScheduleFrequency.Hourly, IntervalHours = 0 }, At(2026, 1, 1)));
        Assert.Null(Next(new() { Frequency = ScheduleFrequency.Annually, Month = 13 }, At(2026, 1, 1)));
    }

    // A fixed zone with US-style DST: spring forward 2nd Sunday of March 02:00, fall back 1st Sunday of November 02:00.
    private static readonly TimeZoneInfo DstZone = TimeZoneInfo.CreateCustomTimeZone(
        "Test/DST", TimeSpan.FromHours(-5), "Test", "Test Std", "Test Dst",
        [
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
                DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 2, DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 11, 1, DayOfWeek.Sunday))
        ]);

    [Fact]
    public void Dst_gap_moves_forward_to_first_valid_time()
    {
        // 2026-03-08 02:30 local does not exist; first valid instant is 03:00 EDT (07:00 UTC).
        var next = Next(new() { TimeOfDay = "02:30" }, new DateTimeOffset(2026, 3, 8, 0, 0, 0, TimeSpan.FromHours(-5)), DstZone);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero), next!.Value.ToUniversalTime());
    }

    [Fact]
    public void Dst_ambiguous_time_runs_once_at_first_occurrence()
    {
        // 2026-11-01 01:30 occurs twice; the first is EDT (-4) = 05:30 UTC.
        var after = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.FromHours(-4));
        var first = Next(new() { TimeOfDay = "01:30" }, after, DstZone)!.Value;
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 5, 30, 0, TimeSpan.Zero), first.ToUniversalTime());

        var second = Next(new() { TimeOfDay = "01:30" }, first, DstZone)!.Value;
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 6, 30, 0, TimeSpan.Zero), second.ToUniversalTime());
    }

    [Theory]
    [InlineData(null, "SRV1", true)]
    [InlineData("", "SRV1", true)]
    [InlineData("srv1", "SRV1", true)]
    [InlineData("SRV2", "SRV1", false)]
    public void RunsOnThisServer_matches_executing_server(string? configured, string machine, bool expected)
        => Assert.Equal(expected, ScheduledTaskConfiguration.RunsOnThisServer(configured, machine));

    [Fact]
    public void Data_refresh_time_prefers_scheduled_tasks_section_over_legacy()
    {
        var legacy = new DataRefreshConfig { DailyRefreshTime = "03:00" };
        var tasks = new ScheduledTasksConfig();
        Assert.Equal("03:00", ScheduledTaskConfiguration.ResolveDataRefreshTime(tasks, legacy));

        tasks.DataRefresh.TimeOfDay = "04:30";
        Assert.Equal("04:30", ScheduledTaskConfiguration.ResolveDataRefreshTime(tasks, legacy));
    }
}
