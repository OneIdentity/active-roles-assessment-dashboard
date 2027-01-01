using System.Globalization;
using System.Text.Json;
using ActiveRoles.Dashboard.Models.Definitions;
using ActiveRoles.Dashboard.Models.Reporting;

namespace ActiveRoles.Dashboard.Services;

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
            var (matching, unknown) = Match(users, item => ReadState(item, metric.Attribute, metric.Flag) is bool value ? value == metric.Expected : null);
            result[metric.Key] = unknown > 0
                ? Failed(AdLdsLocalizer.Text("AccountUnknown", unknown))
                : FromItems(matching);
        }

        var (passwordUsers, passwordError) = CollectItems(inventory,
            p => p.PasswordUsers ?? DatasetResult.Failed(AdLdsLocalizer.Text("PasswordNotCollected")), "PasswordUsers");
        foreach (var (key, read) in AppPasswordMetrics)
        {
            if (passwordError is not null)
            {
                result[key] = Failed(passwordError);
                continue;
            }
            var (matching, unknown) = Match(passwordUsers, read);
            result[key] = unknown > 0
                ? Failed(AdLdsLocalizer.Text("PasswordUnknown", unknown))
                : FromItems(matching);
        }
        return result;
    }

    private static readonly (string Key, Func<JsonElement, bool?> Read)[] AppPasswordMetrics =
    [
        ("AdLdsAppPasswordNotRequired", ReadPasswordNotRequired),
        ("AdLdsAppPasswordNeverExpires", ReadPasswordNeverExpires),
        ("AdLdsAppPasswordExpired", ReadPasswordExpired)
    ];

    private static bool? ReadPasswordNotRequired(JsonElement item) => ReadState(item, "ms-DS-UserPasswordNotRequired", 0x20);
    private static bool? ReadPasswordNeverExpires(JsonElement item) => ReadState(item, "msDS-UserDontExpirePassword", 0x10000);
    private static bool? ReadPasswordExpired(JsonElement item) => ReadBoolean(item, "msDS-UserPasswordExpired");
    private static bool? ReadLocked(JsonElement item) => ReadState(item, "ms-DS-UserAccountAutoLocked", 0x10);

    /// <summary>Items whose state reads true, and the number whose state could not be read.</summary>
    private static (List<SourceItem> Matching, int Unknown) Match(IEnumerable<SourceItem> items, Func<JsonElement, bool?> read)
    {
        var matching = new List<SourceItem>();
        var unknown = 0;
        foreach (var item in items)
        {
            var value = read(item.Item);
            if (value is null) unknown++;
            else if (value.Value) matching.Add(item);
        }
        return (matching, unknown);
    }

    /// <summary>
    /// Counts application users (bind proxies excluded) and groups per partition for the main
    /// overview, and the application-user password and lockout states for the exposure report,
    /// applying the same item validation as the AD LDS dashboard KPIs.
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

            (int Count, string? Error) Count(Func<JsonElement, bool?> read, string unknownText)
            {
                if (usersError is not null) return (0, usersError);
                var (matching, unknown) = Match(users, read);
                return unknown > 0 ? (0, AdLdsLocalizer.Text(unknownText, unknown)) : (matching.Count, null);
            }

            var notRequired = Count(ReadPasswordNotRequired, "PasswordUnknown");
            var neverExpires = Count(ReadPasswordNeverExpires, "PasswordUnknown");
            var expired = Count(ReadPasswordExpired, "PasswordUnknown");
            var locked = Count(ReadLocked, "AccountUnknown");
            totals.Partitions.Add(new Models.AdLdsOverviewPartition
            {
                ConfigurationNamingContext = partition.Partition.ConfigurationNamingContext,
                NamingContext = partition.Partition.NamingContext,
                DisplayName = AdLdsInventoryCollector.ReadPartitionName(partition).Name,
                ApplicationUsers = users.Count,
                ApplicationUsersError = usersError,
                Groups = groups.Count,
                GroupsError = groupsError,
                AppPasswordNotRequired = notRequired.Count,
                AppPasswordNotRequiredError = notRequired.Error,
                AppPasswordNeverExpires = neverExpires.Count,
                AppPasswordNeverExpiresError = neverExpires.Error,
                AppPasswordExpired = expired.Count,
                AppPasswordExpiredError = expired.Error,
                AppLockedUsers = locked.Count,
                AppLockedUsersError = locked.Error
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
