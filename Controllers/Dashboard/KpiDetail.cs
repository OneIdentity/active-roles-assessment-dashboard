namespace ActiveRoles.Dashboard.Controllers;

public sealed class KpiDetail
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public int Count { get; set; }
    public string? Error { get; set; }
    public List<string> Columns { get; set; } = new();
    public List<IReadOnlyList<string>> Rows { get; set; } = new();
    /// <summary>DN of the group itself when its nested membership can be viewed (privileged groups).</summary>
    public string? GroupTreeDn { get; set; }
    /// <summary>Per-row group DN for the nested-membership tree (aligned with Rows; null entries have none).</summary>
    public List<string?>? RowGroupTreeDns { get; set; }
    /// <summary>Exclusions are configured for this KPI but could not be applied to its count.</summary>
    public bool ExclusionsNotApplied { get; set; }
    /// <summary>Configured Active Roles Web Interface base URL (empty when not configured).</summary>
    public string WebInterfaceUrl { get; set; } = string.Empty;
}
