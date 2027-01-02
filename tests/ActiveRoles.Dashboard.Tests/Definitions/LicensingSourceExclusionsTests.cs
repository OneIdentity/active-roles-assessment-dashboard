using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.Licensing;

namespace ActiveRoles.Dashboard.Tests.Definitions;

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Equal_latest_timestamps_block_projection_and_selection_regardless_of_order(bool reverse)
    {
        var timestamp = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
        var first = new ManagedObjectDataPoint { RunTime = timestamp, Items = [Source("Domain", Id, "First")] };
        var second = new ManagedObjectDataPoint { RunTime = timestamp, Items = [Source("Domain", OtherId, "Second")] };
        var statistics = new ManagedObjectSummary { DataPoints = reverse ? [second, first] : [first, second] };
        var excluded = new Dictionary<string, string> { [$"Domain.{Id}"] = "Saved" };

        var inventory = LicensingSourceExclusions.Inventory(statistics, excluded);
        Assert.Empty(inventory.Sources);
        Assert.Contains(inventory.Issues, issue => issue.Contains("latest timestamp"));
        Assert.Equal("Saved", inventory.MissingExclusions[$"Domain.{Id}"]);
        var selection = LicensingSourceExclusions.Select(inventory, []);
        Assert.NotEmpty(selection.Issues);
        Assert.Empty(selection.ExcludedSources);
        var projection = LicensingSourceExclusions.Project(statistics, excluded);
        Assert.Null(projection.Totals(false));
        Assert.Empty(projection.Sources);
    }

    [Fact]
    public void Equal_older_timestamps_do_not_block_a_unique_latest_run()
    {
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var stats = new ManagedObjectSummary { DataPoints =
        [
            new() { RunTime = old, Items = [Source("Domain", OtherId, "Old")] },
            new() { RunTime = old.AddDays(1), Items = [Source("Domain", Id, "Current")] },
            new() { RunTime = old, Items = [Source("Domain", OtherId, "Other old")] }
        ] };

        var projection = LicensingSourceExclusions.Project(stats, new Dictionary<string, string>());
        Assert.Empty(projection.Issues);
        Assert.Equal("Current", Assert.Single(projection.Sources).DisplayName);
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
        Assert.Null(result.Totals(false));
        Assert.Null(result.Totals(true));
    }

    [Fact]
    public void Totals_separate_excluded_sources_without_subtracting_hybrids_from_production()
    {
        var testDomain = Source("Domain", Id, "Test domain");
        testDomain.Count = 8;
        var productionDomain = Source("Domain", OtherId, "Production domain");
        productionDomain.Count = 20;
        var tenant = Source("Azure", Id, "Production tenant");
        tenant.CloudOnlyCount = 3;
        tenant.HybridCount = 6;
        tenant.GuestCount = 2;
        tenant.Count = 11;
        var stats = new ManagedObjectSummary { DataPoints = [new() { Items = [testDomain, productionDomain, tenant] }] };

        var result = LicensingSourceExclusions.Project(stats, new Dictionary<string, string> { [$"Domain.{Id}"] = "Test domain" });

        Assert.Equal(new LicensingStatisticsTotals(20, 0, 3, 6, 2), result.Totals(false));
        Assert.Equal(new LicensingStatisticsTotals(8, 0, 0, 0, 0), result.Totals(true));
    }

    [Fact]
    public void Totals_use_64_bit_sums_and_separate_each_type()
    {
        var first = Source("Domain", Id, "First");
        first.Count = int.MaxValue;
        var second = Source("DOMAIN", OtherId, "Second");
        second.Count = int.MaxValue;
        var partition = Source("Partition", Id, "LDS");
        partition.Count = 7;
        var tenant = Source("Azure", OtherId, "Test tenant");
        tenant.CloudOnlyCount = 5;
        tenant.HybridCount = 4;
        tenant.GuestCount = 2;
        tenant.Count = 11;
        var stats = new ManagedObjectSummary { DataPoints = [new() { Items = [first, second, partition, tenant] }] };

        var result = LicensingSourceExclusions.Project(stats, new Dictionary<string, string> { [$"Azure.{OtherId}"] = "Test tenant", [$"Partition.{Id}"] = "LDS" });

        Assert.Equal(new LicensingStatisticsTotals(2L * int.MaxValue, 0, 0, 0, 0), result.Totals(false));
        Assert.Equal(new LicensingStatisticsTotals(0, 7, 5, 4, 2), result.Totals(true));
    }

    private static ManagedObjectItem Source(string category, string guid, string name) => new()
    {
        Category = category, SourceGuid = guid, DisplayName = name, CollectionFailure = "false", CountsValid = true
    };
}
