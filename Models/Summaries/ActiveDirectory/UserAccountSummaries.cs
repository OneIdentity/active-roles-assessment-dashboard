using System.Text.Json;
using System.Text.Json.Serialization;

namespace ActiveRoles.Dashboard.Models;

public class ADUserAccountsSummary
{
    public int TotalCount { get; set; }
    public List<JsonElement> Items { get; set; } = new();
    public string? Error { get; set; }

    /// <summary>Reduces this summary to items whose domain is in <paramref name="effectiveDomains"/>.</summary>
    public ADUserAccountsSummary Filter(ISet<string> effectiveDomains)
    {
        if (Error != null || effectiveDomains == null)
            return this;

        var items = Items.Where(i => effectiveDomains.Contains(SegmentAttributes.DomainOf(i))).ToList();
        return new ADUserAccountsSummary { TotalCount = items.Count, Items = items, Error = null };
    }
}

public class ADUserAccountDetailSummary
{
    public int TotalCount { get; set; }
    public List<ADUserAccountDetailInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

/// <summary>
/// A node in a nested group membership tree. Groups may be expanded lazily
/// (Children == null until loaded). Cycles and depth limits are flagged so the
/// UI can render them as terminal leaves instead of recursing forever.
/// </summary>
public class GroupMemberNode
{
    public string Name { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
    public bool IsGroup { get; set; }
    public int Depth { get; set; }

    // Populated only for groups. Null = not yet expanded (lazy load).
    public List<GroupMemberNode>? Children { get; set; }

    // True when this DN already appears higher in the current branch (AD cycle).
    public bool CycleReference { get; set; }

    // Group had members but expansion was stopped by the depth cap.
    public bool DepthLimitReached { get; set; }
}

public class ADUserAccountDetailInfo : IPermissionScoped
{
    public string Name { get; set; } = string.Empty;
    public string Domain { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// For Hybrid (Entra-synced) AD users, the correlated Entra directory object id sourced
    /// from <c>msDS-ExternalDirectoryObjectId</c> (e.g. <c>User_&lt;guid&gt;</c>), indicating where
    /// the account is synced to. Empty for On-Prem-Only users.
    /// </summary>
    public string SyncedIdentity { get; set; } = string.Empty;

    /// <summary>
    /// True when the object is managed by Active Roles (i.e. not excluded from the managed scope
    /// by an effective "Exclude from Managed Scope" policy link). Only managed objects consume licences.
    /// </summary>
    public bool IsManaged { get; set; } = true;

    [JsonIgnore] public IReadOnlyCollection<string> EffectiveLinkGuids { get; set; } = System.Array.Empty<string>();
    [JsonIgnore] public string ObjectClass { get; set; } = string.Empty;
}

public class ExpiringUsersSummary
{
    public int TotalCount { get; set; }
    public List<ExpiringUserInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

public class ExpiringUserInfo : IPermissionScoped
{
    public string Name { get; set; } = string.Empty;
    public string Domain { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
    public DateTime ExpiryDate { get; set; }
    public int DaysUntilExpiry { get; set; }

    [JsonIgnore] public IReadOnlyCollection<string> EffectiveLinkGuids { get; set; } = System.Array.Empty<string>();
    [JsonIgnore] public string ObjectClass { get; set; } = string.Empty;
}
