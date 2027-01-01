using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;

namespace ActiveRoles.Dashboard.Services;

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
            else if (!string.IsNullOrEmpty(name) && !saved.TryAdd(canonical, name))
                issues.Add($"Duplicate configured source identifier: {key}");
        }

        if (statistics.Error is not null)
        {
            issues.Add($"Managed object statistics unavailable: {statistics.Error}");
            return new([], saved, issues);
        }
        if (statistics.InvalidRunCount > 0)
            issues.Add($"{statistics.InvalidRunCount} managed object statistics run(s) could not be parsed; the latest run cannot be determined reliably.");
        if (statistics.DataPoints.Any(p => p.HasInvalidRunTime))
            issues.Add("A managed object statistics run has a missing or invalid timestamp; the latest run cannot be determined reliably.");
        var latest = statistics.DataPoints.OrderBy(p => p.RunTime).LastOrDefault();
        if (latest is null)
        {
            issues.Add("No managed object statistics run is available.");
            return new([], saved, issues);
        }
        if (statistics.DataPoints.Count(p => p.RunTime == latest.RunTime) > 1)
        {
            issues.Add("Multiple managed object statistics runs have the latest timestamp; the current source inventory is ambiguous.");
            return new([], saved, issues);
        }
        if (latest.Items.Count == 0)
            issues.Add("The latest managed object statistics run contains no sources.");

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
            if (item.CountsValid != true)
                issues.Add($"Source '{item.DisplayName}' has invalid or unverified statistics counts.");

            if (!sources.TryAdd(key, new(key, item.DisplayName, item.Category, saved.ContainsKey(key))))
                issues.Add($"Duplicate statistics source identifier: {key}");
        }
        var missing = saved.Where(p => !sources.ContainsKey(p.Key))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
        return new(sources.Values.OrderBy(s => s.Category).ThenBy(s => s.DisplayName).ToList(), missing, issues);
    }

    /// <summary>Validates selected keys against the inventory, including previously saved missing sources.</summary>
    public static LicensingSourceSelection Select(LicensingSourceInventory inventory, IEnumerable<string> selectedKeys)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(selectedKeys);
        var known = inventory.Sources.ToDictionary(s => s.Key, s => s.DisplayName, StringComparer.OrdinalIgnoreCase);
        foreach (var missing in inventory.MissingExclusions)
            known.Add(missing.Key, missing.Value);

        var selected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var issues = inventory.Issues.ToList();
        foreach (var candidate in selectedKeys)
        {
            if (!TryKey(candidate, out var key) || !known.TryGetValue(key, out var name))
                issues.Add($"Selected source is invalid or no longer available: {candidate}");
            else if (!selected.TryAdd(key, string.IsNullOrWhiteSpace(name) ? key : name))
                issues.Add($"Source was selected more than once: {key}");
        }
        return issues.Count == 0 ? new(selected, issues) : new(new Dictionary<string, string>(), issues);
    }

    /// <summary>Classifies the latest raw statistics; hybrid identities are not deduplicated.</summary>
    public static LicensingSourceProjection Project(ManagedObjectSummary statistics, IReadOnlyDictionary<string, string> excluded)
    {
        var inventory = Inventory(statistics, excluded);
        var issues = inventory.Issues.ToList();
        foreach (var missing in inventory.MissingExclusions)
            issues.Add($"Configured excluded source '{missing.Value}' ({missing.Key}) is absent from the latest statistics.");
        if (issues.Count > 0)
            return new([], issues);

        var selected = inventory.Sources.Where(s => s.Excluded).Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var latest = statistics.DataPoints.OrderBy(p => p.RunTime).Last();
        var sources = latest.Items.Select(item =>
        {
            TryKey(item.Category, item.SourceGuid, out var key);
            return new LicensingSourceCount(key, item.DisplayName, item.Category, selected.Contains(key),
                item.Count, item.CloudOnlyCount, item.HybridCount, item.GuestCount);
        }).ToList();
        return new(sources, []);
    }
}

public sealed record LicensingSourceCount(string Key, string DisplayName, string Category, bool Excluded,
    int Total, int CloudOnly, int Hybrid, int Guest);

/// <summary>Raw, source-classified statistics, not an exact license count.</summary>
public sealed record LicensingSourceProjection(IReadOnlyList<LicensingSourceCount> Sources, IReadOnlyList<string> Issues)
{
    /// <summary>Summarizes included or excluded sources without equating statistics with licences.</summary>
    public LicensingStatisticsTotals? Totals(bool excluded)
    {
        if (Issues.Count != 0) return null;
        var items = Sources.Where(s => s.Excluded == excluded).ToList();
        long Sum(string category, Func<LicensingSourceCount, int> value) => items
            .Where(s => string.Equals(s.Category, category, StringComparison.OrdinalIgnoreCase))
            .Sum(s => (long)value(s));
        return new(
            Sum("Domain", s => s.Total),
            Sum("Partition", s => s.Total),
            Sum("Azure", s => s.CloudOnly),
            Sum("Azure", s => s.Hybrid),
            Sum("Azure", s => s.Guest));
    }
}

/// <summary>Source statistics only; hybrid overlap is unresolved and no licence total is implied.</summary>
public sealed record LicensingStatisticsTotals(long Domain, long Partition, long CloudOnly, long Hybrid, long Guest);

public sealed record LicensingSource(string Key, string DisplayName, string Category, bool Excluded);

public sealed record LicensingSourceSelection(IReadOnlyDictionary<string, string> ExcludedSources, IReadOnlyList<string> Issues);

public sealed record LicensingSourceInventory(
    IReadOnlyList<LicensingSource> Sources,
    IReadOnlyDictionary<string, string> MissingExclusions,
    IReadOnlyList<string> Issues);
