using ActiveRolesDashboard.Models;
using ActiveRolesDashboard.Services;

namespace ActiveRolesDashboard.Tests.Definitions;

public class LicensingSourceExclusionsTests
{
    private const string Id = "11111111-1111-1111-1111-111111111111";
    private const string OtherId = "22222222-2222-2222-2222-222222222222";

    [Theory]
    [InlineData("domain", "{11111111-1111-1111-1111-111111111111}", "Domain.11111111-1111-1111-1111-111111111111")]
    [InlineData("AZURE", "11111111111111111111111111111111", "Azure.11111111-1111-1111-1111-111111111111")]
    [InlineData("partition", Id, "Partition.11111111-1111-1111-1111-111111111111")]
    public void Normalizes_category_and_guid(string category, string id, string expected)
    {
        Assert.True(LicensingSourceExclusions.TryKey(category, id, out var key));
        Assert.Equal(expected, key);
    }

    [Theory]
    [InlineData("Domain", "invalid")]
    [InlineData("Domain", "00000000-0000-0000-0000-000000000000")]
    [InlineData("Saas", Id)]
    public void Rejects_unknown_or_invalid_sources(string category, string id)
    {
        Assert.False(LicensingSourceExclusions.TryKey(category, id, out _));
    }

    [Fact]
    public void Inventory_uses_latest_run_and_preserves_missing_exclusions()
    {
        var stats = new ManagedObjectSummary
        {
            DataPoints =
            [
                new() { RunTime = new DateTime(2020, 1, 1), Items = [Source("Domain", OtherId, "Old")] },
                new() { RunTime = new DateTime(2021, 1, 1), Items = [Source("Domain", Id, "Renamed"), Source("Azure", Id, "Tenant")] }
            ]
        };
        var excluded = new Dictionary<string, string> { [$"domain.{Id}"] = "Original", [$"Partition.{OtherId}"] = "Missing" };
        var inventory = LicensingSourceExclusions.Inventory(stats, excluded);

        Assert.Empty(inventory.Issues);
        Assert.Equal(2, inventory.Sources.Count);
        Assert.True(Assert.Single(inventory.Sources, s => s.Category == "Domain").Excluded);
        Assert.False(Assert.Single(inventory.Sources, s => s.Category == "Azure").Excluded);
        Assert.Equal("Missing", Assert.Single(inventory.MissingExclusions).Value);
    }

    [Fact]
    public void Inventory_reports_failed_missing_and_duplicate_source_identifiers()
    {
        var stats = new ManagedObjectSummary { DataPoints = [new() { Items =
        [
            Source("Domain", Id, "A"), Source("Domain", Id, "Duplicate"),
            new() { Category = "Azure", DisplayName = "Bad", SourceGuid = "bad" },
            new() { Category = "Partition", DisplayName = "Failed", SourceGuid = OtherId, CollectionFailure = "true" }
        ] }] };
        var inventory = LicensingSourceExclusions.Inventory(stats, new Dictionary<string, string> { ["invalid"] = "bad" });

        Assert.Equal(4, inventory.Issues.Count);
        Assert.Equal(2, inventory.Sources.Count);
    }

    [Fact]
    public void Inventory_reports_missing_or_failed_statistics_without_losing_selections()
    {
        var excluded = new Dictionary<string, string> { [$"Domain.{Id}"] = "Saved" };
        foreach (var stats in new[] { new ManagedObjectSummary(), new ManagedObjectSummary { Error = "Unavailable" } })
        {
            var inventory = LicensingSourceExclusions.Inventory(stats, excluded);
            Assert.Empty(inventory.Sources);
            Assert.Single(inventory.Issues);
            Assert.Single(inventory.MissingExclusions);
        }
    }

    private static ManagedObjectItem Source(string category, string guid, string name) => new()
    {
        Category = category, SourceGuid = guid, DisplayName = name, CollectionFailure = "false"
    };
}
