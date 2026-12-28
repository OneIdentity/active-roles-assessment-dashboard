using System.Text.Json.Nodes;
using ActiveRolesDashboard.Models;
using ActiveRolesDashboard.Services;
using ActiveRolesDashboard.Tests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ActiveRolesDashboard.Tests.DataLoading;

public class AdLdsInventoryCollectionTests : IDisposable
{
    private const string Config = "CN=Configuration,CN={11111111-1111-1111-1111-111111111111}";
    private const string Partition = "DC=app,DC=example";
    private readonly FakeActiveRolesServer _server = new FakeActiveRolesServer().WithHealthyDefaults();

    private ActiveRolesService Create()
    {
        var config = new TestOptionsMonitor<ActiveRolesConfig>(new ActiveRolesConfig { ApiBaseUrl = _server.ApiBaseUrl, RstsUrl = _server.RstsUrl });
        var factory = new TestHttpClientFactory(TimeSpan.FromSeconds(5));
        var tokens = new ServiceAccountTokenProvider(new RstsAuthService(config, factory),
            new ServiceAccountSecretProtector(new EphemeralDataProtectionProvider()), config,
            NullLogger<ServiceAccountTokenProvider>.Instance);
        return new ActiveRolesService(factory, config, NullLogger<ActiveRolesService>.Instance, tokens);
    }

    private void WithPartition()
    {
        _server.WithSearch("objectClass=crossRef",
        [
            Reference("Config", Config),
            Reference("Schema", $"CN=Schema,{Config}"),
            Reference("App", Partition)
        ], pageSize: 1);
    }

    private static JsonNode Reference(string name, string namingContext) => new JsonObject
    {
        ["distinguishedName"] = $"CN={name},CN=Partitions,{Config}",
        ["nCName"] = namingContext
    };

    [Fact]
    public async Task Discovery_only_follows_all_pages_without_collecting_objects()
    {
        WithPartition();
        var result = await Create().GetAdLdsPartitionsAsync(FakeActiveRolesServer.ValidToken);
        Assert.Null(result.Error);
        Assert.Equal(Partition, Assert.Single(result.Partitions).NamingContext);
        var requests = _server.Requests.Select(r => r.RequestMessage).Where(r => r.Path == "/api/objects").ToList();
        Assert.Equal(3, requests.Count);
        Assert.Equal(2, requests.Count(r => r.Query!.ContainsKey("nextPage")));
        var search = Assert.Single(requests.Where(r => r.Query!.ContainsKey("filter")));
        Assert.Contains(AdLdsPartitionDiscovery.Filter, search.Query!["filter"]);
        Assert.Contains("nCName", search.Query["attributes"]);
    }

    [Fact]
    public async Task Paged_discovery_and_partition_searches_request_explicit_attributes()
    {
        WithPartition();
        _server.WithSearch("objectClass=user", [new JsonObject { ["name"] = "User", ["msDS-UserPasswordExpired"] = true }]);
        _server.WithSearch("objectClass=group", [new JsonObject { ["name"] = "Group", ["member"] = new JsonArray("CN=User,DC=app,DC=example") }]);

        var result = await Create().GetAdLdsInventoryAsync(FakeActiveRolesServer.ValidToken);

        Assert.Null(result.DiscoveryError);
        var partition = Assert.Single(result.Partitions);
        Assert.Equal(Partition, partition.Partition.NamingContext);
        Assert.Null(partition.Users.Error);
        Assert.True(Assert.Single(partition.Users.Items).GetProperty("msDS-UserPasswordExpired").GetBoolean());
        Assert.Null(partition.Groups.Error);
        Assert.Equal("CN=User,DC=app,DC=example", Assert.Single(partition.Groups.Items).GetProperty("member")[0].GetString());
        var requests = _server.Requests.Select(r => r.RequestMessage).Where(r => r.Path == "/api/objects").ToList();
        Assert.Equal(2, requests.Count(r => r.Query!.ContainsKey("nextPage")));
        var search = requests.Where(r => r.Query!.ContainsKey("filter")).ToList();
        var root = search.Single(r => r.Query!["filter"].Contains(AdLdsInventoryCollector.RootFilter));
        Assert.Contains("base", root.Query!["scope"]);
        Assert.Contains(Partition, root.Query["base"]);
        Assert.Contains("name", root.Query["attributes"]);
        var user = search.Single(r => r.Query!["filter"].Contains(AdLdsInventoryCollector.UserFilter));
        Assert.Contains(Partition, user.Query!["base"]);
        Assert.Contains("msDS-UserAccountDisabled", user.Query["attributes"]);
        Assert.Contains("edsvaATLinksEffective", user.Query["attributes"]);
        var passwordUsers = search.Single(r => r.Query!["filter"].Contains(AdLdsInventoryCollector.PasswordUserFilter));
        Assert.Contains("(!(objectClass=msDS-BindProxy))", passwordUsers.Query!["filter"].ToString());
        Assert.Contains("msDS-UserPasswordExpired", passwordUsers.Query["attributes"]);
        var group = search.Single(r => r.Query!["filter"].Contains(AdLdsInventoryCollector.GroupFilter));
        Assert.Contains("member", group.Query!["attributes"]);
        Assert.Contains("groupType", group.Query["attributes"]);
    }

