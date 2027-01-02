using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActiveRoles.Dashboard.Collection;
using ActiveRoles.Dashboard.Connector;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Tests.DataLoading;
using ActiveRoles.Dashboard.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;

namespace ActiveRoles.Dashboard.Tests.Security;

/// <summary>
/// Per-user data filtering through the real sign-in flow: a user signs in at <c>/Login</c>, the app
/// resolves their SID set through the service account (search + tokenGroups GET), projects the
/// shared superset with <see cref="PerUserDashboardFilter"/>, and serves the result from
/// <c>/api/dashboard</c>. Filter rule semantics are covered by <see cref="PermissionFilteringTests"/>.
/// </summary>
[Trait("Stage", "Security")]
public class DashboardDataFilteringTests : IDisposable
{
    private const string UserGuid = "0a1b2c3d-0000-0000-0000-000000000001";
    private const string OwnSid = "S-1-5-21-7-1001";
    private const string HelpDeskSid = "S-1-5-21-7-2001";
    private const string OtherSid = "S-1-5-21-7-9999";

    private const string OwnLink = "11111111-1111-1111-1111-111111111111";
    private const string GroupLink = "22222222-2222-2222-2222-222222222222";
    private const string OtherLink = "33333333-3333-3333-3333-333333333333";

    private readonly FakeActiveRolesServer _server = new FakeActiveRolesServer().WithHealthyDefaults();
    private DashboardAppFactory? _app;

    /// <summary>
    /// App whose User role holds <paramref name="userPermissions"/> and whose service account can
    /// authenticate against the fake server, with the superset and permission model published.
    /// </summary>
    private DashboardAppFactory App(params DashboardPermission[] userPermissions)
    {
        var matrix = JsonSerializer.Serialize(new Dictionary<string, List<string>>
        {
            [nameof(DashboardRole.User)] = userPermissions.Select(p => p.ToString()).ToList()
        });

        _app = new DashboardAppFactory(activeRoles: _server)
        {
            ConfigureServices = services => services.AddSingleton<IPostConfigureOptions<ActiveRolesConfig>>(sp =>
                new PostConfigureOptions<ActiveRolesConfig>(Options.DefaultName, c =>
                {
                    c.Roles.ProtectedMatrix = sp.GetRequiredService<RolePermissionProtector>().Protect(matrix);
                    c.ServiceAccount.Username = FakeActiveRolesServer.ValidUser;
                    c.ServiceAccount.ProtectedPassword = sp.GetRequiredService<ServiceAccountSecretProtector>().Protect(FakeActiveRolesServer.ValidPassword);
                }))
        };

        _app.Services.GetRequiredService<DashboardCacheHolder>()
            .Publish(new DashboardSupersetSnapshot(Superset(), DateTimeOffset.UtcNow, permissionModel: Model()));
        return _app;
    }

    private DashboardAppFactory DelegatedApp() => App(
        DashboardPermission.UseDelegatedPermissionsForVisibility,
        DashboardPermission.ViewActiveDirectoryDashboard);

    /// <summary>The directory resolves the signed-in user to <paramref name="ownSid"/> plus <paramref name="groupSids"/>.</summary>
    private void Directory(string ownSid, params string[] groupSids)
    {
        _server.WithSearch("samAccountName=admin",
            [new JsonObject
            {
                ["objectGUID"] = UserGuid,
                ["objectSid"] = ownSid,
                ["objectClass"] = new JsonArray("top", "user"),
                ["sAMAccountName"] = "admin",
                [SegmentAttributes.DomainAttribute] = "TEST",
                ["distinguishedName"] = "CN=Admin,DC=test,DC=local"
            }], priority: 20);
        _server.WithObject(UserGuid, new JsonObject
        {
            ["objectSid"] = ownSid,
            ["tokenGroups"] = new JsonArray(groupSids.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray())
        });
    }

