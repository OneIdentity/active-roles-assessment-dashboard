using ActiveRolesDashboard.Models;

namespace ActiveRolesDashboard.Services;

/// <summary>Matches licensing source exclusions by source category and statistics GUID.</summary>
public static class LicensingSourceExclusions
{
    public static bool TryKey(string? category, string? identifier, out string key)
    {
        key = string.Empty;
        var canonicalCategory = category?.Trim().ToUpperInvariant() switch
        {
            "DOMAIN" => "Domain",
            "PARTITION" => "Partition",
            "AZURE" => "Azure",
            _ => null
        };
        if (canonicalCategory is null || !Guid.TryParse(identifier, out var guid) || guid == Guid.Empty)
            return false;

        key = $"{canonicalCategory}.{guid:D}";
        return true;
    }

    public static bool TryKey(string? value, out string key)
    {
        key = string.Empty;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var parts = value.Split('.', 2);
        return parts.Length == 2 && TryKey(parts[0], parts[1], out key);
    }

    /// <summary>Builds a source inventory without silently matching unknown or duplicate identifiers.</summary>
    public static LicensingSourceInventory Inventory(ManagedObjectSummary statistics, IReadOnlyDictionary<string, string> excluded)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(excluded);

        var issues = new List<string>();
        var saved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, name) in excluded)
        {
            if (!TryKey(key, out var canonical))
                issues.Add($"Invalid configured source identifier: {key}");
            else if (!saved.TryAdd(canonical, name))
                issues.Add($"Duplicate configured source identifier: {key}");
        }

        if (statistics.Error is not null)
            return new([], saved, [$"Managed object statistics unavailable: {statistics.Error}"]);
        var latest = statistics.DataPoints.OrderBy(p => p.RunTime).LastOrDefault();
        if (latest is null)
            return new([], saved, ["No managed object statistics run is available."]);

        var sources = new Dictionary<string, LicensingSource>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in latest.Items)
        {
            if (!TryKey(item.Category, item.SourceGuid, out var key))
            {
                issues.Add($"Source '{item.DisplayName}' has an invalid or missing category or GUID.");
                continue;
            }
            if (!bool.TryParse(item.CollectionFailure, out var failed))
                issues.Add($"Source '{item.DisplayName}' has an unknown collection status.");
            else if (failed)
                issues.Add($"Statistics collection failed for source '{item.DisplayName}'.");

            if (!sources.TryAdd(key, new(key, item.DisplayName, item.Category, saved.ContainsKey(key))))
                issues.Add($"Duplicate statistics source identifier: {key}");
        }
        var missing = saved.Where(p => !sources.ContainsKey(p.Key))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
        return new(sources.Values.OrderBy(s => s.Category).ThenBy(s => s.DisplayName).ToList(), missing, issues);
    }
}

public sealed record LicensingSource(string Key, string DisplayName, string Category, bool Excluded);

public sealed record LicensingSourceInventory(
    IReadOnlyList<LicensingSource> Sources,
    IReadOnlyDictionary<string, string> MissingExclusions,
    IReadOnlyList<string> Issues);
