using System.Text.Json;
using System.Text.Json.Serialization;
using ActiveRoles.Dashboard.Core;

namespace ActiveRoles.Dashboard.Sources.AdLds;

public sealed record AdLdsPartitionReference(
    string NamingContext,
    string ConfigurationNamingContext,
    IReadOnlyList<string> ReplicaLocations)
{
    /// <summary>The source cross-reference, retained for internal permission-scope evaluation.</summary>
    [JsonIgnore]
    public JsonElement? SourceCrossReference { get; init; }
}

/// <summary>Discovers application naming contexts exposed by the Active Roles AD LDS container.</summary>
public static class AdLdsPartitionDiscovery
{
    public const string BaseDn = ActiveRolesRootDns.AdLds;
    public const string Filter = "(objectClass=crossRef)";
    public const string Attributes = "distinguishedName,nCName,msDS-NC-Replica-Locations";

    public static async Task<IReadOnlyList<AdLdsPartitionReference>> DiscoverAsync(
        Func<string, string, string, string, Task<List<JsonElement>>> search)
    {
        ArgumentNullException.ThrowIfNull(search);
        var entries = await search(BaseDn, Filter, "sub", Attributes).ConfigureAwait(false);
        return Parse(entries);
    }

    public static IReadOnlyList<AdLdsPartitionReference> Parse(IEnumerable<JsonElement> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var references = new List<(string Configuration, string NamingContext, IReadOnlyList<string> Replicas, JsonElement Source)>();
        foreach (var entry in entries)
        {
            var dn = ReadSingle(entry, "distinguishedName");
            var namingContext = ReadSingle(entry, "nCName");
            var parent = ParentDn(dn);
            if (parent is null || !parent.StartsWith("CN=Partitions,", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("An AD LDS cross-reference has an invalid distinguished name.");
            var configuration = parent["CN=Partitions,".Length..];
            if (string.IsNullOrWhiteSpace(configuration) || string.IsNullOrWhiteSpace(namingContext))
                throw new InvalidDataException("An AD LDS cross-reference is missing its configuration or naming context.");
            references.Add((configuration, namingContext, ReadValues(entry, "msDS-NC-Replica-Locations"), entry.Clone()));
        }

        var result = new List<AdLdsPartitionReference>();
        foreach (var group in references.GroupBy(r => r.Configuration, StringComparer.OrdinalIgnoreCase))
        {
            if (!group.Any(r => string.Equals(r.NamingContext, group.Key, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("An AD LDS configuration naming-context reference is missing.");
            var schema = $"CN=Schema,{group.Key}";
            if (!group.Any(r => string.Equals(r.NamingContext, schema, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("An AD LDS schema naming-context reference is missing.");
            foreach (var item in group)
            {
                if (string.Equals(item.NamingContext, group.Key, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.NamingContext, schema, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (result.Any(r => string.Equals(r.NamingContext, item.NamingContext, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("An AD LDS application naming context has multiple references.");
                result.Add(new AdLdsPartitionReference(item.NamingContext, group.Key, item.Replicas)
                {
                    SourceCrossReference = item.Source
                });
            }
        }
        return result;
    }

    internal static string? ParentDn(string dn)
    {
        var escaped = false;
        var quoted = false;
        for (var i = 0; i < dn.Length; i++)
        {
            if (escaped) { escaped = false; continue; }
            if (dn[i] == '\\') { escaped = true; continue; }
            if (dn[i] == '"') { quoted = !quoted; continue; }
            if (dn[i] == ',' && !quoted) return dn[(i + 1)..].TrimStart();
        }
        return null;
    }

    private static string ReadSingle(JsonElement entry, string name)
    {
        var values = ReadValues(entry, name);
        if (values.Count != 1)
            throw new InvalidDataException($"AD LDS cross-reference attribute '{name}' must have one value.");
        return values[0];
    }

    private static IReadOnlyList<string> ReadValues(JsonElement entry, string name)
    {
        if (entry.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("An AD LDS cross-reference is not an object.");
        var attribute = entry.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (attribute.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return [];
        IEnumerable<JsonElement> values = attribute.Value.ValueKind == JsonValueKind.Array
            ? attribute.Value.EnumerateArray().ToArray()
            : [attribute.Value];
        var result = new List<string>();
        foreach (var value in values)
        {
            if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
                throw new InvalidDataException($"AD LDS cross-reference attribute '{name}' contains an invalid value.");
            result.Add(value.GetString()!);
        }
        return result;
    }
}
