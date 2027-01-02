using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.Licensing;

namespace ActiveRoles.Dashboard.Controllers;

/// <summary>A labelled count; <see cref="Kind"/> lets the client localise suffixes (e.g. "tenant-hybrid").</summary>
public sealed class LicensingSegment
{
    public string Name { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public int Value { get; set; }
}

public sealed class LicensingThreshold
{
    /// <summary>"Domain" | "Partition" | "Azure" | "Total".</summary>
    public string Key { get; set; } = string.Empty;
    public int Total { get; set; }
    /// <summary>0 = not configured.</summary>
    public int Threshold { get; set; }
}

public sealed class LicensingTrendSeries
{
    public string Name { get; set; } = string.Empty;
    /// <summary>"Domain" | "Partition" | "Azure".</summary>
    public string Category { get; set; } = string.Empty;
    public List<int> Values { get; set; } = new();
}

/// <summary>Raw statistics classified by licence source settings, not a licence count.</summary>
public sealed class LicensingSourceBreakdown
{
    public bool Available { get; set; }
    public LicensingStatisticsTotals? Included { get; set; }
    public LicensingStatisticsTotals? Excluded { get; set; }
}

/// <summary>Specialised licensing charts (formerly the legacy Razor Licensing page).</summary>
public sealed class LicensingView
{
    public string? Error { get; set; }
    public LicensingSourceBreakdown? SourceBreakdown { get; set; }
    public LicensingIdentityResult? CurrentCount { get; set; }
    public List<string> TrendLabels { get; set; } = new();
    public List<LicensingTrendSeries> Trend { get; set; } = new();
    public List<LicensingThreshold> Thresholds { get; set; } = new();
    public bool OverThreshold { get; set; }
    public List<LicensingSegment> Composition { get; set; } = new();
    public List<LicensingSegment> Excluded { get; set; } = new();
}
