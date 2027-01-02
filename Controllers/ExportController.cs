using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Definitions;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Services.Reporting;
using ActiveRoles.Dashboard.Sources.Licensing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ActiveRoles.Dashboard.Controllers;

[ApiController]
[Route("[controller]")]
[Authorize]
public class ExportController : ControllerBase
{
    private readonly ReportBuilder _reportBuilder;
    private readonly ReportExporterFactory _exporterFactory;
    private readonly UserSettingsService _userSettings;
    private readonly ActiveRolesService _activeRoles;
    private readonly PerUserSummaryCache _summaryCache;
    private readonly RoleService _roleService;
    private readonly Microsoft.Extensions.Options.IOptionsMonitor<ActiveRolesConfig> _arConfig;
    private readonly DefinitionKpiCalculator? _kpiCalculator;

    public ExportController(ReportBuilder reportBuilder, ReportExporterFactory exporterFactory, UserSettingsService userSettings, ActiveRolesService activeRoles, PerUserSummaryCache summaryCache, RoleService roleService, Microsoft.Extensions.Options.IOptionsMonitor<ActiveRolesConfig> arConfig, DefinitionKpiCalculator? kpiCalculator = null)
    {
        _arConfig = arConfig;
        _kpiCalculator = kpiCalculator;
        _reportBuilder = reportBuilder;
        _exporterFactory = exporterFactory;
        _userSettings = userSettings;
        _activeRoles = activeRoles;
        _summaryCache = summaryCache;
        _roleService = roleService;
    }

