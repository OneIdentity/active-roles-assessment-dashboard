using System.Text.Json;
using System.Text.Json.Serialization;

namespace ActiveRoles.Dashboard.Models;

public class ADGroupsSummary
{
    public int TotalCount { get; set; }
    public List<JsonElement> Items { get; set; } = new();
    public string? Error { get; set; }

    /// <summary>
    /// Direct member DNs per group DN (case-insensitive), computed locally from the native
    /// <c>member</c> attribute at collection time. Replaces Active Roles' <c>edsaMember</c>.
    /// </summary>
    [JsonIgnore]
    public Dictionary<string, List<string>> DirectByDn { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Indirect (transitive) member DNs per group DN (case-insensitive), computed locally from
    /// nested-group membership at collection time. Replaces Active Roles' <c>edsaMemberIndirect</c>.
    /// </summary>
    [JsonIgnore]
    public Dictionary<string, List<string>> IndirectByDn { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Direct member COUNT per group DN. Unlike <see cref="DirectByDn"/> (the full DN lists,
    /// which are transient and can be enormous), this compact projection is serialized so the
    /// derived group-detail counts remain correct after the summary is round-tripped through the
    /// session store (where the bulky raw <c>member</c> arrays are stripped to control size).
    /// </summary>
    public Dictionary<string, int> DirectCountByDn { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Indirect (transitive) member COUNT per group DN. Serialized companion to
    /// <see cref="IndirectByDn"/>; see <see cref="DirectCountByDn"/> for the rationale.
    /// </summary>
    public Dictionary<string, int> IndirectCountByDn { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Direct members of each group that are themselves groups in this summary, keyed by group DN.
    /// Serialized (unlike <see cref="DirectByDn"/>) and small, so nesting-based KPIs such as circular
    /// group nesting still see the group graph after the raw <c>member</c> arrays are stripped.
    /// </summary>
    public Dictionary<string, List<string>> GroupMembersByDn { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Nesting depth per group DN (longest chain of nested groups; a cycle counts as one level),
    /// computed by <see cref="Services.GroupNestingAnalyzer"/>. Serialized and compact.
    /// </summary>
    public Dictionary<string, int> NestingDepthByDn { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Group DNs that lie on a membership cycle (exact, SCC-based).</summary>
    public HashSet<string> CircularGroupDns { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Number of members reachable through more than one path, per group DN (only non-zero entries).</summary>
    public Dictionary<string, int> MultiPathCountByDn { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when multi-path analysis was skipped because the graph exceeded the configured limit.</summary>
    public bool MultiPathSkipped { get; set; }

    /// <summary>Attribute carrying a group's nesting depth in the definition dataset.</summary>
    public const string NestingDepthAttribute = "nestingDepth";

    /// <summary>Attribute carrying a group's multi-path member count in the definition dataset.</summary>
    public const string MultiPathMemberCountAttribute = "multiPathMemberCount";

    /// <summary>Attribute flagging ('TRUE'/'FALSE') a group that sits on a nesting cycle.</summary>
    public const string CircularNestingAttribute = "circularNesting";

    /// <summary>Attribute carrying a group's direct member count in the definition dataset.</summary>
    public const string DirectMemberCountAttribute = "directMemberCount";

    /// <summary>Attribute carrying a group's indirect (transitive) member count in the definition dataset.</summary>
    public const string IndirectMemberCountAttribute = "indirectMemberCount";

    private (List<JsonElement> Source, List<JsonElement> Items)? _datasetItems;

    /// <summary>
    /// Group items for the definition dataset, each carrying the locally computed direct and
    /// indirect member counts so drilldowns can show them. Cached per <see cref="Items"/> list.
    /// </summary>
    public List<JsonElement> ToDatasetItems()
    {
        if (_datasetItems is { } cached && ReferenceEquals(cached.Source, Items))
            return cached.Items;

        var items = Items.Select(i =>
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(i.GetRawText()) as System.Text.Json.Nodes.JsonObject ?? [];
            var dn = SegmentAttributes.AttrOf(i, "distinguishedName");
            node[DirectMemberCountAttribute] = DirectByDn.TryGetValue(dn, out var d) ? d.Count : DirectCountByDn.GetValueOrDefault(dn);
            node[IndirectMemberCountAttribute] = IndirectByDn.TryGetValue(dn, out var n) ? n.Count : IndirectCountByDn.GetValueOrDefault(dn);
            node[NestingDepthAttribute] = NestingDepthByDn.GetValueOrDefault(dn);
            node[MultiPathMemberCountAttribute] = MultiPathCountByDn.GetValueOrDefault(dn);
            node[CircularNestingAttribute] = CircularGroupDns.Contains(dn) ? "TRUE" : "FALSE";
            if (!SegmentAttributes.MultiAttrOf(i, "member").Any() && GroupMembersByDn.TryGetValue(dn, out var nested) && nested.Count > 0)
                node["member"] = new System.Text.Json.Nodes.JsonArray(nested.Select(m => (System.Text.Json.Nodes.JsonNode?)m).ToArray());
            return JsonSerializer.SerializeToElement(node);
        }).ToList();
        _datasetItems = (Items, items);
        return items;
    }

    /// <summary>Reduces this summary to items whose domain is in <paramref name="effectiveDomains"/>.</summary>
    public ADGroupsSummary Filter(ISet<string> effectiveDomains)
    {
        if (Error != null || effectiveDomains == null)
            return this;

        var items = Items.Where(i => effectiveDomains.Contains(SegmentAttributes.DomainOf(i))).ToList();
        // The membership maps
        // retained items still resolve, and unused keys are harmless.
        return new ADGroupsSummary
        {
            TotalCount = items.Count,
            Items = items,
            Error = null,
            DirectByDn = DirectByDn,
            IndirectByDn = IndirectByDn,
            GroupMembersByDn = GroupMembersByDn,
            DirectCountByDn = DirectCountByDn,
            IndirectCountByDn = IndirectCountByDn,
            NestingDepthByDn = NestingDepthByDn,
            CircularGroupDns = CircularGroupDns,
            MultiPathCountByDn = MultiPathCountByDn,
            MultiPathSkipped = MultiPathSkipped
        };
    }

    /// <summary>
    /// Returns a copy of this summary whose raw items have the bulky native <c>member</c> DN
    /// arrays removed, so it is safe to persist in the (size-sensitive) session store without
    /// bloating the serialized blob on large directories. Membership counts are preserved via
    /// <see cref="DirectCountByDn"/>/<see cref="IndirectCountByDn"/>, and the transient DN-list
    /// maps are carried over by reference (they are <c>[JsonIgnore]</c> and not serialized).
    /// The original instance is left unmodified.
    /// </summary>
    public ADGroupsSummary WithoutMemberPayload()
    {
        if (Items.Count == 0)
            return this;

        return new ADGroupsSummary
        {
            TotalCount = TotalCount,
            Items = Items.Select(i => SegmentAttributes.WithoutAttribute(i, "member")).ToList(),
            Error = Error,
            DirectByDn = DirectByDn,
            IndirectByDn = IndirectByDn,
            GroupMembersByDn = GroupMembersByDn,
            DirectCountByDn = DirectCountByDn,
            IndirectCountByDn = IndirectCountByDn,
            NestingDepthByDn = NestingDepthByDn,
            CircularGroupDns = CircularGroupDns,
            MultiPathCountByDn = MultiPathCountByDn,
            MultiPathSkipped = MultiPathSkipped
        };
    }
}
