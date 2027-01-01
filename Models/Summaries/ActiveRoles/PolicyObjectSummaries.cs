namespace ActiveRoles.Dashboard.Models;

public class PolicyObjectSummary
{
    public int TotalCount { get; set; }
    public List<PolicyObjectInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

public class PolicyObjectInfo
{
    public string Name { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
    public string Guid { get; set; } = string.Empty;
    public int RuleCount { get; set; }
    public bool IsBuiltIn { get; set; } = false;
}
