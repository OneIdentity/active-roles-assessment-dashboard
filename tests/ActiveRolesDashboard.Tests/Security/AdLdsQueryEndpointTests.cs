using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActiveRolesDashboard.Models;
using ActiveRolesDashboard.Services;
using ActiveRolesDashboard.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ActiveRolesDashboard.Tests.Security;

public class AdLdsQueryEndpointTests : IDisposable
{
    private const string Config = "CN=Configuration,CN={11111111-1111-1111-1111-111111111111}";
    private const string Partition = "DC=app,DC=example";
    private readonly FakeActiveRolesServer _server = new FakeActiveRolesServer().WithHealthyDefaults();
    private DashboardAppFactory? _app;

    private async Task<HttpClient> SignedIn(bool admin, bool permission = true)
    {
        var matrix = JsonSerializer.Serialize(new Dictionary<string, List<string>>
        {
            [nameof(DashboardRole.User)] = permission ? [nameof(DashboardPermission.ViewAdLdsDashboard)] : []
        });
        _app = new DashboardAppFactory(activeRoles: _server)
        {
            ConfigureServices = services => services.AddSingleton<IPostConfigureOptions<ActiveRolesConfig>>(sp =>
                new PostConfigureOptions<ActiveRolesConfig>(Options.DefaultName,
                    config => config.Roles.ProtectedMatrix = sp.GetRequiredService<RolePermissionProtector>().Protect(matrix)))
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
        cache.SetRole(FakeActiveRolesServer.ValidUser, admin ? nameof(DashboardRole.DashboardAdministrator) : nameof(DashboardRole.User));
        return client;
    }

    private void WithPartition()
    {
        static JsonNode Reference(string name, string nc) => new JsonObject
        {
            ["distinguishedName"] = $"CN={name},CN=Partitions,{Config}", ["nCName"] = nc
        };
        _server.WithSearch("objectClass=crossRef",
            [Reference("Config", Config), Reference("Schema", $"CN=Schema,{Config}"), Reference("App", Partition)]);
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

    private int DirectoryRequests() => _server.Requests.Count(r => r.RequestMessage.Path == "/api/objects");

    [Fact]
    public async Task Anonymous_requests_are_rejected()
    {
        _app = new DashboardAppFactory(activeRoles: _server);
        using var client = _app.CreateNonRedirectingClient();
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { });
        Assert.False(response.IsSuccessStatusCode);
        Assert.Equal(0, DirectoryRequests());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Non_admin_is_denied_even_with_view_permission(bool permission)
    {
        using var client = await SignedIn(false, permission);
        var before = DirectoryRequests();
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(before, DirectoryRequests());
    }

    [Fact]
    public async Task Admin_receives_selected_counts_and_detail_from_one_inventory()
    {
        WithPartition();
        using var client = await SignedIn(true);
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
        var metrics = root.GetProperty("metrics");
        Assert.Equal(1, metrics.GetProperty("AdLdsTotalUsers").GetProperty("value").GetInt64());
        Assert.Equal(1, metrics.GetProperty("AdLdsTotalGroups").GetProperty("value").GetInt64());
        var row = root.GetProperty("detail").GetProperty("rows")[0];
        Assert.Equal(new[] { Partition, Config, "Alice", $"CN=Alice,{Partition}" }, row.EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(3, DirectoryRequests() - before);
    }

    [Fact]
    public async Task Empty_selection_produces_zero_counts_without_losing_available_partitions()
    {
        WithPartition();
        using var client = await SignedIn(true);
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { selectedPartitions = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(1, doc.RootElement.GetProperty("availablePartitions").GetArrayLength());
        Assert.Equal(0, doc.RootElement.GetProperty("metrics").GetProperty("AdLdsTotalUsers").GetProperty("value").GetInt64());
    }

    [Fact]
    public async Task Successful_empty_discovery_is_distinct_from_failure()
    {
        using var client = await SignedIn(true);
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(0, doc.RootElement.GetProperty("availablePartitions").GetArrayLength());
        Assert.Equal(0, doc.RootElement.GetProperty("metrics").GetProperty("AdLdsPartitions").GetProperty("value").GetInt64());
    }

    [Fact]
    public async Task Loss_of_admin_status_blocks_subsequent_requests()
    {
        WithPartition();
        using var client = await SignedIn(true);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { })).StatusCode);
        var cache = _app!.Services.GetRequiredService<PerUserSummaryCache>();
        cache.InvalidateDirectoryFacts();
        cache.SetAdmin(FakeActiveRolesServer.ValidUser, false);
        cache.SetRole(FakeActiveRolesServer.ValidUser, nameof(DashboardRole.User));
        var before = DirectoryRequests();
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(before, DirectoryRequests());
    }

    [Fact]
    public async Task Invalid_selection_and_unknown_detail_are_rejected()
    {
        WithPartition();
        using var client = await SignedIn(true);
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
        var response = await client.PostAsJsonAsync("/api/dashboard/adlds/query", new { detailKpiKey = "AdLdsTotalUsers" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var users = doc.RootElement.GetProperty("metrics").GetProperty("AdLdsTotalUsers");
        Assert.Equal(JsonValueKind.Null, users.GetProperty("value").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(users.GetProperty("error").GetString()));
        Assert.Equal(0, doc.RootElement.GetProperty("detail").GetProperty("rows").GetArrayLength());
        Assert.Equal(1, doc.RootElement.GetProperty("metrics").GetProperty("AdLdsTotalGroups").GetProperty("value").GetInt64());
    }

    public void Dispose()
    {
        _app?.Dispose();
        _server.Dispose();
    }
}
