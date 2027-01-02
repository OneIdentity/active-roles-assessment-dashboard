using System.Text.Json;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.AdLds;

namespace ActiveRoles.Dashboard.Tests.Definitions;

public class AdLdsInstanceDiscoveryTests
{
    private const string Config = "CN=Configuration,CN={11111111-1111-1111-1111-111111111111}";
    private const string Server = "CN=host$instance,CN=Servers,CN=site,CN=Sites," + Config;
    private const string Settings = "CN=NTDS Settings," + Server;
    private const string First = "DC=first,DC=example";
    private const string Second = "DC=second,DC=example";

    private static AdLdsPartitionReference Partition(string name, params string[] replicas) => new(name, Config, replicas);
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
    private static List<JsonElement> SettingsResult(object ldap, object ssl) =>
        [Json(new Dictionary<string, object> { ["distinguishedName"] = Settings, ["msDS-PortLDAP"] = ldap, ["msDS-PortSSL"] = ssl })];
    private static List<JsonElement> ServerResult(string dn = Server, string host = "host.example.com") =>
        [Json(new { distinguishedName = dn, dNSHostName = host })];

    [Fact]
    public async Task Resolves_shared_replica_once_with_explicit_ports_and_partition_membership()
    {
        var calls = new List<string>();
        var result = await AdLdsInstanceDiscovery.DiscoverAsync(
            [Partition(First, Settings), Partition(Second, Settings.ToUpperInvariant())],
            (dn, filter, scope, attributes) =>
            {
                calls.Add(dn);
                Assert.Equal("base", scope);
                if (dn == Settings)
                {
                    Assert.Equal("(objectClass=nTDSDSA)", filter);
                    Assert.Contains("msDS-PortLDAP", attributes);
                    return Task.FromResult(SettingsResult(50389, "50636"));
                }
                Assert.Equal(Server, dn);
                Assert.Equal("(objectClass=server)", filter);
                Assert.Contains("dNSHostName", attributes);
                return Task.FromResult(ServerResult());
            });

        var instance = Assert.Single(result);
        Assert.Equal(Settings, instance.SettingsDn);
        Assert.Equal(Server, instance.ServerDn);
        Assert.Equal("host.example.com", instance.Host);
        Assert.Equal(50389, instance.LdapPort);
        Assert.Equal(50636, instance.SslPort);
        Assert.Equal(new[] { First, Second }, instance.Partitions.Select(p => p.NamingContext));
        Assert.Equal(2, calls.Count);
    }

    [Fact]
    public async Task Empty_selection_never_queries_the_directory()
    {
        var result = await AdLdsInstanceDiscovery.DiscoverAsync([], (_, _, _, _) => throw new Exception("Unexpected search"));
        Assert.Empty(result);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    [InlineData(-1)]
    public async Task Invalid_ports_are_rejected(int port)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => AdLdsInstanceDiscovery.DiscoverAsync([Partition(First, Settings)],
            (dn, _, _, _) => Task.FromResult(dn == Settings ? SettingsResult(port, 50636) : ServerResult())));
    }

    [Theory]
    [InlineData("")]
    [InlineData("host name with spaces")]
    public async Task Invalid_hosts_are_rejected(string host)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => AdLdsInstanceDiscovery.DiscoverAsync([Partition(First, Settings)],
            (dn, _, _, _) => Task.FromResult(dn == Settings ? SettingsResult(50389, 50636) : ServerResult(host: host))));
    }

    [Fact]
    public async Task Missing_mismatched_and_ambiguous_objects_are_not_accepted()
    {
        foreach (var response in new[] { new List<JsonElement>(), ServerResult("CN=wrong," + Config), ServerResult().Concat(ServerResult()).ToList() })
            await Assert.ThrowsAsync<InvalidDataException>(() => AdLdsInstanceDiscovery.DiscoverAsync([Partition(First, Settings)],
                (dn, _, _, _) => Task.FromResult(dn == Settings ? SettingsResult(50389, 50636) : response)));
    }

    [Fact]
    public async Task Invalid_replica_references_fail_before_any_queries()
    {
        foreach (var partition in new[] { Partition(First), Partition(First, Settings, Settings), Partition(First, "CN=NTDS Settings,CN=server,CN=wrong") })
            await Assert.ThrowsAsync<InvalidDataException>(() => AdLdsInstanceDiscovery.DiscoverAsync([partition],
                (_, _, _, _) => throw new Exception("Unexpected search")));
    }

    [Fact]
    public async Task Search_errors_and_cancellation_are_not_converted_to_empty_results()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => AdLdsInstanceDiscovery.DiscoverAsync([Partition(First, Settings)],
            (_, _, _, _) => throw new InvalidOperationException("search failed")));
        await Assert.ThrowsAsync<OperationCanceledException>(() => AdLdsInstanceDiscovery.DiscoverAsync([Partition(First, Settings)],
            (_, _, _, _) => throw new OperationCanceledException()));
    }
}
