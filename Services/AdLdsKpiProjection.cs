using System.Globalization;
using System.Text.Json;
using ActiveRolesDashboard.Models.Definitions;
using ActiveRolesDashboard.Models.Reporting;

namespace ActiveRolesDashboard.Services;

/// <summary>Projects a complete AD LDS application-partition inventory into dashboard-ready values and detail tables.</summary>
public static class AdLdsKpiProjection
{
    public sealed record Metric(KpiResult Result, ReportTable Table);

    private sealed record SourceItem(string Partition, string Configuration, JsonElement Item);
    private sealed record StateMetric(string Key, string Attribute, uint Flag, bool Expected);

    private static readonly StateMetric[] StateMetrics =
    [
        new("AdLdsEnabledUsers", "msDS-UserAccountDisabled", 0x2, false),
        new("AdLdsDisabledUsers", "msDS-UserAccountDisabled", 0x2, true),
        new("AdLdsLockedUsers", "ms-DS-UserAccountAutoLocked", 0x10, true),
        new("AdLdsPasswordNotRequired", "ms-DS-UserPasswordNotRequired", 0x20, true),
        new("AdLdsPasswordNeverExpires", "msDS-UserDontExpirePassword", 0x10000, true)
    ];

    public static IReadOnlyDictionary<string, Metric> Create(AdLdsInventory inventory, IReadOnlyCollection<AdLdsPartitionKey>? selectedPartitions = null)
    {
        inventory = AdLdsPartitionSelection.Apply(inventory, selectedPartitions);
        var result = new Dictionary<string, Metric>(StringComparer.OrdinalIgnoreCase);
        if (inventory.DiscoveryError is { } discoveryError)
        {
            foreach (var key in AllKeys()) result[key] = Failed(discoveryError);
            return result;
        }

        var partitionRows = inventory.Partitions.Select(p => (IReadOnlyList<string>)
            [p.Partition.NamingContext, p.Partition.ConfigurationNamingContext]).ToList();
        result["AdLdsPartitions"] = FromRows(["Partition", "Configuration partition"], partitionRows);

        var instanceRows = new List<IReadOnlyList<string>>();
        string? instanceError = null;
        foreach (var partition in inventory.Partitions)
        {
            var replicas = partition.Partition.ReplicaLocations;
            if (replicas.Count == 0 || replicas.Any(string.IsNullOrWhiteSpace) || replicas.Distinct(StringComparer.OrdinalIgnoreCase).Count() != replicas.Count)
            {
                instanceError = AdLdsLocalizer.Text("ReplicaInvalid", partition.Partition.NamingContext);
                break;
            }
            instanceRows.AddRange(replicas.Select(replica => (IReadOnlyList<string>)[partition.Partition.NamingContext, partition.Partition.ConfigurationNamingContext, replica]));
        }
        result["AdLdsPartitionInstances"] = instanceError is null ? FromRows(["Partition", "Configuration partition", "Replica location"], instanceRows) : Failed(instanceError);

        var (users, usersError) = CollectItems(inventory, p => p.Users, "Users");
        var (groups, groupsError) = CollectItems(inventory, p => p.Groups, "Groups");
        result["AdLdsTotalUsers"] = usersError is null ? FromItems(users) : Failed(usersError);
        result["AdLdsTotalGroups"] = groupsError is null ? FromItems(groups) : Failed(groupsError);

        foreach (var metric in StateMetrics)
        {
            if (usersError is not null)
            {
                result[metric.Key] = Failed(usersError);
                continue;
            }
            var matching = new List<SourceItem>();
            var unknown = 0;
            foreach (var user in users)
            {
                var value = ReadState(user.Item, metric.Attribute, metric.Flag);
                if (value is null) unknown++;
                else if (value == metric.Expected) matching.Add(user);
            }
            result[metric.Key] = unknown > 0
                ? Failed(AdLdsLocalizer.Text("AccountUnknown", unknown))
                : FromItems(matching);
        }

        var (passwordUsers, passwordError) = CollectItems(inventory,
            p => p.PasswordUsers ?? DatasetResult.Failed(AdLdsLocalizer.Text("PasswordNotCollected")), "PasswordUsers");
        foreach (var (key, attribute, flag) in new[]
        {
            ("AdLdsAppPasswordNotRequired", "ms-DS-UserPasswordNotRequired", (uint?)0x20),
            ("AdLdsAppPasswordNeverExpires", "msDS-UserDontExpirePassword", (uint?)0x10000),
            ("AdLdsAppPasswordExpired", "msDS-UserPasswordExpired", (uint?)null)
        })
        {
            if (passwordError is not null)
            {
                result[key] = Failed(passwordError);
                continue;
            }
            var matching = new List<SourceItem>();
            var unknown = 0;
            foreach (var user in passwordUsers)
            {
                var value = flag is uint mask ? ReadState(user.Item, attribute, mask) : ReadBoolean(user.Item, attribute);
                if (value is null) unknown++;
                else if (value.Value) matching.Add(user);
            }
            result[key] = unknown > 0
                ? Failed(AdLdsLocalizer.Text("PasswordUnknown", unknown))
                : FromItems(matching);
        }
        return result;
    }

