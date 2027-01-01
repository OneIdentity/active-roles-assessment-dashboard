namespace ActiveRoles.Dashboard.Controllers;

public sealed class SourceSplitItem
{
    public string Source { get; set; } = string.Empty;
    public int Count { get; set; }
}

public sealed class ViewKpi
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public int Count { get; set; }
    public string? Error { get; set; }
    public string ColorToken { get; set; } = string.Empty;
    public string Color { get; set; } = DashboardChartPalette.Fallback;
    public string SectionId { get; set; } = string.Empty;
    public bool IsRisk { get; set; }
    /// <summary>Threshold severity (none/low/medium/high), or null when the KPI has no thresholds.</summary>
    public string? Severity { get; set; }
    /// <summary>Count at or above which the KPI warns, or null when the KPI has no thresholds.</summary>
    public int? WarnThreshold { get; set; }
    /// <summary>Count at or above which the KPI fails, or null when the KPI has no thresholds.</summary>
    public int? FailThreshold { get; set; }
    /// <summary>Exclusions are configured
    public bool ExclusionsNotApplied { get; set; }
}

public sealed class ViewCategory
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public bool IsOverview { get; set; }
    public bool IsRisk { get; set; }
    public List<ViewKpi> Kpis { get; set; } = new();
    public List<ChartDataset> Charts { get; set; } = new();
}

public sealed class DashboardTab
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
}

public sealed class DashboardView
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public List<ViewCategory> Categories { get; set; } = new();
    public List<SourceSplitItem> SourceSplit { get; set; } = new();
    public ViewKpi? ManagedObjects { get; set; }
    public LicensingView? Licensing { get; set; }
    /// <summary>Endpoint certificate monitoring results (only on the "Certificates" tab).</summary>
    public CertificatesView? Certificates { get; set; }
    public DateTime GeneratedAtUtc { get; set; }
}
