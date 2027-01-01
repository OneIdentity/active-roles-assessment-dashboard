namespace ActiveRoles.Dashboard.Models;

public class DynamicGroupSummary
{
    public int TotalCount { get; set; }
    public List<DynamicGroupInfo> Items { get; set; } = new();
    public string? Error { get; set; }

    /// <summary>Count of dynamic groups per originating (controlling) service.</summary>
    public Dictionary<string, int> ServiceDistribution { get; set; } = new();
}

public class DynamicGroupInfo
{
    public string Name { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
    public string Guid { get; set; } = string.Empty;
    public string OriginatingService { get; set; } = string.Empty;
    public int RuleCount { get; set; }
    public bool IsExpensive { get; set; } = false;
}
