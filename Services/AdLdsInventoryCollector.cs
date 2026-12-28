using System.Text.Json;
using ActiveRolesDashboard.Models.Definitions;

namespace ActiveRolesDashboard.Services;

public sealed record AdLdsPartitionInventory(AdLdsPartitionReference Partition, DatasetResult Users, DatasetResult Groups, DatasetResult? Root = null, DatasetResult? PasswordUsers = null);

public sealed record AdLdsInventory(IReadOnlyList<AdLdsPartitionInventory> Partitions, string? DiscoveryError);

public sealed record AdLdsDiscoveryResult(IReadOnlyList<AdLdsPartitionReference> Partitions, string? Error);

/// <summary>Collects application-partition users and groups without mixing them into AD datasets.</summary>
public sealed class AdLdsInventoryCollector(ILogger logger)
{
    public const string UserFilter = "(&(objectClass=user)(!(objectClass=computer)))";
    public const string PasswordUserFilter = "(&(objectClass=user)(!(objectClass=computer))(!(objectClass=msDS-BindProxy)))";
    public const string GroupFilter = "(objectClass=group)";
    public const string RootFilter = "(objectClass=domainDNS)";
    public const string UserAttributes = "name,displayName,distinguishedName,objectGUID,objectSid,msDS-UserAccountDisabled,ms-DS-UserAccountAutoLocked,ms-DS-UserPasswordNotRequired,msDS-UserDontExpirePassword,msDS-UserPasswordExpired,msDS-User-Account-Control-Computed,pwdLastSet,accountExpires,manager";
    public const string GroupAttributes = "name,distinguishedName,objectGUID,objectSid,groupType,member,managedBy,edsvaSecondaryOwners";

    public async Task<AdLdsDiscoveryResult> DiscoverAsync(Func<string, string, string, string, Task<List<JsonElement>>> search)
    {
        ArgumentNullException.ThrowIfNull(search);
        try
        {
            return new AdLdsDiscoveryResult(await AdLdsPartitionDiscovery.DiscoverAsync(search).ConfigureAwait(false), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "AD LDS partition discovery failed");
            return new AdLdsDiscoveryResult([], $"AD LDS partition discovery failed ({ex.GetType().Name}: {ex.Message})");
        }
    }

    public async Task<AdLdsInventory> CollectAsync(Func<string, string, string, string, Task<List<JsonElement>>> search)
    {
        var discovery = await DiscoverAsync(search).ConfigureAwait(false);
        if (discovery.Error is not null) return new AdLdsInventory([], discovery.Error);

        var result = new List<AdLdsPartitionInventory>();
        foreach (var partition in discovery.Partitions)
        {
            var root = await CollectDatasetAsync(partition.NamingContext, RootFilter, "name,distinguishedName", "partition root", search, "base").ConfigureAwait(false);
            var users = await CollectDatasetAsync(partition.NamingContext, UserFilter, UserAttributes, "users", search).ConfigureAwait(false);
            var passwordUsers = await CollectDatasetAsync(partition.NamingContext, PasswordUserFilter, UserAttributes, "password chart users", search).ConfigureAwait(false);
            var groups = await CollectDatasetAsync(partition.NamingContext, GroupFilter, GroupAttributes, "groups", search).ConfigureAwait(false);
            result.Add(new AdLdsPartitionInventory(partition, users, groups, root, passwordUsers));
        }
        return new AdLdsInventory(result, null);
    }

    public static (string? Name, string? Error) ReadPartitionName(AdLdsPartitionInventory partition)
    {
        if (partition.Root?.Error is { } error) return (null, error);
        if (partition.Root is null || partition.Root.Items.Count != 1)
            return (null, $"The AD LDS partition root was not uniquely returned for '{partition.Partition.NamingContext}'.");
        var root = partition.Root.Items[0];
        if (root.ValueKind != JsonValueKind.Object)
            return (null, "The AD LDS partition root response is invalid.");
        string? Read(string key)
        {
            var property = root.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase));
            return property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
        }
        var dn = Read("distinguishedName");
        var name = Read("name");
        return string.Equals(dn, partition.Partition.NamingContext, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(name)
            ? (name, null)
            : (null, $"The AD LDS partition root name or identity is invalid for '{partition.Partition.NamingContext}'.");
    }

    private async Task<DatasetResult> CollectDatasetAsync(string baseDn, string filter, string attributes, string label,
        Func<string, string, string, string, Task<List<JsonElement>>> search, string scope = "sub")
    {
        try
        {
            var items = await search(baseDn, filter, scope, attributes).ConfigureAwait(false);
            return new DatasetResult(items, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "AD LDS {Dataset} collection failed for partition {Partition}", label, baseDn);
            return DatasetResult.Failed($"AD LDS {label} collection failed ({ex.GetType().Name}: {ex.Message})");
        }
    }
}
