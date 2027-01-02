using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.Licensing;

namespace ActiveRoles.Dashboard.Tests.Definitions;

public class LicensingKpiProjectionTests
{
    [Fact]
    public void Metrics_preserve_correlated_counts_and_separate_test_statistics()
    {
        var summary = LicensingIdentityCalculatorTests.Pair();
        var config = new LicensingConfig();
        config.ExcludedSources[$"Azure.{LicensingIdentityCalculatorTests.TenantId}"] = "Test tenant";
        var count = LicensingIdentityCalculator.Calculate(summary, config);
        var sources = LicensingSourceExclusions.Project(summary.ManagedObjectStatistics, config.ExcludedSources);

        var metrics = LicensingKpiProjection.Create(count, sources);
        Assert.Equal(metrics.Count, metrics.Select(m => m.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(1, metrics.Single(m => m.Key == "LicensingAdOnly").Value);
        Assert.Equal(0, metrics.Single(m => m.Key == "LicensingHybrid").Value);
        Assert.Equal(8, metrics.Single(m => m.Key == "LicensingEstimate").Value);
        Assert.Equal(1, metrics.Single(m => m.Key == "LicensingDiagEntraUsers").Value);
        Assert.DoesNotContain(metrics, metric => metric.Key == "LicensingDiagSyncMissing");
        Assert.Equal(1, metrics.Single(m => m.Key == "LicensingDiagMatchedAnchor").Value);
        Assert.Equal(1, metrics.Single(m => m.Key == "LicensingTestHybrid").Value);
        Assert.Equal(0, metrics.Single(m => m.Key == "LicensingProdHybrid").Value);

        var review = LicensingIdentityCalculator.CalculateReview(summary, config);
        LicensingKpiProjection.Apply(summary, review, sources, new KpiSettings());
        foreach (var metric in metrics.Where(metric => metric.Category == "LicensingDiagnostics"))
        {
            var detail = summary.DefinitionDetailTables[metric.Key].Value;
            Assert.Equal(metric.Value, detail.Rows.Count);
            Assert.Equal(["Source", "Distinguished Name"], detail.Columns);
        }

        var matchedDetail = summary.DefinitionDetailTables["LicensingDiagMatchedAnchor"].Value;
        var matchedRow = Assert.Single(matchedDetail.Rows);
        Assert.Equal("test.onmicrosoft.com", matchedRow[0]);
        Assert.Equal("CN=44444444-4444-4444-4444-444444444444,CN=Azure Users,CN=test.onmicrosoft.com,CN=Azure,CN=Configuration", matchedRow[1]);
    }

    [Fact]
    public void Unavailable_calculations_do_not_become_zeroes()
    {
        var summary = LicensingIdentityCalculatorTests.Pair();
        summary.ADUserAccounts.Error = "Collection failed";
        var config = new LicensingConfig();
        config.ExcludedSources["Domain.99999999-9999-9999-9999-999999999999"] = "Missing source";
        var metrics = LicensingKpiProjection.Create(
            LicensingIdentityCalculator.Calculate(summary, config),
            LicensingSourceExclusions.Project(summary.ManagedObjectStatistics, config.ExcludedSources));

        Assert.All(metrics, metric => Assert.Null(metric.Value));
    }
}
