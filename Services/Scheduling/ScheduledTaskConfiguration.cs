using ActiveRoles.Dashboard.Models;

namespace ActiveRoles.Dashboard.Services.Scheduling;

/// <summary>Helpers shared by the scheduler and the settings UI for resolving task configuration.</summary>
public static class ScheduledTaskConfiguration
{
    /// <summary>Run-history id of the built-in shared-superset refresh task.</summary>
    public const string DataRefreshTaskId = "system-data-refresh";

    /// <summary>
    /// Effective daily refresh time: ScheduledTasks:DataRefresh:TimeOfDay when set, otherwise the
    /// legacy DataRefresh:DailyRefreshTime.
    /// </summary>
    public static string ResolveDataRefreshTime(ActiveRolesConfig config)
        => string.IsNullOrWhiteSpace(config.ScheduledTasks.DataRefresh.TimeOfDay)
            ? config.DataRefresh.DailyRefreshTime
            : config.ScheduledTasks.DataRefresh.TimeOfDay;

    /// <summary>The system refresh schedule: always daily, only the time is configurable.</summary>
    public static ScheduleDefinition DataRefreshSchedule(ActiveRolesConfig config)
        => new() { Frequency = ScheduleFrequency.Daily, TimeOfDay = ResolveDataRefreshTime(config) };

    /// <summary>True when the task is assigned to this server (empty ExecutingServer = any server).</summary>
    public static bool RunsOnThisServer(string? executingServer, string machineName)
        => string.IsNullOrWhiteSpace(executingServer)
           || string.Equals(executingServer.Trim(), machineName, StringComparison.OrdinalIgnoreCase);
}