    private static ArPermissionModel Model()
    {
        static AccessTemplateLinkModel Link(string guid, string trusteeSid)
        {
            var template = new AccessTemplateReadModel { Name = $"AT-{guid[..4]}" };
            template.AllowReadTargets.Add("user");
            var link = new AccessTemplateLinkModel { LinkGuid = guid, AccessTemplateName = template.Name, Template = template };
            link.TrusteeSids.Add(trusteeSid);
            return link;
        }

        return new ArPermissionModel
        {
            LinksByGuid = new Dictionary<string, AccessTemplateLinkModel>(StringComparer.OrdinalIgnoreCase)
            {
                [OwnLink] = Link(OwnLink, OwnSid),
                [GroupLink] = Link(GroupLink, HelpDeskSid),
                [OtherLink] = Link(OtherLink, OtherSid)
            }
        };
    }

    private static JsonElement RawUser(string name, string link) => JsonSerializer.SerializeToElement(new Dictionary<string, object>
    {
        ["name"] = name,
        ["distinguishedName"] = $"CN={name},OU=Users,DC=test,DC=local",
        ["objectClass"] = new[] { "top", "user" },
        ["edsvaATLinksEffective"] = new[] { $"CN={{{link}}},CN=AT Links,CN=Configuration" },
        [SegmentAttributes.DomainAttribute] = "TEST"
    });

    private static ADUserAccountDetailInfo DetailUser(string name, string link) => new()
    {
        Name = name,
        Dn = $"CN={name},OU=Users,DC=test,DC=local",
        ObjectClass = "user",
        EffectiveLinkGuids = [link]
    };

    private static DashboardSummary Superset()
    {
        List<JsonElement> users = [RawUser("own-user", OwnLink), RawUser("group-user", GroupLink), RawUser("other-user", OtherLink)];
        return new DashboardSummary
        {
            ADUserAccounts = new ADUserAccountsSummary { Items = users, TotalCount = users.Count },
            EnabledUsers = new ADUserAccountDetailSummary
            {
                Items = [DetailUser("own-enabled", OwnLink), DetailUser("group-enabled", GroupLink), DetailUser("other-enabled", OtherLink)],
                TotalCount = 3
            },
            KpiResults =
            {
                ["ADUserAccounts"] = new Core.KpiResult(3, null),
                ["AdOverviewUsers"] = new Core.KpiResult(3, null),
                ["EntraOverviewUsers"] = new Core.KpiResult(0, null),
                ["AdLdsOverviewUsers"] = new Core.KpiResult(0, null),
                ["EnabledUsers"] = new Core.KpiResult(3, null)
            }
        };
    }

