using System.Text.Json.Serialization;

namespace ActiveRoles.Dashboard.Models;

public class GovernanceKpiSummary
{
    public int TotalCount { get; set; }
    public List<GovernanceKpiInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

public class GovernanceKpiInfo : IPermissionScoped
{
    public string Name { get; set; } = string.Empty;
    public string Domain { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
    public string Guid { get; set; } = string.Empty;

    /// <summary>
    /// Optional resolved trustee(s) for permission-oriented KPIs (e.g. Send As), rendered as a single
    /// comma-separated string of account names. Empty for count-only KPIs.
    /// </summary>
    public string Trustee { get; set; } = string.Empty;

    [JsonIgnore] public IReadOnlyCollection<string> EffectiveLinkGuids { get; set; } = System.Array.Empty<string>();
    [JsonIgnore] public string ObjectClass { get; set; } = string.Empty;
}
