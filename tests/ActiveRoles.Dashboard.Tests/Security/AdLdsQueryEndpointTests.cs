using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActiveRoles.Dashboard.Collection;
using ActiveRoles.Dashboard.Connector;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Definitions;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.AdLds;
using ActiveRoles.Dashboard.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Tests.Security;

public class AdLdsQueryEndpointTests : IDisposable
{
    private const string Config = "CN=Configuration,CN={11111111-1111-1111-1111-111111111111}";
    private const string Partition = "DC=app,DC=example";
    private const string Other = "DC=other,DC=example";
    private const string ViewerGuid = "0a1b2c3d-0000-0000-0000-000000000001";
    private const string ViewerSid = "S-1-5-21-7-1001";
    private const string GroupSid = "S-1-5-21-7-2001";
    private const string DelegationLink = "44a219bd-d124-4808-b54e-646d3b0f5489";
    private readonly FakeActiveRolesServer _server = new FakeActiveRolesServer().WithHealthyDefaults();
    private DashboardAppFactory? _app;

    private async Task<HttpClient> SignedIn(bool admin, bool permission = true, DashboardRole? role = null, bool delegated = true)
    {
        _server.WithSearch("samAccountName=admin", [new JsonObject
        {
            ["objectGUID"] = ViewerGuid, ["objectSid"] = ViewerSid, ["objectClass"] = new JsonArray("top", "user"),
            ["sAMAccountName"] = "admin", [SegmentAttributes.DomainAttribute] = "TEST",
            ["distinguishedName"] = "CN=Admin,DC=test,DC=local"
        }], priority: 1);
        _server.WithObject(ViewerGuid, new JsonObject { ["objectSid"] = ViewerSid, ["tokenGroups"] = new JsonArray(GroupSid) });
        var permissions = new List<string>();
        if (permission) permissions.Add(nameof(DashboardPermission.ViewAdLdsDashboard));
        if (delegated) permissions.Add(nameof(DashboardPermission.UseDelegatedPermissionsForVisibility));
        var matrix = JsonSerializer.Serialize(new Dictionary<string, List<string>>
        {
            [nameof(DashboardRole.User)] = permissions
        });
        _app = new DashboardAppFactory(activeRoles: _server)
        {
            ConfigureServices = services => services.AddSingleton<IPostConfigureOptions<ActiveRolesConfig>>(sp =>
                new PostConfigureOptions<ActiveRolesConfig>(Options.DefaultName, config =>
                {
                    config.Roles.ProtectedMatrix = sp.GetRequiredService<RolePermissionProtector>().Protect(matrix);
                    config.ServiceAccount.Username = FakeActiveRolesServer.ValidUser;
                    config.ServiceAccount.ProtectedPassword = sp.GetRequiredService<ServiceAccountSecretProtector>().Protect(FakeActiveRolesServer.ValidPassword);
                }))
        };
        var client = _app.CreateNonRedirectingClient();
        var login = new HttpRequestMessage(HttpMethod.Post, "/Login")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Username"] = FakeActiveRolesServer.ValidUser,
                ["Password"] = FakeActiveRolesServer.ValidPassword
            })
        };
        login.Headers.Accept.ParseAdd("application/json");
        var response = await client.SendAsync(login);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("/app/", await response.Content.ReadAsStringAsync());
        var cache = _app.Services.GetRequiredService<PerUserSummaryCache>();
        cache.InvalidateDirectoryFacts();
        cache.SetAdmin(FakeActiveRolesServer.ValidUser, admin);
        cache.SetRole(FakeActiveRolesServer.ValidUser, (role ?? (admin ? DashboardRole.DashboardAdministrator : DashboardRole.User)).ToString());
        return client;
    }

    private void WithPartition()
    {
        static JsonNode Reference(string name, string nc) => new JsonObject
        {
            ["distinguishedName"] = $"CN={name},CN=Partitions,{Config}", ["nCName"] = nc
        };
        var app = Reference("App", Partition);
        app["msDS-NC-Replica-Locations"] = $"CN=NTDS Settings,CN=server,CN=Servers,{Config}";
        _server.WithSearch("objectClass=crossRef",
            [Reference("Config", Config), Reference("Schema", $"CN=Schema,{Config}"), app]);
        _server.WithSearch("objectClass=domainDNS", [new JsonObject { ["name"] = "app", ["distinguishedName"] = Partition, ["objectClass"] = new JsonArray("top", "domainDNS") }]);
        _server.WithSearch("objectClass=user", [new JsonObject
        {
            ["name"] = "Alice", ["distinguishedName"] = $"CN=Alice,{Partition}", ["objectClass"] = new JsonArray("top", "user"),
            ["msDS-User-Account-Control-Computed"] = 0
        }]);
        _server.WithSearch("objectClass=group", [new JsonObject
        {
            ["name"] = "Team", ["distinguishedName"] = $"CN=Team,{Partition}", ["objectClass"] = new JsonArray("top", "group")
        }]);
    }

    private static ArPermissionModel Model(params AccessTemplateLinkModel[] links) => new()
    {
        LinksByGuid = links.ToDictionary(link => link.LinkGuid, StringComparer.OrdinalIgnoreCase),
        AccessTemplateLinkPagesComplete = true,
        ObservedLinkIdentitiesAndTrusteesValid = true
    };

    private static AccessTemplateLinkModel Grant(string sid)
    {
        var template = new AccessTemplateReadModel { Name = "AD LDS delegation", EffectiveTemplates = [] };
        template.AllowReadTargets.UnionWith(["domainDNS", "user", "group"]);
        var link = new AccessTemplateLinkModel { LinkGuid = DelegationLink, AccessTemplateName = template.Name, Template = template };
        link.TrusteeSids.Add(sid);
        return link;
    }

    /// <summary>Collects the inventory from the fake directory with the service account and publishes it as the superset.</summary>
    private async Task PublishSuperset()
    {
        var inventory = await _app!.Services.GetRequiredService<ActiveRolesService>().GetAdLdsInventoryAsync(FakeActiveRolesServer.ValidToken);
        Publish(inventory, Model());
    }

    private void Publish(AdLdsInventory inventory, ArPermissionModel model) =>
        _app!.Services.GetRequiredService<DashboardCacheHolder>()
            .Publish(new DashboardSupersetSnapshot(new DashboardSummary(), DateTimeOffset.UtcNow, inventory, model));

    private static JsonElement Item(string name, string dn, string objectClass, params string[] links)
    {
        var item = new Dictionary<string, object?>
        {
            ["name"] = name, ["distinguishedName"] = dn, ["objectClass"] = new[] { "top", objectClass },
            [SegmentAttributes.EffectiveLinksAttribute] = links.Select(link => $"CN={link},CN=AT Links,CN=Configuration").ToArray()
        };
        if (objectClass == "user") item["msDS-User-Account-Control-Computed"] = 0;
        return JsonSerializer.SerializeToElement(item);
    }

    /// <summary>App is delegated to the viewer's group (root, Alice, Team); Bob and the Other partition are not.</summary>
    private static AdLdsInventory DelegatedInventory()
    {
        static AdLdsPartitionInventory PartitionOf(string nc, string[] rootLinks, JsonElement[] users, JsonElement[] groups) => new(
            new AdLdsPartitionReference(nc, Config, []),
            new DatasetResult(users, null), new DatasetResult(groups, null),
            new DatasetResult([Item(nc[3..nc.IndexOf(',')], nc, "domainDNS", rootLinks)], null));
        return new AdLdsInventory(
        [
            PartitionOf(Partition, [DelegationLink],
                [Item("Alice", $"CN=Alice,{Partition}", "user", DelegationLink), Item("Bob", $"CN=Bob,{Partition}", "user")],
                [Item("Team", $"CN=Team,{Partition}", "group", DelegationLink)]),
            PartitionOf(Other, [],
                [Item("Carol", $"CN=Carol,{Other}", "user", DelegationLink)], [])
        ], null);
    }

    private void WithInstance(int ldapPort = 50389)
    {
        WithPartition();
        var server = $"CN=server,CN=Servers,{Config}";
        var settings = $"CN=NTDS Settings,{server}";
        _server.WithSearch("objectClass=nTDSDSA", [new JsonObject
        {
            ["distinguishedName"] = settings, ["msDS-PortLDAP"] = ldapPort, ["msDS-PortSSL"] = 50636
        }]);
        _server.WithSearch("objectClass=server", [new JsonObject
        {
            ["distinguishedName"] = server, ["dNSHostName"] = "127.0.0.1"
        }]);
    }

    private int DirectoryRequests() => _server.Requests.Count(r => r.RequestMessage.Path == "/api/objects");

    [Fact]
    public async Task Anonymous_requests_are_rejected()
    {
        _app = new DashboardAppFactory(activeRoles: _server);
        using var client = _app.CreateNonRedirectingClient();
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { });
        Assert.False(response.IsSuccessStatusCode);
        var discovery = await client.GetAsync("/api/dashboard/adlds/partitions");
        Assert.False(discovery.IsSuccessStatusCode);
        Assert.False((await client.PostAsJsonAsync("/api/diagnostics/adlds/targets", new { })).IsSuccessStatusCode);
        Assert.False((await client.PostAsJsonAsync("/api/diagnostics/adlds/run", new { })).IsSuccessStatusCode);
        Assert.False((await client.PostAsJsonAsync("/api/diagnostics/adlds/trends", new { })).IsSuccessStatusCode);
        Assert.Equal(0, DirectoryRequests());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delegated_viewer_without_visible_partitions_gets_not_found_and_no_diagnostics(bool permission)
    {
        using var client = await SignedIn(false, permission);
        Publish(DelegatedInventory(), Model(Grant("S-1-5-21-7-9999")));
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var discovery = await client.GetAsync("/api/dashboard/adlds/partitions");
        Assert.Equal(HttpStatusCode.NotFound, discovery.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/diagnostics/adlds/targets", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/diagnostics/adlds/run", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/diagnostics/adlds/trends", new { })).StatusCode);
        Assert.Equal(0, _server.Requests.Count(r => r.RequestMessage.Path == "/api/objects"
            && r.RequestMessage.Url.Contains("crossRef", StringComparison.OrdinalIgnoreCase)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delegated_viewer_sees_only_delegated_partitions_and_objects(bool permission)
    {
        using var client = await SignedIn(false, permission);
        Publish(DelegatedInventory(), Model(Grant(GroupSid)));

        var discovery = await client.GetAsync("/api/dashboard/adlds/partitions");
        Assert.Equal(HttpStatusCode.OK, discovery.StatusCode);
        using (var doc = JsonDocument.Parse(await discovery.Content.ReadAsStringAsync()))
            Assert.Equal(Partition, Assert.Single(doc.RootElement.GetProperty("partitions").EnumerateArray()).GetProperty("namingContext").GetString());

        var query = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { detailKpiKey = "AdLdsTotalUsers" });
        Assert.Equal(HttpStatusCode.OK, query.StatusCode);
        using var result = JsonDocument.Parse(await query.Content.ReadAsStringAsync());
        var root = result.RootElement;
        Assert.Equal(Partition, Assert.Single(root.GetProperty("availablePartitions").EnumerateArray()).GetProperty("namingContext").GetString());
        Assert.Equal(1, root.GetProperty("metrics").GetProperty("AdLdsTotalUsers").GetProperty("value").GetInt64());
        Assert.Equal(1, root.GetProperty("metrics").GetProperty("AdLdsTotalGroups").GetProperty("value").GetInt64());
        Assert.Equal("Alice", Assert.Single(root.GetProperty("detail").GetProperty("rows").EnumerateArray())[2].GetString());

        var hidden = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new
        {
            selectedPartitions = new[] { new { configurationNamingContext = Config, namingContext = Other } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, hidden.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/diagnostics/adlds/targets", new { })).StatusCode);
    }

    [Fact]
    public async Task Delegated_viewer_gets_an_error_when_the_superset_is_not_collected()
    {
        WithPartition();
        using var client = await SignedIn(false);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/dashboard/adlds/partitions")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { })).StatusCode);
        Assert.Equal(0, _server.Requests.Count(r => r.RequestMessage.Path == "/api/objects"
            && r.RequestMessage.Url.Contains("crossRef", StringComparison.OrdinalIgnoreCase)));
    }

    [Theory]
    [InlineData(DashboardRole.DashboardAdministrator)]
    [InlineData(DashboardRole.Auditor)]
    [InlineData(DashboardRole.User)]
    public async Task Full_visibility_role_reads_the_superset_and_obeys_performance_permission(DashboardRole role)
    {
        WithInstance();
        using var client = await SignedIn(false, role: role, delegated: false);
        await PublishSuperset();
        var before = DirectoryRequests();
        var discovery = await client.GetAsync("/api/dashboard/adlds/partitions");
        Assert.Equal(HttpStatusCode.OK, discovery.StatusCode);
        var query = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { detailKpiKey = "AdLdsTotalUsers" });
        Assert.Equal(HttpStatusCode.OK, query.StatusCode);
        Assert.Equal(before, DirectoryRequests());
        using var result = JsonDocument.Parse(await query.Content.ReadAsStringAsync());
        Assert.Equal(1, result.RootElement.GetProperty("metrics").GetProperty("AdLdsTotalUsers").GetProperty("value").GetInt64());
        var targets = await client.PostAsJsonAsync("/api/diagnostics/adlds/targets", new { });
        Assert.Equal(role == DashboardRole.DashboardAdministrator ? HttpStatusCode.OK : HttpStatusCode.Forbidden, targets.StatusCode);
        var trends = await client.PostAsJsonAsync("/api/diagnostics/adlds/trends", new { });
        Assert.Equal(role == DashboardRole.DashboardAdministrator ? HttpStatusCode.OK : HttpStatusCode.Forbidden, trends.StatusCode);
    }

    [Fact]
    public async Task Discovery_reads_partitions_from_the_superset_without_directory_requests()
    {
        WithPartition();
        using var client = await SignedIn(true);
        await PublishSuperset();
        var before = DirectoryRequests();
        var response = await client.GetAsync("/api/dashboard/adlds/partitions");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var partition = Assert.Single(doc.RootElement.GetProperty("partitions").EnumerateArray());
        Assert.Equal(Partition, partition.GetProperty("namingContext").GetString());
        Assert.Equal(Config, partition.GetProperty("configurationNamingContext").GetString());
        Assert.Equal(before, DirectoryRequests());
    }

    [Fact]
    public async Task Discovery_successfully_returns_an_empty_list_when_no_partitions_exist()
    {
        using var client = await SignedIn(true);
        await PublishSuperset();
        var response = await client.GetAsync("/api/dashboard/adlds/partitions");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Empty(doc.RootElement.GetProperty("partitions").EnumerateArray());
    }

    [Fact]
    public async Task Discovery_endpoint_reports_failure_instead_of_an_empty_list()
    {
        _server.WithSearchError("objectClass=crossRef", 500);
        using var client = await SignedIn(true);
        await PublishSuperset();
        var before = DirectoryRequests();
        var response = await client.GetAsync("/api/dashboard/adlds/partitions");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("error").GetString()));
        Assert.Equal(before, DirectoryRequests());
    }

    [Fact]
    public async Task Request_time_errors_follow_the_signed_in_users_language_on_each_request()
    {
        WithPartition();
        _server.WithSearch("objectClass=domainDNS", [new JsonObject { ["distinguishedName"] = Partition }], priority: 10);
        using var client = await SignedIn(true);
        await PublishSuperset();
        var settings = _app!.Services.GetRequiredService<UserSettingsService>();
        settings.Save(FakeActiveRolesServer.ValidUser, new UserSettings { Language = "fr" });
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var french = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var error = french.RootElement.GetProperty("availablePartitions")[0].GetProperty("nameError").GetString();
        Assert.Contains("identité de la racine", error);

        settings.Save(FakeActiveRolesServer.ValidUser, new UserSettings { Language = "en" });
        response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var english = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        error = english.RootElement.GetProperty("availablePartitions")[0].GetProperty("nameError").GetString();
        Assert.Contains("root name or identity is invalid", error);
    }

    [Fact]
    public async Task Admin_receives_selected_counts_and_detail_from_one_inventory()
    {
        WithPartition();
        using var client = await SignedIn(true);
        await PublishSuperset();
        var before = DirectoryRequests();
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new
        {
            selectedPartitions = new[] { new { configurationNamingContext = Config, namingContext = Partition } },
            detailKpiKey = "AdLdsTotalUsers"
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.Equal(Partition, root.GetProperty("availablePartitions")[0].GetProperty("namingContext").GetString());
        Assert.Equal("app", root.GetProperty("availablePartitions")[0].GetProperty("displayName").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("availablePartitions")[0].GetProperty("nameError").ValueKind);
        var metrics = root.GetProperty("metrics");
        Assert.Equal(1, metrics.GetProperty("AdLdsTotalUsers").GetProperty("value").GetInt64());
        Assert.Equal(1, metrics.GetProperty("AdLdsTotalGroups").GetProperty("value").GetInt64());
        Assert.Equal(1, metrics.GetProperty("AdLdsPartitionInstances").GetProperty("value").GetInt64());
        var source = Assert.Single(root.GetProperty("partitionSummaries").EnumerateArray());
        Assert.Equal(Partition, source.GetProperty("partition").GetProperty("namingContext").GetString());
        Assert.Equal(1, source.GetProperty("users").GetProperty("value").GetInt64());
        Assert.Equal(1, source.GetProperty("groups").GetProperty("value").GetInt64());
        var row = root.GetProperty("detail").GetProperty("rows")[0];
        Assert.Equal(new[] { Partition, Config, "Alice", $"CN=Alice,{Partition}" }, row.EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(before, DirectoryRequests());
    }

    [Fact]
    public async Task Password_chart_metrics_use_the_filtered_search_and_report_unknown_values()
    {
        WithPartition();
        _server.WithSearch("objectClass=msDS-BindProxy", [new JsonObject
        {
            ["name"] = "App", ["distinguishedName"] = $"CN=App,{Partition}",
            ["msDS-User-Account-Control-Computed"] = 0x10020, ["msDS-UserPasswordExpired"] = true
        }], priority: 30);
        using var client = await SignedIn(true);
        await PublishSuperset();
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { detailKpiKey = "AdLdsAppPasswordExpired" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var metrics = doc.RootElement.GetProperty("metrics");
        Assert.Equal(1, metrics.GetProperty("AdLdsAppPasswordExpired").GetProperty("value").GetInt64());
        Assert.Equal(1, metrics.GetProperty("AdLdsAppPasswordNeverExpires").GetProperty("value").GetInt64());
        Assert.Equal("App", doc.RootElement.GetProperty("detail").GetProperty("rows")[0][2].GetString());
        _server.WithSearchError("objectClass=msDS-BindProxy", 500, priority: 20);
        await PublishSuperset();
        response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { });
        using var failed = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        metrics = failed.RootElement.GetProperty("metrics");
        Assert.Equal(JsonValueKind.Null, metrics.GetProperty("AdLdsAppPasswordExpired").GetProperty("value").ValueKind);
        Assert.False(string.IsNullOrEmpty(metrics.GetProperty("AdLdsAppPasswordExpired").GetProperty("error").GetString()));
        Assert.Equal(1, metrics.GetProperty("AdLdsTotalUsers").GetProperty("value").GetInt64());
    }

    [Fact]
    public async Task Missing_partition_root_name_is_reported_without_hiding_user_counts()
    {
        WithPartition();
        _server.WithSearchError("objectClass=domainDNS", 500);
        using var client = await SignedIn(true);
        await PublishSuperset();
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var partition = Assert.Single(doc.RootElement.GetProperty("availablePartitions").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, partition.GetProperty("displayName").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(partition.GetProperty("nameError").GetString()));
        Assert.Equal(1, doc.RootElement.GetProperty("metrics").GetProperty("AdLdsTotalUsers").GetProperty("value").GetInt64());
    }

    [Fact]
    public async Task Chart_sources_include_only_selected_partitions()
    {
        WithPartition();
        const string other = "DC=other,DC=example";
        static JsonNode Reference(string name, string nc) => new JsonObject
        {
            ["distinguishedName"] = $"CN={name},CN=Partitions,{Config}", ["nCName"] = nc
        };
        _server.WithSearch("objectClass=crossRef",
            [Reference("Config", Config), Reference("Schema", $"CN=Schema,{Config}"), Reference("App", Partition), Reference("Other", other)]);
        using var client = await SignedIn(true);
        await PublishSuperset();
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new
        {
            selectedPartitions = new[] { new { configurationNamingContext = Config, namingContext = Partition } }
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(2, doc.RootElement.GetProperty("availablePartitions").GetArrayLength());
        var source = Assert.Single(doc.RootElement.GetProperty("partitionSummaries").EnumerateArray());
        Assert.Equal(Partition, source.GetProperty("partition").GetProperty("namingContext").GetString());
        Assert.Equal(1, source.GetProperty("users").GetProperty("value").GetInt64());
    }

    [Fact]
    public async Task Empty_selection_produces_zero_counts_without_losing_available_partitions()
    {
        WithPartition();
        using var client = await SignedIn(true);
        await PublishSuperset();
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { selectedPartitions = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(1, doc.RootElement.GetProperty("availablePartitions").GetArrayLength());
        Assert.Equal(0, doc.RootElement.GetProperty("metrics").GetProperty("AdLdsTotalUsers").GetProperty("value").GetInt64());
        Assert.Empty(doc.RootElement.GetProperty("partitionSummaries").EnumerateArray());
    }

    [Fact]
    public async Task Successful_empty_discovery_is_distinct_from_failure()
    {
        using var client = await SignedIn(true);
        await PublishSuperset();
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(0, doc.RootElement.GetProperty("availablePartitions").GetArrayLength());
        Assert.Equal(0, doc.RootElement.GetProperty("metrics").GetProperty("AdLdsPartitions").GetProperty("value").GetInt64());
    }

    [Fact]
    public async Task Diagnostics_discover_scoped_targets_and_reject_stale_or_arbitrary_requests()
    {
        WithInstance();
        using var client = await SignedIn(true);
        var targets = await client.PostAsJsonAsync("/api/diagnostics/adlds/targets", new { });
        Assert.Equal(HttpStatusCode.OK, targets.StatusCode);
        Assert.True(targets.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await targets.Content.ReadAsStringAsync());
        Assert.Equal(2, json.RootElement.GetArrayLength());
        Assert.Equal("127.0.0.1:50389 (LDAP)", json.RootElement[0].GetProperty("name").GetString());
        Assert.Equal("127.0.0.1:50636 (LDAPS)", json.RootElement[1].GetProperty("name").GetString());
        var id = json.RootElement[0].GetProperty("id").GetString();
        var empty = await client.PostAsJsonAsync("/api/diagnostics/adlds/targets", new { selectedPartitions = Array.Empty<object>() });
        Assert.Equal("[]", await empty.Content.ReadAsStringAsync());
        var stale = await client.PostAsJsonAsync("/api/diagnostics/adlds/targets", new { selectedPartitions = new[] { new { configurationNamingContext = Config, namingContext = "DC=missing" } } });
        Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/diagnostics/adlds/run", new { targetIds = Array.Empty<string>() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/diagnostics/adlds/run", new { targetIds = new[] { "arbitrary" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/diagnostics/adlds/run", new { targetIds = new[] { id }, testType = "Ping" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/diagnostics/targets?dashboard=AdLds")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/diagnostics/trends?dashboard=AdLds")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/diagnostics/run", new { dashboard = "AdLds" })).StatusCode);
    }

    [Fact]
    public async Task Trends_return_only_currently_authorized_selected_targets_and_preserve_retention()
    {
        WithInstance();
        using var client = await SignedIn(true);
        using var targets = JsonDocument.Parse(await (await client.PostAsJsonAsync("/api/diagnostics/adlds/targets", new { })).Content.ReadAsStringAsync());
        var id = targets.RootElement[0].GetProperty("id").GetString()!;
        var store = _app!.Services.GetRequiredService<PerformanceTrendStore>();
        void Record(string target, DateTimeOffset timestamp, long latency) => store.Record(DiagnosticsDashboard.AdLds, new DiagnosticsResult
        {
            CompletedUtc = timestamp,
            Probes = [new DiagnosticsProbeResult { TargetId = target, TargetName = target, ServerType = DiagnosticsServerType.AdLdsInstance, TestType = DiagnosticsTestType.TcpConnect, Status = DiagnosticsStatus.Ok, LatencyMs = latency }]
        }, TimeSpan.FromDays(1));
        Record(id, DateTimeOffset.UtcNow.AddHours(-2), 1);
        Record(id, DateTimeOffset.UtcNow, 2);
        Record("not-authorized", DateTimeOffset.UtcNow, 3);
        store.SetAdLdsSamplingFailed(true);

        var shortResponse = await client.PostAsJsonAsync("/api/diagnostics/adlds/trends", new { periodHours = 1 });
        Assert.Equal(HttpStatusCode.OK, shortResponse.StatusCode);
        Assert.True(shortResponse.Headers.CacheControl?.NoStore);
        using var shortResult = JsonDocument.Parse(await shortResponse.Content.ReadAsStringAsync());
        Assert.True(shortResult.RootElement.GetProperty("samplingFailed").GetBoolean());
        var shortSeries = Assert.Single(shortResult.RootElement.GetProperty("series").EnumerateArray());
        Assert.Equal(id, shortSeries.GetProperty("targetId").GetString());
        Assert.Equal(2, Assert.Single(shortSeries.GetProperty("samples").EnumerateArray()).GetProperty("latencyMs").GetInt64());

        var longResponse = await client.PostAsJsonAsync("/api/diagnostics/adlds/trends", new { periodHours = 24 });
        using var longResult = JsonDocument.Parse(await longResponse.Content.ReadAsStringAsync());
        Assert.Equal(2, Assert.Single(longResult.RootElement.GetProperty("series").EnumerateArray()).GetProperty("samples").GetArrayLength());
        var empty = await client.PostAsJsonAsync("/api/diagnostics/adlds/trends", new { selectedPartitions = Array.Empty<object>() });
        using var emptyResult = JsonDocument.Parse(await empty.Content.ReadAsStringAsync());
        Assert.Equal(0, emptyResult.RootElement.GetProperty("series").GetArrayLength());
        var stale = await client.PostAsJsonAsync("/api/diagnostics/adlds/trends", new { selectedPartitions = new[] { new { configurationNamingContext = Config, namingContext = "DC=missing" } } });
        Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
    }

    [Fact]
    public async Task Diagnostics_resolves_only_replicas_of_selected_partitions()
    {
        WithInstance();
        const string other = "DC=other,DC=example";
        static JsonObject Reference(string name, string nc) => new()
        {
            ["distinguishedName"] = $"CN={name},CN=Partitions,{Config}", ["nCName"] = nc
        };
        var app = Reference("App", Partition);
        app["msDS-NC-Replica-Locations"] = $"CN=NTDS Settings,CN=server,CN=Servers,{Config}";
        _server.WithSearch("objectClass=crossRef",
            [Reference("Config", Config), Reference("Schema", $"CN=Schema,{Config}"), app, Reference("Other", other)]);
        using var client = await SignedIn(true);
        var first = await client.PostAsJsonAsync("/api/diagnostics/adlds/targets", new
        {
            selectedPartitions = new[] { new { configurationNamingContext = Config, namingContext = Partition } }
        });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var json = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        Assert.Equal(2, json.RootElement.GetArrayLength());
        var invalid = await client.PostAsJsonAsync("/api/diagnostics/adlds/targets", new
        {
            selectedPartitions = new[] { new { configurationNamingContext = Config, namingContext = other } }
        });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostAsJsonAsync("/api/diagnostics/adlds/targets", new { })).StatusCode);
    }

    [Fact]
    public async Task Diagnostics_runs_a_selected_tcp_target()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            WithInstance(port);
            using var client = await SignedIn(true);
            var targets = await client.PostAsJsonAsync("/api/diagnostics/adlds/targets", new { });
            using var body = JsonDocument.Parse(await targets.Content.ReadAsStringAsync());
            var id = body.RootElement[0].GetProperty("id").GetString();
            var response = await client.PostAsJsonAsync("/api/diagnostics/adlds/run", new { targetIds = new[] { id }, testType = "TcpConnect" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var result = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var probe = Assert.Single(result.RootElement.GetProperty("probes").EnumerateArray());
            Assert.Equal("Ok", probe.GetProperty("status").GetString());
            Assert.Equal("TcpConnect", probe.GetProperty("testType").GetString());
            Assert.Equal($"127.0.0.1:{port} (LDAP)", probe.GetProperty("targetName").GetString());
            Assert.Equal(id, probe.GetProperty("targetId").GetString());
            Assert.Contains(port.ToString(), probe.GetProperty("message").GetString());
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task Diagnostics_reports_instance_search_failures()
    {
        WithInstance();
        _server.WithSearchError("objectClass=nTDSDSA", 500);
        using var client = await SignedIn(true);
        var response = await client.PostAsJsonAsync("/api/diagnostics/adlds/targets", new { });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Loss_of_admin_status_switches_subsequent_requests_to_the_delegated_projection()
    {
        WithPartition();
        using var client = await SignedIn(true);
        await PublishSuperset();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { })).StatusCode);
        var cache = _app!.Services.GetRequiredService<PerUserSummaryCache>();
        cache.InvalidateDirectoryFacts();
        cache.SetAdmin(FakeActiveRolesServer.ValidUser, false);
        cache.SetRole(FakeActiveRolesServer.ValidUser, nameof(DashboardRole.User));
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Invalid_selection_and_unknown_detail_are_rejected()
    {
        WithPartition();
        using var client = await SignedIn(true);
        await PublishSuperset();
        var invalid = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new
        {
            selectedPartitions = new[] { new { configurationNamingContext = Config, namingContext = "DC=missing" } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var unknown = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { detailKpiKey = "Unknown" });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task Discovery_failure_is_service_unavailable_and_not_a_successful_empty_result()
    {
        _server.WithSearchError("objectClass=crossRef", 500);
        using var client = await SignedIn(true);
        await PublishSuperset();
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrEmpty(doc.RootElement.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task Dataset_error_exposes_null_value_and_error_without_partial_rows()
    {
        WithPartition();
        using var client = await SignedIn(true);
        _server.WithSearchError("objectClass=user", 500);
        await PublishSuperset();
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { detailKpiKey = "AdLdsTotalUsers" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var users = doc.RootElement.GetProperty("metrics").GetProperty("AdLdsTotalUsers");
        Assert.Equal(JsonValueKind.Null, users.GetProperty("value").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(users.GetProperty("error").GetString()));
        Assert.Equal(0, doc.RootElement.GetProperty("detail").GetProperty("rows").GetArrayLength());
        Assert.Equal(1, doc.RootElement.GetProperty("metrics").GetProperty("AdLdsTotalGroups").GetProperty("value").GetInt64());
        var source = Assert.Single(doc.RootElement.GetProperty("partitionSummaries").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, source.GetProperty("users").GetProperty("value").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(source.GetProperty("users").GetProperty("error").GetString()));
        Assert.Equal(1, source.GetProperty("groups").GetProperty("value").GetInt64());
    }

    public void Dispose()
    {
        _app?.Dispose();
        _server.Dispose();
    }
}
