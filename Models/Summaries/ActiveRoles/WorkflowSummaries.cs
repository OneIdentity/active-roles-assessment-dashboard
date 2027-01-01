namespace ActiveRoles.Dashboard.Models;

public class WorkflowSummary
{
    public int TotalCount { get; set; }
    public List<WorkflowInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

public class WorkflowInfo
{
    public string Name { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
    public string Guid { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = false;
    public bool IsAutomationWorkflow { get; set; } = false;
}
