namespace ActiveRoles.Dashboard.Core;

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
    /// When empty, <c>KpiThresholdDefaults.TotalKpiKeyFor</c> is used.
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
