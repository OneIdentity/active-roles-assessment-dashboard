namespace ActiveRoles.Dashboard.Sources.AdLds;

/// <summary>Identifies an application partition within its AD LDS configuration.</summary>
public readonly record struct AdLdsPartitionKey(string ConfigurationNamingContext, string NamingContext);

/// <summary>Applies an explicit AD LDS partition selection without modifying the source inventory.</summary>
public static class AdLdsPartitionSelection
{
    /// <summary>
    /// Null selects all partitions; an empty selection selects none. A discovery failure or an
    /// unknown or ambiguous selection remains unavailable rather than becoming an empty result.
    /// </summary>
    public static AdLdsInventory Apply(AdLdsInventory inventory, IReadOnlyCollection<AdLdsPartitionKey>? selected)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        if (inventory.DiscoveryError is not null) return inventory;

        var available = new Dictionary<AdLdsPartitionKey, AdLdsPartitionInventory>(KeyComparer.Instance);
        foreach (var partition in inventory.Partitions)
        {
            var key = new AdLdsPartitionKey(partition.Partition.ConfigurationNamingContext, partition.Partition.NamingContext);
            if (!IsValid(key) || !available.TryAdd(key, partition))
                return new AdLdsInventory([], "AD LDS partition discovery returned a missing or duplicate partition identity.");
        }

        if (selected is null) return inventory;
        var requested = new HashSet<AdLdsPartitionKey>(KeyComparer.Instance);
        foreach (var key in selected)
        {
            if (!IsValid(key) || !available.ContainsKey(key))
                return new AdLdsInventory([], "An AD LDS partition selection is invalid or no longer available. Refresh the selection and try again.");
            requested.Add(key);
        }

        return new AdLdsInventory(inventory.Partitions.Where(p => requested.Contains(
            new AdLdsPartitionKey(p.Partition.ConfigurationNamingContext, p.Partition.NamingContext))).ToList(), null);
    }

    private static bool IsValid(AdLdsPartitionKey key) =>
        !string.IsNullOrWhiteSpace(key.ConfigurationNamingContext) && !string.IsNullOrWhiteSpace(key.NamingContext);

    private sealed class KeyComparer : IEqualityComparer<AdLdsPartitionKey>
    {
        public static readonly KeyComparer Instance = new();

        public bool Equals(AdLdsPartitionKey x, AdLdsPartitionKey y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.ConfigurationNamingContext, y.ConfigurationNamingContext)
            && StringComparer.OrdinalIgnoreCase.Equals(x.NamingContext, y.NamingContext);

        public int GetHashCode(AdLdsPartitionKey key) => HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(key.ConfigurationNamingContext),
            StringComparer.OrdinalIgnoreCase.GetHashCode(key.NamingContext));
    }
}
