using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Tests.Security;

/// <summary>
/// Signed-in integration coverage for the DrillDown API, the GroupTree Razor Page and the
/// dashboard view endpoint, driven through the real /Login flow against the fake Active Roles API.
/// </summary>
[Trait("Stage", "Security")]
public class DrillDownGroupTreeAndViewTests : IDisposable
{
    private readonly FakeActiveRolesServer _server = new FakeActiveRolesServer().WithHealthyDefaults();
    private DashboardAppFactory? _app;

    private DashboardAppFactory App(params DashboardPermission[] userPermissions)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, List<string>>
        {
            [nameof(DashboardRole.User)] = userPermissions.Select(p => p.ToString()).ToList()
        });

        _app = new DashboardAppFactory(activeRoles: _server)
        {
            ConfigureServices = services => services.AddSingleton<IPostConfigureOptions<ActiveRolesConfig>>(sp =>
                new PostConfigureOptions<ActiveRolesConfig>(Options.DefaultName,
                    c => c.Roles.ProtectedMatrix = sp.GetRequiredService<RolePermissionProtector>().Protect(json)))
        };
        return _app;
    }

    private static async Task<HttpClient> SignedIn(DashboardAppFactory app)
    {
        var client = app.CreateNonRedirectingClient();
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
        Assert.Contains("/app/", await response.Content.ReadAsStringAsync());

        app.Services.GetRequiredService<PerUserSummaryCache>()
            .SetSummary(FakeActiveRolesServer.ValidUser, JsonSerializer.Serialize(new DashboardSummary()));
        return client;
    }

    private static async Task<JsonElement> GetJson(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    private static JsonObject Obj(params (string Key, JsonNode? Value)[] props)
    {
        var o = new JsonObject();
        foreach (var (k, v) in props) o[k] = v;
        return o;
    }

    // ---------------------------------------------------------------- DrillDown

    [Fact]
    public async Task DrillDown_access_templates_maps_backend_items()
    {
        _server.WithSearch("objectClass=edsAccessTemplate", [
            Obj(("name", "AT One"), ("distinguishedName", "CN=AT One,CN=Access Templates,CN=Configuration"), ("objectGuid", "11111111-0000-0000-0000-000000000001")),
            Obj(("name", "AT Two"), ("distinguishedName", "CN=AT Two,CN=Access Templates,CN=Configuration"), ("objectGuid", "11111111-0000-0000-0000-000000000002"))
        ]);
        using var client = await SignedIn(App());

        var json = await GetJson(client, "/api/DrillDown/accesstemplates");

        Assert.Equal(2, json.GetProperty("totalCount").GetInt32());
        var names = json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()).ToList();
        Assert.Equal(["AT One", "AT Two"], names);
    }

    [Fact]
    public async Task DrillDown_empty_access_templates_returns_only_templates_without_aces()
    {
        _server.WithSearch("objectClass=edsAccessTemplate", [
            Obj(("name", "Empty AT"), ("distinguishedName", "CN=Empty AT,CN=Access Templates,CN=Configuration")),
            Obj(("name", "Full AT"), ("distinguishedName", "CN=Full AT,CN=Access Templates,CN=Configuration"), ("edsaATEList", new JsonArray("A;RP;;")))
        ]);
        using var client = await SignedIn(App());

        var json = await GetJson(client, "/api/DrillDown/emptyaccesstemplates");

        Assert.Equal(1, json.GetProperty("totalCount").GetInt32());
        Assert.Equal("Empty AT", json.GetProperty("items")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task DrillDown_backend_failure_is_reported_as_error_not_exception()
    {
        _server.WithSearchError("objectClass=edsAccessTemplate", 500);
        using var client = await SignedIn(App());

        var json = await GetJson(client, "/api/DrillDown/accesstemplates");

        Assert.StartsWith("No data", json.GetProperty("error").GetString());
        Assert.Equal(0, json.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task DrillDown_details_passes_through_object_and_reports_missing_object()
    {
        const string guid = "22222222-0000-0000-0000-000000000001";
        _server.WithObject(guid, Obj(("name", "Detail Object"), ("objectGUID", guid)));
        using var client = await SignedIn(App());

        var found = await GetJson(client, $"/api/DrillDown/details/{guid}");
        Assert.Equal("Detail Object", found.GetProperty("name").GetString());

        var missing = await GetJson(client, "/api/DrillDown/details/22222222-0000-0000-0000-000000000099");
        Assert.Equal("No data", missing.GetProperty("error").GetString());
    }

    // ---------------------------------------------------------------- GroupTree

    [Fact]
    public async Task GroupTree_anonymous_is_redirected_to_login()
    {
        using var client = App().CreateNonRedirectingClient();

        var response = await client.GetAsync("/GroupTree?group=Admins");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Login", response.Headers.Location!.OriginalString, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GroupTree_resolves_group_and_renders_root()
    {
        _server.WithSearch("objectClass=group)(|(name=", [
            Obj(("name", "Admins"), ("distinguishedName", "CN=Admins,OU=Groups,DC=test,DC=local"))
        ]);
        using var client = await SignedIn(App());

        var response = await client.GetAsync("/GroupTree?group=Admins");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("id=\"tree-root\"", html);
        Assert.Contains("data-dn=\"CN=Admins,OU=Groups,DC=test,DC=local\"", html);
        Assert.Contains(_server.Requests, r => r.RequestMessage.Query?.TryGetValue("filter", out var f) == true
            && f.Any(v => v.Contains("name=Admins")));
    }

    [Fact]
    public async Task GroupTree_unknown_group_renders_without_tree()
    {
        using var client = await SignedIn(App());

        var response = await client.GetAsync("/GroupTree?group=DoesNotExist");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("id=\"tree-root\"", html);
    }

    private const string GroupA = "CN=GroupA,OU=Groups,DC=test,DC=local";
    private const string GroupB = "CN=GroupB,OU=Groups,DC=test,DC=local";
    private const string UserU = "CN=UserU,OU=Users,DC=test,DC=local";

    private void WithGroupAMembers()
    {
        // Base-scope read of GroupA's members; GroupA contains itself to form a cycle.
        _server.WithSearch("(objectClass=*)", [Obj(("member", new JsonArray(UserU, GroupB, GroupA)))], priority: 60);
        _server.WithSearch("(|(distinguishedName=", [
            Obj(("name", "UserU"), ("distinguishedName", UserU), ("objectClass", new JsonArray("top", "person", "user"))),
            Obj(("name", "GroupB"), ("distinguishedName", GroupB), ("objectClass", new JsonArray("top", "group"))),
            Obj(("name", "GroupA"), ("distinguishedName", GroupA), ("objectClass", new JsonArray("top", "group")))
        ], priority: 30);
    }

    [Fact]
    public async Task GroupTree_expand_renders_members_and_marks_cycle()
    {
        WithGroupAMembers();
        using var client = await SignedIn(App());

        var response = await client.GetAsync($"/GroupTree?handler=Expand&dn={Uri.EscapeDataString(GroupA)}&depth=0");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("UserU", html);
        Assert.Contains($"data-dn=\"{GroupB}\"", html);
        Assert.DoesNotContain($"data-dn=\"{GroupA}\"", html);
        Assert.Contains("tree-note", html);
        Assert.True(html.IndexOf("GroupB", StringComparison.Ordinal) < html.IndexOf("UserU", StringComparison.Ordinal), "groups are listed first");
    }

    [Fact]
    public async Task GroupTree_expand_at_depth_cap_does_not_offer_further_expansion()
    {
        WithGroupAMembers();
        using var client = await SignedIn(App());

        var response = await client.GetAsync($"/GroupTree?handler=Expand&dn={Uri.EscapeDataString(GroupA)}&depth=1000");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("GroupB", html);
        Assert.DoesNotContain("class=\"tree-toggle\"", html);
    }

    [Fact]
    public async Task GroupTree_expand_group_without_members_renders_empty_message()
    {
        using var client = await SignedIn(App());

        var response = await client.GetAsync($"/GroupTree?handler=Expand&dn={Uri.EscapeDataString(GroupA)}&depth=0");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("gt-message", html);
        Assert.DoesNotContain("group-tree-item", html);
    }

    // ---------------------------------------------------------------- dashboard view

    [Fact]
    public async Task Dashboard_view_overview_is_returned()
    {
        using var client = await SignedIn(App());

        var json = await GetJson(client, "/api/dashboard/view/Overview");

        Assert.Equal("Overview", json.GetProperty("key").GetString());
        Assert.Equal(JsonValueKind.Array, json.GetProperty("categories").ValueKind);
    }

    [Fact]
    public async Task Dashboard_view_unknown_key_is_not_found()
    {
        using var client = await SignedIn(App());

        var response = await client.GetAsync("/api/dashboard/view/NoSuchDashboard");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Dashboard_view_permitted_dashboard_returns_its_categories()
    {
        using var client = await SignedIn(App(DashboardPermission.ViewActiveDirectoryDashboard));

        var json = await GetJson(client, "/api/dashboard/view/ActiveDirectory");

        Assert.Equal("ActiveDirectory", json.GetProperty("key").GetString());
        Assert.Equal(DashboardInfo.All.Single(d => d.Key == "ActiveDirectory").Title, json.GetProperty("title").GetString());
        Assert.NotEqual(0, json.GetProperty("categories").GetArrayLength());
    }

    [Theory]
    [InlineData("ActiveRoles", DashboardPermission.ViewActiveDirectoryDashboard)]
    [InlineData("ActiveDirectory", DashboardPermission.ViewActiveRolesDashboard)]
    public async Task Dashboard_view_without_permission_is_not_found(string key, DashboardPermission otherPermission)
    {
        using var client = await SignedIn(App(otherPermission));

        var response = await client.GetAsync($"/api/dashboard/view/{key}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Licensing_source_classification_is_separate_from_existing_dashboard_figures()
    {
        const string id = "11111111-1111-1111-1111-111111111111";
        var app = App(DashboardPermission.ViewLicensingDashboard);
        using var client = await SignedIn(app);
        var statistics = new ManagedObjectSummary { DataPoints = [new()
        {
            RunTime = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc),
            Items =
            [
                new() { Category = "Domain", SourceGuid = id, DisplayName = "Test domain", Count = 10, CollectionFailure = "false", CountsValid = true },
                new() { Category = "Partition", SourceGuid = id, DisplayName = "LDS", Count = 7, CollectionFailure = "false", CountsValid = true },
                new() { Category = "Azure", SourceGuid = id, DisplayName = "Tenant", Count = 9, CloudOnlyCount = 3, HybridCount = 4, GuestCount = 2, CollectionFailure = "false", CountsValid = true }
            ]
        }] };
        app.Services.GetRequiredService<PerUserSummaryCache>().SetSummary(FakeActiveRolesServer.ValidUser,
            JsonSerializer.Serialize(new DashboardSummary { ManagedObjects = statistics }));
        var settings = app.Services.GetRequiredService<IOptionsMonitor<ActiveRolesConfig>>().CurrentValue.Licensing;
        var before = (await GetJson(client, "/api/dashboard/view/Licensing")).GetProperty("licensing");
        Assert.Equal(10, before.GetProperty("sourceBreakdown").GetProperty("included").GetProperty("domain").GetInt32());

        settings.ExcludedSources[$"Domain.{id}"] = "Test domain";
        settings.ExcludedSources[$"Partition.{id}"] = "LDS";
        var after = (await GetJson(client, "/api/dashboard/view/Licensing")).GetProperty("licensing");
        var breakdown = after.GetProperty("sourceBreakdown");
        Assert.True(breakdown.GetProperty("available").GetBoolean());
        Assert.Equal(0, breakdown.GetProperty("included").GetProperty("domain").GetInt32());
        Assert.Equal(10, breakdown.GetProperty("excluded").GetProperty("domain").GetInt32());
        Assert.Equal(7, breakdown.GetProperty("excluded").GetProperty("partition").GetInt32());
        Assert.Equal(3, breakdown.GetProperty("included").GetProperty("cloudOnly").GetInt32());
        Assert.Equal(4, breakdown.GetProperty("included").GetProperty("hybrid").GetInt32());
        Assert.Equal(2, breakdown.GetProperty("included").GetProperty("guest").GetInt32());
        Assert.False(breakdown.TryGetProperty("sources", out _));
        foreach (var property in new[] { "trendLabels", "trend", "thresholds", "overThreshold", "composition", "excluded" })
            Assert.Equal(before.GetProperty(property).GetRawText(), after.GetProperty(property).GetRawText());

        settings.ExcludedSources[$"Azure.{id}"] = "Tenant";
        var tenant = (await GetJson(client, "/api/dashboard/view/Licensing")).GetProperty("licensing").GetProperty("sourceBreakdown");
        Assert.Equal(0, tenant.GetProperty("included").GetProperty("hybrid").GetInt32());
        Assert.Equal(4, tenant.GetProperty("excluded").GetProperty("hybrid").GetInt32());
        Assert.False(tenant.TryGetProperty("sources", out _));

        foreach (var dimension in new[] { "Domain", "Tenant" })
        {
            using var content = new StringContent($"{{\"dimension\":\"{dimension}\",\"segments\":[]}}", System.Text.Encoding.UTF8, "application/json");
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/dashboard/segment", content)).StatusCode);
        }
        var filtered = (await GetJson(client, "/api/dashboard/view/Licensing")).GetProperty("licensing").GetProperty("sourceBreakdown");
        Assert.Equal(tenant.GetRawText(), filtered.GetRawText());

        settings.ExcludedSources["Domain.22222222-2222-2222-2222-222222222222"] = "Missing source";
        var unavailable = (await GetJson(client, "/api/dashboard/view/Licensing")).GetProperty("licensing").GetProperty("sourceBreakdown");
        Assert.False(unavailable.GetProperty("available").GetBoolean());
        Assert.Equal(JsonValueKind.Null, unavailable.GetProperty("included").ValueKind);
        Assert.Equal(JsonValueKind.Null, unavailable.GetProperty("excluded").ValueKind);
        Assert.False(unavailable.TryGetProperty("sources", out _));
        Assert.DoesNotContain("Missing source", unavailable.GetRawText());
    }

    [Fact]
    public async Task Licensing_source_selection_updates_global_licensing_kpis_without_changing_operational_kpis()
    {
        var app = App(DashboardPermission.ViewLicensingDashboard);
        using var client = await SignedIn(app);
        var summary = Definitions.LicensingIdentityCalculatorTests.Pair();
        summary.EnabledUsers = new() { TotalCount = 1, Items = [new() { Enabled = true, IsManaged = true, Domain = "TEST" }] };
        app.Services.GetRequiredService<PerUserSummaryCache>().SetSummary(FakeActiveRolesServer.ValidUser, JsonSerializer.Serialize(summary));
        var before = await GetJson(client, "/api/dashboard/view/Licensing");
        var current = before.GetProperty("licensing").GetProperty("currentCount");
        Assert.True(current.GetProperty("available").GetBoolean());
        Assert.Equal(8, current.GetProperty("total").GetInt64());
        Assert.Equal(1, current.GetProperty("correlated").GetInt64());

        app.Services.GetRequiredService<IOptionsMonitor<ActiveRolesConfig>>().CurrentValue.Licensing.ExcludedSources
            [$"Domain.{Definitions.LicensingIdentityCalculatorTests.DomainId}"] = "Test";
        var after = await GetJson(client, "/api/dashboard/view/Licensing");
        Assert.Equal(1, after.GetProperty("licensing").GetProperty("currentCount").GetProperty("entra").GetInt64());
        Assert.Equal(0, after.GetProperty("licensing").GetProperty("currentCount").GetProperty("domain").GetInt64());
        var licensingCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "LicensingClassifications", "LicensingEstimate", "LicensingDiagnostics", "LicensingSourceStatistics" };
        var beforeOperational = before.GetProperty("categories").EnumerateArray()
            .Where(category => !licensingCategories.Contains(category.GetProperty("key").GetString()!)).Select(category => category.GetRawText());
        var afterOperational = after.GetProperty("categories").EnumerateArray()
            .Where(category => !licensingCategories.Contains(category.GetProperty("key").GetString()!)).Select(category => category.GetRawText());
        Assert.Equal(beforeOperational, afterOperational);
        var afterClasses = after.GetProperty("categories").EnumerateArray()
            .Single(category => category.GetProperty("key").GetString() == "LicensingClassifications").GetProperty("kpis");
        Assert.Equal(0, afterClasses.EnumerateArray().Single(kpi => kpi.GetProperty("key").GetString() == "LicensingHybrid").GetProperty("count").GetInt32());
        Assert.Equal(1, afterClasses.EnumerateArray().Single(kpi => kpi.GetProperty("key").GetString() == "LicensingHybridOther").GetProperty("count").GetInt32());
        foreach (var property in new[] { "trendLabels", "trend", "thresholds", "overThreshold", "composition", "excluded" })
            Assert.Equal(before.GetProperty("licensing").GetProperty(property).GetRawText(), after.GetProperty("licensing").GetProperty(property).GetRawText());

        foreach (var dimension in new[] { "Domain", "Tenant" })
        {
            using var content = new StringContent($"{{\"dimension\":\"{dimension}\",\"segments\":[]}}", System.Text.Encoding.UTF8, "application/json");
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/dashboard/segment", content)).StatusCode);
        }
        var filtered = await GetJson(client, "/api/dashboard/view/Licensing");
        Assert.Equal(after.GetProperty("licensing").GetProperty("currentCount").GetRawText(),
            filtered.GetProperty("licensing").GetProperty("currentCount").GetRawText());
    }

    [Fact]
    public async Task Licensing_categories_and_uncertainty_drilldown_use_the_correlated_result()
    {
        var app = App(DashboardPermission.ViewLicensingDashboard);
        using var client = await SignedIn(app);
        var summary = Definitions.LicensingIdentityCalculatorTests.Pair();
        summary.EntraTotals.Items.Add(new EntraObjectInfo
        {
            Name = "Review user", Tenant = "test.onmicrosoft.com", ObjectType = EntraObjectType.User,
            Dn = "CN=review,CN=Azure Users,CN=test.onmicrosoft.com,CN=Azure,CN=Configuration",
            Raw = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
            {
                ["edsvaAzureObjectId"] = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
                ["edsaAzureUserAccountEnabled"] = true,
                ["edsaAzureUserPrincipalName"] = "review@example.invalid"
            })
        });
        summary.EntraTotals.Items.Add(new EntraObjectInfo
        {
            Name = "Unmatched user", Tenant = "test.onmicrosoft.com", ObjectType = EntraObjectType.User,
            Dn = "CN=unmatched,CN=Azure Users,CN=test.onmicrosoft.com,CN=Azure,CN=Configuration",
            Raw = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
            {
                ["edsvaAzureObjectId"] = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
                ["edsvaAzureOnPremImmutabaleId"] = Convert.ToBase64String(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb").ToByteArray()),
                ["edsvaOnPremisesSyncEnabled"] = true,
                ["edsaAzureUserAccountEnabled"] = true,
                ["edsaAzureUserPrincipalName"] = "unmatched@example.invalid"
            })
        });
        summary.EntraTotals.ByObjectType.Single(c => c.ObjectType == EntraObjectType.User).TotalCount += 2;
        app.Services.GetRequiredService<PerUserSummaryCache>()
            .SetSummary(FakeActiveRolesServer.ValidUser, JsonSerializer.Serialize(summary));

        var dashboard = await GetJson(client, "/api/dashboard/view/Licensing");
        var categories = dashboard.GetProperty("categories").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!);
        Assert.Contains("LicensingClassifications", categories.Keys);
        Assert.Contains("LicensingEstimate", categories.Keys);
        Assert.Contains("LicensingDiagnostics", categories.Keys);
        Assert.Contains("LicensingSourceStatistics", categories.Keys);
        var uncertain = categories["LicensingEstimate"].GetProperty("kpis").EnumerateArray()
            .Single(kpi => kpi.GetProperty("key").GetString() == "LicensingUncertain");
        Assert.Equal(2, uncertain.GetProperty("count").GetInt32());

        var detail = await GetJson(client, "/api/dashboard/kpi/LicensingUncertain");
        Assert.Equal(2, detail.GetProperty("count").GetInt32());
        Assert.Equal("review@example.invalid", detail.GetProperty("rows")[0][1].GetString());
        Assert.Contains("Synchronization state is missing", detail.GetProperty("rows")[0][3].GetString());

        var diagnostic = await GetJson(client, "/api/dashboard/kpi/LicensingDiagSyncAnchorMissing");
        Assert.Equal(1, diagnostic.GetProperty("count").GetInt32());
        Assert.Equal(new[] { "Source", "Distinguished Name" },
            diagnostic.GetProperty("columns").EnumerateArray().Select(column => column.GetString()).ToArray());
        var diagnosticRow = Assert.Single(diagnostic.GetProperty("rows").EnumerateArray());
        Assert.Equal("test.onmicrosoft.com", diagnosticRow[0].GetString());
        Assert.Equal("CN=review,CN=Azure Users,CN=test.onmicrosoft.com,CN=Azure,CN=Configuration", diagnosticRow[1].GetString());

        var matched = await GetJson(client, "/api/dashboard/kpi/LicensingDiagMatchedAnchor");
        Assert.Equal("Source", matched.GetProperty("columns")[0].GetString());
        Assert.Equal("Distinguished Name", matched.GetProperty("columns")[1].GetString());
        var matchedRow = Assert.Single(matched.GetProperty("rows").EnumerateArray());
        Assert.Equal("test.onmicrosoft.com", matchedRow[0].GetString());
        Assert.Equal("CN=44444444-4444-4444-4444-444444444444,CN=Azure Users,CN=test.onmicrosoft.com,CN=Azure,CN=Configuration", matchedRow[1].GetString());

        var collectedAd = await GetJson(client, "/api/dashboard/kpi/LicensingDiagAdUsers");
        var adRow = Assert.Single(collectedAd.GetProperty("rows").EnumerateArray());
        Assert.Equal("Domain", adRow[0].GetString());
        Assert.Equal("CN=44444444-4444-4444-4444-444444444444,DC=test,DC=local", adRow[1].GetString());

        var unmatched = await GetJson(client, "/api/dashboard/kpi/LicensingDiagUnmatched");
        var unmatchedRow = Assert.Single(unmatched.GetProperty("rows").EnumerateArray());
        Assert.Equal("test.onmicrosoft.com", unmatchedRow[0].GetString());
        Assert.Equal("CN=unmatched,CN=Azure Users,CN=test.onmicrosoft.com,CN=Azure,CN=Configuration", unmatchedRow[1].GetString());
    }

    [Fact]
    public async Task Delegated_viewer_does_not_receive_global_source_classifications_or_details()
    {
        using var client = await SignedIn(App(DashboardPermission.ViewLicensingDashboard, DashboardPermission.UseDelegatedPermissionsForVisibility));
        var dashboard = await GetJson(client, "/api/dashboard/view/Licensing");
        var licensing = dashboard.GetProperty("licensing");
        Assert.Equal(JsonValueKind.Null, licensing.GetProperty("sourceBreakdown").ValueKind);
        Assert.Equal(JsonValueKind.Null, licensing.GetProperty("currentCount").ValueKind);
        Assert.DoesNotContain(dashboard.GetProperty("categories").EnumerateArray(),
            category => category.GetProperty("key").GetString() == "LicensingClassifications");
        var detail = await client.GetAsync("/api/dashboard/kpi/LicensingUncertain");
        Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);
    }

    public void Dispose()
    {
        _app?.Dispose();
        _server.Dispose();
    }
}
