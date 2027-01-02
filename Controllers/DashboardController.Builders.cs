using ActiveRoles.Dashboard.Collection;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Services;

namespace ActiveRoles.Dashboard.Controllers;

public partial class DashboardController
{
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
                Color = DashboardChartPalette.Resolve(kpi.CssColor),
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
                    dataset.Colors.Add(DashboardChartPalette.Resolve(token));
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
                    dataset.Colors.Add(DashboardChartPalette.Resolve(colorToken));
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
}
