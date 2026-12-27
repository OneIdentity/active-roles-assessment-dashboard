using ActiveRolesDashboard.Models;
using ActiveRolesDashboard.Models.Reporting;

namespace ActiveRolesDashboard.Services;

/// <summary>Maps the existing global licensing calculation to named KPI values without changing its scope.</summary>
public static class LicensingKpiProjection
{
    public sealed record Metric(string Key, string Category, string Label, long? Value);

    public static IReadOnlyList<Metric> Create(LicensingIdentityResult result, LicensingSourceProjection sources)
    {
        var c = result.Classification;
        var d = result.Diagnostics;
        var production = sources.Totals(false);
        var test = sources.Totals(true);
        return
        [
            new("LicensingAdOnly", "LicensingClassifications", "AD only", c?.AdOnly),
            new("LicensingHybrid", "LicensingClassifications", "Hybrid", c?.TrueHybrid),
            new("LicensingCloudOnly", "LicensingClassifications", "Cloud only", c?.CloudOnly),
            new("LicensingHybridOther", "LicensingClassifications", "Hybrid (other)", c?.HybridOther),
            new("LicensingAmbiguous", "LicensingClassifications", "Ambiguous", c?.Ambiguous),
            new("LicensingPartition", "LicensingClassifications", "AD LDS partition objects", c?.Partition),
            new("LicensingMinimum", "LicensingEstimate", "Confirmed minimum", result.ConfirmedMinimum),
            new("LicensingEstimate", "LicensingEstimate", "Conservative estimate", result.ConservativeEstimate),
            new("LicensingUncertain", "LicensingEstimate", "Additional users with uncertain eligibility or overlap", result.AmbiguousUsers),
            new("LicensingDiagAdUsers", "LicensingDiagnostics", "Collected AD users", d?.AdUsers),
            new("LicensingDiagEntraUsers", "LicensingDiagnostics", "Collected Entra users", d?.EntraUsers),
            new("LicensingDiagAdSource", "LicensingDiagnostics", "AD users without a unique source match", d?.AdUsersWithoutSource),
            new("LicensingDiagEntraSource", "LicensingDiagnostics", "Entra users without a unique source match", d?.EntraUsersWithoutSource),
            new("LicensingDiagMissingDn", "LicensingDiagnostics", "AD and Entra sources without a statistics DN", d?.SourcesWithoutDistinguishedName),
            new("LicensingDiagUnmapped", "LicensingDiagnostics", "Nonzero sources without mapped users", d?.NonzeroSourcesWithoutMappedUsers),
            new("LicensingDiagInvalidId", "LicensingDiagnostics", "Entra users with missing or invalid object IDs", d?.EntraInvalidObjectIds),
            new("LicensingDiagEnabled", "LicensingDiagnostics", "Entra users with unknown enabled state", d?.EntraEnabledUnknown),
            new("LicensingDiagSyncInvalid", "LicensingDiagnostics", "Entra users with invalid sync state", d?.EntraSyncInvalid),
            new("LicensingDiagSyncAnchorMissing", "LicensingDiagnostics", "Entra users missing both sync state and immutable ID", d?.EntraSyncMissingWithoutAnchor),
            new("LicensingDiagSyncedNoAnchor", "LicensingDiagnostics", "Synced Entra users without an immutable ID", d?.EntraSyncedWithoutAnchor),
            new("LicensingDiagMatchedAnchor", "LicensingDiagnostics", "Entra users with a collected AD anchor match", d?.Tenants.Sum(tenant => tenant.MatchedAnchor)),
            new("LicensingDiagInvalidAnchor", "LicensingDiagnostics", "Entra users with invalid immutable IDs", d?.EntraInvalidAnchor),
            new("LicensingDiagUnmatched", "LicensingDiagnostics", "Entra users with valid object IDs and no collected AD anchor match", d?.EntraUnmatchedAnchor),
            new("LicensingProdDomain", "LicensingSourceStatistics", "Production AD domain objects", production?.Domain),
            new("LicensingTestDomain", "LicensingSourceStatistics", "Test AD domain objects", test?.Domain),
            new("LicensingProdPartition", "LicensingSourceStatistics", "Production AD LDS partition objects", production?.Partition),
            new("LicensingTestPartition", "LicensingSourceStatistics", "Test AD LDS partition objects", test?.Partition),
            new("LicensingProdCloud", "LicensingSourceStatistics", "Production Entra cloud-only", production?.CloudOnly),
            new("LicensingTestCloud", "LicensingSourceStatistics", "Test Entra cloud-only", test?.CloudOnly),
            new("LicensingProdHybrid", "LicensingSourceStatistics", "Production Entra hybrid", production?.Hybrid),
            new("LicensingTestHybrid", "LicensingSourceStatistics", "Test Entra hybrid", test?.Hybrid),
            new("LicensingProdGuest", "LicensingSourceStatistics", "Production Entra guest", production?.Guest),
            new("LicensingTestGuest", "LicensingSourceStatistics", "Test Entra guest", test?.Guest)
        ];
    }

