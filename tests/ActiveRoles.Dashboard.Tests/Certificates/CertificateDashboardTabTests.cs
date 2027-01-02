using System.Net;
using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Services.Certificates;
using ActiveRoles.Dashboard.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Tests.Certificates;

/// <summary>
/// The Certificates dashboard tab is only offered (and its view only served) to Certificate Inspector
/// users when endpoints are monitored, and the view reports latest results with correct counts and order.
/// </summary>
[Trait("Stage", "Security")]
public class CertificateDashboardTabTests : IDisposable
{
    private readonly FakeActiveRolesServer _server = new FakeActiveRolesServer().WithHealthyDefaults();
    private DashboardAppFactory? _app;

    private static readonly MonitoredCertificateEndpoint[] Endpoints =
    [
        new() { Id = "ok", Name = "Web OK", Host = "web.test", Port = 443, Environment = "Prod" },
        new() { Id = "expired", Name = "Sql Expired", Host = "sql.test", Port = 1433, Protocol = CertificateEndpointProtocol.SqlServer, Environment = "Prod" },
        new() { Id = "expiring", Name = "Api Expiring", Host = "api.test", Port = 443, Environment = "Test" },
        new() { Id = "unchecked", Name = "New", Host = "new.test", Port = 443, Environment = "Test" },
        new() { Id = "disabled", Name = "Old", Host = "old.test", Port = 443, Environment = "Test", Enabled = false },
    ];

    private DashboardAppFactory App(bool withEndpoints, params DashboardPermission[] userPermissions)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, List<string>>
        {
            [nameof(DashboardRole.User)] = userPermissions.Select(p => p.ToString()).ToList()
        });

        _app = new DashboardAppFactory(activeRoles: _server)
        {
            ConfigureServices = services =>
            {
                services.AddSingleton<IPostConfigureOptions<ActiveRolesConfig>>(sp =>
                    new PostConfigureOptions<ActiveRolesConfig>(Options.DefaultName, c =>
                        c.Roles.ProtectedMatrix = sp.GetRequiredService<RolePermissionProtector>().Protect(json)));
                services.PostConfigure<CertificateMonitoringConfig>(c =>
                {
                    c.WarningDays = 30;
                    c.Endpoints = withEndpoints ? Endpoints.ToList() : new();
                });
            }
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

    private static async Task<List<string>> TabKeys(HttpClient client)
    {
        using var doc = JsonDocument.Parse(await client.GetStringAsync("/api/dashboard"));
        return doc.RootElement.GetProperty("tabs").EnumerateArray().Select(t => t.GetProperty("key").GetString()!).ToList();
    }

    private static void Seed(DashboardAppFactory app, string id, CertificateStatus status, int? days, bool selfSigned = false)
    {
        app.Services.GetRequiredService<CertificateResultStore>().Set(new CertificateEndpointResult
        {
            EndpointId = id,
            Environment = Endpoints.First(e => e.Id == id).Environment,
            Result = new CertificateInspectionResult
            {
                Host = "h", Port = 443, CheckedAtUtc = DateTime.UtcNow, Status = status,
                Subject = status == CertificateStatus.Error ? null : "CN=" + id,
                DaysRemaining = days, HostnameMatches = true, SelfSigned = selfSigned,
                Error = status == CertificateStatus.Error ? "unreachable" : null
            }
        });
    }

    [Fact]
    public async Task Tab_is_hidden_and_view_not_found_without_permission()
    {
        using var client = await SignedIn(App(true, DashboardPermission.ManageUserSettings));

        Assert.DoesNotContain("Certificates", await TabKeys(client));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/dashboard/view/Certificates")).StatusCode);
    }

    [Fact]
    public async Task Tab_is_hidden_when_no_endpoints_are_monitored()
    {
        using var client = await SignedIn(App(false, DashboardPermission.UseCertificateInspector));

        Assert.DoesNotContain("Certificates", await TabKeys(client));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/dashboard/view/Certificates")).StatusCode);
    }

    [Fact]
    public async Task Packaged_settings_serve_dashboard_without_certificate_endpoints()
    {
        _app = new DashboardAppFactory(activeRoles: _server);
        using var client = await SignedIn(_app);

        var tabs = await TabKeys(client);

        Assert.Contains("Overview", tabs);
        Assert.DoesNotContain("Certificates", tabs);
    }

    [Fact]
    public async Task Tab_follows_overview_in_alphabetical_order()
    {
        using var client = await SignedIn(App(true, DashboardPermission.UseCertificateInspector));

        using var doc = JsonDocument.Parse(await client.GetStringAsync("/api/dashboard"));
        var tabs = doc.RootElement.GetProperty("tabs").EnumerateArray().ToList();
        Assert.Equal("Overview", tabs[0].GetProperty("key").GetString());
        Assert.Contains(tabs, t => t.GetProperty("key").GetString() == "Certificates");
        var titles = tabs.Skip(1).Select(t => t.GetProperty("title").GetString()!).ToList();
        Assert.Equal(titles.OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase), titles);
    }

    [Fact]
    public async Task View_reports_counts_and_orders_worst_first()
    {
        var app = App(true, DashboardPermission.UseCertificateInspector);
        using var client = await SignedIn(app);
        Seed(app, "ok", CertificateStatus.Ok, 200, selfSigned: true);
        Seed(app, "expired", CertificateStatus.Expired, -3);
        Seed(app, "expiring", CertificateStatus.Expiring, 10);
        Seed(app, "disabled", CertificateStatus.Expired, -50);

        using var doc = JsonDocument.Parse(await client.GetStringAsync("/api/dashboard/view/Certificates"));
        var view = doc.RootElement.GetProperty("certificates");

        Assert.Equal(30, view.GetProperty("warningDays").GetInt32());
        Assert.Equal(4, view.GetProperty("total").GetInt32());
        Assert.Equal(1, view.GetProperty("ok").GetInt32());
        Assert.Equal(1, view.GetProperty("expired").GetInt32());
        Assert.Equal(1, view.GetProperty("expiring").GetInt32());
        Assert.Equal(1, view.GetProperty("notChecked").GetInt32());
        Assert.Equal(0, view.GetProperty("unreachable").GetInt32());
        Assert.Equal(1, view.GetProperty("trustIssues").GetInt32());

        var rows = view.GetProperty("endpoints").EnumerateArray().ToList();
        Assert.Equal(5, rows.Count);
        Assert.Equal(["disabled", "expired", "expiring", "unchecked", "ok"], rows.Select(r => r.GetProperty("id").GetString()));
        var sql = rows.Single(r => r.GetProperty("id").GetString() == "expired");
        Assert.Equal("Prod", sql.GetProperty("environment").GetString());
        Assert.Equal("SqlServer", sql.GetProperty("protocol").GetString());
        Assert.False(rows[0].GetProperty("enabled").GetBoolean());
    }

    public void Dispose() => _app?.Dispose();
}
