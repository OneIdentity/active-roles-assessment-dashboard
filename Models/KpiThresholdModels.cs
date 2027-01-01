namespace ActiveRoles.Dashboard.Models;

/// <summary>How the configurable thresholds of a KPI are expressed.</summary>
public enum KpiThresholdMode
{
    /// <summary>Medium/High are absolute object counts.</summary>
    Count,
    /// <summary>Medium/High are percentages (0-100) of the KPI's total population.</summary>
    Percent
}

/// <summary>Severity band derived from a KPI count and its thresholds.</summary>
public enum KpiThresholdLevel
{
    None = 0,
    Low = 1,
    Medium = 2,
    High = 3
}

/// <summary>
/// Configurable thresholds for a single KPI (bound from ActiveRoles:KpiThresholds:&lt;KpiKey&gt;).
/// None is fixed at 0 and Low is calculated (above 0 and below Medium); only Medium and High
/// are configurable, and both share the same <see cref="Mode"/>.
/// </summary>
public class KpiThresholdConfig
{
    public KpiThresholdMode Mode { get; set; } = KpiThresholdMode.Count;
    public double Medium { get; set; }
    public double High { get; set; }

    /// <summary>
    /// Optional KPI key whose count is used as the total for <see cref="KpiThresholdMode.Percent"/>.
    /// When empty, <see cref="KpiThresholdDefaults.TotalKpiKeyFor"/> is used.
    /// </summary>
    public string? TotalKpiKey { get; set; }

    /// <summary>Returns a validation error, or null when the configuration is valid.</summary>
    public string? Validate()
    {
        if (Medium <= 0 || High <= 0)
            return "Medium and High thresholds must be greater than 0.";
        if (High < Medium)
            return "High threshold must be greater than or equal to Medium.";
        if (Mode == KpiThresholdMode.Percent && High > 100)
            return "Percentage thresholds must not exceed 100.";
        return null;
    }
}

/// <summary>Medium/High thresholds resolved to absolute counts.</summary>
public readonly record struct ResolvedKpiThresholds(int Medium, int High);

/// <summary>Built-in defaults used by the threshold resolver.</summary>
public static class KpiThresholdDefaults
{
    private static readonly Lazy<IReadOnlyDictionary<string, ResolvedKpiThresholds>> _builtIn = new(BuildBuiltIn);

    /// <summary>
    /// Built-in Count thresholds per KPI, derived from the existing MITRE mappings (preferred) and
    /// "higher is worse" assessment rules. These are the values shown/used when nothing is configured.
    /// </summary>
    public static IReadOnlyDictionary<string, ResolvedKpiThresholds> BuiltIn => _builtIn.Value;

    private static IReadOnlyDictionary<string, ResolvedKpiThresholds> BuildBuiltIn()
    {
        var result = new Dictionary<string, ResolvedKpiThresholds>(StringComparer.OrdinalIgnoreCase);
        foreach (var mapping in MitreTechniqueLibrary.All.SelectMany(t => t.Mappings))
            result.TryAdd(mapping.KpiKey, new ResolvedKpiThresholds(mapping.MediumThreshold, mapping.HighThreshold));
        foreach (var rule in AssessmentRuleLibrary.All.Where(r => r.Comparison == AssessmentComparison.AtLeast))
            result.TryAdd(rule.KpiKey, new ResolvedKpiThresholds(rule.WarnThreshold, rule.FailThreshold));
        result.TryAdd("CertificatesExpiring", new ResolvedKpiThresholds(1, 5));
        result.TryAdd("CertificatesNotYetValid", new ResolvedKpiThresholds(1, 5));
        result.TryAdd("CertificatesExpired", new ResolvedKpiThresholds(1, 1));
        result.TryAdd("CertificatesUnreachable", new ResolvedKpiThresholds(1, 1));
        result.TryAdd("CertificatesTrustIssues", new ResolvedKpiThresholds(1, 1));
        return result;
    }

    /// <summary>
    /// Default total-population KPI used for percentage thresholds, by KPI key prefix/family.
    /// Returns null when no sensible total is known (percentage mode then falls back).
    /// </summary>
    public static string? TotalKpiKeyFor(string kpiKey)
    {
        if (string.IsNullOrEmpty(kpiKey)) return null;
        if (kpiKey.StartsWith("Exchange", StringComparison.OrdinalIgnoreCase)) return null;
        if (AdLdsOverviewTotals.IsKpi(kpiKey))
            return kpiKey.Contains("Group", StringComparison.OrdinalIgnoreCase) ? "AdLdsOverviewGroups" : "AdLdsOverviewUsers";
        if (kpiKey.StartsWith("Entra", StringComparison.OrdinalIgnoreCase))
            return kpiKey.Contains("Group", StringComparison.OrdinalIgnoreCase) ? "EntraGroups" : null;
        if (kpiKey.Contains("Computer", StringComparison.OrdinalIgnoreCase)
            || kpiKey.Contains("ServerOs", StringComparison.OrdinalIgnoreCase)
            || kpiKey.Contains("ClientOs", StringComparison.OrdinalIgnoreCase))
            return "Computers";
        if (kpiKey.Contains("Group", StringComparison.OrdinalIgnoreCase))
            return "ADGroups";
        return "ADUserAccounts";
    }
}