    [Fact]
    public async Task No_partitions_is_a_successful_empty_inventory()
    {
        var result = await Create().GetAdLdsInventoryAsync(FakeActiveRolesServer.ValidToken);
        Assert.Null(result.DiscoveryError);
        Assert.Empty(result.Partitions);
        Assert.Single(_server.Requests.Where(r => r.RequestMessage.Path == "/api/objects"));
    }

    [Fact]
    public async Task Instance_resolution_uses_base_scoped_strict_searches_and_configured_ports()
    {
        const string server = "CN=host$instance,CN=Servers,CN=site,CN=Sites," + Config;
        const string settings = "CN=NTDS Settings," + server;
        _server.WithSearch("objectClass=nTDSDSA", [new JsonObject
        {
            ["distinguishedName"] = settings, ["msDS-PortLDAP"] = 50389, ["msDS-PortSSL"] = 50636
        }]);
        _server.WithSearch("objectClass=server", [new JsonObject
        {
            ["distinguishedName"] = server, ["dNSHostName"] = "host.example.com"
        }]);
        var result = await Create().GetAdLdsInstancesAsync(FakeActiveRolesServer.ValidToken,
            [new AdLdsPartitionReference(Partition, Config, [settings])]);
        var instance = Assert.Single(result);
        Assert.Equal(50389, instance.LdapPort);
        Assert.Equal(50636, instance.SslPort);
        Assert.Equal("host.example.com", instance.Host);
        var requests = _server.Requests.Select(r => r.RequestMessage).Where(r => r.Path == "/api/objects").ToList();
        Assert.Equal(2, requests.Count);
        Assert.All(requests, r => Assert.Contains("base", r.Query!["scope"]));
    }

    [Theory]
    [InlineData("{\"value\":[]}")]
    [InlineData("{\"items\":[1]}")]
    [InlineData("{\"items\":[],\"nextPage\":42}")]
    [InlineData("{\"items\":[],\"nextPage\":\"\"}")]
    public async Task Invalid_discovery_responses_are_reported_not_treated_as_empty(string response)
    {
        _server.WithSearchRawBody("objectClass=crossRef", response);
        var result = await Create().GetAdLdsInventoryAsync(FakeActiveRolesServer.ValidToken);
        Assert.NotNull(result.DiscoveryError);
        Assert.Empty(result.Partitions);
    }

    [Fact]
    public async Task A_failed_user_search_does_not_hide_groups_or_partition()
    {
        WithPartition();
        _server.WithSearchError("objectClass=user", 500);
        _server.WithSearch("objectClass=group", [new JsonObject { ["name"] = "Group" }]);
        var result = await Create().GetAdLdsInventoryAsync(FakeActiveRolesServer.ValidToken);
        Assert.Null(result.DiscoveryError);
        var partition = Assert.Single(result.Partitions);
        Assert.NotNull(partition.Users.Error);
        Assert.Null(partition.Groups.Error);
        Assert.Single(partition.Groups.Items);
    }

    [Fact]
    public async Task Failed_discovery_does_not_query_partition_data()
    {
        _server.WithSearchError("objectClass=crossRef", 500);
        var result = await Create().GetAdLdsInventoryAsync(FakeActiveRolesServer.ValidToken);
        Assert.NotNull(result.DiscoveryError);
        Assert.Empty(result.Partitions);
        Assert.Single(_server.Requests.Where(r => r.RequestMessage.Path == "/api/objects"));
    }

    public void Dispose() => _server.Dispose();
}
