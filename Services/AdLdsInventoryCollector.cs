using System.Text.Json;
using ActiveRolesDashboard.Models.Definitions;

namespace ActiveRolesDashboard.Services;

public sealed record AdLdsPartitionInventory(AdLdsPartitionReference Partition, DatasetResult Users, DatasetResult Groups);

public sealed record AdLdsInventory(IReadOnlyList<AdLdsPartitionInventory> Partitions, string? DiscoveryError);

/// <summary>Collects application-partition users and groups without mixing them into AD datasets.</summary>
public sealed class AdLdsInventoryCollector(ILogger logger)
{
    public const string UserFilter = "(&(objectClass=user)(!(objectClass=computer)))";
    public const string GroupFilter = "(objectClass=group)";
    public const string UserAttributes = "name,displayName,distinguishedName,objectGUID,objectSid,msDS-UserAccountDisabled,ms-DS-UserAccountAutoLocked,ms-DS-UserPasswordNotRequired,msDS-UserDontExpirePassword,msDS-UserPasswordExpired,msDS-User-Account-Control-Computed,pwdLastSet,accountExpires,manager";
    public const string GroupAttributes = "name,distinguishedName,objectGUID,objectSid,groupType,member,managedBy,edsvaSecondaryOwners";

    public async Task<AdLdsInventory> CollectAsync(Func<string, string, string, string, Task<List<JsonElement>>> search)
    {
        ArgumentNullException.ThrowIfNull(search);
        IReadOnlyList<AdLdsPartitionReference> partitions;
        try
        {
            partitions = await AdLdsPartitionDiscovery.DiscoverAsync(search).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "AD LDS partition discovery failed");
            return new AdLdsInventory([], $"AD LDS partition discovery failed ({ex.GetType().Name}: {ex.Message})");
        }

        var result = new List<AdLdsPartitionInventory>();
        foreach (var partition in partitions)
        {
            var users = await CollectDatasetAsync(partition.NamingContext, UserFilter, UserAttributes, "users", search).ConfigureAwait(false);
            var groups = await CollectDatasetAsync(partition.NamingContext, GroupFilter, GroupAttributes, "groups", search).ConfigureAwait(false);
            result.Add(new AdLdsPartitionInventory(partition, users, groups));
        }
        return new AdLdsInventory(result, null);
    }

    private async Task<DatasetResult> CollectDatasetAsync(string baseDn, string filter, string attributes, string label,
        Func<string, string, string, string, Task<List<JsonElement>>> search)
    {
        try
        {
            var items = await search(baseDn, filter, "sub", attributes).ConfigureAwait(false);
            return new DatasetResult(items, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "AD LDS {Dataset} collection failed for partition {Partition}", label, baseDn);
            return DatasetResult.Failed($"AD LDS {label} collection failed ({ex.GetType().Name}: {ex.Message})");
        }
    }
}