    [HttpPost]
    public async Task<IActionResult> Export([FromForm] ReportRequest request)
    {
        var token = HttpContext.Session.GetString("AccessToken");
        if (string.IsNullOrEmpty(token))
            return Unauthorized();

        // Reuse the already-computed dashboard summary cached in session when available
        // (no new queries). Category/KPI dashboards cache the full summary under
        // "DashboardSummary". The main (Overview) dashboard only caches overview totals
        // under "OverviewTotals", which is insufficient for exporting the governance/risk
        // and other category KPIs. In that case compute a full summary on demand, reusing
        // the cached overview totals so the overview reads are not repeated.
        var username = User.Identity?.Name ?? string.Empty;
        var userSettings = _userSettings.Load(username);
        var settings = userSettings.KpiSettings;

        DashboardSummary? summary = null;

        summary = _summaryCache.GetSummaryModel(username);
        if (summary == null)
        {
            OverviewTotalsCache? cachedTotals = null;
            var totalsJson = _summaryCache.GetOverview(username);
            if (!string.IsNullOrEmpty(totalsJson))
                cachedTotals = JsonSerializer.Deserialize<OverviewTotalsCache>(totalsJson);

            summary = await _activeRoles.GetDashboardSummaryAsync(
                token, settings, userSettings, skipOverviewTotals: false, cachedTotals: cachedTotals);

            // Cache the freshly-computed full summary (unfiltered) so subsequent exports
            // reuse it instead of re-querying. The active segment filter is applied below
            // per-request, so the cached copy must remain unfiltered.
            if (summary != null)
                _summaryCache.SetSummary(username, JsonSerializer.Serialize(summary.ToSessionCacheSafe()));
        }

        if (summary == null)
            return BadRequest("No dashboard data is available to export. Please load the dashboard first.");

        // Resolve the caller's role permissions before calculating global Licensing KPIs.
        var isActiveRolesAdmin = string.Equals(HttpContext.Session.GetString("IsActiveRolesAdmin"), "True", StringComparison.OrdinalIgnoreCase);
        var role = Enum.TryParse<DashboardRole>(HttpContext.Session.GetString("DashboardRole"), out var parsedRole)
            ? parsedRole
            : DashboardRole.User;
        var permissions = _roleService.GetPermissions(role);
        var fullVisibility = isActiveRolesAdmin || !permissions.Contains(DashboardPermission.UseDelegatedPermissionsForVisibility);
        LicensingReviewResult? licensingReview = null;
        LicensingSourceProjection? licensingSources = null;
        if (summary.LicensingVisible && LicensingKpiProjection.RequiresIdentityData(settings))
        {
            if (fullVisibility)
            {
                licensingReview = LicensingIdentityCalculator.CalculateReview(summary, _arConfig.CurrentValue.Licensing);
                licensingSources = LicensingSourceExclusions.Project(summary.ManagedObjectStatistics, _arConfig.CurrentValue.Licensing.ExcludedSources);
            }
            else
            {
                LicensingKpiProjection.MarkUnavailable(summary, settings,
                    "Global licensing KPI values require full-visibility access.");
            }
        }

        // Honour the active segment (domain/tenant) filter so the export reflects exactly
        // what the user is viewing. Licensing metrics are then restored from the unfiltered calculation.
        var segmentFilter = SegmentFilterSession.Get(HttpContext.Session);
        summary.ApplySegmentFilter(segmentFilter);
        _kpiCalculator?.Reevaluate(summary, DefinitionKpiCalculator.CreateContext(_arConfig.CurrentValue, DateTimeOffset.UtcNow, summary.ExcludeFromManagementLinkDns));
        if (licensingReview is not null && licensingSources is not null)
            LicensingKpiProjection.Apply(summary, licensingReview, licensingSources, settings);
        else if (!fullVisibility && summary.LicensingVisible && LicensingKpiProjection.RequiresIdentityData(settings))
            LicensingKpiProjection.MarkUnavailable(summary, settings,
                "Global licensing KPI values require full-visibility access.");

        // Resolve the caller's role permissions to enforce export governance server-side. The
        // Export button is hidden without ExportDashboardData, but a crafted POST must also be
        // rejected here. The allowed dashboard-key set reuses the same visibility rules as the
        // dashboards themselves (folding in the now segment-filtered summary flags), so a user can
        // only export dashboards/categories/KPIs they are permitted to view.
        if (!RolePermissionRegistry.CanExportDashboardData(permissions, isActiveRolesAdmin))
            return Forbid();

        var allowedKeys = RolePermissionRegistry.GetExportableDashboardKeys(
            permissions,
            isActiveRolesAdmin,
            summary.AdVisible,
            summary.EntraVisible,
            summary.ExchangeVisible,
            summary.LicensingVisible);

        // Reject a scope whose owning dashboard the user may not view (403).
        var requestedDashboardKey = ResolveOwningDashboardKey(request);
        if (requestedDashboardKey != null && !allowedKeys.Contains(requestedDashboardKey))
            return Forbid();

        if (!_exporterFactory.TryGet(request.Format, out var exporter))
            return BadRequest($"Export format '{request.Format}' is not supported.");

        var model = _reportBuilder.Build(request, summary, settings, username, allowedKeys);
        var bytes = exporter.Export(model);

        var fileName = BuildFileName(request, model) + exporter.FileExtension;

        // Signal download completion to the client. The browser gives no JS event when a
        // file download finishes, so we echo the client's token back in a short-lived,
        // non-HttpOnly cookie on the file response. The client polls for this cookie and
        // hides the "Exporting..." overlay as soon as it appears.
        var downloadToken = Request.Form["DownloadToken"].ToString();
        if (!string.IsNullOrEmpty(downloadToken))
        {
            Response.Cookies.Append("exportDownload", downloadToken, new CookieOptions
            {
                HttpOnly = false,
                Secure = Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                Expires = DateTimeOffset.UtcNow.AddMinutes(1)
            });
        }

        return File(bytes, exporter.ContentType, fileName);
    }

    /// <summary>
    /// Resolves the dashboard key that owns the requested export scope, so the caller's view
    /// permissions can be enforced. Returns "Main" for the aggregate dashboard scope (always
    /// allowed when the user can export at all), or null when the scope cannot be resolved (which
    /// yields an empty report from the builder rather than a leak).
    /// </summary>
    private static string? ResolveOwningDashboardKey(ReportRequest request)
    {
        switch (request.Scope)
        {
            case ReportScope.SubDashboard:
                return request.SubDashboardKey;
            case ReportScope.Category:
                return CategoryInfo.All.FirstOrDefault(c => c.Key == request.CategoryKey)?.DashboardKey;
            case ReportScope.Kpi:
                var kpi = KpiInfo.All.FirstOrDefault(k => k.Key == request.KpiKey);
                if (kpi == null) return null;
                return CategoryInfo.All
                    .FirstOrDefault(c => KpiInfo.ForCategory(c).Any(k => k.Key == kpi.Key))?
                    .DashboardKey;
            default:
                return request.DashboardKey;
        }
    }

    private static string BuildFileName(ReportRequest request, ReportModel model)
    {
        var scopePart = request.Scope switch
        {
            ReportScope.Kpi => model.Title,
            ReportScope.Category => $"{model.Title}-{model.Subtitle}",
            _ => model.Title
        };

        var safe = string.Join("_", (scopePart ?? "Export").Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        return $"{safe}_{DateTime.Now:yyyyMMdd_HHmm}";
    }
}
