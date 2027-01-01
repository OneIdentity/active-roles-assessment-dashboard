using System.Text.Json.Serialization;

namespace ActiveRoles.Dashboard.Models;

public class DomainSummary
{
    public int TotalCount { get; set; }
    public List<DomainInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

public class DomainInfo : IPermissionScoped
{
    public string Name { get; set; } = string.Empty;
    public string DnsName { get; set; } = string.Empty;
    public bool UseOverride { get; set; } = false;
    public string Dn { get; set; } = string.Empty;
    public string Guid { get; set; } = string.Empty;

    [JsonIgnore] public IReadOnlyCollection<string> EffectiveLinkGuids { get; set; } = System.Array.Empty<string>();
    [JsonIgnore] public string ObjectClass { get; set; } = string.Empty;
}

public class DomainControllersSummary
{
    public int TotalCount { get; set; }
    public List<DomainControllerInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

public class DomainControllerInfo : IPermissionScoped
{
    public string Name { get; set; } = string.Empty;
    public string Domain { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
    public string SiteName { get; set; } = string.Empty;

    /// <summary>True when the domain controller is also a Global Catalog (msDS-isGC = TRUE).</summary>
    public bool IsGlobalCatalog { get; set; }

    [JsonIgnore] public IReadOnlyCollection<string> EffectiveLinkGuids { get; set; } = System.Array.Empty<string>();
    [JsonIgnore] public string ObjectClass { get; set; } = string.Empty;
}