    /// <summary>
    /// Counts application users (bind proxies excluded) and groups per partition for the main
    /// overview, applying the same item validation as the AD LDS dashboard KPIs.
    /// </summary>
    public static Models.AdLdsOverviewTotals CreateOverviewTotals(AdLdsInventory inventory)
    {
        if (inventory.DiscoveryError is { } discoveryError)
            return new Models.AdLdsOverviewTotals { Error = discoveryError };
        var totals = new Models.AdLdsOverviewTotals();
        foreach (var partition in inventory.Partitions)
        {
            var single = new AdLdsInventory([partition], null);
            var (users, usersError) = CollectItems(single,
                p => p.PasswordUsers ?? DatasetResult.Failed(AdLdsLocalizer.Text("PasswordNotCollected")), "PasswordUsers");
            var (groups, groupsError) = CollectItems(single, p => p.Groups, "Groups");
            totals.Partitions.Add(new Models.AdLdsOverviewPartition
            {
                ConfigurationNamingContext = partition.Partition.ConfigurationNamingContext,
                NamingContext = partition.Partition.NamingContext,
                DisplayName = AdLdsInventoryCollector.ReadPartitionName(partition).Name,
                ApplicationUsers = users.Count,
                ApplicationUsersError = usersError,
                Groups = groups.Count,
                GroupsError = groupsError
            });
        }
        return totals;
    }

    private static IEnumerable<string> AllKeys() =>
        new[] { "AdLdsPartitions", "AdLdsPartitionInstances", "AdLdsTotalUsers", "AdLdsTotalGroups", "AdLdsAppPasswordNotRequired", "AdLdsAppPasswordNeverExpires", "AdLdsAppPasswordExpired" }.Concat(StateMetrics.Select(m => m.Key));

    private static (List<SourceItem> Items, string? Error) CollectItems(AdLdsInventory inventory,
        Func<AdLdsPartitionInventory, DatasetResult> dataset, string label)
    {
        var items = new List<SourceItem>();
        foreach (var partition in inventory.Partitions)
        {
            var data = dataset(partition);
            if (data.Error is not null)
                return ([], AdLdsLocalizer.Text("DatasetUnavailable", AdLdsLocalizer.Text(label), partition.Partition.NamingContext, data.Error));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in data.Items)
            {
                var dn = ReadText(item, "distinguishedName");
                if (string.IsNullOrWhiteSpace(dn) || !seen.Add(dn))
                    return ([], AdLdsLocalizer.Text("DatasetDuplicate", AdLdsLocalizer.Text(label), partition.Partition.NamingContext));
                if (!IsWithinPartition(dn, partition.Partition.NamingContext))
                    return ([], AdLdsLocalizer.Text("DatasetOutside", AdLdsLocalizer.Text(label), partition.Partition.NamingContext));
                items.Add(new SourceItem(partition.Partition.NamingContext, partition.Partition.ConfigurationNamingContext, item));
            }
        }
        return (items, null);
    }

    private static bool IsWithinPartition(string dn, string partition)
    {
        for (string? current = dn; current is not null; current = AdLdsPartitionDiscovery.ParentDn(current))
            if (string.Equals(current, partition, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static Metric FromItems(IEnumerable<SourceItem> items) => FromRows(
        ["Partition", "Configuration partition", "Name", "Distinguished Name"],
        items.Select(i => (IReadOnlyList<string>)[i.Partition, i.Configuration, ReadText(i.Item, "name") ?? string.Empty,
            ReadText(i.Item, "distinguishedName")!]).ToList());

    private static Metric FromRows(IReadOnlyList<string> columns, List<IReadOnlyList<string>> rows) =>
        new(new KpiResult(rows.Count, null), new ReportTable { Columns = columns.ToList(), Rows = rows });

    private static Metric Failed(string error) => new(KpiResult.Failed(error), new ReportTable { Error = error });

    private static bool? ReadState(JsonElement item, string attribute, uint flag)
    {
        const string computedName = "msDS-User-Account-Control-Computed";
        var direct = ReadBoolean(item, attribute);
        var computed = ReadUInt(item, computedName);
        if ((HasValue(item, attribute) && direct is null) || (HasValue(item, computedName) && computed is null)) return null;
        var derived = computed is null ? (bool?)null : (computed.Value & flag) != 0;
        if (direct is not null && derived is not null && direct != derived) return null;
        return direct ?? derived;
    }

    private static bool HasValue(JsonElement item, string name) =>
        Attribute(item, name).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);

    private static bool? ReadBoolean(JsonElement item, string name)
    {
        var value = Attribute(item, name);
        if (value.ValueKind == JsonValueKind.True) return true;
        if (value.ValueKind == JsonValueKind.False) return false;
        return value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var parsed) ? parsed : null;
    }

    private static uint? ReadUInt(JsonElement item, string name)
    {
        var value = Attribute(item, name);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out var numeric)) return numeric;
        return value.ValueKind == JsonValueKind.String && uint.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : null;
    }

    private static string? ReadText(JsonElement item, string name)
    {
        var value = Attribute(item, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static JsonElement Attribute(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object) return default;
        foreach (var property in item.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) return property.Value;
        return default;
    }
}
