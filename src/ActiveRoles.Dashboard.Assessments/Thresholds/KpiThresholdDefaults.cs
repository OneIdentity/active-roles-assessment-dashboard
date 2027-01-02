using ActiveRoles.Dashboard.Core;

namespace ActiveRoles.Dashboard.Assessments;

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
