namespace ActiveRoles.Dashboard.Models;

public class BrokenRuleSummary
{
    public int TotalCount { get; set; }
    public List<BrokenRuleInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

public class BrokenRuleInfo
{
    public string Name { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
    public string Problems { get; set; } = string.Empty;
}
