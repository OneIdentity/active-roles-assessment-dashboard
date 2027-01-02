using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Definitions;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.AdLds;

namespace ActiveRoles.Dashboard.Tests.Definitions;

public class AdLdsKpiProjectionTests
{
    private const string First = "DC=first,DC=example";
    private const string Second = "DC=second,DC=example";

    private static JsonElement User(string name, object? computed, bool? disabled = null) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["name"] = name,
            ["distinguishedName"] = $"CN={name},{First}",
            ["msDS-User-Account-Control-Computed"] = computed,
            ["msDS-UserAccountDisabled"] = disabled
        });

    private static AdLdsPartitionInventory Partition(string dn, IReadOnlyList<JsonElement> users, IReadOnlyList<JsonElement> groups) =>
        new(new AdLdsPartitionReference(dn, "CN=Configuration,CN=instance", []), new DatasetResult(users, null), new DatasetResult(groups, null));

    [Fact]
    public void Values_and_drilldown_rows_come_from_the_same_partition_records()
    {
        var enabled = User("Enabled", 0x10000);
        var disabled = User("Disabled", 0x32, true);
        var group = JsonSerializer.SerializeToElement(new { name = "Team", distinguishedName = $"CN=Team,{Second}" });
        var inventory = new AdLdsInventory([Partition(First, [enabled, disabled], []), Partition(Second, [], [group])], null);
        var metrics = AdLdsKpiProjection.Create(inventory);

        Assert.Equal(2, metrics["AdLdsPartitions"].Result.Value);
        Assert.Equal(2, metrics["AdLdsTotalUsers"].Result.Value);
        Assert.Equal(1, metrics["AdLdsTotalGroups"].Result.Value);
        Assert.Equal(1, metrics["AdLdsEnabledUsers"].Result.Value);
        Assert.Equal(1, metrics["AdLdsDisabledUsers"].Result.Value);
        Assert.Equal(1, metrics["AdLdsLockedUsers"].Result.Value);
        Assert.Equal(1, metrics["AdLdsPasswordNotRequired"].Result.Value);
        Assert.Equal(1, metrics["AdLdsPasswordNeverExpires"].Result.Value);
        Assert.Equal(new[] { First, "CN=Configuration,CN=instance", "Disabled", $"CN=Disabled,{First}" }, Assert.Single(metrics["AdLdsDisabledUsers"].Table.Rows));
        Assert.Equal(new[] { Second, "CN=Configuration,CN=instance", "Team", $"CN=Team,{Second}" }, Assert.Single(metrics["AdLdsTotalGroups"].Table.Rows));
        Assert.All(metrics.Values, metric => Assert.Equal(metric.Result.Value, metric.Table.Rows.Count));
    }

    [Fact]
    public void Password_chart_metrics_use_proxy_excluding_dataset_and_selected_partitions()
    {
        const string config = "CN=Configuration,CN=instance";
        var first = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["name"] = "App", ["distinguishedName"] = $"CN=App,{First}",
            ["msDS-User-Account-Control-Computed"] = 0x10020, ["msDS-UserPasswordExpired"] = true
        });
        var second = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["name"] = "Other", ["distinguishedName"] = $"CN=Other,{Second}",
            ["msDS-User-Account-Control-Computed"] = 0, ["msDS-UserPasswordExpired"] = "FALSE"
        });
        var proxy = User("Proxy", 0);
        var inventory = new AdLdsInventory([
            Partition(First, [first, proxy], []) with { PasswordUsers = new DatasetResult([first], null) },
            Partition(Second, [second], []) with { PasswordUsers = new DatasetResult([second], null) }
        ], null);
        var all = AdLdsKpiProjection.Create(inventory);
        Assert.Equal(3, all["AdLdsTotalUsers"].Result.Value);
        Assert.Equal(1, all["AdLdsAppPasswordNeverExpires"].Result.Value);
        Assert.Equal(1, all["AdLdsAppPasswordNotRequired"].Result.Value);
        Assert.Equal(1, all["AdLdsAppPasswordExpired"].Result.Value);
        Assert.Equal("App", Assert.Single(all["AdLdsAppPasswordExpired"].Table.Rows)[2]);
        var selected = AdLdsKpiProjection.Create(inventory, [new(config, Second)]);
        Assert.Equal(0, selected["AdLdsAppPasswordExpired"].Result.Value);
        Assert.Null(selected["AdLdsAppPasswordExpired"].Result.Error);
        Assert.Equal(0, selected["AdLdsAppPasswordNotRequired"].Result.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    public void Unknown_expiration_is_not_reported_as_zero(object? expired)
    {
        var user = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["name"] = "App", ["distinguishedName"] = $"CN=App,{First}",
            ["msDS-User-Account-Control-Computed"] = 0, ["msDS-UserPasswordExpired"] = expired
        });
        var inventory = new AdLdsInventory([Partition(First, [user], []) with { PasswordUsers = new DatasetResult([user], null) }], null);
        var metrics = AdLdsKpiProjection.Create(inventory);
        Assert.NotNull(metrics["AdLdsAppPasswordExpired"].Result.Error);
        Assert.Empty(metrics["AdLdsAppPasswordExpired"].Table.Rows);
        Assert.Null(metrics["AdLdsAppPasswordNeverExpires"].Result.Error);
    }

    [Fact]
    public void Missing_or_failed_password_population_does_not_hide_existing_metrics()
    {
        var user = User("User", 0);
        foreach (var passwordUsers in new DatasetResult?[] { null, DatasetResult.Failed("unavailable") })
        {
            var inventory = new AdLdsInventory([Partition(First, [user], []) with { PasswordUsers = passwordUsers }], null);
            var metrics = AdLdsKpiProjection.Create(inventory);
            Assert.Equal(1, metrics["AdLdsTotalUsers"].Result.Value);
            Assert.NotNull(metrics["AdLdsAppPasswordNotRequired"].Result.Error);
            Assert.NotNull(metrics["AdLdsAppPasswordExpired"].Result.Error);
        }
    }

    [Fact]
    public void Partition_instances_are_scoped_replica_references_and_missing_replicas_are_unavailable()
    {
        const string config = "CN=Configuration,CN=instance";
        var first = Partition(First, [], []) with { Partition = new(First, config, ["CN=NTDS Settings,CN=server1", "CN=NTDS Settings,CN=server2"]) };
        var second = Partition(Second, [], []);
        var inventory = new AdLdsInventory([first, second], null);
        var selected = AdLdsKpiProjection.Create(inventory, [new(config, First)])["AdLdsPartitionInstances"];
        Assert.Null(selected.Result.Error);
        Assert.Equal(2, selected.Result.Value);
        Assert.Equal(new[] { First, config, "CN=NTDS Settings,CN=server1" }, selected.Table.Rows[0]);
        Assert.NotNull(AdLdsKpiProjection.Create(inventory)["AdLdsPartitionInstances"].Result.Error);
        var duplicated = first with { Partition = new(First, config, ["CN=one", "cn=ONE"]) };
        Assert.NotNull(AdLdsKpiProjection.Create(new AdLdsInventory([duplicated], null))["AdLdsPartitionInstances"].Result.Error);
    }

    [Fact]
    public void Unknown_account_state_does_not_count_as_enabled_or_disabled()
    {
        var metrics = AdLdsKpiProjection.Create(new AdLdsInventory([Partition(First, [User("Unknown", null)], [])], null));
        Assert.Equal(1, metrics["AdLdsTotalUsers"].Result.Value);
        Assert.Null(metrics["AdLdsTotalUsers"].Result.Error);
        Assert.NotNull(metrics["AdLdsEnabledUsers"].Result.Error);
        Assert.NotNull(metrics["AdLdsDisabledUsers"].Result.Error);
        Assert.NotNull(metrics["AdLdsLockedUsers"].Table.Error);
    }

    [Fact]
    public void Direct_boolean_and_computed_flag_conflict_is_reported()
    {
        var metrics = AdLdsKpiProjection.Create(new AdLdsInventory([Partition(First, [User("Conflicting", 0, true)], [])], null));
        Assert.NotNull(metrics["AdLdsEnabledUsers"].Result.Error);
        Assert.NotNull(metrics["AdLdsDisabledUsers"].Result.Error);
        Assert.Null(metrics["AdLdsLockedUsers"].Result.Error);
    }

    [Fact]
    public void Explicit_boolean_is_used_when_computed_attribute_is_missing()
    {
        var metrics = AdLdsKpiProjection.Create(new AdLdsInventory([Partition(First, [User("Disabled", null, true)], [])], null));
        Assert.Equal(1, metrics["AdLdsDisabledUsers"].Result.Value);
        Assert.Null(metrics["AdLdsEnabledUsers"].Result.Error);
        Assert.NotNull(metrics["AdLdsLockedUsers"].Result.Error);
    }

    [Fact]
    public void Malformed_state_is_not_hidden_by_a_valid_computed_flag()
    {
        var user = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["name"] = "Invalid",
            ["distinguishedName"] = $"CN=Invalid,{First}",
            ["msDS-UserAccountDisabled"] = "not-a-boolean",
            ["msDS-User-Account-Control-Computed"] = 0
        });
        var metrics = AdLdsKpiProjection.Create(new AdLdsInventory([Partition(First, [user], [])], null));
        Assert.NotNull(metrics["AdLdsDisabledUsers"].Result.Error);
        Assert.Null(metrics["AdLdsLockedUsers"].Result.Error);
    }

    [Fact]
    public void Failed_partition_makes_only_affected_aggregates_unavailable()
    {
        var failed = new AdLdsPartitionInventory(new AdLdsPartitionReference(Second, "CN=Configuration,CN=instance", []),
            DatasetResult.Failed("user query failed"), new DatasetResult([], null));
        var metrics = AdLdsKpiProjection.Create(new AdLdsInventory([Partition(First, [User("User", 0)], []), failed], null));
        Assert.Contains("user query failed", metrics["AdLdsTotalUsers"].Result.Error);
        Assert.NotNull(metrics["AdLdsDisabledUsers"].Result.Error);
        Assert.Empty(metrics["AdLdsTotalUsers"].Table.Rows);
        Assert.Null(metrics["AdLdsTotalGroups"].Result.Error);
        Assert.Equal(2, metrics["AdLdsPartitions"].Result.Value);
    }

    [Fact]
    public void Discovery_failure_marks_every_metric_unavailable()
    {
        var metrics = AdLdsKpiProjection.Create(new AdLdsInventory([], "discovery failed"));
        Assert.All(metrics.Values, metric => Assert.Equal("discovery failed", metric.Result.Error));
    }

    [Theory]
    [InlineData("CN=User,DC=second,DC=example")]
    [InlineData("CN=User\\,DC=first,DC=example")]
    public void Out_of_partition_or_escaped_suffix_fails_the_affected_dataset(string dn)
    {
        var user = JsonSerializer.SerializeToElement(new { name = "User", distinguishedName = dn });
        var metrics = AdLdsKpiProjection.Create(new AdLdsInventory([Partition(First, [user], [])], null));
        Assert.Contains("outside partition", metrics["AdLdsTotalUsers"].Result.Error);
        Assert.Null(metrics["AdLdsTotalGroups"].Result.Error);
    }

    [Fact]
    public void Missing_or_duplicate_dn_makes_the_dataset_unavailable()
    {
        var missing = JsonSerializer.SerializeToElement(new { name = "No DN" });
        var duplicate = User("Same", 0);
        foreach (var users in new[] { new[] { missing }, new[] { duplicate, duplicate } })
        {
            var metrics = AdLdsKpiProjection.Create(new AdLdsInventory([Partition(First, users, [])], null));
            Assert.NotNull(metrics["AdLdsTotalUsers"].Result.Error);
            Assert.NotNull(metrics["AdLdsEnabledUsers"].Result.Error);
        }
    }
}
