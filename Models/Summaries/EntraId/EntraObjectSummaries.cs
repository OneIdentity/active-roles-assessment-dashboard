using System.Text.Json;

namespace ActiveRoles.Dashboard.Models;

/// <summary>A single Entra object with its resolved source tenant and object type.</summary>
public class EntraObjectInfo
{
    public string Name { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
    public string Tenant { get; set; } = string.Empty;
    public EntraObjectType ObjectType { get; set; }
    public JsonElement Raw { get; set; }
}

/// <summary>A single Entra user-account detail row (Name / Tenant / DN / Enabled).</summary>
public class EntraUserDetailInfo
{
    public string Name { get; set; } = string.Empty;
    public string Tenant { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
    public bool Enabled { get; set; }

    /// <summary>
    /// True when the Entra user is managed by Active Roles (not excluded from the managed scope
    /// by an effective "Exclude from Managed Scope" policy link). Only managed users consume licences.
    /// </summary>
    public bool IsManaged { get; set; } = true;

    /// portion of <c>edsaAzureUserPrincipalName</c> before the <c>#EXT#</c> marker.
    /// Empty for internal users.
    /// </summary>
    public string HomeTenant { get; set; } = string.Empty;

    /// <summary>
    /// For Hybrid (on-premises synced) Entra users, an optional correlation value indicating
    /// where the account is synced from. Populated best-effort and left empty when no
    /// correlation identifier is loaded. Cloud-Only users are always empty.
    /// </summary>
    public string SyncedIdentity { get; set; } = string.Empty;
}

/// <summary>A derived detail list of Entra user accounts for a User Accounts KPI drilldown.</summary>
public class EntraUserDetailSummary
{
    public int TotalCount { get; set; }
    public List<EntraUserDetailInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

/// <summary>A single Entra group detail row (Name / Tenant / DN).</summary>
public class EntraGroupDetailInfo
{
    public string Name { get; set; } = string.Empty;
    public string Tenant { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
}

/// <summary>A derived detail list of Entra group objects for a Groups KPI drilldown.</summary>
public class EntraGroupDetailSummary
{
    public int TotalCount { get; set; }
    public List<EntraGroupDetailInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

/// <summary>Per-object-type count within the aggregated Entra totals.</summary>
public class EntraObjectTypeCount
{
    public EntraObjectType ObjectType { get; set; }
    public string DisplayName => EntraObjectTypeInfo.DisplayName(ObjectType);
    public int TotalCount { get; set; }
    public string? Error { get; set; }
}