    private static async Task<HttpResponseMessage> Login(HttpClient client, string password = FakeActiveRolesServer.ValidPassword)
    {
        using var login = new HttpRequestMessage(HttpMethod.Post, "/Login")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Username"] = FakeActiveRolesServer.ValidUser,
                ["Password"] = password
            })
        };
        login.Headers.Accept.ParseAdd("application/json");
        return await client.SendAsync(login);
    }

    private async Task<HttpClient> SignedIn()
    {
        var client = _app!.CreateNonRedirectingClient();
        using var response = await Login(client);
        Assert.Contains("/app/", await response.Content.ReadAsStringAsync());
        return client;
    }

    private static async Task<JsonNode> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {body}");
        return JsonNode.Parse(body)!;
    }

    private static async Task<int> TotalUsers(HttpClient client)
    {
        var payload = await Json(await client.GetAsync("/api/dashboard"));
        var tile = payload["overview"]!["kpis"]!.AsArray().Single(k => (string?)k!["key"] == "ADUserAccounts")!;
        return (int)tile["count"]!;
    }

    private static async Task AssertDashboardFails(HttpClient client)
    {
        using var response = await client.GetAsync("/api/dashboard");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("ADUserAccounts", body);
        Assert.DoesNotContain("own-user", body);
        Assert.DoesNotContain("other-user", body);
    }

    private int SidLookups() =>
        _server.Requests.Count(r => r.RequestMessage.Path == $"/api/objects/{UserGuid}");

    // ---------------------------------------------------------------- overview totals

    [Fact]
    public async Task Delegated_viewer_sees_only_objects_linked_to_their_own_sid()
    {
        DelegatedApp();
        Directory(OwnSid);
        using var client = await SignedIn();

        Assert.Equal(1, await TotalUsers(client));
    }

    [Fact]
    public async Task Delegated_viewer_gains_visibility_through_nested_group_sids()
    {
        DelegatedApp();
        Directory(OwnSid, HelpDeskSid);
        using var client = await SignedIn();

        Assert.Equal(2, await TotalUsers(client));
    }

    [Fact]
    public async Task Delegated_viewer_without_any_delegation_sees_zero()
    {
        DelegatedApp();
        Directory("S-1-5-21-7-5555");
        using var client = await SignedIn();

        Assert.Equal(0, await TotalUsers(client));
    }

    [Fact]
    public async Task Ambiguous_viewer_never_receives_the_first_matching_users_projection()
    {
        DelegatedApp();
        Directory(OwnSid, HelpDeskSid);
        using var client = await SignedIn();
        _server.WithSearch("samAccountName=admin",
        [
            new JsonObject { ["objectGUID"] = UserGuid, ["objectSid"] = OwnSid, ["objectClass"] = "user", ["sAMAccountName"] = "admin" },
            new JsonObject { ["objectGUID"] = "aaaaaaaa-0000-0000-0000-000000000001", ["objectSid"] = OtherSid, ["objectClass"] = "user", ["sAMAccountName"] = "admin" }
        ], priority: 1);

        await AssertDashboardFails(client);
        Assert.Equal(0, SidLookups());
    }

    [Fact]
    public async Task Role_without_delegated_visibility_sees_the_full_superset()
    {
        App(DashboardPermission.ViewActiveDirectoryDashboard);
        Directory(OwnSid);
        using var client = await SignedIn();

        Assert.Equal(3, await TotalUsers(client));
        Assert.Equal(0, SidLookups());
    }

    // ---------------------------------------------------------------- drilldowns

    [Fact]
    public async Task Kpi_detail_rows_contain_only_visible_objects()
    {
        DelegatedApp();
        Directory(OwnSid, HelpDeskSid);
        using var client = await SignedIn();

        var detail = await Json(await client.GetAsync("/api/dashboard/kpi/EnabledUsers"));
        var body = detail.ToJsonString();

        Assert.Equal(2, (int)detail["count"]!);
        Assert.Equal(2, detail["rows"]!.AsArray().Count);
        Assert.Contains("own-user", body);
        Assert.Contains("group-user", body);
        Assert.DoesNotContain("other-user", body);
    }

    [Fact]
    public async Task Kpi_detail_is_empty_for_a_viewer_without_delegation()
    {
        DelegatedApp();
        Directory("S-1-5-21-7-5555");
        using var client = await SignedIn();

        var detail = await Json(await client.GetAsync("/api/dashboard/kpi/EnabledUsers"));

        Assert.Equal(0, (int)detail["count"]!);
        Assert.Empty(detail["rows"]!.AsArray());
        Assert.DoesNotContain("-enabled", detail.ToJsonString());
    }

    // ---------------------------------------------------------------- caching and isolation

    private static DefaultHttpContext ViewerHttp(string username = FakeActiveRolesServer.ValidUser) => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, username)], "Test")),
        Session = new DashboardDataServiceTests.InMemorySession()
    };

    [Fact]
    public async Task Viewer_sid_cache_preserves_response_evidence()
    {
        var app = DelegatedApp();
        Directory(OwnSid, HelpDeskSid);
        _server.WithSearch("objectSid=",
            [new JsonObject { ["distinguishedName"] = "CN=Help Desk,DC=test,DC=local", ["objectSid"] = HelpDeskSid }], priority: 10);
        var http = ViewerHttp();
        var data = app.Services.GetRequiredService<DashboardDataService>();
        var access = new DashboardAccess();

        var first = await data.GetViewerSidSetAsync(http, access);
        var second = await data.GetViewerSidSetAsync(http, access);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.True(first.UniqueUserSearchResult);
        Assert.True(first.TokenGroupsResponseWellFormed);
        Assert.True(second.UniqueUserSearchResult);
        Assert.True(second.TokenGroupsResponseWellFormed);
        Assert.Equal(first.Sids.Order(), second.Sids.Order());
        Assert.Equal("CN=Admin,DC=test,DC=local", second.DistinguishedName);
        Assert.Equal(new[] { "CN=Admin,DC=test,DC=local", "CN=Help Desk,DC=test,DC=local" }.Order(), second.PrincipalDns.Order());
        Assert.True(second.PrincipalDnsComplete);
        Assert.Equal(1, SidLookups());
    }

    [Fact]
    public async Task Malformed_token_groups_are_not_cached_as_a_partial_viewer_sid_set()
    {
        var app = DelegatedApp();
        Directory(OwnSid);
        _server.WithObject(UserGuid, new JsonObject { ["tokenGroups"] = new JsonArray(HelpDeskSid, 42) });
        var http = ViewerHttp();
        var data = app.Services.GetRequiredService<DashboardDataService>();

        await Assert.ThrowsAsync<InvalidDataException>(() => data.GetViewerSidSetAsync(http, new DashboardAccess()));
        Assert.Null(http.Session.GetString("ViewerSidsV3"));
        await Assert.ThrowsAsync<InvalidDataException>(() => data.GetViewerSidSetAsync(http, new DashboardAccess()));
        Assert.Equal(2, SidLookups());
    }

    [Fact]
    public async Task Missing_token_groups_are_not_cached_as_a_partial_viewer_sid_set()
    {
        var app = DelegatedApp();
        Directory(OwnSid);
        _server.WithObject(UserGuid, new JsonObject { ["objectSid"] = OwnSid });
        var http = ViewerHttp();
        var data = app.Services.GetRequiredService<DashboardDataService>();

        await Assert.ThrowsAsync<InvalidDataException>(() => data.GetViewerSidSetAsync(http, new DashboardAccess()));
        Assert.Null(http.Session.GetString("ViewerSidsV3"));
        await Assert.ThrowsAsync<InvalidDataException>(() => data.GetViewerSidSetAsync(http, new DashboardAccess()));
        Assert.Equal(2, SidLookups());
    }

    [Fact]
    public async Task Legacy_viewer_sid_cache_has_no_response_evidence()
    {
        var app = DelegatedApp();
        var http = ViewerHttp();
        http.Session.SetString("ViewerSids", JsonSerializer.Serialize(new[] { OwnSid, HelpDeskSid }));

        var set = await app.Services.GetRequiredService<DashboardDataService>()
            .GetViewerSidSetAsync(http, new DashboardAccess());

        Assert.NotNull(set);
        Assert.Equal(new[] { OwnSid, HelpDeskSid }.Order(), set.Sids.Order());
        Assert.False(set.UniqueUserSearchResult);
        Assert.False(set.TokenGroupsResponseWellFormed);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Viewer_sid_cache_is_not_reused_for_another_username()
    {
        var app = DelegatedApp();
        Directory(OwnSid, HelpDeskSid);
        var http = ViewerHttp();
        var data = app.Services.GetRequiredService<DashboardDataService>();
        var first = await data.GetViewerSidSetAsync(http, new DashboardAccess());
        http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, @"TEST\other")], "Test"));

        Assert.NotNull(first);
        Assert.True(first.UniqueUserSearchResult);
        await Assert.ThrowsAsync<InvalidDataException>(() => data.GetViewerSidSetAsync(http, new DashboardAccess()));
    }

    [Fact]
    public async Task Viewer_sids_are_resolved_once_per_session()
    {
        DelegatedApp();
        Directory(OwnSid);
        using var client = await SignedIn();

        await TotalUsers(client);
        _app!.Services.GetRequiredService<PerUserSummaryCache>().Clear(FakeActiveRolesServer.ValidUser);
        await TotalUsers(client);

        Assert.Equal(1, SidLookups());
    }

    [Fact]
    public async Task Reauthentication_refreshes_membership_and_the_cached_projection()
    {
        var app = DelegatedApp();
        Directory(OwnSid, HelpDeskSid);
        using var client = await SignedIn();
        Assert.Equal(2, await TotalUsers(client));
        Assert.Equal(1, SidLookups());
        Assert.NotNull(app.Services.GetRequiredService<PerUserSummaryCache>().GetSummary(FakeActiveRolesServer.ValidUser));

        _server.Server.Given(Request.Create().WithPath($"/api/objects/{UserGuid}").UsingGet())
            .AtPriority(-1).RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json")
                .WithBody(new JsonObject { ["objectSid"] = OwnSid, ["tokenGroups"] = new JsonArray() }.ToJsonString()));
        using var response = await Login(client);
        Assert.Contains("/app/", await response.Content.ReadAsStringAsync());

        Assert.Null(app.Services.GetRequiredService<PerUserSummaryCache>().GetSummary(FakeActiveRolesServer.ValidUser));
        Assert.Equal(1, await TotalUsers(client));
        Assert.Equal(2, SidLookups());
    }

    [Fact]
    public async Task Failed_reauthentication_preserves_the_existing_session_and_projection()
    {
        var app = DelegatedApp();
        Directory(OwnSid, HelpDeskSid);
        using var client = await SignedIn();
        Assert.Equal(2, await TotalUsers(client));

        using var response = await Login(client, "wrong-password");
        Assert.DoesNotContain("/app/", await response.Content.ReadAsStringAsync());
        Assert.NotNull(app.Services.GetRequiredService<PerUserSummaryCache>().GetSummary(FakeActiveRolesServer.ValidUser));
        Assert.Equal(2, await TotalUsers(client));
        Assert.Equal(1, SidLookups());
    }

    [Fact]
    public void Clearing_viewer_sid_cache_removes_all_formats_only()
    {
        var session = new DashboardDataServiceTests.InMemorySession();
        session.SetString("ViewerSids", "legacy");
        session.SetString("ViewerSidsV2", "previous");
        session.SetString("ViewerSidsV3", "current");
        session.SetString("other", "retained");

        DashboardDataService.ClearViewerSidSet(session);

        Assert.Null(session.GetString("ViewerSids"));
        Assert.Null(session.GetString("ViewerSidsV2"));
        Assert.Null(session.GetString("ViewerSidsV3"));
        Assert.Equal("retained", session.GetString("other"));
    }

    [Fact]
    public async Task Per_user_cache_holds_the_filtered_projection_and_superset_is_untouched()
    {
        var app = DelegatedApp();
        Directory(OwnSid);
        using var client = await SignedIn();

        await TotalUsers(client);

        var cached = app.Services.GetRequiredService<PerUserSummaryCache>().GetSummaryModel(FakeActiveRolesServer.ValidUser);
        Assert.NotNull(cached);
        Assert.Equal(1, cached!.ADUserAccounts.TotalCount);
        Assert.Equal(1, cached.EnabledUsers.TotalCount);

        var superset = app.Services.GetRequiredService<DashboardCacheHolder>().Current!.Summary;
        Assert.Equal(3, superset.ADUserAccounts.Items.Count);
        Assert.Equal(3, superset.EnabledUsers.Items.Count);
    }

    [Fact]
    public async Task Unresolvable_viewer_is_not_shown_the_superset()
    {
        DelegatedApp();
        Directory(OwnSid);
        using var client = await SignedIn();
        _server.WithSearch("samAccountName=admin", [], priority: 1);

        await AssertDashboardFails(client);
    }

    public void Dispose()
    {
        _app?.Dispose();
        _server.Dispose();
    }
}
