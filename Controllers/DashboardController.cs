using ActiveRoles.Dashboard.Assessments;
using ActiveRoles.Dashboard.Collection;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Services.Certificates;
using System.Globalization;
using ActiveRoles.Dashboard.Sources.Licensing;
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
public partial class DashboardController : ControllerBase
{
    private readonly DashboardDataService _data;
    private readonly UserSettingsService _userSettingsService;
    private readonly DashboardCacheHolder _cache;
    private readonly IOptionsMonitor<ActiveRolesConfig> _arConfig;
    private readonly IOptionsMonitor<CertificateMonitoringConfig> _certificatesConfig;
    private readonly KpiThresholdService _thresholds;
    private readonly KpiExclusionService _exclusions;
    private readonly CertificateResultStore _certificateResults;

    public DashboardController(DashboardDataService data, UserSettingsService userSettingsService, DashboardCacheHolder cache, IOptionsMonitor<ActiveRolesConfig> arConfig, KpiThresholdService thresholds, KpiExclusionService exclusions, CertificateResultStore certificateResults, IOptionsMonitor<CertificateMonitoringConfig> certificatesConfig)
    {
        _data = data;
        _userSettingsService = userSettingsService;
        _cache = cache;
        _arConfig = arConfig;
        _certificatesConfig = certificatesConfig;
        _thresholds = thresholds;
        _exclusions = exclusions;
        _certificateResults = certificateResults;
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
            Color = DashboardChartPalette.Resolve(kpi.CssColor),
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
}
