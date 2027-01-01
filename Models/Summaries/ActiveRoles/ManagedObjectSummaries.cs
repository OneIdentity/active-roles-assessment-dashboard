namespace ActiveRoles.Dashboard.Models;

public class ManagedObjectSummary
{
    public int TotalCount { get; set; }
    public List<ManagedObjectDataPoint> DataPoints { get; set; } = new();
    public int InvalidRunCount { get; set; }
    public string? Error { get; set; }
}

public class ManagedObjectDataPoint
{
    public DateTime RunTime { get; set; }
    public bool HasInvalidRunTime { get; set; }
    public string ServiceName { get; set; } = string.Empty;
    public List<ManagedObjectItem> Items { get; set; } = new();
}

public class ManagedObjectItem
{
    public string DisplayName { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public int Count { get; set; }
    public string SourceGuid { get; set; } = string.Empty;
    public string DistinguishedName { get; set; } = string.Empty;
    public string CollectionFailure { get; set; } = string.Empty;
    public bool? CountsValid { get; set; }

    /// <summary>For Azure/Entra tenants: the cloud-only object count from statistics.</summary>
    public int CloudOnlyCount { get; set; }
    /// <summary>For Azure/Entra tenants: the hybrid object count; licensing depends on correlation.</summary>
    public int HybridCount { get; set; }
    /// <summary>For Azure/Entra tenants: the guest object count from statistics.</summary>
    public int GuestCount { get; set; }
}
