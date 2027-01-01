using ActiveRoles.Dashboard.Core;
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
    public static string ResolveDataRefreshTime(ScheduledTasksConfig tasks, DataRefreshConfig legacy)
        => string.IsNullOrWhiteSpace(tasks.DataRefresh.TimeOfDay)
            ? legacy.DailyRefreshTime
            : tasks.DataRefresh.TimeOfDay;

    /// <summary>The system refresh schedule: always daily, only the time is configurable.</summary>
    public static ScheduleDefinition DataRefreshSchedule(ScheduledTasksConfig tasks, DataRefreshConfig legacy)
        => new() { Frequency = ScheduleFrequency.Daily, TimeOfDay = ResolveDataRefreshTime(tasks, legacy) };

    /// <summary>True when the task is assigned to this server (empty ExecutingServer = any server).</summary>
    public static bool RunsOnThisServer(string? executingServer, string machineName)
        => string.IsNullOrWhiteSpace(executingServer)
           || string.Equals(executingServer.Trim(), machineName, StringComparison.OrdinalIgnoreCase);
}
