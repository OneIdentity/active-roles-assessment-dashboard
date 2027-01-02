using System.Globalization;
using System.Text.Json;

namespace ActiveRoles.Dashboard.Sources.AdLds;

/// <summary>An instance referenced by one or more selected application partitions.</summary>
public sealed record AdLdsInstance(
    string SettingsDn,
    string ServerDn,
    string Host,
    int LdapPort,
    int SslPort,
    IReadOnlyList<AdLdsPartitionKey> Partitions);

/// <summary>Resolves replica references to their actual host and explicitly configured ports.</summary>
public static class AdLdsInstanceDiscovery
{
    public static async Task<IReadOnlyList<AdLdsInstance>> DiscoverAsync(
        IReadOnlyCollection<AdLdsPartitionReference> partitions,
        Func<string, string, string, string, Task<List<JsonElement>>> search)
    {
        ArgumentNullException.ThrowIfNull(partitions);
        ArgumentNullException.ThrowIfNull(search);

        var replicas = new Dictionary<string, (string Configuration, List<AdLdsPartitionKey> Partitions)>(StringComparer.OrdinalIgnoreCase);
        foreach (var partition in partitions)
        {
            if (string.IsNullOrWhiteSpace(partition.NamingContext) || string.IsNullOrWhiteSpace(partition.ConfigurationNamingContext))
                throw new InvalidDataException("An AD LDS partition identity is missing.");
            if (partition.ReplicaLocations.Count == 0 || partition.ReplicaLocations.Any(string.IsNullOrWhiteSpace)
                || partition.ReplicaLocations.Distinct(StringComparer.OrdinalIgnoreCase).Count() != partition.ReplicaLocations.Count)
                throw new InvalidDataException($"AD LDS replica locations are missing or invalid for '{partition.NamingContext}'.");

            var key = new AdLdsPartitionKey(partition.ConfigurationNamingContext, partition.NamingContext);
            foreach (var replica in partition.ReplicaLocations)
            {
                var serverDn = AdLdsPartitionDiscovery.ParentDn(replica);
                if (!replica.StartsWith("CN=NTDS Settings,", StringComparison.OrdinalIgnoreCase)
                    || serverDn is null || !IsWithin(serverDn, partition.ConfigurationNamingContext))
                    throw new InvalidDataException($"AD LDS replica reference '{replica}' is outside its configuration or invalid.");
                if (!replicas.TryGetValue(replica, out var item))
                    replicas.Add(replica, (partition.ConfigurationNamingContext, [key]));
                else
                {
                    if (!string.Equals(item.Configuration, partition.ConfigurationNamingContext, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"AD LDS replica reference '{replica}' belongs to multiple configurations.");
                    if (!item.Partitions.Any(p => SamePartition(p, key))) item.Partitions.Add(key);
                }
            }
        }

        var instances = new List<AdLdsInstance>();
        foreach (var (settingsDn, item) in replicas)
        {
            var serverDn = AdLdsPartitionDiscovery.ParentDn(settingsDn)!;
            var settings = RequireSingle(await search(settingsDn, "(objectClass=nTDSDSA)", "base",
                "distinguishedName,msDS-PortLDAP,msDS-PortSSL").ConfigureAwait(false), settingsDn);
            var server = RequireSingle(await search(serverDn, "(objectClass=server)", "base",
                "distinguishedName,dNSHostName").ConfigureAwait(false), serverDn);
            var host = ReadText(server, "dNSHostName");
            if (string.IsNullOrWhiteSpace(host) || Uri.CheckHostName(host) == UriHostNameType.Unknown)
                throw new InvalidDataException($"AD LDS server '{serverDn}' has no valid DNS host name.");
            instances.Add(new AdLdsInstance(settingsDn, serverDn, host,
                ReadPort(settings, "msDS-PortLDAP"), ReadPort(settings, "msDS-PortSSL"), item.Partitions.AsReadOnly()));
        }
        return instances;
    }

    private static bool SamePartition(AdLdsPartitionKey a, AdLdsPartitionKey b) =>
        string.Equals(a.ConfigurationNamingContext, b.ConfigurationNamingContext, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.NamingContext, b.NamingContext, StringComparison.OrdinalIgnoreCase);

    private static bool IsWithin(string dn, string configuration)
    {
        for (string? current = dn; current is not null; current = AdLdsPartitionDiscovery.ParentDn(current))
            if (string.Equals(current, configuration, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static JsonElement RequireSingle(List<JsonElement> items, string expectedDn)
    {
        if (items.Count != 1 || !string.Equals(ReadText(items[0], "distinguishedName"), expectedDn, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"AD LDS object '{expectedDn}' was missing, ambiguous or mismatched.");
        return items[0];
    }

    private static string? ReadText(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in item.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
        return null;
    }

    private static int ReadPort(JsonElement item, string name)
    {
        if (item.ValueKind == JsonValueKind.Object)
            foreach (var property in item.EnumerateObject())
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    var value = property.Value;
                    if ((value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number is >= 1 and <= 65535)) return number;
                    if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out number)
                        && number is >= 1 and <= 65535) return number;
                    break;
                }
        throw new InvalidDataException($"AD LDS instance attribute '{name}' is missing or invalid.");
    }
}
