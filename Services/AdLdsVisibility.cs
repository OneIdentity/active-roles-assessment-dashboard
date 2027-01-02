using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Definitions;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Security;

namespace ActiveRoles.Dashboard.Services;

/// <summary>
/// Projects a service-account AD LDS inventory onto what a delegated viewer may see, using the same
/// Access Template rule as AD (<see cref="PermissionScope"/>). A partition is visible only when its
/// root is; objects in a visible partition are filtered individually. Incomplete or malformed
/// evidence is an error rather than an empty or partial result.
/// </summary>
public static class AdLdsVisibility
{
    public static AdLdsInventory Filter(AdLdsInventory inventory, UserSidSet viewer, ArPermissionModel model)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(model);
        if (inventory.DiscoveryError is not null)
            return new AdLdsInventory([], inventory.DiscoveryError);
        if (!model.AccessTemplateLinkPagesComplete || !model.ObservedLinkIdentitiesAndTrusteesValid)
            throw new InvalidOperationException("AD LDS visibility requires complete Access Template Link evidence.");
        if (AdLdsPartitionSelection.Apply(inventory, null).DiscoveryError is not null)
            throw new InvalidOperationException("AD LDS visibility requires unique partition identities.");

        var visible = new List<AdLdsPartitionInventory>();
        foreach (var partition in inventory.Partitions)
        {
            var root = ValidRoot(partition);
            if (!IsVisible(root, viewer, model))
                continue;
            visible.Add(partition with
            {
                Users = FilterDataset(partition.Users, viewer, model),
                Groups = FilterDataset(partition.Groups, viewer, model),
                PasswordUsers = partition.PasswordUsers is null ? null : FilterDataset(partition.PasswordUsers, viewer, model)
            });
        }
        return new AdLdsInventory(visible, null);
    }

    private static JsonElement ValidRoot(AdLdsPartitionInventory partition)
    {
        var root = partition.Root;
        if (root is null || root.Error is not null || root.Items.Count != 1)
            throw new InvalidOperationException("AD LDS visibility requires one successfully collected root object.");
        var item = root.Items[0];
        if (item.ValueKind != JsonValueKind.Object
            || !item.TryGetProperty("distinguishedName", out var dn)
            || dn.ValueKind != JsonValueKind.String
            || !string.Equals(dn.GetString(), partition.Partition.NamingContext, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(SegmentAttributes.ClassOf(item), "domainDNS", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("AD LDS visibility requires a matching domainDNS root object.");
        return item;
    }

    private static DatasetResult FilterDataset(DatasetResult dataset, UserSidSet viewer, ArPermissionModel model)
    {
        if (dataset.Error is not null)
            return new DatasetResult([], dataset.Error);
        var items = new List<JsonElement>(dataset.Items.Count);
        foreach (var item in dataset.Items)
        {
            if (item.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("An AD LDS dataset contains an invalid object.");
            if (IsVisible(item, viewer, model))
                items.Add(item);
        }
        return new DatasetResult(items, null);
    }

    private static bool IsVisible(JsonElement item, UserSidSet viewer, ArPermissionModel model) =>
        PermissionScope.IsVisibleTo(ReadLinks(item), SegmentAttributes.ClassOf(item), viewer, model,
            item.TryGetProperty("distinguishedName", out var dn) && dn.ValueKind == JsonValueKind.String ? dn.GetString() : null);

    // Strict: silently skipping an unreadable link could drop a Deny. An absent value means no links.
    private static IReadOnlyList<string> ReadLinks(JsonElement item)
    {
        if (!item.TryGetProperty(SegmentAttributes.EffectiveLinksAttribute, out var value) || value.ValueKind == JsonValueKind.Null)
            return [];
        var values = value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : [value];
        var links = new List<string>(values.Length);
        foreach (var entry in values)
        {
            if (entry.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(entry.GetString()))
                throw new InvalidOperationException("An AD LDS object has an invalid effective link.");
            var dn = entry.GetString()!.Trim();
            var separator = dn.IndexOf(',');
            if (separator <= 3 || !dn.StartsWith("CN=", StringComparison.OrdinalIgnoreCase)
                || !dn[(separator + 1)..].TrimStart().StartsWith("CN=AT Links,", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("An AD LDS object has an invalid effective link.");
            var linkId = SegmentAttributes.LinkGuidFromDn(dn);
            if (string.IsNullOrWhiteSpace(linkId))
                throw new InvalidOperationException("An AD LDS object has an invalid effective link.");
            links.Add(linkId);
        }
        return links;
    }
}
