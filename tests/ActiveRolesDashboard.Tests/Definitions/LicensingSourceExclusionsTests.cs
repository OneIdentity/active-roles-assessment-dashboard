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
            new() { Category = "Partition", DisplayName = "Failed", SourceGuid = OtherId, CollectionFailure = "true", CountsValid = true }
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

    [Fact]
    public void Selection_resolves_authoritative_names_and_can_retain_or_remove_missing_sources()
    {
        var stats = new ManagedObjectSummary { DataPoints = [new() { Items = [Source("Domain", Id, "Current name")] }] };
        var inventory = LicensingSourceExclusions.Inventory(stats, new Dictionary<string, string> { [$"Partition.{OtherId}"] = "Missing" });

        var retained = LicensingSourceExclusions.Select(inventory, [$"domain.{Id}", $"Partition.{OtherId}"]);
        Assert.Empty(retained.Issues);
        Assert.Equal("Current name", retained.ExcludedSources[$"Domain.{Id}"]);
        Assert.Equal("Missing", retained.ExcludedSources[$"Partition.{OtherId}"]);
        var removed = LicensingSourceExclusions.Select(inventory, [$"Domain.{Id}"]);
        Assert.Single(removed.ExcludedSources);
    }

    [Fact]
    public void Selection_rejects_stale_unknown_or_duplicate_keys_without_returning_partial_changes()
    {
        var stats = new ManagedObjectSummary { DataPoints = [new() { Items = [Source("Domain", Id, "Domain")] }] };
        var inventory = LicensingSourceExclusions.Inventory(stats, new Dictionary<string, string>());
        var result = LicensingSourceExclusions.Select(inventory, [$"Domain.{Id}", $"domain.{Id}", $"Azure.{OtherId}"]);

        Assert.Empty(result.ExcludedSources);
        Assert.Equal(2, result.Issues.Count);
    }

    [Fact]
    public void Projection_preserves_source_categories_and_hybrid_counts_without_cross_source_deduplication()
    {
        var domain = Source("Domain", Id, "Test domain");
        domain.Count = 10;
        var tenant = Source("Azure", OtherId, "Production tenant");
        tenant.Count = 8;
        tenant.CloudOnlyCount = 3;
        tenant.HybridCount = 4;
        tenant.GuestCount = 1;
        var stats = new ManagedObjectSummary { DataPoints = [new() { Items = [domain, tenant] }] };

        var result = LicensingSourceExclusions.Project(stats, new Dictionary<string, string> { [$"Domain.{Id}"] = "Test domain" });

        Assert.Empty(result.Issues);
        Assert.Collection(result.Sources,
            source => { Assert.True(source.Excluded); Assert.Equal(10, source.Total); },
            source => { Assert.False(source.Excluded); Assert.Equal(3, source.CloudOnly); Assert.Equal(4, source.Hybrid); Assert.Equal(1, source.Guest); });
    }

    [Fact]
    public void Projection_refuses_to_supply_totals_when_counts_are_unverified_or_exclusions_missing()
    {
        var invalid = Source("Domain", Id, "Domain");
        invalid.CountsValid = false;
        var stats = new ManagedObjectSummary { DataPoints = [new() { Items = [invalid] }] };
        var result = LicensingSourceExclusions.Project(stats, new Dictionary<string, string> { [$"Partition.{OtherId}"] = "Missing" });

        Assert.Empty(result.Sources);
        Assert.Equal(2, result.Issues.Count);
    }

    private static ManagedObjectItem Source(string category, string guid, string name) => new()
    {
        Category = category, SourceGuid = guid, DisplayName = name, CollectionFailure = "false", CountsValid = true
    };
}
