using System.Text.Json.Nodes;
using ActiveRoles.Dashboard.Connector;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.AdLds;
using ActiveRoles.Dashboard.Tests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using WireMock.Matchers;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;

namespace ActiveRoles.Dashboard.Tests.DataLoading;

public class AdLdsInventoryCollectionTests : IDisposable
{
    private const string Config = "CN=Configuration,CN={11111111-1111-1111-1111-111111111111}";
    private const string Partition = "DC=app,DC=example";
    private readonly FakeActiveRolesServer _server = new FakeActiveRolesServer().WithHealthyDefaults();

    private ActiveRolesService Create()
    {
        var config = new TestOptionsMonitor<ActiveRolesConfig>(new ActiveRolesConfig { ApiBaseUrl = _server.ApiBaseUrl, RstsUrl = _server.RstsUrl });
        var factory = new TestHttpClientFactory(TimeSpan.FromSeconds(30));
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
        Assert.Contains("objectClass", search.Query["attributes"]);
        Assert.Contains("edsvaATLinksEffective", search.Query["attributes"]);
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
    public async Task Collected_scope_evidence_can_be_evaluated_without_granting_missing_or_denied_objects()
    {
        const string ownSid = "S-1-5-21-100-200-300-1001";
        const string groupSid = "S-1-5-21-100-200-300-2001";
        const string otherSid = "S-1-5-21-100-200-300-3001";
        static string LinkDn(string link) => $"CN={link},CN=AT Links,CN=Configuration";
        static JsonObject Scoped(string name, string dn, string objectClass, params string[] links) => new()
        {
            ["name"] = name,
            ["distinguishedName"] = dn,
            ["objectClass"] = objectClass,
            ["edsvaATLinksEffective"] = new JsonArray(links.Select(link => (JsonNode)JsonValue.Create(LinkDn(link))!).ToArray())
        };
        static AccessTemplateLinkModel Link(string name, string sid, bool deny = false)
        {
            var template = new AccessTemplateReadModel
            {
                Name = name,
                EffectiveTemplates = [new EffectiveTemplateEntry("CN=Template", [deny ? "[D;;LO;;]" : "[A;;LO;;]"])]
            };
            if (deny) template.DenyReadTargets.Add("Any");
            else template.AllowReadTargets.Add("Any");
            var link = new AccessTemplateLinkModel { LinkGuid = name, AccessTemplateName = name, Template = template };
            link.TrusteeSids.Add(sid);
            return link;
        }
        var app = Reference("App", Partition);
        app["objectClass"] = "crossRef";
        app["edsvaATLinksEffective"] = LinkDn("direct");
        _server.WithSearch("objectClass=crossRef", [Reference("Config", Config), Reference("Schema", $"CN=Schema,{Config}"), app]);
        _server.WithSearch("objectClass=domainDNS", [Scoped("App", Partition, "domainDNS", "direct")]);
        _server.WithSearch("objectClass=user", [
            Scoped("Direct", $"CN=Direct,{Partition}", "user", "direct"),
            Scoped("Indirect", $"CN=Indirect,{Partition}", "user", "group"),
            Scoped("Denied", $"CN=Denied,{Partition}", "user", "direct", "deny"),
            Scoped("Other", $"CN=Other,{Partition}", "user", "other"),
            new JsonObject { ["name"] = "Missing Scope", ["distinguishedName"] = $"CN=Missing,{Partition}", ["objectClass"] = "user" }
        ]);
        _server.WithSearch("objectClass=group", [Scoped("Team", $"CN=Team,{Partition}", "group", "group")]);
        var model = new ArPermissionModel
        {
            LinksByGuid = new Dictionary<string, AccessTemplateLinkModel>(StringComparer.OrdinalIgnoreCase)
            {
                ["direct"] = Link("direct", ownSid),
                ["group"] = Link("group", groupSid),
                ["deny"] = Link("deny", groupSid, deny: true),
                ["other"] = Link("other", otherSid)
            },
            AccessTemplateLinkPagesComplete = true,
            ObservedLinkIdentitiesAndTrusteesValid = true
        };
        var viewer = new UserSidSet { Username = "viewer" };
        viewer.Sids.UnionWith([ownSid, groupSid]);

        var inventory = await Create().GetAdLdsInventoryAsync(FakeActiveRolesServer.ValidToken);

        Assert.Null(inventory.DiscoveryError);
        var partition = Assert.Single(inventory.Partitions);
        Assert.True(PermissionScope.IsVisibleTo(partition.Partition.SourceCrossReference!.Value, viewer, model));
        Assert.True(PermissionScope.IsVisibleTo(Assert.Single(partition.Root!.Items), viewer, model));
        var filtered = Assert.Single(AdLdsVisibility.Filter(inventory, viewer, model).Partitions);
        Assert.Equal(Partition, filtered.Partition.NamingContext);
        Assert.Equal(["Direct", "Indirect"], filtered.Users.Items.Select(item => item.GetProperty("name").GetString()));
        Assert.Equal(["Direct", "Indirect"], filtered.PasswordUsers!.Items.Select(item => item.GetProperty("name").GetString()));
        Assert.Equal("Team", Assert.Single(filtered.Groups.Items).GetProperty("name").GetString());
        var users = PermissionScope.VisibleItems(partition.Users.Items, viewer, model);
        var passwordUsers = PermissionScope.VisibleItems(partition.PasswordUsers!.Items, viewer, model);
        var groups = PermissionScope.VisibleItems(partition.Groups.Items, viewer, model);
        Assert.Equal(["Direct", "Indirect"], users.Select(item => item.GetProperty("name").GetString()));
        Assert.Equal(["Direct", "Indirect"], passwordUsers.Select(item => item.GetProperty("name").GetString()));
        Assert.Equal("Team", Assert.Single(groups).GetProperty("name").GetString());
        Assert.Equal(5, partition.Users.Items.Count);
    }

    [Fact]
    public async Task Inventory_uses_each_supplied_token_for_every_page_and_returns_only_its_simulated_results()
    {
        const string firstToken = "test-viewer-one";
        const string secondToken = "test-viewer-two";
        WithPartition();
        foreach (var (token, name) in new[] { (firstToken, "Alice"), (secondToken, "Bob") })
        {
            var user = new JsonObject { ["name"] = name, ["distinguishedName"] = $"CN={name},{Partition}" };
            if (token == secondToken)
            {
                user["msDS-User-Account-Control-Computed"] = 0;
                user["msDS-UserPasswordExpired"] = true;
            }
            var body = new JsonObject { ["items"] = new JsonArray(user) }.ToJsonString();
            _server.Server.Given(Request.Create().WithPath("/api/objects").UsingGet()
                    .WithHeader("Authorization", $"Bearer {token}")
                    .WithParam("filter", new WildcardMatcher("*objectClass=user*", ignoreCase: true)))
                .AtPriority(1).RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody(body));
        }
        var service = Create();

        var first = await service.GetAdLdsInventoryAsync(firstToken);
        var firstRequests = _server.Requests.Select(r => r.RequestMessage).Where(r => r.Path == "/api/objects").ToList();
        var second = await service.GetAdLdsInventoryAsync(secondToken);
        var secondRequests = _server.Requests.Select(r => r.RequestMessage).Where(r => r.Path == "/api/objects").Skip(firstRequests.Count).ToList();

        Assert.Null(first.DiscoveryError);
        Assert.Null(second.DiscoveryError);
        var firstPartition = Assert.Single(first.Partitions);
        var secondPartition = Assert.Single(second.Partitions);
        Assert.Equal("Alice", Assert.Single(firstPartition.Users.Items).GetProperty("name").GetString());
        Assert.Equal("Alice", Assert.Single(firstPartition.PasswordUsers!.Items).GetProperty("name").GetString());
        Assert.Equal("Bob", Assert.Single(secondPartition.Users.Items).GetProperty("name").GetString());
        Assert.Equal("Bob", Assert.Single(secondPartition.PasswordUsers!.Items).GetProperty("name").GetString());
        var firstMetrics = AdLdsKpiProjection.Create(first);
        var secondMetrics = AdLdsKpiProjection.Create(second);
        Assert.Equal(1, firstMetrics["AdLdsTotalUsers"].Result.Value);
        Assert.Equal("Alice", Assert.Single(firstMetrics["AdLdsTotalUsers"].Table.Rows)[2]);
        Assert.NotNull(firstMetrics["AdLdsEnabledUsers"].Result.Error);
        Assert.NotNull(firstMetrics["AdLdsAppPasswordExpired"].Result.Error);
        Assert.Equal(1, secondMetrics["AdLdsTotalUsers"].Result.Value);
        Assert.Equal("Bob", Assert.Single(secondMetrics["AdLdsTotalUsers"].Table.Rows)[2]);
        Assert.Equal(1, secondMetrics["AdLdsEnabledUsers"].Result.Value);
        Assert.Null(secondMetrics["AdLdsEnabledUsers"].Result.Error);
        Assert.Equal(1, secondMetrics["AdLdsAppPasswordExpired"].Result.Value);
        Assert.Null(secondMetrics["AdLdsAppPasswordExpired"].Result.Error);
        Assert.Equal(7, firstRequests.Count);
        Assert.Equal(7, secondRequests.Count);
        Assert.Equal(2, firstRequests.Count(r => r.Query!.ContainsKey("nextPage")));
        Assert.All(firstRequests, request => Assert.Contains("Bearer " + firstToken, request.Headers!["Authorization"]));
        Assert.All(secondRequests, request => Assert.Contains("Bearer " + secondToken, request.Headers!["Authorization"]));
        Assert.DoesNotContain(_server.Requests, r => r.RequestMessage.Path == "/RSTS/oauth2/token");
    }

