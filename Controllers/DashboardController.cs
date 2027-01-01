using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Services.Certificates;
using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Controllers;

/// <summary>
/// REST API that backs the React dashboard
/// All loading, permission, caching and segment-filter behaviour is shared with the Razor
/// dashboards through <see cref="DashboardDataService"/>; this controller only shapes the
/// result into a typed payload (overview KPI tiles, overview charts, navigation tiles,
/// segment-filter state and the caller's capabilities).
/// </summary>
[ApiController]
[Route("api/dashboard")]
[Authorize]
public class DashboardController : ControllerBase
{
    /// <summary>Named chart colour tokens → hex (kept in sync with <c>wwwroot/js/dashboard.js</c>).</summary>
    private static readonly IReadOnlyDictionary<string, string> ChartPalette =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["blue"] = "#2563eb",
            ["green"] = "#16a34a",
            ["purple"] = "#7c3aed",
            ["teal"] = "#0d9488",
            ["amber"] = "#d97706",
            ["pink"] = "#db2777",
            ["slate"] = "#475569",
            ["red"] = "#dc2626",
            ["orange"] = "#ea580c",
            ["indigo"] = "#4f46e5"
        };

    private const string FallbackChartColor = "#94a3b8";

    private readonly DashboardDataService _data;
    private readonly UserSettingsService _userSettingsService;
    private readonly DashboardCacheHolder _cache;
    private readonly IOptionsMonitor<ActiveRolesConfig> _arConfig;
    private readonly KpiThresholdService _thresholds;
    private readonly KpiExclusionService _exclusions;
    private readonly CertificateResultStore _certificateResults;

    public DashboardController(DashboardDataService data, UserSettingsService userSettingsService, DashboardCacheHolder cache, IOptionsMonitor<ActiveRolesConfig> arConfig, KpiThresholdService thresholds, KpiExclusionService exclusions, CertificateResultStore certificateResults)
    {
        _data = data;
        _userSettingsService = userSettingsService;
        _cache = cache;
        _arConfig = arConfig;
        _thresholds = thresholds;
        _exclusions = exclusions;
        _certificateResults = certificateResults;
    }

    // ---------------------------------------------------------------------
    // Contracts
    // ---------------------------------------------------------------------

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
        public string Color { get; set; } = FallbackChartColor;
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
        public string Color { get; set; } = FallbackChartColor;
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

    /// <summary>Latest result for one monitored endpoint.</summary>
    public sealed class CertificateRow
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Environment { get; set; } = string.Empty;
        public string Host { get; set; } = string.Empty;
        public int Port { get; set; }
        public string Protocol { get; set; } = string.Empty;
        public bool Enabled { get; set; }
        /// <summary>"Ok" | "Expiring" | "Expired" | "NotYetValid" | "Error" | "NotChecked".</summary>
        public string Status { get; set; } = string.Empty;
        public string? Subject { get; set; }
        public string? Issuer { get; set; }
        public DateTime? NotAfterUtc { get; set; }
        public int? DaysRemaining { get; set; }
        public bool? HostnameMatches { get; set; }
        public bool? SelfSigned { get; set; }
        public int ChainErrorCount { get; set; }
        public string? Error { get; set; }
        public DateTime? CheckedAtUtc { get; set; }
    }

    public sealed class CertificatesView
    {
        public int WarningDays { get; set; }
        public int Total { get; set; }
        public int Ok { get; set; }
        public int Expiring { get; set; }
        public int Expired { get; set; }
        public int NotYetValid { get; set; }
        public int Unreachable { get; set; }
        public int NotChecked { get; set; }
        /// <summary>Checked endpoints whose certificate does not match the host name, is self-signed or has chain errors.</summary>
        public int TrustIssues { get; set; }
        /// <summary>Certificate KPIs rendered as standard KPI tiles (thresholds configurable via ActiveRoles:KpiThresholds).</summary>
        public List<ViewKpi> Kpis { get; set; } = new();
        public List<CertificateRow> Endpoints { get; set; } = new();
    }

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

    public sealed class KpiDetail
    {
        public string Key { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public int Count { get; set; }
        public string? Error { get; set; }
        public List<string> Columns { get; set; } = new();
        public List<IReadOnlyList<string>> Rows { get; set; } = new();
        /// <summary>DN of the group itself when its nested membership can be viewed (privileged groups).</summary>
        public string? GroupTreeDn { get; set; }
        /// <summary>Per-row group DN for the nested-membership tree (aligned with Rows; null entries have none).</summary>
        public List<string?>? RowGroupTreeDns { get; set; }
        /// <summary>Exclusions are configured for this KPI but could not be applied to its count.</summary>
        public bool ExclusionsNotApplied { get; set; }
        /// <summary>Configured Active Roles Web Interface base URL (empty when not configured).</summary>
        public string WebInterfaceUrl { get; set; } = string.Empty;
    }

    public sealed class SegmentRequest
    {
        /// <summary>"Domain", "Tenant" or "Partition" (AD LDS partition ids).</summary>
        public string Dimension { get; set; } = string.Empty;
        public List<string>? Segments { get; set; }
    }

    public sealed class AdLdsQueryRequest
    {
        /// <summary>Null selects all discovered partitions; an empty list selects none.</summary>
        public List<AdLdsPartitionKey>? SelectedPartitions { get; set; }
        /// <summary>When provided, include the detail table for this KPI in the same response.</summary>
        public string? DetailKpiKey { get; set; }
    }

    // ---------------------------------------------------------------------
    // Endpoints
    // ---------------------------------------------------------------------

    [HttpGet("adlds/partitions")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> GetAdLdsPartitions()
    {
        var token = DashboardDataService.GetAccessToken(HttpContext);
        if (string.IsNullOrWhiteSpace(token)) return Unauthorized();
        var access = await _data.ResolveAccessAsync(HttpContext, token);
        if (!DashboardDataService.CanRequestAdLdsInventory(access))
            return NotFound();

        var inventory = await _data.LoadAdLdsInventoryAsync(HttpContext, access);
        if (inventory.DiscoveryError is not null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = inventory.DiscoveryError });
        if (!access.UsesFullVisibility && inventory.Partitions.Count == 0)
            return NotFound();
        return Ok(new { partitions = inventory.Partitions.Select(p => new AdLdsPartitionKey(p.Partition.ConfigurationNamingContext, p.Partition.NamingContext)) });
    }

    [HttpPost("adlds/query")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> QueryAdLds([FromBody] AdLdsQueryRequest request)
    {
        var token = DashboardDataService.GetAccessToken(HttpContext);
        if (string.IsNullOrWhiteSpace(token)) return Unauthorized();
        var access = await _data.ResolveAccessAsync(HttpContext, token);
        if (!DashboardDataService.CanRequestAdLdsInventory(access))
            return NotFound();

        var inventory = await _data.LoadAdLdsInventoryAsync(HttpContext, access);
        if (inventory.DiscoveryError is not null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = inventory.DiscoveryError });
        if (!access.UsesFullVisibility && inventory.Partitions.Count == 0)
            return NotFound();

        var selected = AdLdsPartitionSelection.Apply(inventory, request.SelectedPartitions);
        if (selected.DiscoveryError is not null)
            return BadRequest(new { error = selected.DiscoveryError });

        var metrics = AdLdsKpiProjection.Create(selected);
        AdLdsKpiProjection.Metric? detail = null;
        if (request.DetailKpiKey is not null && !metrics.TryGetValue(request.DetailKpiKey, out detail))
            return BadRequest(new { error = "Unknown AD LDS KPI." });

        return Ok(new
        {
            availablePartitions = inventory.Partitions.Select(p =>
            {
                var (name, error) = AdLdsInventoryCollector.ReadPartitionName(p);
                return new { configurationNamingContext = p.Partition.ConfigurationNamingContext, namingContext = p.Partition.NamingContext, displayName = name, nameError = error };
            }).ToList(),
            metrics = metrics.ToDictionary(pair => pair.Key, pair => new
            {
                value = pair.Value.Result.Error is null ? (long?)pair.Value.Result.Value : null,
                error = pair.Value.Result.Error
            }),
            partitionSummaries = selected.Partitions.Select(partition =>
            {
                var values = AdLdsKpiProjection.Create(new AdLdsInventory([partition], null));
                return new
                {
                    partition = new AdLdsPartitionKey(partition.Partition.ConfigurationNamingContext, partition.Partition.NamingContext),
                    users = new { value = values["AdLdsTotalUsers"].Result.Error is null ? (long?)values["AdLdsTotalUsers"].Result.Value : null, error = values["AdLdsTotalUsers"].Result.Error },
                    groups = new { value = values["AdLdsTotalGroups"].Result.Error is null ? (long?)values["AdLdsTotalGroups"].Result.Value : null, error = values["AdLdsTotalGroups"].Result.Error }
                };
            }).ToList(),
            detail = detail?.Table
        });
    }

    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var token = DashboardDataService.GetAccessToken(HttpContext);
        if (string.IsNullOrEmpty(token))
            return Unauthorized();

        var userSettings = _userSettingsService.Load(User.Identity?.Name ?? string.Empty);
        var kpiSettings = userSettings.KpiSettings;
        var access = await _data.ResolveAccessAsync(HttpContext, token);

        var summary = await _data.LoadIndexSummaryAsync(HttpContext, token, access, kpiSettings);
        var segments = _data.ApplyActiveSegmentFilter(HttpContext, summary);
        if (access.UsesFullVisibility && summary.LicensingVisible && LicensingKpiProjection.RequiresIdentityData(kpiSettings))
        {
            var review = LicensingIdentityCalculator.CalculateReview(summary, _arConfig.CurrentValue.Licensing);
            var sources = LicensingSourceExclusions.Project(summary.ManagedObjectStatistics, _arConfig.CurrentValue.Licensing.ExcludedSources);
            LicensingKpiProjection.Apply(summary, review, sources, kpiSettings);
        }

        var payload = new DashboardPayload
        {
            UserName = User.Identity?.Name ?? string.Empty,
            UserRole = access.IsActiveRolesAdmin ? "ActiveRolesAdmin" : access.Role.ToString(),
            AutoRefreshMinutes = userSettings.AutoRefreshMinutes,
            Capabilities = BuildCapabilities(access),
            Overview = BuildOverview(summary, kpiSettings),
            SegmentFilter = new SegmentFilterView
            {
                Enabled = segments.AvailableDomains.Count > 0 || segments.AvailableTenants.Count > 0 || segments.AvailablePartitions.Count > 0,
                AvailableDomains = segments.AvailableDomains.ToList(),
                SelectedDomains = segments.SelectedDomains.ToList(),
                AvailableTenants = segments.AvailableTenants.ToList(),
                SelectedTenants = segments.SelectedTenants.ToList(),
                AvailablePartitions = segments.AvailablePartitions.Select(p => new SegmentPartition
                {
                    Id = p.Id,
                    DisplayName = p.DisplayName,
                    NamingContext = p.NamingContext,
                    ConfigurationNamingContext = p.ConfigurationNamingContext
                }).ToList(),
                SelectedPartitions = segments.SelectedPartitions.ToList()
            },
            Tiles = BuildTiles(summary, access),
            GeneratedAtUtc = DateTime.UtcNow
        };
        payload.Tabs.Add(new DashboardTab { Key = OverviewKey, Title = CategoryInfo.Get("Overview").DisplayName });
        var tabs = payload.Tiles.Select(t => new DashboardTab { Key = t.Key, Title = t.Title }).ToList();
        if (CanViewCertificates(access))
            tabs.Add(new DashboardTab { Key = CertificatesKey, Title = CertificatesTitle });
        payload.Tabs.AddRange(tabs.OrderBy(t => t.Title, StringComparer.Create(CultureInfo.CurrentUICulture, ignoreCase: true)));
        payload.KpiIndex = BuildKpiIndex(payload.Tabs, summary, kpiSettings);

        return Ok(payload);
    }

    /// <summary>Categories shown on a dashboard tab, or null when the key is not a known dashboard.</summary>
    private static IEnumerable<CategoryInfo>? CategoriesForTab(string key)
    {
        if (string.Equals(key, OverviewKey, StringComparison.OrdinalIgnoreCase))
            return [CategoryInfo.Get("Overview"), CategoryInfo.Get("ADGovernance")];
        var dashboard = DashboardInfo.All.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase));
        return dashboard is null ? null : CategoryInfo.ForDashboard(dashboard);
    }

    /// <summary>Visible KPIs of a category, using the same filtering as <see cref="GetView"/>.</summary>
    private static IEnumerable<KpiInfo> VisibleKpis(CategoryInfo category, DashboardSummary summary, KpiSettings kpiSettings) =>
        KpiInfo.ForCategory(category)
            .Where(kpi => kpiSettings.IsKpiEnabled(kpi.CategoryKey, kpi.Key))
            .Where(kpi => kpi.Key != "MainTotalMailboxes" || summary.ExchangeVisible);

    /// <summary>
    /// Builds the header search index from the caller's permitted tabs only, so the search can never
    /// reveal a KPI on a dashboard the caller cannot open.
    /// </summary>
    private List<SearchKpi> BuildKpiIndex(IEnumerable<DashboardTab> tabs, DashboardSummary summary, KpiSettings kpiSettings)
    {
        var index = new List<SearchKpi>();
        foreach (var tab in tabs)
        {
            var categories = CategoriesForTab(tab.Key);
            if (categories is null) continue;
            foreach (var category in categories)
            {
                if (!kpiSettings.IsCategoryEnabled(category.Key)) continue;
                foreach (var kpi in VisibleKpis(category, summary, kpiSettings))
                {
                    index.Add(new SearchKpi
                    {
                        DashboardKey = tab.Key,
                        DashboardTitle = tab.Title,
                        CategoryKey = category.Key,
                        CategoryTitle = category.DisplayName,
                        Kpi = ToViewKpi(kpi, summary)
                    });
                }
            }
        }
        return index;
    }

    /// <summary>
    /// Returns the content of one dashboard tab ("Overview" or a <see cref="DashboardInfo"/> key):
    /// its enabled categories with KPIs and charts, plus the source split shown in the
    /// Source Distribution section. Uses the same permission gating as the Razor dashboards.
    /// </summary>
    [HttpGet("view/{key}")]
    public async Task<IActionResult> GetView(string key)
    {
        var token = DashboardDataService.GetAccessToken(HttpContext);
        if (string.IsNullOrEmpty(token))
            return Unauthorized();

        var kpiSettings = _userSettingsService.Load(User.Identity?.Name ?? string.Empty).KpiSettings;
        var access = await _data.ResolveAccessAsync(HttpContext, token);

        if (string.Equals(key, CertificatesKey, StringComparison.OrdinalIgnoreCase))
        {
            if (!CanViewCertificates(access))
                return NotFound();
            return Ok(new DashboardView
            {
                Key = CertificatesKey,
                Title = CertificatesTitle,
                Certificates = BuildCertificates(),
                GeneratedAtUtc = DateTime.UtcNow
            });
        }

        var summary = await _data.LoadIndexSummaryAsync(HttpContext, token, access, kpiSettings);
        var licensingReview = string.Equals(key, "Licensing", StringComparison.OrdinalIgnoreCase) && access.UsesFullVisibility
            ? LicensingIdentityCalculator.CalculateReview(summary, _arConfig.CurrentValue.Licensing)
            : null;
        var currentLicensing = licensingReview?.Count;
        var licensingSources = licensingReview is null ? null
            : LicensingSourceExclusions.Project(summary.ManagedObjectStatistics, _arConfig.CurrentValue.Licensing.ExcludedSources);
        _data.ApplyActiveSegmentFilter(HttpContext, summary);
        if (licensingReview is not null && licensingSources is not null && summary.LicensingVisible
            && LicensingKpiProjection.RequiresIdentityData(kpiSettings))
            LicensingKpiProjection.Apply(summary, licensingReview, licensingSources, kpiSettings);

        var isOverview = string.Equals(key, OverviewKey, StringComparison.OrdinalIgnoreCase);
        IEnumerable<CategoryInfo> categories;
        string title;
        string sourceSplitKey;
        if (isOverview)
        {
            categories = [CategoryInfo.Get("Overview"), CategoryInfo.Get("ADGovernance")];
            title = CategoryInfo.Get("Overview").DisplayName;
            sourceSplitKey = "ADUserAccounts";
        }
        else
        {
            var tile = BuildTiles(summary, access).FirstOrDefault(t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase));
            var dashboard = DashboardInfo.All.FirstOrDefault(d => d.Key == tile?.Key);
            if (dashboard is null)
                return NotFound();
            categories = CategoryInfo.ForDashboard(dashboard);
            title = dashboard.Title;
            sourceSplitKey = dashboard.Key == "ActiveDirectory" ? "AdOverviewUsers" : string.Empty;
        }

        var view = new DashboardView
        {
            Key = isOverview ? OverviewKey : key,
            Title = title,
            GeneratedAtUtc = DateTime.UtcNow
        };

        foreach (var category in categories)
        {
            if (!kpiSettings.IsCategoryEnabled(category.Key)) continue;
            if (string.Equals(key, "Licensing", StringComparison.OrdinalIgnoreCase)
                && !access.UsesFullVisibility && LicensingKpiProjection.RequiresIdentityData(kpiSettings)
                && category.Key != "Licensing") continue;
            var viewCategory = new ViewCategory
            {
                Key = category.Key,
                Title = category.DisplayName,
                IsOverview = category.IsOverviewCategory,
                IsRisk = category.IsRiskCategory,
                Charts = BuildCharts(category, summary, kpiSettings)
            };
            foreach (var kpi in KpiInfo.ForCategory(category))
            {
                if (!kpiSettings.IsKpiEnabled(kpi.CategoryKey, kpi.Key)) continue;
                if (kpi.Key == "MainTotalMailboxes" && !summary.ExchangeVisible) continue;
                viewCategory.Kpis.Add(ToViewKpi(kpi, summary));
            }
            if (viewCategory.Kpis.Count > 0 || viewCategory.Charts.Count > 0)
                view.Categories.Add(viewCategory);
        }

        if (!string.IsNullOrEmpty(sourceSplitKey))
        {
            view.SourceSplit = summary.GetSourceSplit(sourceSplitKey)
                .Where(s => s.Count > 0)
                .Select(s => new SourceSplitItem { Source = s.Source, Count = s.Count })
                .ToList();
        }

        var canViewLicensing = access.HasPermission(DashboardPermission.ViewLicensingDashboard) || summary.LicensingVisible;
        var managedObjects = KpiInfo.All.FirstOrDefault(k => k.Key == "ManagedObjects");
        if (isOverview && canViewLicensing && managedObjects is not null
            && kpiSettings.IsKpiEnabled(managedObjects.CategoryKey, managedObjects.Key))
        {
            view.ManagedObjects = ToViewKpi(managedObjects, summary);
        }

        if (!isOverview && view.Key.Equals("Licensing", StringComparison.OrdinalIgnoreCase)
            && kpiSettings.IsCategoryEnabled(CategoryInfo.Get("Licensing").Key)
            && kpiSettings.IsKpiEnabled(CategoryInfo.Get("Licensing").Key, "ManagedObjects"))
        {
            view.Licensing = BuildLicensing(summary, access.UsesFullVisibility);
            view.Licensing.CurrentCount = currentLicensing;
        }

        return Ok(view);
    }

    /// <summary>
    /// Detail rows for one KPI (same table as the export's detail section). Rejects KPIs whose
    /// owning dashboard is not visible to the caller, and honours the active segment filter.
    /// </summary>
    [HttpGet("kpi/{key}")]
    public async Task<IActionResult> GetKpiDetail(string key)
    {
        var token = DashboardDataService.GetAccessToken(HttpContext);
        if (string.IsNullOrEmpty(token))
            return Unauthorized();

        var kpi = KpiInfo.All.FirstOrDefault(k => string.Equals(k.Key, key, StringComparison.OrdinalIgnoreCase));
        if (kpi is null)
            return NotFound();

        var kpiSettings = _userSettingsService.Load(User.Identity?.Name ?? string.Empty).KpiSettings;
        if (!kpiSettings.IsKpiEnabled(kpi.CategoryKey, kpi.Key))
            return NotFound();

        var access = await _data.ResolveAccessAsync(HttpContext, token);
        if (LicensingKpiProjection.IsKpi(kpi.Key))
        {
            if (!access.UsesFullVisibility || !kpi.Key.StartsWith("Licensing", StringComparison.OrdinalIgnoreCase))
                return NotFound();
            var licensingSummary = await _data.LoadIndexSummaryAsync(HttpContext, token, access, kpiSettings);
            if (!licensingSummary.LicensingVisible || !BuildTiles(licensingSummary, access).Any(t => t.Key == "Licensing"))
                return NotFound();
            var review = LicensingIdentityCalculator.CalculateReview(licensingSummary, _arConfig.CurrentValue.Licensing);
            var sources = LicensingSourceExclusions.Project(licensingSummary.ManagedObjectStatistics, _arConfig.CurrentValue.Licensing.ExcludedSources);
            LicensingKpiProjection.Apply(licensingSummary, review, sources, kpiSettings);
            var value = licensingSummary.GetKpiResult(kpi.Key);
            var details = licensingSummary.GetKpiDetailTable(kpi.Key);
            return Ok(new KpiDetail
            {
                Key = kpi.Key,
                Label = kpi.Label,
                Count = value.Count,
                Error = details?.Error ?? value.Error,
                Columns = details?.Columns ?? [],
                Rows = details?.Rows ?? [],
                WebInterfaceUrl = _arConfig.CurrentValue.WebInterfaceUrl?.Trim() ?? string.Empty
            });
        }
        var summary = await _data.LoadFilteredSummaryAsync(HttpContext, token, access, kpiSettings);

        var category = CategoryInfo.All.FirstOrDefault(c => KpiInfo.ForCategory(c).Any(k => k.Key == kpi.Key));
        var dashboardKey = category?.DashboardKey ?? string.Empty;
        var visible = dashboardKey == "Main"
            || BuildTiles(summary, access).Any(t => t.Key == dashboardKey);
        if (!visible)
            return NotFound();

        var result = _exclusions.Evaluate(summary, kpi.Key);
        var table = summary.GetKpiDetailTable(kpi.Key);
        _exclusions.ApplyToTable(kpi.Key, table);
        var rowGroupTreeDns = table?.RowGroupTreeDns;
        return Ok(new KpiDetail
        {
            Key = kpi.Key,
            Label = kpi.Label,
            Count = result.Count,
            Error = table?.Error ?? result.Error,
            Columns = table?.Columns ?? new(),
            Rows = table?.Rows ?? new(),
            GroupTreeDn = table?.Error is null ? table?.GroupTreeDn : null,
            RowGroupTreeDns = table?.Error is null && rowGroupTreeDns is not null && rowGroupTreeDns.Count == table!.Rows.Count ? rowGroupTreeDns : null,
            ExclusionsNotApplied = result.NotApplied,
            WebInterfaceUrl = _arConfig.CurrentValue.WebInterfaceUrl?.Trim() ?? string.Empty
        });
    }

    /// <summary>Rebuild polling endpoint (mirrors <c>IndexModel.OnGetRefreshStatusAsync</c>).</summary>
    [HttpGet("refresh-status")]
    public async Task<IActionResult> GetRefreshStatus()
    {
        var token = DashboardDataService.GetAccessToken(HttpContext);
        if (string.IsNullOrEmpty(token))
            return Unauthorized();

        var access = await _data.ResolveAccessAsync(HttpContext, token);
        if (!(access.IsActiveRolesAdmin || access.HasPermission(DashboardPermission.RebuildCache)))
            return Forbid();

        return Ok(new
        {
            sequence = _cache.RefreshSequence,
            refreshing = _cache.State == CacheState.Refreshing,
            failed = _cache.LastRefreshFailed,
            error = _cache.LastError
        });
    }

    /// <summary>Server-side licensing calculations (formerly the legacy Razor Licensing page).</summary>
    private LicensingView BuildLicensing(DashboardSummary summary, bool includeSourceBreakdown)
    {
        var view = new LicensingView();
        var managed = summary.ManagedObjectStatistics;
        if (includeSourceBreakdown)
        {
            var projection = LicensingSourceExclusions.Project(managed, _arConfig.CurrentValue.Licensing.ExcludedSources);
            view.SourceBreakdown = new LicensingSourceBreakdown
            {
                Available = projection.Issues.Count == 0,
                Included = projection.Totals(false),
                Excluded = projection.Totals(true)
            };
        }
        if (managed.Error != null)
        {
            view.Error = managed.Error;
            return view;
        }

        // Historical trend: one series per source (domain total / partition total / tenant cloud-only).
        var points = managed.DataPoints.OrderBy(p => p.RunTime).ToList();
        view.TrendLabels = points.Select(p => p.RunTime.ToString("yyyy-MM-dd HH:mm")).ToList();
        var sources = points.SelectMany(p => p.Items)
            .Where(i => !string.Equals(i.Category, "SAAS", StringComparison.OrdinalIgnoreCase))
            .Select(i => (i.Category, i.DisplayName))
            .Distinct()
            .ToList();
        foreach (var (category, name) in sources)
        {
            var isAzure = string.Equals(category, "Azure", StringComparison.OrdinalIgnoreCase);
            view.Trend.Add(new LicensingTrendSeries
            {
                Name = name,
                Category = category,
                Values = points.Select(p =>
                {
                    var item = p.Items.FirstOrDefault(i => i.Category == category && i.DisplayName == name);
                    return item is null ? 0 : (isAzure ? item.CloudOnlyCount : item.Count);
                }).ToList()
            });
        }

        var cfg = _arConfig.CurrentValue.Licensing;
        var latest = points.LastOrDefault(p => p.Items.Count > 0) ?? points.LastOrDefault();
        if (latest != null)
        {
            int Total(string cat) => latest.Items
                .Where(i => string.Equals(i.Category, cat, StringComparison.OrdinalIgnoreCase)).Sum(i => i.Count);
            var domain = Total("Domain");
            var partition = Total("Partition");
            var azure = latest.Items
                .Where(i => string.Equals(i.Category, "Azure", StringComparison.OrdinalIgnoreCase)).Sum(i => i.CloudOnlyCount);
            var grand = domain + partition + azure;
            view.Thresholds =
            [
                new() { Key = "Domain", Total = domain, Threshold = Math.Max(0, cfg.DomainObjects) },
                new() { Key = "Partition", Total = partition, Threshold = Math.Max(0, cfg.PartitionObjects) },
                new() { Key = "Azure", Total = azure, Threshold = Math.Max(0, cfg.AzureObjects) },
                new() { Key = "Total", Total = grand, Threshold = Math.Max(0, cfg.TotalObjects) }
            ];
            view.OverThreshold = view.Thresholds.Any(t => t.Threshold > 0 && t.Total > t.Threshold);
        }

        // Composition (licensed) and excluded segments.
        var comp = view.Composition;
        var excl = view.Excluded;
        var addedDomainFromKpi = false;
        if (summary.EnabledUsers?.Items is { Count: > 0 } enabled)
        {
            foreach (var g in enabled.Where(i => i.IsManaged)
                .GroupBy(i => string.IsNullOrWhiteSpace(i.Domain) ? "(unknown)" : i.Domain)
                .OrderByDescending(g => g.Count()))
            {
                comp.Add(new() { Name = g.Key, Kind = "domain", Value = g.Count() });
                addedDomainFromKpi = true;
            }
            var adExcluded = enabled.Count(i => !i.IsManaged);
            if (adExcluded > 0)
                excl.Add(new() { Name = "Active Directory", Kind = "excluded-mgmt-ad", Value = adExcluded });
        }

        if (summary.DisabledUsers?.Items is { Count: > 0 } disabled)
        {
            foreach (var g in disabled
                .GroupBy(i => string.IsNullOrWhiteSpace(i.Domain) ? "(unknown)" : i.Domain)
                .OrderByDescending(g => g.Count()))
                excl.Add(new() { Name = g.Key, Kind = "domain-disabled", Value = g.Count() });
        }

        if (latest != null)
        {
            if (!addedDomainFromKpi)
            {
                foreach (var d in latest.Items
                    .Where(i => string.Equals(i.Category, "Domain", StringComparison.OrdinalIgnoreCase) && i.Count > 0)
                    .OrderByDescending(i => i.Count))
                    comp.Add(new() { Name = d.DisplayName, Kind = "domain", Value = d.Count });
            }

            var azureItems = latest.Items
                .Where(i => string.Equals(i.Category, "Azure", StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var t in azureItems.Where(i => i.CloudOnlyCount > 0).OrderByDescending(i => i.CloudOnlyCount))
                comp.Add(new() { Name = t.DisplayName, Kind = "tenant", Value = t.CloudOnlyCount });
            foreach (var t in azureItems.Where(i => i.HybridCount > 0).OrderByDescending(i => i.HybridCount))
                excl.Add(new() { Name = t.DisplayName, Kind = "tenant-hybrid", Value = t.HybridCount });
            foreach (var t in azureItems.Where(i => i.GuestCount > 0).OrderByDescending(i => i.GuestCount))
                excl.Add(new() { Name = t.DisplayName, Kind = "tenant-guest", Value = t.GuestCount });
        }

        if (summary.EntraTotals?.Error == null && summary.EntraTotals != null)
        {
            var entraExcluded = summary.EntraTotals.EntraUsers(onPremSynced: false).Items.Count(i => !i.IsManaged);
            if (entraExcluded > 0)
            {
                var remaining = entraExcluded;
                foreach (var seg in comp.Where(s => s.Kind == "tenant"))
                {
                    if (remaining <= 0) break;
                    var take = Math.Min(remaining, seg.Value);
                    seg.Value -= take;
                    remaining -= take;
                }
                comp.RemoveAll(s => s.Kind == "tenant" && s.Value <= 0);
                excl.Add(new() { Name = "Entra ID", Kind = "excluded-mgmt-cloud", Value = entraExcluded });
            }
        }

        return view;
    }

    /// <summary>
    /// Triggers a rebuild of the shared superset cache (mirrors <c>IndexModel.OnPostRefreshAsync</c>)
    /// and clears the caller's cached summary. Returns the refresh sequence captured at trigger time.
    /// </summary>
    [HttpPost("rebuild")]
    public async Task<IActionResult> Rebuild([FromServices] SupersetLoaderHostedService loader)
    {
        var token = DashboardDataService.GetAccessToken(HttpContext);
        if (string.IsNullOrEmpty(token))
            return Unauthorized();

        var access = await _data.ResolveAccessAsync(HttpContext, token);
        if (!(access.IsActiveRolesAdmin || access.HasPermission(DashboardPermission.RebuildCache)))
            return Forbid();

        loader.TriggerManualRefresh();
        _data.ClearCachedSummary(HttpContext);
        return Ok(new { refreshFrom = _cache.RefreshSequence });
    }

    private const string OverviewKey = "Overview";
    private const string CertificatesKey = "Certificates";
    private static string CertificatesTitle => ToolCatalog.Localize("Dashboard_Certificates", "Certificates");

    /// <summary>The Certificates tab is shown to Certificate Inspector users once at least one endpoint is monitored.</summary>
    private bool CanViewCertificates(DashboardAccess access) =>
        RolePermissionRegistry.CanUseCertificateInspector(access.Permissions, access.IsActiveRolesAdmin)
        && _arConfig.CurrentValue.Certificates.Endpoints.Any(e => !string.IsNullOrWhiteSpace(e.Id));

    private CertificatesView BuildCertificates()
    {
        var config = _arConfig.CurrentValue.Certificates;
        var view = new CertificatesView { WarningDays = config.WarningDays };
        foreach (var endpoint in config.Endpoints.Where(e => !string.IsNullOrWhiteSpace(e.Id)))
        {
            var result = _certificateResults.Get(endpoint.Id)?.Result;
            var row = new CertificateRow
            {
                Id = endpoint.Id,
                Name = endpoint.DisplayName,
                Environment = endpoint.Environment ?? string.Empty,
                Host = endpoint.Host,
                Port = endpoint.Port,
                Protocol = endpoint.Protocol.ToString(),
                Enabled = endpoint.Enabled,
                Status = result?.Status.ToString() ?? "NotChecked"
            };
            if (result is not null)
            {
                row.Subject = result.Subject;
                row.Issuer = result.Issuer;
                row.NotAfterUtc = result.NotAfterUtc;
                row.DaysRemaining = result.DaysRemaining;
                row.Error = result.Error;
                row.CheckedAtUtc = result.CheckedAtUtc;
                if (result.Subject is not null)
                {
                    row.HostnameMatches = result.HostnameMatches;
                    row.SelfSigned = result.SelfSigned;
                    row.ChainErrorCount = result.ChainErrors.Count;
                }
            }
            view.Endpoints.Add(row);
        }

        view.Endpoints = view.Endpoints
            .OrderBy(r => StatusRank(r.Status))
            .ThenBy(r => r.DaysRemaining ?? int.MaxValue)
            .ThenBy(r => r.Environment, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var active = view.Endpoints.Where(r => r.Enabled).ToList();
        view.Total = active.Count;
        view.Ok = active.Count(r => r.Status == nameof(CertificateStatus.Ok));
        view.Expiring = active.Count(r => r.Status == nameof(CertificateStatus.Expiring));
        view.Expired = active.Count(r => r.Status == nameof(CertificateStatus.Expired));
        view.NotYetValid = active.Count(r => r.Status == nameof(CertificateStatus.NotYetValid));
        view.Unreachable = active.Count(r => r.Status == nameof(CertificateStatus.Error));
        view.NotChecked = active.Count(r => r.Status == "NotChecked");
        view.TrustIssues = active.Count(r => r.HostnameMatches == false || r.SelfSigned == true || r.ChainErrorCount > 0);
        view.Kpis =
        [
            CertificateKpi("CertificatesMonitored", "Monitored endpoints", view.Total, false),
            CertificateKpi("CertificatesValid", "Valid", view.Ok, false),
            CertificateKpi("CertificatesExpiring", "Expiring", view.Expiring, true),
            CertificateKpi("CertificatesExpired", "Expired", view.Expired, true),
            CertificateKpi("CertificatesNotYetValid", "Not yet valid", view.NotYetValid, true),
            CertificateKpi("CertificatesUnreachable", "Unreachable", view.Unreachable, true),
            CertificateKpi("CertificatesTrustIssues", "Trust issues", view.TrustIssues, true),
            CertificateKpi("CertificatesNotChecked", "Not checked", view.NotChecked, false),
        ];
        return view;
    }

    private ViewKpi CertificateKpi(string key, string label, int count, bool isRisk)
    {
        ResolvedKpiThresholds? thresholds = KpiThresholdDefaults.BuiltIn.TryGetValue(key, out var builtIn)
            ? _thresholds.Resolve(key, builtIn, null)
            : _thresholds.GetConfigured(key) is { } configured
                ? KpiThresholdService.Resolve(configured, key, new ResolvedKpiThresholds(1, 1), null)
                : null;
        return new ViewKpi
        {
            Key = key,
            Label = ToolCatalog.Localize($"Kpi_{key}", label),
            Count = count,
            SectionId = "cert-endpoints-title",
            IsRisk = isRisk,
            Severity = thresholds is { } t ? KpiThresholdService.LevelFor(count, t).ToString().ToLowerInvariant() : null,
            WarnThreshold = thresholds?.Medium,
            FailThreshold = thresholds?.High
        };
    }

    private static int StatusRank(string status) => status switch
    {
        nameof(CertificateStatus.Expired) => 0,
        nameof(CertificateStatus.Error) => 1,
        nameof(CertificateStatus.NotYetValid) => 2,
        nameof(CertificateStatus.Expiring) => 3,
        "NotChecked" => 4,
        _ => 5
    };

    private ViewKpi ToViewKpi(KpiInfo kpi, DashboardSummary summary)
    {
        var result = _exclusions.Evaluate(summary, kpi.Key);
        var thresholds = result.Error == null ? ResolveThresholds(kpi.Key, summary) : null;
        return new ViewKpi
        {
            Key = kpi.Key,
            Label = kpi.Label,
            Count = result.Count,
            Error = result.Error,
            ColorToken = kpi.CssColor,
            Color = ResolveColor(kpi.CssColor),
            SectionId = kpi.SectionId,
            IsRisk = kpi.IsRiskKpi,
            Severity = thresholds is { } t ? KpiThresholdService.LevelFor(result.Count, t).ToString().ToLowerInvariant() : null,
            WarnThreshold = thresholds?.Medium,
            FailThreshold = thresholds?.High,
            ExclusionsNotApplied = result.NotApplied
        };
    }

    private ResolvedKpiThresholds? ResolveThresholds(string kpiKey, DashboardSummary summary)
    {
        ResolvedKpiThresholds? thresholds = null;
        var lookup = _exclusions.LookupFor(summary);
        if (KpiThresholdDefaults.BuiltIn.TryGetValue(kpiKey, out var builtIn))
            thresholds = _thresholds.Resolve(kpiKey, builtIn, lookup);
        else if (_thresholds.GetConfigured(kpiKey) is { } configured)
            thresholds = KpiThresholdService.Resolve(configured, kpiKey, new ResolvedKpiThresholds(1, 1), lookup);
        return thresholds;
    }

    /// <summary>
    /// Persists a segment selection for one dimension to session (mirrors
    /// <c>DashboardPageModel.OnPostSetSegmentFilter</c>) and returns the stored raw selection.
    /// The client re-fetches <c>GET /api/dashboard</c> to render the filtered data.
    /// </summary>
    [HttpPost("segment")]
    public IActionResult SetSegment([FromBody] SegmentRequest request)
    {
        if (string.IsNullOrEmpty(DashboardDataService.GetAccessToken(HttpContext)))
            return Unauthorized();

        if (request.Dimension is not ("Domain" or "Tenant" or "Partition"))
            return BadRequest(new { error = "Dimension must be 'Domain', 'Tenant' or 'Partition'." });

        var state = _data.SetSegmentFilter(HttpContext, request.Dimension, request.Segments);
        return Ok(new { domains = state.Domains, tenants = state.Tenants, partitions = state.Partitions });
    }

    // ---------------------------------------------------------------------
    // Builders
    // ---------------------------------------------------------------------

    private DashboardCapabilities BuildCapabilities(DashboardAccess access) => new()
    {
        IsActiveRolesAdmin = access.IsActiveRolesAdmin,
        CanAccessSettings = RolePermissionRegistry.CanAccessSettings(access.Permissions),
        CanViewSnapshots = access.HasPermission(DashboardPermission.ViewSnapshots),
        CanViewExposureReport = access.HasPermission(DashboardPermission.ViewExposureReport),
        CanViewAssessments = access.HasPermission(DashboardPermission.ViewAssessments),
        CanExportDashboardData = RolePermissionRegistry.CanExportDashboardData(access.Permissions, access.IsActiveRolesAdmin),
        CanRebuildCache = access.IsActiveRolesAdmin || access.HasPermission(DashboardPermission.RebuildCache),
        CanViewTools = RolePermissionRegistry.CanViewTools(access.Permissions, access.IsActiveRolesAdmin),
        CanManageScheduledTasks = RolePermissionRegistry.CanManageAnyScheduledTask(access.Permissions, access.IsActiveRolesAdmin),
        CanUseGroupAnalyzer = RolePermissionRegistry.CanUseGroupAnalyzer(access.Permissions, access.IsActiveRolesAdmin),
        CanUsePermissionTracker = RolePermissionRegistry.CanUsePermissionTracker(access.Permissions, access.IsActiveRolesAdmin),
        CacheRebuildInProgress = _cache.State == CacheState.Refreshing,
        PerformanceTestDashboards = Enum.GetValues<DiagnosticsDashboard>()
            .Where(d => RolePermissionRegistry.CanRunPerformanceTests(access.Permissions, access.IsActiveRolesAdmin, d))
            .Select(d => d.ToString())
            .ToList()
    };

    private OverviewSection BuildOverview(DashboardSummary summary, KpiSettings settings)
    {
        var category = CategoryInfo.Get("Overview");
        var section = new OverviewSection
        {
            Enabled = settings.OverviewEnabled,
            Title = category.DisplayName
        };
        if (!section.Enabled)
            return section;

        foreach (var kpi in KpiInfo.ForCategory(category))
        {
            if (!settings.IsKpiEnabled(category.Key, kpi.Key)) continue;
            // The mailbox total is only meaningful/authorized when the Exchange dashboard is visible.
            if (kpi.Key == "MainTotalMailboxes" && !summary.ExchangeVisible) continue;

            var result = _exclusions.Evaluate(summary, kpi.Key);
            section.Kpis.Add(new KpiTile
            {
                Key = kpi.Key,
                Label = kpi.Label,
                Count = result.Count,
                Error = result.Error,
                ColorToken = kpi.CssColor,
                Color = ResolveColor(kpi.CssColor),
                ExclusionsNotApplied = result.NotApplied
            });
        }

        section.Charts = BuildCharts(category, summary, settings);
        return section;
    }

    /// <summary>Server-side category chart data (formerly rendered by the legacy Razor category charts).</summary>
    private List<ChartDataset> BuildCharts(CategoryInfo category, DashboardSummary summary, KpiSettings settings)
    {
        var result = new List<ChartDataset>();

        foreach (var chart in ChartInfo.ForCategory(category))
        {
            var dataset = new ChartDataset
            {
                Key = chart.Key,
                Title = chart.Title,
                Type = chart.Type.ToString().ToLowerInvariant(),
                DisableTypeToggle = chart.DisableTypeToggle,
                SliceOffset = chart.SliceOffset
            };

            if (!string.IsNullOrEmpty(chart.SourceSplitKpiKey))
            {
                var kpi = KpiInfo.All.FirstOrDefault(k => k.Key == chart.SourceSplitKpiKey);
                if (kpi is null || !settings.IsKpiEnabled(kpi.CategoryKey, kpi.Key)) continue;

                var colorIndex = 0;
                foreach (var part in summary.GetSourceSplit(chart.SourceSplitKpiKey))
                {
                    if (part.Count <= 0) continue;

                    string token;
                    if (part.Source == "Active Directory")
                        token = ChartColors.SourceSplit[0];
                    else if (part.Source == "Entra ID")
                        token = ChartColors.SourceSplit[1 % ChartColors.SourceSplit.Count];
                    else if (part.Source == AdLdsOverviewTotals.SourceName)
                        token = ChartColors.SourceSplit[2 % ChartColors.SourceSplit.Count];
                    else
                        token = ChartColors.SourceSplit[colorIndex % ChartColors.SourceSplit.Count];

                    dataset.Labels.Add(part.Source);
                    dataset.Values.Add(part.Count);
                    dataset.Colors.Add(ResolveColor(token));
                    dataset.ColorTokens.Add(token);
                    colorIndex++;
                }
            }
            else
            {
                foreach (var item in chart.Series)
                {
                    var kpi = KpiInfo.All.FirstOrDefault(k => k.Key == item.KpiKey);
                    if (kpi is null || !settings.IsKpiEnabled(kpi.CategoryKey, kpi.Key)) continue;

                    var kpiResult = _exclusions.GetAdjustedResult(summary, kpi.Key);
                    if (kpiResult.Error is not null || kpiResult.Count <= 0) continue;

                    dataset.Labels.Add(string.IsNullOrEmpty(item.Label) ? kpi.Label : item.Label);
                    dataset.Values.Add(kpiResult.Count);
                    var colorToken = string.IsNullOrEmpty(item.CssColor) ? kpi.CssColor : item.CssColor;
                    dataset.Colors.Add(ResolveColor(colorToken));
                    dataset.ColorTokens.Add(colorToken);
                }
            }

            if (dataset.Values.Count > 0)
                result.Add(dataset);
        }

        return result;
    }

    /// <summary>Navigation tiles with the same gating as the former legacy Razor overview.</summary>
    private static List<NavigationTile> BuildTiles(DashboardSummary summary, DashboardAccess access)
    {
        var canViewActiveRoles = access.IsActiveRolesAdmin || access.HasPermission(DashboardPermission.ViewActiveRolesDashboard);
        var canViewAd = access.HasPermission(DashboardPermission.ViewActiveDirectoryDashboard) || summary.AdVisible;
        var canViewEntra = access.HasPermission(DashboardPermission.ViewEntraIdDashboard) || summary.EntraVisible;
        var canViewLicensing = access.HasPermission(DashboardPermission.ViewLicensingDashboard) || summary.LicensingVisible;
        var canViewExchange = summary.ExchangeVisible;

        var tiles = new List<NavigationTile>();
        foreach (var dash in DashboardInfo.All)
        {
            if (dash.Key == "ActiveRoles")
            {
                if (!canViewActiveRoles) continue;
            }
            else if (dash.RequiresAdmin && !access.IsActiveRolesAdmin) continue;

            if (dash.Key == "ActiveDirectory" && !canViewAd) continue;
            if (dash.Key == "EntraId" && !canViewEntra) continue;
            if (dash.Key == "Licensing" && !canViewLicensing) continue;
            if (dash.Key == "Exchange" && !canViewExchange) continue;

            tiles.Add(new NavigationTile
            {
                Key = dash.Key,
                Title = dash.Title,
                Subtitle = dash.Subtitle,
                Url = dash.Url,
                Image = dash.Image
            });
        }

        return tiles;
    }

    private static string ResolveColor(string? token) =>
        !string.IsNullOrEmpty(token) && ChartPalette.TryGetValue(token, out var hex) ? hex : FallbackChartColor;
}
