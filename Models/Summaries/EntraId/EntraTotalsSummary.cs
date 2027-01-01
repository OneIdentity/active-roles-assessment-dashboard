using System.Text.Json;
using System.Text.Json.Serialization;

namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Aggregated totals for all Entra object types across every connected tenant.
/// <see cref="Items"/> retains each object's source tenant for later filtering/breakdowns.
/// </summary>
public class EntraTotalsSummary
{
    /// <summary>Grand total across all object types and tenants.</summary>
    public int TotalCount { get; set; }

    /// <summary>Tenant names discovered under the Azure configuration base.</summary>
    public List<string> Tenants { get; set; } = new();

    /// <summary>Per-object-type counts (aggregated across tenants).</summary>
    public List<EntraObjectTypeCount> ByObjectType { get; set; } = new();

    /// <summary>All collected objects, each tagged with its source tenant and object type.</summary>
    public List<EntraObjectInfo> Items { get; set; } = new();

    public string? Error { get; set; }

    /// <summary>
    /// True once group membership (the <c>member</c> attribute) and owner
    /// (<c>edsaAzureGroupManagedBy</c>) have been lazily loaded and merged into the group
    /// items' raw data. The membership-dependent KPIs (Empty Groups, No Group Owner,
    /// Guest-Containing Groups) are only meaningful when this is true.
    /// </summary>
    public bool MembershipLoaded { get; set; }

