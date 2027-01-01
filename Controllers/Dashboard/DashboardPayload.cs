using ActiveRoles.Dashboard.Models;

namespace ActiveRoles.Dashboard.Controllers;

public sealed class DashboardCapabilities
{
    public bool IsActiveRolesAdmin { get; set; }
    public bool CanAccessSettings { get; set; }
    public bool CanViewSnapshots { get; set; }
    public bool CanViewExposureReport { get; set; }
    public bool CanViewAssessments { get; set; }
    public bool CanExportDashboardData { get; set; }
    public bool CanRebuildCache { get; set; }
    public bool CanViewTools { get; set; }
    public bool CanManageScheduledTasks { get; set; }
    public bool CanUseGroupAnalyzer { get; set; }
    public bool CanUsePermissionTracker { get; set; }
    public bool CacheRebuildInProgress { get; set; }
    public List<string> PerformanceTestDashboards { get; set; } = new();
}

public sealed class KpiTile
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public int Count { get; set; }
    public string? Error { get; set; }
    /// <summary>Named colour token (e.g. "blue").</summary>
    public string ColorToken { get; set; } = string.Empty;
    /// <summary>Resolved hex colour for the token.</summary>
    public string Color { get; set; } = DashboardChartPalette.Fallback;
    /// <summary>Exclusions are configured for this KPI but could not be applied to its count.</summary>
    public bool ExclusionsNotApplied { get; set; }
}

public sealed class ChartDataset
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    /// <summary>"doughnut" | "pie" | "bar".</summary>
    public string Type { get; set; } = "doughnut";
    public bool DisableTypeToggle { get; set; }
    public int SliceOffset { get; set; }
    public List<string> Labels { get; set; } = new();
    public List<int> Values { get; set; } = new();
    /// <summary>Hex colours, parallel to <see cref="Labels"/>.</summary>
    public List<string> Colors { get; set; } = new();
    /// <summary>Named colour tokens, parallel to <see cref="Labels"/> (mapped to IRIS CSS variables by the client).</summary>
    public List<string> ColorTokens { get; set; } = new();
}

public sealed class NavigationTile
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    /// <summary>App-relative URL (no PathBase); the client prefixes its base href.</summary>
    public string Url { get; set; } = string.Empty;
    public string Image { get; set; } = string.Empty;
}

public sealed class SegmentFilterView
{
    public bool Enabled { get; set; }
    public List<string> AvailableDomains { get; set; } = new();
    public List<string> SelectedDomains { get; set; } = new();
    public List<string> AvailableTenants { get; set; } = new();
    public List<string> SelectedTenants { get; set; } = new();
    public List<SegmentPartition> AvailablePartitions { get; set; } = new();
    /// <summary>Selected <see cref="SegmentPartition.Id"/> values.</summary>
    public List<string> SelectedPartitions { get; set; } = new();
}

/// <summary>An AD LDS partition segment; <see cref="Id"/> is opaque to the client.</summary>
public sealed class SegmentPartition
{
    public string Id { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public string NamingContext { get; set; } = string.Empty;
    public string ConfigurationNamingContext { get; set; } = string.Empty;
}

public sealed class OverviewSection
{
    public bool Enabled { get; set; }
    public string Title { get; set; } = string.Empty;
    public List<KpiTile> Kpis { get; set; } = new();
    public List<ChartDataset> Charts { get; set; } = new();
}

public sealed class DashboardPayload
{
    public string UserName { get; set; } = string.Empty;
    /// <summary>Role shown under the user name in the avatar tooltip: "ActiveRolesAdmin" or a <see cref="DashboardRole"/> name.</summary>
    public string UserRole { get; set; } = string.Empty;
    public int AutoRefreshMinutes { get; set; }
    public DashboardCapabilities Capabilities { get; set; } = new();
    public OverviewSection Overview { get; set; } = new();
    public SegmentFilterView SegmentFilter { get; set; } = new();
    public List<NavigationTile> Tiles { get; set; } = new();
    /// <summary>Tabs visible to the caller: "Overview" followed by each permitted dashboard.</summary>
    public List<DashboardTab> Tabs { get; set; } = new();
    /// <summary>Every KPI visible to the caller across all permitted dashboards, for the header KPI search.</summary>
    public List<SearchKpi> KpiIndex { get; set; } = new();
    public DateTime GeneratedAtUtc { get; set; }
}

/// <summary>One KPI search entry: where the KPI lives (dashboard tab and category) plus its current value.</summary>
public sealed class SearchKpi
{
    public string DashboardKey { get; set; } = string.Empty;
    public string DashboardTitle { get; set; } = string.Empty;
    public string CategoryKey { get; set; } = string.Empty;
    public string CategoryTitle { get; set; } = string.Empty;
    public ViewKpi Kpi { get; set; } = new();
}
