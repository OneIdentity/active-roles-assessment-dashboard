using System.Text.Json;
using ActiveRolesDashboard.Models;

namespace ActiveRolesDashboard.Services;

/// <summary>
/// Evaluates candidate partition visibility from collected application roots. This alone does not
/// establish authenticated identity, complete group membership, or attribute-level read access.
/// </summary>
public static class AdLdsPartitionVisibility
{
    public static IReadOnlyList<AdLdsPartitionKey> Evaluate(AdLdsInventory inventory, UserSidSet viewer, ArPermissionModel model)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(model);
        if (inventory.DiscoveryError is not null)
            throw new InvalidOperationException("AD LDS partition visibility cannot be evaluated after a discovery failure.");
        if (!model.AccessTemplateLinkPagesComplete || !model.ObservedLinkIdentitiesAndTrusteesValid)
            throw new InvalidOperationException("AD LDS partition visibility requires complete Access Template Link evidence.");

        var selection = AdLdsPartitionSelection.Apply(inventory, null);
        if (selection.DiscoveryError is not null)
            throw new InvalidOperationException("AD LDS partition visibility requires unique partition identities.");

        var visible = new List<AdLdsPartitionKey>();
        foreach (var partition in inventory.Partitions)
        {
            var root = partition.Root;
            if (root is null || root.Error is not null || root.Items.Count != 1)
                throw new InvalidOperationException("AD LDS partition visibility requires one successfully collected root object.");
            var item = root.Items[0];
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("distinguishedName", out var dn)
                || dn.ValueKind != JsonValueKind.String
                || !string.Equals(dn.GetString(), partition.Partition.NamingContext, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(SegmentAttributes.ClassOf(item), "domainDNS", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("AD LDS partition visibility requires a matching domainDNS root object.");

            var links = ReadLinks(item);
            if (AccessTemplatePropertyEvidence.HasObservedListObjectGrant(links, "domainDNS", viewer, model))
                visible.Add(new AdLdsPartitionKey(partition.Partition.ConfigurationNamingContext, partition.Partition.NamingContext));
        }
        return visible;
    }

    private static IReadOnlyList<string> ReadLinks(JsonElement item)
    {
        if (!item.TryGetProperty(SegmentAttributes.EffectiveLinksAttribute, out var value))
            throw new InvalidOperationException("AD LDS partition visibility requires effective links on each root.");
        var values = value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : [value];
        var links = new List<string>(values.Length);
        foreach (var entry in values)
        {
            if (entry.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(entry.GetString()))
                throw new InvalidOperationException("An AD LDS root has an invalid effective link.");
            var dn = entry.GetString()!.Trim();
            var separator = dn.IndexOf(',');
            if (separator <= 3 || !dn.StartsWith("CN=", StringComparison.OrdinalIgnoreCase)
                || !dn[(separator + 1)..].TrimStart().StartsWith("CN=AT Links,", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("An AD LDS root has an invalid effective link.");
            var linkId = SegmentAttributes.LinkGuidFromDn(dn);
            if (string.IsNullOrWhiteSpace(linkId))
                throw new InvalidOperationException("An AD LDS root has an invalid effective link.");
            links.Add(linkId);
        }
        return links;
    }
}
