using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.AdLds;

namespace ActiveRoles.Dashboard.Controllers;

public sealed class SegmentRequest
{
    /// <summary>"Domain", "Tenant" or "Partition" (AD LDS partition ids).</summary>
    public string Dimension { get; set; } = string.Empty;
    public List<string>? Segments { get; set; }
}

public sealed class AdLdsQueryRequest
{
    /// <summary>Null selects all discovered partitions; an empty list selects none.</summary>
    public List<AdLdsPartitionKey>? SelectedPartitions { get; set; }
    /// <summary>When provided, include the detail table for this KPI in the same response.</summary>
    public string? DetailKpiKey { get; set; }
}
