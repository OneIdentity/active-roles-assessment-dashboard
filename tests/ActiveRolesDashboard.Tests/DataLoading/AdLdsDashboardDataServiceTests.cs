using System.Security.Claims;
using System.Text.Json.Nodes;
using ActiveRolesDashboard.Models;
using ActiveRolesDashboard.Services;
using ActiveRolesDashboard.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;

namespace ActiveRolesDashboard.Tests.DataLoading;

public class AdLdsDashboardDataServiceTests : IDisposable
{
    private const string Config = "CN=Configuration,CN={11111111-1111-1111-1111-111111111111}";
    private const string Partition = "DC=app,DC=example";
    private readonly FakeActiveRolesServer _server = new FakeActiveRolesServer().WithHealthyDefaults();
    private readonly DashboardAppFactory _factory;

    public AdLdsDashboardDataServiceTests() => _factory = new DashboardAppFactory(activeRoles: _server);

    private DashboardDataService Data => _factory.Services.GetRequiredService<DashboardDataService>();
    private DashboardCacheHolder Cache => _factory.Services.GetRequiredService<DashboardCacheHolder>();
    private PerUserSummaryCache UserCache => _factory.Services.GetRequiredService<PerUserSummaryCache>();

    private static DashboardAccess Access(bool admin, bool permission, bool delegated = false, bool performance = false)
    {
        var permissions = new HashSet<DashboardPermission>();
        if (permission) permissions.Add(DashboardPermission.ViewAdLdsDashboard);
        if (delegated) permissions.Add(DashboardPermission.UseDelegatedPermissionsForVisibility);
        if (performance) permissions.Add(DashboardPermission.RunAdLdsPerformanceTests);
        return new DashboardAccess { IsActiveRolesAdmin = admin, Permissions = permissions };
    }

    private static DefaultHttpContext Http(bool token = true)
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "TEST\\alice")], "Test")),
            Session = new DashboardDataServiceTests.InMemorySession()
        };
        if (token) http.Session.SetString("AccessToken", FakeActiveRolesServer.ValidToken);
        return http;
    }

    private void WithPartition()
    {
        static JsonNode Reference(string name, string nc) => new JsonObject
        {
            ["distinguishedName"] = $"CN={name},CN=Partitions,{Config}",
            ["nCName"] = nc
        };
        _server.WithSearch("objectClass=crossRef",
            [Reference("Config", Config), Reference("Schema", $"CN=Schema,{Config}"), Reference("App", Partition)], 1);
        _server.WithSearch("objectClass=user", [new JsonObject
        {
            ["name"] = "Alice", ["distinguishedName"] = $"CN=Alice,{Partition}",
            ["msDS-User-Account-Control-Computed"] = 0
        }]);
        _server.WithSearch("objectClass=group", [new JsonObject
        {
            ["name"] = "Team", ["distinguishedName"] = $"CN=Team,{Partition}"
        }]);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    public async Task Unauthorized_callers_never_collect_inventory(bool admin, bool permission, bool delegated)
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Data.LoadAdLdsInventoryAsync(Http(), Access(admin, permission, delegated)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Data.LoadAdLdsPartitionsAsync(Http(), Access(admin, permission, delegated)));
        Assert.Empty(_server.Requests.Where(r => r.RequestMessage.Path == "/api/objects"));
        Assert.Null(Cache.Current);
        Assert.Null(UserCache.GetSummary("TEST\\alice"));
    }

    [Fact]
    public async Task Missing_session_token_does_not_trigger_a_service_account_fallback()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Data.LoadAdLdsInventoryAsync(Http(false), Access(true, true)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Data.LoadAdLdsPartitionsAsync(Http(false), Access(true, true)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Data.LoadAdLdsInstancesAsync(Http(false), Access(true, true, performance: true), []));
        Assert.Empty(_server.Requests);
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    public async Task Instance_resolution_requires_full_visibility_view_and_performance_permission(bool admin, bool view, bool performance, bool delegated)
    {
        var partitions = new[] { new AdLdsPartitionReference(Partition, Config, ["CN=NTDS Settings,CN=server," + Config]) };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Data.LoadAdLdsInstancesAsync(Http(), Access(admin, view, delegated, performance), partitions));
        Assert.Empty(_server.Requests.Where(r => r.RequestMessage.Path == "/api/objects"));
    }

    [Fact]
    public async Task Full_visibility_non_admin_does_not_fall_back_to_the_session_if_service_account_is_missing()
    {
        WithPartition();
        _factory.Services.GetRequiredService<IOptionsMonitor<ActiveRolesConfig>>().CurrentValue.ServiceAccount.Username = string.Empty;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Data.LoadAdLdsInventoryAsync(Http(), Access(false, true)));
        Assert.Empty(_server.Requests.Where(r => r.RequestMessage.Path == "/api/objects"));
    }

    [Fact]
    public async Task Discovery_uses_the_session_token_not_a_service_account_token()
    {
        const string callerToken = "caller-specific-test-token";
        _server.WithSearchError("objectClass=crossRef", 401);
        _server.Server.Given(Request.Create().WithPath("/api/objects").UsingGet()
                .WithHeader("Authorization", $"Bearer {callerToken}"))
            .AtPriority(1)
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json")
                .WithBody("{\"items\":[]}"));
        var http = Http();
        http.Session.SetString("AccessToken", callerToken);

        var inventory = await Data.LoadAdLdsInventoryAsync(http, Access(true, true));

        Assert.Null(inventory.DiscoveryError);
        Assert.Empty(inventory.Partitions);
        Assert.Single(_server.Requests.Where(r => r.RequestMessage.Path == "/api/objects"));
    }

    [Fact]
    public async Task Admin_loads_and_projects_the_caller_scoped_inventory_without_using_the_shared_cache()
    {
        WithPartition();
        var inventory = await Data.LoadAdLdsInventoryAsync(Http(), Access(true, true));
        var metrics = AdLdsKpiProjection.Create(inventory, [new(Config, Partition)]);

        Assert.Null(inventory.DiscoveryError);
        Assert.Equal(1, metrics["AdLdsPartitions"].Result.Value);
        Assert.Equal(1, metrics["AdLdsTotalUsers"].Result.Value);
        Assert.Equal(1, metrics["AdLdsEnabledUsers"].Result.Value);
        Assert.Equal(1, metrics["AdLdsTotalGroups"].Result.Value);
        Assert.Equal(new[] { Partition, Config, "Alice", $"CN=Alice,{Partition}" }, Assert.Single(metrics["AdLdsTotalUsers"].Table.Rows));
        Assert.Equal(7, _server.Requests.Count(r => r.RequestMessage.Path == "/api/objects"));
        Assert.Null(Cache.Current);
        Assert.Null(UserCache.GetSummary("TEST\\alice"));
    }

    [Fact]
    public async Task Discovery_failure_stays_unavailable_instead_of_becoming_an_empty_inventory()
    {
        _server.WithSearchError("objectClass=crossRef", 500);
        var inventory = await Data.LoadAdLdsInventoryAsync(Http(), Access(true, true));
        Assert.NotNull(inventory.DiscoveryError);
        Assert.All(AdLdsKpiProjection.Create(inventory).Values, metric => Assert.NotNull(metric.Result.Error));
        Assert.Single(_server.Requests.Where(r => r.RequestMessage.Path == "/api/objects"));
    }

    public void Dispose()
    {
        _factory.Dispose();
        _server.Dispose();
    }
}
