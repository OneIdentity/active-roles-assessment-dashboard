using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Definitions;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.AdLds;

namespace ActiveRoles.Dashboard.Tests.Definitions;

public class AdLdsPartitionSelectionTests
{
    private const string First = "DC=first,DC=example";
    private const string Second = "DC=second,DC=example";
    private const string Config = "CN=Configuration,CN=instance";
    private const string OtherConfig = "CN=Configuration,CN=other";

    private static AdLdsPartitionInventory Partition(string dn, string config, string name, string? error = null)
    {
        var user = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["name"] = name,
            ["distinguishedName"] = $"CN={name},{dn}",
            ["msDS-User-Account-Control-Computed"] = 0
        });
        var group = JsonSerializer.SerializeToElement(new { name = $"{name} group", distinguishedName = $"CN={name} group,{dn}" });
        return new AdLdsPartitionInventory(new AdLdsPartitionReference(dn, config, []),
            error is null ? new DatasetResult([user], null) : DatasetResult.Failed(error), new DatasetResult([group], null));
    }

    [Fact]
    public void Selection_applies_to_all_values_and_detail_rows_without_mutating_the_inventory()
    {
        var inventory = new AdLdsInventory([Partition(First, Config, "First"), Partition(Second, Config, "Second")], null);
        var metrics = AdLdsKpiProjection.Create(inventory, [new(Config.ToUpperInvariant(), Second.ToUpperInvariant())]);

        Assert.Equal(1, metrics["AdLdsPartitions"].Result.Value);
        Assert.Equal(1, metrics["AdLdsTotalUsers"].Result.Value);
        Assert.Equal(1, metrics["AdLdsEnabledUsers"].Result.Value);
        Assert.Equal(1, metrics["AdLdsTotalGroups"].Result.Value);
        Assert.Equal(new[] { Second, Config }, Assert.Single(metrics["AdLdsPartitions"].Table.Rows));
        Assert.Equal(new[] { Second, Config, "Second", $"CN=Second,{Second}" }, Assert.Single(metrics["AdLdsTotalUsers"].Table.Rows));
        Assert.Equal(new[] { Second, Config, "Second group", $"CN=Second group,{Second}" }, Assert.Single(metrics["AdLdsTotalGroups"].Table.Rows));
        Assert.Equal(2, inventory.Partitions.Count);
        Assert.Equal(2, AdLdsKpiProjection.Create(inventory)["AdLdsTotalUsers"].Result.Value);
    }

    [Fact]
    public void Empty_selection_is_distinct_from_all_partitions()
    {
        var inventory = new AdLdsInventory([Partition(First, Config, "First")], null);
        var metrics = AdLdsKpiProjection.Create(inventory, []);
        Assert.All(metrics.Values, metric =>
        {
            Assert.Null(metric.Result.Error);
            Assert.Equal(0, metric.Result.Value);
            Assert.Empty(metric.Table.Rows);
        });
        Assert.Equal(1, AdLdsKpiProjection.Create(inventory)["AdLdsPartitions"].Result.Value);
    }

    [Fact]
    public void Selection_includes_configuration_identity_and_deduplicates_requests()
    {
        var inventory = new AdLdsInventory([Partition(First, Config, "First"), Partition(First, OtherConfig, "Other")], null);
        var key = new AdLdsPartitionKey(OtherConfig, First);
        var metrics = AdLdsKpiProjection.Create(inventory, [key, key]);
        Assert.Equal(1, metrics["AdLdsTotalUsers"].Result.Value);
        Assert.Equal(new[] { First, OtherConfig, "Other", $"CN=Other,{First}" }, Assert.Single(metrics["AdLdsTotalUsers"].Table.Rows));
        Assert.Equal(OtherConfig, Assert.Single(metrics["AdLdsPartitions"].Table.Rows)[1]);
    }

    [Fact]
    public void Unselected_dataset_failure_does_not_invalidate_selected_partitions()
    {
        var inventory = new AdLdsInventory([Partition(First, Config, "First"), Partition(Second, Config, "Second", "failed")], null);
        var selected = AdLdsKpiProjection.Create(inventory, [new(Config, First)]);
        Assert.Null(selected["AdLdsTotalUsers"].Result.Error);
        Assert.Equal(1, selected["AdLdsTotalUsers"].Result.Value);
        Assert.NotNull(AdLdsKpiProjection.Create(inventory)["AdLdsTotalUsers"].Result.Error);
    }

    [Fact]
    public void Unknown_or_invalid_selection_fails_every_metric()
    {
        var inventory = new AdLdsInventory([Partition(First, Config, "First")], null);
        foreach (var key in new[] { new AdLdsPartitionKey(Config, Second), new AdLdsPartitionKey("", First), default })
        {
            var metrics = AdLdsKpiProjection.Create(inventory, [key]);
            Assert.All(metrics.Values, metric =>
            {
                Assert.Contains("selection is invalid", metric.Result.Error);
                Assert.Empty(metric.Table.Rows);
            });
        }
    }

    [Fact]
    public void Discovery_failure_is_not_hidden_by_empty_selection()
    {
        var metrics = AdLdsKpiProjection.Create(new AdLdsInventory([], "discovery failed"), []);
        Assert.All(metrics.Values, metric => Assert.Equal("discovery failed", metric.Result.Error));
    }

    [Fact]
    public void Ambiguous_discovered_partition_identity_fails_even_when_not_selected()
    {
        var inventory = new AdLdsInventory([Partition(First, Config, "First"), Partition(First.ToUpperInvariant(), Config.ToUpperInvariant(), "Other")], null);
        var metrics = AdLdsKpiProjection.Create(inventory, []);
        Assert.All(metrics.Values, metric => Assert.Contains("duplicate partition identity", metric.Result.Error));
    }
}