    [Fact]
    public async Task Discovery_preserves_reserved_characters_in_continuation_token()
    {
        const string pageToken = "page+1/2=&value";
        var first = new JsonObject
        {
            ["items"] = new JsonArray(Reference("Config", Config)),
            ["nextPage"] = pageToken
        };
        var second = new JsonObject
        {
            ["items"] = new JsonArray(Reference("Schema", $"CN=Schema,{Config}"), Reference("App", Partition))
        };
        _server.WithSearchRawBody("objectClass=crossRef", first.ToJsonString());
        _server.Server.Given(Request.Create().WithPath("/api/objects").UsingGet().WithParam("nextPage", pageToken))
            .AtPriority(1).RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json")
                .WithBody(second.ToJsonString()));

        var result = await Create().GetAdLdsPartitionsAsync(FakeActiveRolesServer.ValidToken);

        Assert.Null(result.Error);
        Assert.Equal(Partition, Assert.Single(result.Partitions).NamingContext);
        Assert.Single(_server.Requests.Where(r => r.RequestMessage.Query is { } query
            && query.TryGetValue("nextPage", out var tokens) && tokens.Contains(pageToken)));
    }

    [Fact]
    public async Task Failed_later_user_page_does_not_produce_partial_counts_or_details()
    {
        WithPartition();
        var first = new JsonObject
        {
            ["items"] = new JsonArray(new JsonObject { ["name"] = "Alice", ["distinguishedName"] = $"CN=Alice,{Partition}" }),
            ["nextPage"] = "failed-user-page"
        };
        _server.WithSearchRawBody("objectClass=user", first.ToJsonString());
        _server.Server.Given(Request.Create().WithPath("/api/objects").UsingGet().WithParam("nextPage", "failed-user-page"))
            .AtPriority(1).RespondWith(Response.Create().WithStatusCode(403));

        var result = await Create().GetAdLdsInventoryAsync(FakeActiveRolesServer.ValidToken);
        var partition = Assert.Single(result.Partitions);
        var metrics = AdLdsKpiProjection.Create(result);

        Assert.Null(result.DiscoveryError);
        Assert.NotNull(partition.Users.Error);
        Assert.NotNull(partition.PasswordUsers!.Error);
        Assert.Empty(partition.Users.Items);
        Assert.NotNull(metrics["AdLdsTotalUsers"].Result.Error);
        Assert.NotNull(metrics["AdLdsTotalUsers"].Table.Error);
        Assert.Empty(metrics["AdLdsTotalUsers"].Table.Rows);
        Assert.Null(metrics["AdLdsTotalGroups"].Result.Error);
    }

    [Fact]
    public async Task Denied_caller_search_is_reported_without_service_account_fallback()
    {
        const string callerToken = "test-denied-viewer";
        WithPartition();
        _server.WithSearchError("objectClass=user", 403);

        var result = await Create().GetAdLdsInventoryAsync(callerToken);

        Assert.Null(result.DiscoveryError);
        var partition = Assert.Single(result.Partitions);
        Assert.NotNull(partition.Users.Error);
        Assert.NotNull(partition.PasswordUsers!.Error);
        Assert.Null(partition.Groups.Error);
        var requests = _server.Requests.Select(r => r.RequestMessage).Where(r => r.Path == "/api/objects").ToList();
        Assert.Equal(7, requests.Count);
        Assert.All(requests, request => Assert.Contains("Bearer " + callerToken, request.Headers!["Authorization"]));
        Assert.DoesNotContain(_server.Requests, r => r.RequestMessage.Path == "/RSTS/oauth2/token");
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
