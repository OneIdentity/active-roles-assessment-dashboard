using System.Text.Json;
using ActiveRolesDashboard.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace ActiveRolesDashboard.Tests.Definitions;

public class AdLdsInventoryCollectorTests
{
    private const string Config = "CN=Configuration,CN={11111111-1111-1111-1111-111111111111}";
    private const string First = "DC=first,DC=example";
    private const string Second = "DC=second,DC=example";

    private static JsonElement Ref(string name, string nc) => JsonSerializer.SerializeToElement(new
    {
        distinguishedName = $"CN={name},CN=Partitions,{Config}",
        nCName = nc
    });

    [Fact]
    public async Task Partition_and_dataset_failures_are_independent()
    {
        var collector = new AdLdsInventoryCollector(NullLogger.Instance);
        var result = await collector.CollectAsync((baseDn, filter, scope, attributes) =>
        {
            Assert.Equal("sub", scope);
            if (filter == AdLdsPartitionDiscovery.Filter)
                return Task.FromResult(new List<JsonElement> { Ref("Configuration", Config), Ref("Schema", $"CN=Schema,{Config}"), Ref("First", First), Ref("Second", Second) });
            if (baseDn == First && filter == AdLdsInventoryCollector.GroupFilter)
                throw new InvalidOperationException("group search failed");
            Assert.True(baseDn == First || baseDn == Second);
            return Task.FromResult(new List<JsonElement> { JsonSerializer.SerializeToElement(new { name = baseDn }) });
        });

        Assert.Null(result.DiscoveryError);
        Assert.Equal(2, result.Partitions.Count);
        var first = result.Partitions.Single(p => p.Partition.NamingContext == First);
        Assert.Single(first.Users.Items);
        Assert.Contains("group search failed", first.Groups.Error);
        var second = result.Partitions.Single(p => p.Partition.NamingContext == Second);
        Assert.Null(second.Users.Error);
        Assert.Null(second.Groups.Error);
        Assert.Single(second.Users.Items);
        Assert.Single(second.Groups.Items);
    }

    [Fact]
    public async Task Cancellation_is_not_converted_to_a_collection_error()
    {
        var collector = new AdLdsInventoryCollector(NullLogger.Instance);
        await Assert.ThrowsAsync<OperationCanceledException>(() => collector.CollectAsync(
            (_, _, _, _) => throw new OperationCanceledException()));
    }
}
