namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Inventory of the Entra/Azure tenants managed by Active Roles, discovered from the
/// <c>edsAzureTenantcontainer</c> objects under the Azure configuration base.
/// </summary>
public class TenantSummary
{
    public int TotalCount { get; set; }
    public List<TenantInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

/// <summary>
/// A single AR-managed Entra tenant, with the count of managed objects discovered
/// directly beneath its tenant container (scope=one).
/// </summary>
public class TenantInfo
{
    public string Name { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;

    /// <summary>
    /// Number of managed objects directly under the tenant container (scope=one).
    /// Null when the per-tenant count could not be obtained.
    /// </summary>
    public int? ObjectCount { get; set; }

    /// <summary>
    /// Optional per-tenant diagnostic message (e.g. why the object count is unavailable).
    /// Empty when the tenant was read successfully.
    /// </summary>
    public string Note { get; set; } = string.Empty;
}
