using System.Text.Json;
using ActiveRolesDashboard.Models;
using ActiveRolesDashboard.Models.Definitions;

namespace ActiveRolesDashboard.Tests.Definitions;

public class ManagedObjectStatisticsParsingTests
{
    [Fact]
    public void Statistics_preserve_source_identity_status_and_existing_counts()
    {
        const string xml = """
            <Statistics xmlns="urn:test">
              <Domain><DisplayName>Domain</DisplayName><Guid>11111111-1111-1111-1111-111111111111</Guid><DN>DC=example</DN><IsFailure>false</IsFailure><Count>10</Count></Domain>
              <Partition><DisplayName>Partition</DisplayName><Guid>22222222-2222-2222-2222-222222222222</Guid><DN>DC=partition</DN><IsFailure>true</IsFailure><Count>20</Count></Partition>
              <AzureCount><DisplayName>Tenant</DisplayName><Guid>33333333-3333-3333-3333-333333333333</Guid><DN>CN=tenant</DN><IsFailure>false</IsFailure><CloudOnlyCount>3</CloudOnlyCount><HybridCount>4</HybridCount><GuestCount>5</GuestCount></AzureCount>
            </Statistics>
            """;
        var summary = SummaryWithXml(xml);

        var items = Assert.Single(summary.ManagedObjectStatistics.DataPoints).Items;
        Assert.All(items, item => Assert.True(item.CountsValid));
        Assert.Collection(items,
            domain => AssertSource(domain, "Domain", "11111111-1111-1111-1111-111111111111", "DC=example", "false", 10),
            partition => AssertSource(partition, "Partition", "22222222-2222-2222-2222-222222222222", "DC=partition", "true", 20),
            tenant =>
            {
                AssertSource(tenant, "Azure", "33333333-3333-3333-3333-333333333333", "CN=tenant", "false", 12);
                Assert.Equal(3, tenant.CloudOnlyCount);
                Assert.Equal(4, tenant.HybridCount);
                Assert.Equal(5, tenant.GuestCount);
            });
    }

    [Fact]
    public void Missing_or_invalid_metadata_remains_distinguishable()
    {
        const string xml = """
            <Statistics>
              <Domain><DisplayName>Missing</DisplayName><Count>1</Count></Domain>
              <Domain><DisplayName>Invalid</DisplayName><Guid>invalid</Guid><IsFailure>unknown</IsFailure><Count>2</Count></Domain>
            </Statistics>
            """;
        var items = Assert.Single(SummaryWithXml(xml).ManagedObjectStatistics.DataPoints).Items;

        AssertSource(items[0], "Domain", "", "", "", 1);
        AssertSource(items[1], "Domain", "invalid", "", "unknown", 2);
    }

    [Fact]
    public void Invalid_missing_and_negative_counts_are_not_verified()
    {
        const string xml = """
            <Statistics>
              <Domain><Count>-1</Count></Domain>
              <Partition><Count>bad</Count></Partition>
              <AzureCount><CloudOnlyCount>1</CloudOnlyCount><HybridCount>2</HybridCount></AzureCount>
            </Statistics>
            """;
        var items = Assert.Single(SummaryWithXml(xml).ManagedObjectStatistics.DataPoints).Items;
        Assert.All(items, item => Assert.False(item.CountsValid));
    }

    [Fact]
    public void Malformed_run_does_not_allow_a_stale_statistics_projection()
    {
        var valid = JsonSerializer.SerializeToElement(new { edsaStatisticsCountXML = "<Statistics><Domain><DisplayName>Domain</DisplayName><Guid>11111111-1111-1111-1111-111111111111</Guid><IsFailure>false</IsFailure><Count>2</Count></Domain></Statistics>" });
        var invalid = JsonSerializer.SerializeToElement(new { edsaStatisticsCountXML = "<Statistics>" });
        var summary = new DashboardSummary { CollectedDatasets = new() { ["ManagedObjects"] = new DatasetResult([valid, invalid], null) } };

        var statistics = summary.ManagedObjectStatistics;
        Assert.Equal(1, statistics.InvalidRunCount);
        var result = ActiveRolesDashboard.Services.LicensingSourceExclusions.Project(statistics, new Dictionary<string, string>());
        Assert.Empty(result.Sources);
        Assert.Contains(result.Issues, issue => issue.Contains("could not be parsed"));
        Assert.Null(result.Totals(false));
    }

    private static DashboardSummary SummaryWithXml(string xml)
    {
        var item = JsonSerializer.SerializeToElement(new { edsaStatisticsCountXML = xml });
        return new DashboardSummary
        {
            CollectedDatasets = new() { ["ManagedObjects"] = new DatasetResult([item], null) }
        };
    }

    private static void AssertSource(ManagedObjectItem item, string category, string guid, string dn, string failure, int count)
    {
        Assert.Equal(category, item.Category);
        Assert.Equal(guid, item.SourceGuid);
        Assert.Equal(dn, item.DistinguishedName);
        Assert.Equal(failure, item.CollectionFailure);
        Assert.Equal(count, item.Count);
    }
}