    public static bool IsKpi(string key) => key.StartsWith("Licensing", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(key, "ManagedObjects", StringComparison.OrdinalIgnoreCase);

    public static bool RequiresIdentityData(KpiSettings settings) =>
        new[] { "LicensingClassifications", "LicensingEstimate", "LicensingDiagnostics", "LicensingSourceStatistics" }
            .Any(category => settings.IsCategoryEnabled(category));

    public static void MarkUnavailable(DashboardSummary summary, KpiSettings settings, string error)
    {
        foreach (var kpi in Models.KpiInfo.All.Where(k => IsKpi(k.Key) && settings.IsKpiEnabled(k.CategoryKey, k.Key)))
        {
            summary.KpiResults[kpi.Key] = Models.Definitions.KpiResult.Failed(error);
            summary.DefinitionDetailTables[kpi.Key] = new Lazy<ReportTable>(new ReportTable { Error = error });
        }
    }

    public static void Apply(DashboardSummary summary, LicensingReviewResult review,
        LicensingSourceProjection sources, KpiSettings settings)
    {
        var metrics = Create(review.Count, sources)
            .Where(metric => settings.IsKpiEnabled(metric.Category, metric.Key));
        foreach (var metric in metrics)
        {
            summary.KpiResults[metric.Key] = metric.Value is { } value
                ? new Models.Definitions.KpiResult(value, null)
                : Models.Definitions.KpiResult.Failed("Licensing result is unavailable; review the licensing issues.");
        }

        var userRows = review.Users?.Select(user => (IReadOnlyList<string>)[
            user.Name, user.UserPrincipalName, user.Tenant, string.Join("; ", user.Reasons), user.DistinguishedName]).ToList();
        SetTable("LicensingUncertain", ["Name", "User Principal Name", "Tenant", "Review reason", "Distinguished Name"], userRows,
            review.Users is null ? "Licensing uncertainty details are unavailable." : null);

        foreach (var metric in Create(review.Count, sources).Where(m => m.Category == "LicensingSourceStatistics"))
        {
            var isTest = metric.Key.StartsWith("LicensingTest", StringComparison.OrdinalIgnoreCase);
            var sourceKind = metric.Key.EndsWith("Domain", StringComparison.OrdinalIgnoreCase) ? "Domain"
                : metric.Key.EndsWith("Partition", StringComparison.OrdinalIgnoreCase) ? "Partition" : "Azure";
            var sourceRows = sources.Issues.Count == 0
                ? sources.Sources.Where(source => source.Excluded == isTest
                    && string.Equals(source.Category, sourceKind, StringComparison.OrdinalIgnoreCase))
                    .Select(source => (IReadOnlyList<string>)[source.DisplayName, source.Category,
                        source.Total.ToString(), source.CloudOnly.ToString(), source.Hybrid.ToString(), source.Guest.ToString()]).ToList()
                : null;
            SetTable(metric.Key, ["Source", "Category", "AD or AD LDS objects", "Cloud-only", "Hybrid", "Guest"], sourceRows,
                sources.Issues.Count > 0 ? string.Join(" ", sources.Issues) : null);
        }

        foreach (var metric in Create(review.Count, sources).Where(m =>
                     (m.Category is "LicensingClassifications" or "LicensingEstimate" or "LicensingDiagnostics")
                     && m.Key != "LicensingUncertain"))
        {
            var value = metric.Value?.ToString() ?? "Unavailable";
            if (TenantDiagnosticValues(metric.Key) is { } tenantValues && review.Count.Diagnostics is { } tenantDiagnostics)
            {
                var rows = tenantDiagnostics.Tenants.Select(tenant => (IReadOnlyList<string>)[
                    tenant.Name ?? "Unmapped tenant", tenantValues(tenant).ToString()]).ToList();
                SetTable(metric.Key, ["Tenant", metric.Label], rows, null);
            }
            else
            {
                SetTable(metric.Key, ["Statistic", "Value", "Notes"], [[metric.Label, value,
                    metric.Category == "LicensingDiagnostics" ? "Aggregate diagnostic; may overlap and is not a licence count." : "See licensing assumptions and caveats on the dashboard."]],
                    metric.Value is null ? "Licensing result is unavailable." : null);
            }
        }

        void SetTable(string key, IReadOnlyList<string> columns, List<IReadOnlyList<string>>? rows, string? error)
        {
            if (!settings.IsKpiEnabled(CategoryFor(key), key)) return;
            var table = new ReportTable { Columns = columns.ToList(), Rows = rows ?? [], Error = error };
            summary.DefinitionDetailTables[key] = new Lazy<ReportTable>(table);
        }

        static Func<LicensingTenantDiagnostics, long>? TenantDiagnosticValues(string key) => key switch
        {
            "LicensingDiagEntraUsers" => tenant => tenant.Users,
            "LicensingDiagSyncAnchorMissing" => tenant => tenant.MissingSyncAndAnchor,
            "LicensingDiagSyncedNoAnchor" => tenant => tenant.SyncedWithoutAnchor,
            "LicensingDiagMatchedAnchor" => tenant => tenant.MatchedAnchor,
            "LicensingDiagUnmatched" => tenant => tenant.UnmatchedAnchor,
            _ => null
        };

        static string CategoryFor(string key) => key switch
        {
            "LicensingUncertain" => "LicensingEstimate",
            _ when key.StartsWith("LicensingProd", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("LicensingTest", StringComparison.OrdinalIgnoreCase) => "LicensingSourceStatistics",
            _ => CreateCategory(key)
        };

        static string CreateCategory(string key) => key.StartsWith("LicensingDiag", StringComparison.OrdinalIgnoreCase)
            ? "LicensingDiagnostics"
            : key is "LicensingMinimum" or "LicensingEstimate" or "LicensingUncertain" ? "LicensingEstimate"
            : "LicensingClassifications";
    }
}
