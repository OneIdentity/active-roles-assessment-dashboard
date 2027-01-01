namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Tool-only stand-in for the dashboard's session-backed segment filter. The assessment tool
/// always evaluates every domain and tenant, so no selection is ever applied.
/// </summary>
public class SegmentFilterState
{
    public List<string>? Domains { get; set; }

    public List<string>? Tenants { get; set; }

    public List<string>? Partitions { get; set; }

    public SegmentSelection DomainSelection => SegmentSelection.ExplicitOf(Domains);

    public SegmentSelection TenantSelection => SegmentSelection.ExplicitOf(Tenants);

    public SegmentSelection PartitionSelection => SegmentSelection.ExplicitOf(Partitions);
}