    /// <summary>
    /// Effective (non-blocking) "Exclude from Managed Scope" policy link DNs. Populated by the
    /// service layer. An Entra user whose <c>edsvaAPOLinksEffective</c> contains one of these DNs
    /// is excluded from Active Roles management and does not consume a licence.
    /// </summary>
    [JsonIgnore] public HashSet<string> ExcludeLinkDns { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns true when the Entra object is managed (not excluded from the managed scope).</summary>
    private bool IsEntraObjectManaged(EntraObjectInfo info)
    {
        if (ExcludeLinkDns.Count == 0) return true;
        var links = SegmentAttributes.MultiAttrOf(info.Raw, "edsvaAPOLinksEffective");
        foreach (var dn in links)
        {
            if (!string.IsNullOrWhiteSpace(dn) && ExcludeLinkDns.Contains(dn.Trim()))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Number of group items whose membership has already been lazily loaded (across one or
    /// more batches). Persisted in session so that navigating between dashboard pages resumes
    /// batched loading from this offset instead of restarting from the full group count.
    /// </summary>
    public int MembershipLoadedCount { get; set; }

    /// <summary>
    /// Nesting depth per cloud-only Entra group DN (a cycle counts as one level). Computed by
    /// <see cref="Services.GroupNestingAnalyzer"/> once <see cref="MembershipLoaded"/> is true.
    /// </summary>
    public Dictionary<string, int> NestingDepthByDn { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Cloud-only Entra group DNs that lie on a membership cycle.</summary>
    public HashSet<string> CircularGroupDns { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Number of members reachable through more than one path, per cloud-only group DN (non-zero only).</summary>
    public Dictionary<string, int> MultiPathCountByDn { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when multi-path analysis was skipped because the graph exceeded the configured limit.</summary>
    public bool MultiPathSkipped { get; set; }

    /// <summary>Definition dataset id exposing <see cref="Items"/> to generic KPI definitions.</summary>
    public const string DatasetId = "EntraObjects";

    /// <summary>Attribute added to each dataset item carrying its <see cref="EntraObjectType"/> name.</summary>
    public const string DatasetObjectTypeAttribute = "entraObjectType";

    /// <summary>Attribute added to each dataset item carrying its source tenant.</summary>
    public const string DatasetTenantAttribute = "entraTenant";

    /// <summary>
    /// Projects <see cref="Items"/> into definition dataset items: the raw attributes plus the
    /// object type and tenant, which are not part of the raw Active Roles data.
    /// </summary>
    public IReadOnlyList<JsonElement> ToDatasetItems()
    {
        var list = new List<JsonElement>(Items.Count);
        foreach (var item in Items)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                if (item.Raw.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in item.Raw.EnumerateObject())
                    {
                        if (p.Name is DatasetObjectTypeAttribute or DatasetTenantAttribute
                            or ADGroupsSummary.NestingDepthAttribute or ADGroupsSummary.MultiPathMemberCountAttribute
                            or ADGroupsSummary.CircularNestingAttribute) continue;
                        p.WriteTo(writer);
                    }
                }
                writer.WriteString(DatasetObjectTypeAttribute, item.ObjectType.ToString());
                writer.WriteString(DatasetTenantAttribute, item.Tenant);
                var dn = item.Dn ?? string.Empty;
                writer.WriteNumber(ADGroupsSummary.NestingDepthAttribute, NestingDepthByDn.GetValueOrDefault(dn));
                writer.WriteNumber(ADGroupsSummary.MultiPathMemberCountAttribute, MultiPathCountByDn.GetValueOrDefault(dn));
                writer.WriteString(ADGroupsSummary.CircularNestingAttribute, CircularGroupDns.Contains(dn) ? "TRUE" : "FALSE");
                writer.WriteEndObject();
            }
            using var doc = JsonDocument.Parse(stream.ToArray());
            list.Add(doc.RootElement.Clone());
        }
        return list;
    }

    public int CountFor(EntraObjectType type) =>
        ByObjectType.FirstOrDefault(c => c.ObjectType == type)?.TotalCount ?? 0;

    /// <summary>
    /// True when the collected set contains at least one Entra group object of any type. Used
    /// to decide whether the membership-dependent KPIs (and the "membership still loading"
    /// staleness guard) are relevant at all.
    /// </summary>
    public bool HasGroupObjects =>
        Items.Any(i => i.ObjectType is EntraObjectType.DistributionGroup
            or EntraObjectType.DynamicDistributionGroup
            or EntraObjectType.Microsoft365Group
            or EntraObjectType.SecurityGroup);

    /// <summary>
    /// True when there are Entra group objects but their lazily-loaded membership/owner data
    /// has not been merged in yet. While this is true, the membership-dependent Entra Groups
    /// KPIs (Empty Groups, No Group Owner, Guest-Containing Groups, Single-Owner Groups, Large
    /// Groups) report provisional (typically zero) counts and should not be treated as final by
    /// snapshots, assessments, or the MITRE exposure view.
    /// </summary>
    public bool MembershipDataPending => HasGroupObjects && !MembershipLoaded;


    /// <summary>
    /// Per-tenant counts for a given object type, in discovered-tenant order. Only tenants
    /// in <see cref="Tenants"/> (the effective/selected set after filtering) are returned,
    /// so the Entra dashboard's source-split charts break down by selected tenant.
    /// </summary>
    /// <summary>
    /// Reads the account-enabled state for an Entra user from its raw attributes.
    /// The Active Roles attribute <c>edsaAzureUserAccountEnabled</c> is a boolean-like
    /// string ("TRUE"/"FALSE"); an account is treated as enabled unless explicitly FALSE.
    /// </summary>
    private static bool IsEntraUserEnabled(EntraObjectInfo info)
    {
        var raw = SegmentAttributes.AttrOf(info.Raw, "edsaAzureUserAccountEnabled");
        return !string.Equals(raw, "FALSE", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase)
            && raw != "0";
    }

    /// <summary>
    /// Projects the Entra <see cref="EntraObjectType.User"/> objects into user-account
    /// detail rows (Name / Tenant / DN / Enabled) for the User Accounts category KPIs and
    /// drilldowns. When <paramref name="enabled"/> is non-null the result is filtered to
    /// enabled (true) or disabled (false) accounts; when <paramref name="noManager"/> is
    /// true only users without a <c>manager</c> value are returned.
    /// </summary>
    public EntraUserDetailSummary EntraUsers(bool? enabled = null, bool noManager = false, bool? onPremSynced = null)
    {
        if (Error != null)
            return new EntraUserDetailSummary { Error = Error };

        var users = Items.Where(i => i.ObjectType == EntraObjectType.User);
        var rows = new List<EntraUserDetailInfo>();
        foreach (var u in users)
        {
            var isEnabled = IsEntraUserEnabled(u);
            if (enabled.HasValue && isEnabled != enabled.Value) continue;

            if (noManager)
            {
                var manager = SegmentAttributes.AttrOf(u.Raw, "manager");
                if (!string.IsNullOrWhiteSpace(manager)) continue;
            }

            var syncRaw = SegmentAttributes.AttrOf(u.Raw, "edsvaOnPremisesSyncEnabled");
            var synced = string.Equals(syncRaw, "true", StringComparison.OrdinalIgnoreCase) || syncRaw == "1";
            if (onPremSynced.HasValue && synced != onPremSynced.Value) continue;

            rows.Add(new EntraUserDetailInfo
            {
                Name = u.Name,
                Tenant = u.Tenant,
                Dn = u.Dn,
                Enabled = isEnabled,
                IsManaged = IsEntraObjectManaged(u),
                SyncedIdentity = synced ? "On-premises Active Directory" : string.Empty
            });
        }

        return new EntraUserDetailSummary { Items = rows, TotalCount = rows.Count };
    }

    /// <summary>
    /// Projects the Entra <see cref="EntraObjectType.GuestUser"/> objects into user-account
    /// detail rows (Name / Tenant / DN / Enabled) for the Guest Users KPI and its drilldown.
    /// </summary>
    public EntraUserDetailSummary GuestUsers()
    {
        if (Error != null)
            return new EntraUserDetailSummary { Error = Error };

        var rows = Items
            .Where(i => i.ObjectType == EntraObjectType.GuestUser)
            .Select(u => new EntraUserDetailInfo
            {
                Name = u.Name,
                Tenant = u.Tenant,
                Dn = u.Dn,
                Enabled = IsEntraUserEnabled(u),
                IsManaged = IsEntraObjectManaged(u)
            })
            .ToList();

        return new EntraUserDetailSummary { Items = rows, TotalCount = rows.Count };
    }

    /// <summary>
    /// Projects the collected Entra objects of a given <paramref name="type"/> into simple
    /// detail rows (Name / Tenant / DN) for a Groups category KPI drilldown.
    /// </summary>
    public EntraGroupDetailSummary EntraObjectsOf(EntraObjectType type)
    {
        if (Error != null)
            return new EntraGroupDetailSummary { Error = Error };

        var rows = Items
            .Where(i => i.ObjectType == type)
            .Select(o => new EntraGroupDetailInfo
            {
                Name = o.Name,
                Tenant = o.Tenant,
                Dn = o.Dn
            })
            .ToList();

        return new EntraGroupDetailSummary { Items = rows, TotalCount = rows.Count };
    }

    /// <summary>
    /// Projects Entra group objects (across all four group types) that have no direct
    /// members, using the Active Roles <c>member</c> attribute. An absent or empty
    /// <c>member</c> value indicates an empty group. Backs the Empty Groups hygiene KPI
    /// drilldown for the Entra Groups category.
    /// </summary>
    public EntraGroupDetailSummary EntraEmptyGroups()
    {
        if (Error != null)
            return new EntraGroupDetailSummary { Error = Error };

        var rows = Items
            .Where(i => i.ObjectType is EntraObjectType.DistributionGroup
                or EntraObjectType.DynamicDistributionGroup
                or EntraObjectType.Microsoft365Group
                or EntraObjectType.SecurityGroup)
            .Where(i => string.IsNullOrWhiteSpace(SegmentAttributes.AttrOf(i.Raw, "member")))
            .Select(o => new EntraGroupDetailInfo
            {
                Name = o.Name,
                Tenant = o.Tenant,
                Dn = o.Dn
            })
            .ToList();

        return new EntraGroupDetailSummary { Items = rows, TotalCount = rows.Count };
    }

    /// <summary>
    /// Projects Entra group objects (across all four group types) that have no owner,
    /// using the Active Roles <c>edsaAzureGroupManagedBy</c> multi-valued owner attribute.
    /// An absent or empty value indicates the group has no assigned owner. Backs the
    /// No Group Owner hygiene KPI drilldown for the Entra Groups category.
    /// </summary>
    public EntraGroupDetailSummary EntraNoGroupOwnerGroups()
    {
        if (Error != null)
            return new EntraGroupDetailSummary { Error = Error };

        var rows = Items
            .Where(i => i.ObjectType is EntraObjectType.DistributionGroup
                or EntraObjectType.DynamicDistributionGroup
                or EntraObjectType.Microsoft365Group
                or EntraObjectType.SecurityGroup)
            .Where(i => string.IsNullOrWhiteSpace(SegmentAttributes.AttrOf(i.Raw, "edsaAzureGroupManagedBy")))
            .Select(o => new EntraGroupDetailInfo
            {
                Name = o.Name,
                Tenant = o.Tenant,
                Dn = o.Dn
            })
            .ToList();

        return new EntraGroupDetailSummary { Items = rows, TotalCount = rows.Count };
    }

    /// <summary>
    /// Projects Entra group objects (across all four group types) that contain at least one
    /// guest (B2B) member. Guest membership is determined by cross-referencing each group's
    /// <c>member</c> DNs against the set of collected guest-user DNs, so no per-member
    /// attribute lookup is required. Backs the Guest-Containing Groups hygiene KPI drilldown.
    /// </summary>
    public EntraGroupDetailSummary EntraGuestContainingGroups()
    {
        if (Error != null)
            return new EntraGroupDetailSummary { Error = Error };

        var guestDns = Items
            .Where(i => i.ObjectType == EntraObjectType.GuestUser)
            .Select(i => i.Dn)
            .Where(dn => !string.IsNullOrWhiteSpace(dn))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var rows = Items
            .Where(i => i.ObjectType is EntraObjectType.DistributionGroup
                or EntraObjectType.DynamicDistributionGroup
                or EntraObjectType.Microsoft365Group
                or EntraObjectType.SecurityGroup)
            .Where(i => SegmentAttributes.MultiAttrOf(i.Raw, "member")
                .Any(dn => guestDns.Contains(dn)))
            .Select(o => new EntraGroupDetailInfo
            {
                Name = o.Name,
                Tenant = o.Tenant,
                Dn = o.Dn
            })
            .ToList();

        return new EntraGroupDetailSummary { Items = rows, TotalCount = rows.Count };
    }

    /// <summary>
    /// Projects Microsoft 365 group objects whose <c>visibility</c> is <c>Public</c>.
    /// Public M365 groups allow any member to join and see content, so they are surfaced
    /// as an external-exposure hygiene signal. Uses the eagerly-loaded <c>visibility</c>
    /// attribute (no membership load required).
    /// </summary>
    public EntraGroupDetailSummary EntraPublicGroups()
    {
        if (Error != null)
            return new EntraGroupDetailSummary { Error = Error };

        var rows = Items
            .Where(i => i.ObjectType == EntraObjectType.Microsoft365Group)
            .Where(i => string.Equals(
                SegmentAttributes.AttrOf(i.Raw, "visibility"), "Public", StringComparison.OrdinalIgnoreCase))
            .Select(o => new EntraGroupDetailInfo
            {
                Name = o.Name,
                Tenant = o.Tenant,
                Dn = o.Dn
            })
            .ToList();

        return new EntraGroupDetailSummary { Items = rows, TotalCount = rows.Count };
    }

    /// <summary>
    /// Projects Entra group objects synchronized from on-premises Active Directory, using
    /// the eagerly-loaded <c>edsvaOnPremisesSyncEnabled</c> attribute. On-prem-synced groups
    /// cannot have their membership managed in the cloud, so surfacing them aids hybrid
    /// governance. No membership load required.
    /// </summary>
    public EntraGroupDetailSummary EntraOnPremSyncedGroups()
    {
        if (Error != null)
            return new EntraGroupDetailSummary { Error = Error };

        var rows = Items
            .Where(i => i.ObjectType is EntraObjectType.DistributionGroup
                or EntraObjectType.DynamicDistributionGroup
                or EntraObjectType.Microsoft365Group
                or EntraObjectType.SecurityGroup)
            .Where(i =>
            {
                var v = SegmentAttributes.AttrOf(i.Raw, "edsvaOnPremisesSyncEnabled");
                return string.Equals(v, "true", StringComparison.OrdinalIgnoreCase) || v == "1";
            })
            .Select(o => new EntraGroupDetailInfo
            {
                Name = o.Name,
                Tenant = o.Tenant,
                Dn = o.Dn
            })
            .ToList();

        return new EntraGroupDetailSummary { Items = rows, TotalCount = rows.Count };
    }

    /// <summary>
    /// Projects Entra group objects (across all four group types) that have exactly one
    /// owner in the <c>edsaAzureGroupManagedBy</c> multi-valued owner attribute. A single
    /// owner is an orphaning risk (the group becomes unmanaged if that owner leaves).
    /// Depends on the lazily-loaded owner attribute.
    /// </summary>
    public EntraGroupDetailSummary EntraSingleOwnerGroups()
    {
        if (Error != null)
            return new EntraGroupDetailSummary { Error = Error };

        var rows = Items
            .Where(i => i.ObjectType is EntraObjectType.DistributionGroup
                or EntraObjectType.DynamicDistributionGroup
                or EntraObjectType.Microsoft365Group
                or EntraObjectType.SecurityGroup)
            .Where(i => SegmentAttributes.MultiAttrOf(i.Raw, "edsaAzureGroupManagedBy").Count() == 1)
            .Select(o => new EntraGroupDetailInfo
            {
                Name = o.Name,
                Tenant = o.Tenant,
                Dn = o.Dn
            })
            .ToList();

        return new EntraGroupDetailSummary { Items = rows, TotalCount = rows.Count };
    }

    /// <summary>
    /// Projects Entra group objects (across all four group types) whose direct member count
    /// (the lazily-loaded <c>member</c> attribute) meets or exceeds <paramref name="threshold"/>.
    /// Oversized groups have a large access blast radius and are access-review candidates.
    /// </summary>
    public EntraGroupDetailSummary EntraLargeGroups(int threshold)
    {
        if (Error != null)
            return new EntraGroupDetailSummary { Error = Error };

        if (threshold < 1) threshold = 1;

        var rows = Items
            .Where(i => i.ObjectType is EntraObjectType.DistributionGroup
                or EntraObjectType.DynamicDistributionGroup
                or EntraObjectType.Microsoft365Group
                or EntraObjectType.SecurityGroup)
            .Where(i => SegmentAttributes.MultiAttrOf(i.Raw, "member").Count() >= threshold)
            .Select(o => new EntraGroupDetailInfo
            {
                Name = o.Name,
                Tenant = o.Tenant,
                Dn = o.Dn
            })
            .ToList();

        return new EntraGroupDetailSummary { Items = rows, TotalCount = rows.Count };
    }

    /// expose a reliable userType flag, so this is derived from the presence of the
    /// <c>#EXT#</c> marker in <c>edsaAzureUserPrincipalName</c>.
    /// </summary>
    private static bool IsExternalUser(EntraObjectInfo info)
    {
        var upn = SegmentAttributes.AttrOf(info.Raw, "edsaAzureUserPrincipalName");
        return !string.IsNullOrEmpty(upn)
            && upn.Contains("#EXT#", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Resolves the home tenant of an external user from the portion of
    /// <c>edsaAzureUserPrincipalName</c> before the <c>#EXT#</c> marker, e.g.
    /// <c>dane_barentine.com#EXT#@mistyvalley.onmicrosoft.com</c> resolves to
    /// <c>barentine.com</c>. Returns an empty string when the value cannot be parsed.
    /// </summary>
    private static string HomeTenantOf(EntraObjectInfo info) =>
        HomeTenantOfUpn(SegmentAttributes.AttrOf(info.Raw, "edsaAzureUserPrincipalName"));

    /// <summary>Home tenant parsed from an external user's UPN; empty when not external.</summary>
    internal static string HomeTenantOfUpn(string? upn)
    {
        if (string.IsNullOrEmpty(upn))
            return string.Empty;

        var extIndex = upn.IndexOf("#EXT#", StringComparison.OrdinalIgnoreCase);
        if (extIndex < 0)
            return string.Empty;

        var local = upn.Substring(0, extIndex);
        var lastUnderscore = local.LastIndexOf('_');
        return lastUnderscore >= 0 && lastUnderscore < local.Length - 1
            ? local.Substring(lastUnderscore + 1)
            : local;
    }

    /// <summary>
    /// Projects the Entra user-account objects into detail rows filtered to internal
    /// (<paramref name="external"/> = false) or external (<paramref name="external"/> = true)
    /// accounts. From a dashboard perspective an account is external when its
    /// <c>edsaAzureUserPrincipalName</c> contains the <c>#EXT#</c> marker, regardless of the
    /// Active Roles object class (both <see cref="EntraObjectType.User"/> and
    /// <see cref="EntraObjectType.GuestUser"/> are considered) or the parent container.
    /// External rows include the resolved <see cref="EntraUserDetailInfo.HomeTenant"/>.
    /// </summary>
    public EntraUserDetailSummary EntraUsersByOrigin(bool external)
    {
        if (Error != null)
            return new EntraUserDetailSummary { Error = Error };

        var rows = Items
            .Where(i => (i.ObjectType == EntraObjectType.User || i.ObjectType == EntraObjectType.GuestUser)
                        && IsExternalUser(i) == external)
            .Select(u => new EntraUserDetailInfo
            {
                Name = u.Name,
                Tenant = u.Tenant,
                Dn = u.Dn,
                Enabled = IsEntraUserEnabled(u),
                HomeTenant = external ? HomeTenantOf(u) : string.Empty
            })
            .ToList();

        return new EntraUserDetailSummary { Items = rows, TotalCount = rows.Count };
    }

    public IReadOnlyList<(string Tenant, int Count)> CountForByTenant(EntraObjectType type)
    {
        if (Error != null) return Array.Empty<(string, int)>();
        var counts = Items
            .Where(i => i.ObjectType == type)
            .GroupBy(i => i.Tenant, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        return Tenants
            .Select(t => (t, counts.TryGetValue(t, out var c) ? c : 0))
            .ToList();
    }

    /// <summary>
    /// Returns a new summary reduced to the effective tenant set for the given selection.
    /// This is the single server-side filter choke point for Entra: both live tiles and the
    /// per-segment export project onto the result of this reduction, so filtering logic lives
    /// in exactly one place. On error, the error is preserved and no filtering is attempted.
    /// </summary>
    public EntraTotalsSummary Filter(SegmentSelection selection)
    {
        if (Error != null)
            return this;

        var effective = selection.Resolve(Tenants);
        var effectiveSet = new HashSet<string>(effective, StringComparer.OrdinalIgnoreCase);

        // Fast path: nothing to reduce.
        if (effectiveSet.Count == Tenants.Count && Tenants.All(effectiveSet.Contains))
            return this;

        var items = Items.Where(i => effectiveSet.Contains(i.Tenant)).ToList();

        var byType = items
            .GroupBy(i => i.ObjectType)
            .Select(g => new EntraObjectTypeCount { ObjectType = g.Key, TotalCount = g.Count() })
            .ToList();

        return new EntraTotalsSummary
        {
            Tenants = effective.ToList(),
            Items = items,
            ByObjectType = byType,
            TotalCount = items.Count,
            Error = null,
            MembershipLoaded = MembershipLoaded,
            MembershipLoadedCount = MembershipLoadedCount,
            NestingDepthByDn = NestingDepthByDn,
            CircularGroupDns = CircularGroupDns,
            MultiPathCountByDn = MultiPathCountByDn,
            MultiPathSkipped = MultiPathSkipped
        };
    }
}
