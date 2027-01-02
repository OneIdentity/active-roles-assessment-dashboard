using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.AdLds;

namespace ActiveRoles.Dashboard.Tests.Definitions;

public class AdLdsPartitionDiscoveryTests
{
    private const string Config = "CN=Configuration,CN={11111111-1111-1111-1111-111111111111}";
    private const string Partition = "DC=app,DC=example";
    private const string Replica = "CN=NTDS Settings,CN=server,CN=Servers,CN=site," + Config;

    private static JsonElement Reference(string name, string namingContext, object? replicas = null, string config = Config) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["distinguishedName"] = $"CN={name},CN=Partitions,{config}",
            ["nCName"] = namingContext,
            ["msDS-NC-Replica-Locations"] = replicas
        });

    private static JsonElement[] References() =>
    [
        Reference("Configuration", Config),
        Reference("Schema", $"CN=Schema,{Config}"),
        Reference("App", Partition, Replica)
    ];

    [Fact]
    public async Task Discovery_uses_virtual_container_subtree_and_excludes_configuration_and_schema()
    {
        var result = await AdLdsPartitionDiscovery.DiscoverAsync((baseDn, filter, scope, attributes) =>
        {
            Assert.Equal("CN=AD LDS (ADAM)", baseDn);
            Assert.Equal("(objectClass=crossRef)", filter);
            Assert.Equal("sub", scope);
            Assert.Contains("nCName", attributes);
            return Task.FromResult(References().ToList());
        });

        var partition = Assert.Single(result);
        Assert.Equal(Partition, partition.NamingContext);
        Assert.Equal(Config, partition.ConfigurationNamingContext);
        Assert.Equal([Replica], partition.ReplicaLocations);
    }

    [Fact]
    public void Discovery_retains_application_cross_reference_scope_without_serializing_it()
    {
        using var source = JsonDocument.Parse(JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["distinguishedName"] = $"CN=App,CN=Partitions,{Config}",
            ["nCName"] = Partition,
            ["objectClass"] = "crossRef",
            ["edsvaATLinksEffective"] = "CN=Named Link,CN=AT Links,CN=Configuration"
        }));
        var partition = Assert.Single(AdLdsPartitionDiscovery.Parse(References().Take(2).Append(source.RootElement)));
        source.Dispose();

        var reference = Assert.IsType<JsonElement>(partition.SourceCrossReference);
        Assert.Equal("crossref", SegmentAttributes.ClassOf(reference));
        Assert.Equal(["Named Link"], SegmentAttributes.EffectiveLinksOf(reference));
        Assert.DoesNotContain("SourceCrossReference", JsonSerializer.Serialize(partition));
        Assert.DoesNotContain("Named Link", JsonSerializer.Serialize(partition));
    }

    [Fact]
    public void Discovery_handles_multiple_configurations_and_replica_arrays()
    {
        const string other = "CN=Configuration,CN={22222222-2222-2222-2222-222222222222}";
        var items = References().Concat([
            Reference("Configuration", other, config: other),
            Reference("Schema", $"CN=Schema,{other}", config: other),
            Reference("App", "DC=second,DC=example", new[] { Replica, "CN=replica2" }, other)
        ]);
        var result = AdLdsPartitionDiscovery.Parse(items);
        Assert.Equal(2, result.Count);
        Assert.Equal(2, result.Single(p => p.ConfigurationNamingContext == other).ReplicaLocations.Count);
    }

    [Fact]
    public void Empty_successful_search_returns_no_partitions() =>
        Assert.Empty(AdLdsPartitionDiscovery.Parse([]));

    [Fact]
    public async Task Search_failure_is_not_treated_as_an_empty_result()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => AdLdsPartitionDiscovery.DiscoverAsync(
            (_, _, _, _) => throw new InvalidOperationException("Search failed")));
    }

    [Fact]
    public void Missing_configuration_or_schema_reference_is_not_a_valid_empty_inventory()
    {
        Assert.Throws<InvalidDataException>(() => AdLdsPartitionDiscovery.Parse([Reference("App", Partition)]));
        Assert.Throws<InvalidDataException>(() => AdLdsPartitionDiscovery.Parse([Reference("Configuration", Config)]));
    }

    [Fact]
    public void Duplicate_application_reference_is_rejected()
    {
        var items = References().Append(Reference("Another", Partition.ToUpperInvariant()));
        Assert.Throws<InvalidDataException>(() => AdLdsPartitionDiscovery.Parse(items));
    }

    [Fact]
    public void Escaped_comma_in_cross_reference_name_does_not_change_parent()
    {
        var items = References().Take(2).Append(Reference(@"Application\, One", Partition));
        Assert.Equal(Partition, Assert.Single(AdLdsPartitionDiscovery.Parse(items)).NamingContext);
    }

    [Fact]
    public void Missing_or_invalid_naming_context_is_rejected()
    {
        var item = JsonSerializer.SerializeToElement(new { distinguishedName = $"CN=App,CN=Partitions,{Config}" });
        Assert.Throws<InvalidDataException>(() => AdLdsPartitionDiscovery.Parse([item]));
    }
}
