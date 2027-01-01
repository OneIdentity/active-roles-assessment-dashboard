using System.Text.Json.Serialization;

namespace ActiveRoles.Dashboard.Models;

/// <summary>How often a schedule recurs.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScheduleFrequency
{
    Hourly,
    Daily,
    Weekly,
    Monthly,
    Quarterly,
    Annually
}

/// <summary>
/// Which occurrence of a weekday in a month a monthly/quarterly/annual schedule targets. Ignored
/// when <see cref="ScheduleDefinition.DayOfMonth"/> is used instead.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WeekdayOccurrence
{
    First,
    Second,
    Third,
    Fourth,
    Last
}

/// <summary>
/// Structured recurrence definition shared by every scheduled task. Times are evaluated in the
/// server's local time zone.
/// <list type="bullet">
/// <item><b>Hourly</b>: every <see cref="IntervalHours"/> hours from midnight, at the minute of <see cref="TimeOfDay"/>.</item>
/// <item><b>Daily</b>: every day at <see cref="TimeOfDay"/>.</item>
/// <item><b>Weekly</b>: on each of <see cref="Weekdays"/> at <see cref="TimeOfDay"/>.</item>
/// <item><b>Monthly</b>: on <see cref="DayOfMonth"/> (clamped to the month's last day), or on the
/// <see cref="Occurrence"/> <see cref="Weekday"/> when <see cref="DayOfMonth"/> is null.</item>
/// <item><b>Quarterly</b>: as monthly, in month <see cref="MonthOfQuarter"/> (1-3) of each quarter.</item>
/// <item><b>Annually</b>: as monthly, in <see cref="Month"/> (1-12).</item>
/// </list>
/// </summary>
public class ScheduleDefinition
{
    public ScheduleFrequency Frequency { get; set; } = ScheduleFrequency.Daily;

    /// <summary>Local time of day (HH:mm, 24-hour).</summary>
    public string TimeOfDay { get; set; } = "02:00";

    /// <summary>Hourly interval (1-23). Only used by <see cref="ScheduleFrequency.Hourly"/>.</summary>
    public int IntervalHours { get; set; } = 1;

    /// <summary>Days of the week for <see cref="ScheduleFrequency.Weekly"/>.</summary>
    public List<DayOfWeek> Weekdays { get; set; } = new();

    /// <summary>Day of month (1-31, clamped to the last day). Null selects the weekday-occurrence rule.</summary>
    public int? DayOfMonth { get; set; } = 1;

    public WeekdayOccurrence Occurrence { get; set; } = WeekdayOccurrence.First;

    public DayOfWeek Weekday { get; set; } = DayOfWeek.Monday;

    /// <summary>Month within the quarter (1-3) for <see cref="ScheduleFrequency.Quarterly"/>.</summary>
    public int MonthOfQuarter { get; set; } = 1;

    /// <summary>Month (1-12) for <see cref="ScheduleFrequency.Annually"/>.</summary>
    public int Month { get; set; } = 1;
}

/// <summary>Kinds of work a scheduled task can perform.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScheduledTaskType
{
    DataRefresh,
    Snapshot,
    Assessment,
    Cleanup,
    CertificateCheck
}

/// <summary>A user-defined scheduled task stored in appsettings.</summary>
public class ScheduledTaskDefinition
{
    /// <summary>Stable identifier; run history is keyed by it.</summary>
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public ScheduledTaskType Type { get; set; }

    public bool Enabled { get; set; } = true;

    public ScheduleDefinition Schedule { get; set; } = new();

    /// <summary>
    /// Machine name of the server that executes this task. Empty means any server (the current
    /// single-instance deployment). Reserved for future multi-server deployments.
    /// </summary>
    public string ExecutingServer { get; set; } = string.Empty;

    /// <summary>Also run the task as soon as a shared-superset rebuild completes successfully.</summary>
    public bool RunAfterCacheRebuild { get; set; }

    /// <summary>Run once at startup when an occurrence was missed while the app was down.</summary>
    public bool RunMissedOnStartup { get; set; }

    /// <summary>Task-type specific parameters (e.g. assessment type), interpreted by the executor.</summary>
    public Dictionary<string, string> Parameters { get; set; } = new();
}

/// <summary>The built-in shared-superset refresh task. It is always daily; only the time is configurable.</summary>
public class SystemDataRefreshTaskConfig
{
    /// <summary>
    /// Local time (HH:mm). Empty falls back to the legacy <see cref="DataRefreshConfig.DailyRefreshTime"/>.
    /// Every instance holds its own in-memory superset, so this task always runs on every server.
    /// </summary>
    public string TimeOfDay { get; set; } = string.Empty;
}

/// <summary>Configuration for the scheduled task system (ActiveRoles:ScheduledTasks).</summary>
public class ScheduledTasksConfig
{
    public SystemDataRefreshTaskConfig DataRefresh { get; set; } = new();

    public List<ScheduledTaskDefinition> Tasks { get; set; } = new();
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScheduledTaskOutcome
{
    Succeeded,
    Failed,
    Skipped
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScheduledTaskTrigger
{
    Schedule,
    Startup,
    CacheRebuild,
    Manual,
    MissedRun
}

/// <summary>Last execution state of a task. Persisted outside appsettings.</summary>
public class ScheduledTaskRunRecord
{
    public string TaskId { get; set; } = string.Empty;
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset CompletedUtc { get; set; }
    public ScheduledTaskOutcome Outcome { get; set; }
    public ScheduledTaskTrigger Trigger { get; set; }
    public string Server { get; set; } = string.Empty;
    public string? Message { get; set; }
}
