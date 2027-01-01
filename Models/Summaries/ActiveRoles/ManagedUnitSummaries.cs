namespace ActiveRoles.Dashboard.Models;

public class ManagedUnitSummary
{
    public int TotalCount { get; set; }
    public List<ManagedUnitInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

public class ManagedUnitInfo
{
    public string Name { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
    public string Guid { get; set; } = string.Empty;
    public int RuleCount { get; set; }
}
