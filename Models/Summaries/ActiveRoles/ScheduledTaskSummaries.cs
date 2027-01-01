namespace ActiveRoles.Dashboard.Models;

public class ScheduledTaskSummary
{
    public int TotalCount { get; set; }
    public List<ScheduledTaskInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

public class ScheduledTaskInfo
{
    public string Name { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
    public string Guid { get; set; } = string.Empty;
    public DateTime? LastRunTime { get; set; }
    public DateTime? NextRunTime { get; set; }
    public bool IsEnabled { get; set; } = true;
}
