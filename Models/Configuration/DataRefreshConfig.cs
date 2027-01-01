namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Configuration for the shared-superset background refresh schedule.
/// </summary>
public class DataRefreshConfig
{
    /// <summary>
    /// Local time of day (HH:mm, 24-hour) at which the shared superset is refreshed daily.
    /// The main dashboard also exposes a manual refresh for Active Roles admins.
    /// </summary>
    public string DailyRefreshTime { get; set; } = "02:00";

    /// <summary>
    /// Whether the superset should be (re)loaded automatically at application startup.
    /// </summary>
    public bool LoadOnStartup { get; set; } = true;
}
