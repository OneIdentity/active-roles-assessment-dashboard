namespace ActiveRoles.Dashboard.Models;

public class PolicyObjectLinkSummary
{
    public int TotalCount { get; set; }
    public List<PolicyObjectLinkInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

public class PolicyObjectLinkInfo
{
    public string Name { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;

    /// <summary>
    /// Comma-separated list of key attributes that are missing, marking the link as orphaned.
    /// Empty when the link is healthy.
    /// </summary>
    public string MissingAttributes { get; set; } = string.Empty;
}
