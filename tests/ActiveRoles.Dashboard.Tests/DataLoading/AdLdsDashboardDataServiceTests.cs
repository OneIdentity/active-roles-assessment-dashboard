using System.Security.Claims;
using System.Text.Json.Nodes;
using ActiveRoles.Dashboard.Collection;
using ActiveRoles.Dashboard.Connector;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.AdLds;
using ActiveRoles.Dashboard.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;

namespace ActiveRoles.Dashboard.Tests.DataLoading;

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

    private async Task<AdLdsInventory> PublishSuperset()
    {
        var inventory = await _factory.Services.GetRequiredService<ActiveRolesService>().GetAdLdsInventoryAsync(FakeActiveRolesServer.ValidToken);
        Cache.Publish(new DashboardSupersetSnapshot(new DashboardSummary(), DateTimeOffset.UtcNow, inventory));
        return inventory;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Full_visibility_without_view_permission_never_reads_the_superset(bool admin)
    {
        WithPartition();
        await PublishSuperset();
        var before = _server.Requests.Count;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Data.LoadAdLdsInventoryAsync(Http(), Access(admin, false)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Data.LoadAdLdsPartitionsAsync(Http(), Access(admin, false)));
        Assert.Equal(before, _server.Requests.Count);
        Assert.Null(UserCache.GetSummary("TEST\\alice"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Cold_superset_is_an_error_and_never_collects_on_demand(bool admin, bool delegated)
    {
        WithPartition();
        var inventory = await Data.LoadAdLdsInventoryAsync(Http(), Access(admin, true, delegated));
        Assert.False(string.IsNullOrWhiteSpace(inventory.DiscoveryError));
        Assert.Empty(inventory.Partitions);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Superset_without_ad_lds_inventory_is_an_error()
    {
        Cache.Publish(new DashboardSupersetSnapshot(new DashboardSummary(), DateTimeOffset.UtcNow));
        var inventory = await Data.LoadAdLdsInventoryAsync(Http(), Access(true, true));
        Assert.False(string.IsNullOrWhiteSpace(inventory.DiscoveryError));
        Assert.Empty(_server.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Full_visibility_receives_the_unfiltered_superset_without_directory_requests(bool admin)
    {
        WithPartition();
        var published = await PublishSuperset();
        var before = _server.Requests.Count;

        var inventory = await Data.LoadAdLdsInventoryAsync(Http(false), Access(admin, true));
        var metrics = AdLdsKpiProjection.Create(inventory, [new(Config, Partition)]);

        Assert.Same(published, inventory);
        Assert.Equal(1, metrics["AdLdsPartitions"].Result.Value);
        Assert.Equal(1, metrics["AdLdsTotalUsers"].Result.Value);
        Assert.Equal(1, metrics["AdLdsEnabledUsers"].Result.Value);
        Assert.Equal(1, metrics["AdLdsTotalGroups"].Result.Value);
        Assert.Equal(new[] { Partition, Config, "Alice", $"CN=Alice,{Partition}" }, Assert.Single(metrics["AdLdsTotalUsers"].Table.Rows));
        Assert.Equal(before, _server.Requests.Count);
        Assert.Null(UserCache.GetSummary("TEST\\alice"));
    }

    [Fact]
    public async Task Delegated_viewer_without_a_resolved_identity_fails_closed()
    {
        WithPartition();
        await PublishSuperset();
        _factory.Services.GetRequiredService<IOptionsMonitor<ActiveRolesConfig>>().CurrentValue.ServiceAccount.Username = string.Empty;
        _factory.Services.GetRequiredService<ServiceAccountTokenProvider>().Invalidate();
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Data.LoadAdLdsInventoryAsync(Http(), Access(false, false, delegated: true)));
    }

    [Fact]
    public async Task Superset_discovery_failure_stays_unavailable_instead_of_becoming_an_empty_inventory()
    {
        _server.WithSearchError("objectClass=crossRef", 500);
        await PublishSuperset();
        var inventory = await Data.LoadAdLdsInventoryAsync(Http(), Access(true, true));
        Assert.NotNull(inventory.DiscoveryError);
        Assert.All(AdLdsKpiProjection.Create(inventory).Values, metric => Assert.NotNull(metric.Result.Error));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    public async Task Unauthorized_callers_never_run_live_diagnostics_discovery(bool admin, bool permission, bool delegated)
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Data.LoadAdLdsPartitionsAsync(Http(), Access(admin, permission, delegated)));
        Assert.Empty(_server.Requests.Where(r => r.RequestMessage.Path == "/api/objects"));
    }

    [Fact]
    public async Task Missing_session_token_does_not_trigger_a_service_account_fallback()
    {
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
        await Assert.ThrowsAsync<InvalidOperationException>(() => Data.LoadAdLdsPartitionsAsync(Http(), Access(false, true)));
        Assert.Empty(_server.Requests.Where(r => r.RequestMessage.Path == "/api/objects"));
    }

    [Fact]
    public async Task Diagnostics_discovery_uses_the_session_token_not_a_service_account_token()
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

        var discovery = await Data.LoadAdLdsPartitionsAsync(http, Access(true, true));

        Assert.Null(discovery.Error);
        Assert.Empty(discovery.Partitions);
        Assert.Single(_server.Requests.Where(r => r.RequestMessage.Path == "/api/objects"));
    }

    public void Dispose()
    {
        _factory.Dispose();
        _server.Dispose();
    }
}
