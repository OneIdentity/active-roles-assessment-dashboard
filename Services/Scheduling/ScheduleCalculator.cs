using System.Globalization;
using ActiveRoles.Dashboard.Models;

namespace ActiveRoles.Dashboard.Services.Scheduling;

/// <summary>
/// Pure next-occurrence calculator for <see cref="ScheduleDefinition"/>. Candidate times are
/// generated as local wall-clock times in the supplied time zone and converted to UTC:
/// times inside a DST gap move forward to the first valid instant, and ambiguous times (DST
/// fall-back) resolve to their first occurrence.
/// </summary>
public static class ScheduleCalculator
{
    private static readonly string[] TimeFormats = [@"hh\:mm", @"h\:mm"];

    // Longest gap between matches is an annual Feb 29 rule clamped to Feb 28: one year. Allow slack.
    private const int MaxDaysToScan = 366 * 2 + 1;

    /// <summary>Parses an HH:mm 24-hour time of day.</summary>
    public static bool TryParseTimeOfDay(string? value, out TimeSpan timeOfDay)
    {
        if (TimeSpan.TryParseExact((value ?? string.Empty).Trim(), TimeFormats, CultureInfo.InvariantCulture, out timeOfDay)
            && timeOfDay >= TimeSpan.Zero && timeOfDay < TimeSpan.FromDays(1))
            return true;
        timeOfDay = default;
        return false;
    }

    /// <summary>Returns validation errors for a schedule; empty when it is valid.</summary>
    public static IReadOnlyList<string> Validate(ScheduleDefinition schedule)
    {
        var errors = new List<string>();
        if (!TryParseTimeOfDay(schedule.TimeOfDay, out _))
            errors.Add("Time of day must be in HH:mm (24-hour) format.");

        switch (schedule.Frequency)
        {
            case ScheduleFrequency.Hourly when schedule.IntervalHours is < 1 or > 23:
                errors.Add("Hourly interval must be between 1 and 23.");
                break;
            case ScheduleFrequency.Weekly when schedule.Weekdays.Count == 0:
                errors.Add("Select at least one weekday.");
                break;
            case ScheduleFrequency.Monthly or ScheduleFrequency.Quarterly or ScheduleFrequency.Annually:
                if (schedule.DayOfMonth is < 1 or > 31)
                    errors.Add("Day of month must be between 1 and 31.");
                if (schedule.Frequency == ScheduleFrequency.Quarterly && schedule.MonthOfQuarter is < 1 or > 3)
                    errors.Add("Month of quarter must be between 1 and 3.");
                if (schedule.Frequency == ScheduleFrequency.Annually && schedule.Month is < 1 or > 12)
                    errors.Add("Month must be between 1 and 12.");
                break;
        }
        return errors;
    }

    /// <summary>
    /// Returns the first occurrence strictly after <paramref name="after"/>, or null when the
    /// schedule is invalid.
    /// </summary>
    public static DateTimeOffset? NextOccurrence(ScheduleDefinition schedule, DateTimeOffset after, TimeZoneInfo timeZone)
    {
        if (Validate(schedule).Count > 0 || !TryParseTimeOfDay(schedule.TimeOfDay, out var timeOfDay))
            return null;

        // Start one day early so occurrences shifted across midnight by offsets are not missed.
        var startDate = TimeZoneInfo.ConvertTime(after, timeZone).Date.AddDays(-1);
        for (var i = 0; i <= MaxDaysToScan; i++)
        {
            var date = startDate.AddDays(i);
            if (!MatchesDate(schedule, date))
                continue;

            foreach (var time in TimesOfDay(schedule, timeOfDay))
            {
                var candidate = ToInstant(date.Add(time), timeZone);
                if (candidate > after)
                    return candidate;
            }
        }
        return null;
    }

    private static IEnumerable<TimeSpan> TimesOfDay(ScheduleDefinition schedule, TimeSpan timeOfDay)
    {
        if (schedule.Frequency != ScheduleFrequency.Hourly)
        {
            yield return timeOfDay;
            yield break;
        }

        var minute = TimeSpan.FromMinutes(timeOfDay.Minutes);
        for (var hour = 0; hour < 24; hour += schedule.IntervalHours)
            yield return TimeSpan.FromHours(hour) + minute;
    }

    private static bool MatchesDate(ScheduleDefinition schedule, DateTime date) => schedule.Frequency switch
    {
        ScheduleFrequency.Hourly or ScheduleFrequency.Daily => true,
        ScheduleFrequency.Weekly => schedule.Weekdays.Contains(date.DayOfWeek),
        ScheduleFrequency.Monthly => MatchesDayInMonth(schedule, date),
        ScheduleFrequency.Quarterly => (date.Month - 1) % 3 == schedule.MonthOfQuarter - 1 && MatchesDayInMonth(schedule, date),
        ScheduleFrequency.Annually => date.Month == schedule.Month && MatchesDayInMonth(schedule, date),
        _ => false
    };

    private static bool MatchesDayInMonth(ScheduleDefinition schedule, DateTime date)
    {
        var daysInMonth = DateTime.DaysInMonth(date.Year, date.Month);
        if (schedule.DayOfMonth is { } day)
            return date.Day == Math.Min(day, daysInMonth);

        if (date.DayOfWeek != schedule.Weekday)
            return false;

        return schedule.Occurrence == WeekdayOccurrence.Last
            ? date.Day + 7 > daysInMonth
            : (date.Day - 1) / 7 == (int)schedule.Occurrence;
    }

    private static DateTimeOffset ToInstant(DateTime local, TimeZoneInfo timeZone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);

        // DST gap (spring forward): move to the first valid local minute after the gap.
        while (timeZone.IsInvalidTime(local))
            local = local.AddMinutes(1);

        if (timeZone.IsAmbiguousTime(local))
        {
            // Fall back: the larger offset is the first (daylight) occurrence.
            var offset = timeZone.GetAmbiguousTimeOffsets(local).Max();
            return new DateTimeOffset(local, offset);
        }

        return new DateTimeOffset(local, timeZone.GetUtcOffset(local));
    }
}
