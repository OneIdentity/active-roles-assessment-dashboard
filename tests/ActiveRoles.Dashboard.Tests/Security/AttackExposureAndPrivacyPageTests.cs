using System.Net;
using System.Text.Json;
using ActiveRoles.Dashboard.Collection;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Tests.Security;

/// <summary>
/// Signed-in page-load coverage for the AttackExposure and Privacy Razor Pages.
/// </summary>
[Trait("Stage", "Security")]
public class AttackExposureAndPrivacyPageTests : IDisposable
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

    private static async Task<Snapshot> SeedSnapshot(DashboardAppFactory app, string label, DateTime createdUtc)
    {
        var service = app.Services.GetRequiredService<SnapshotService>();
        var snapshot = service.Capture(new DashboardSummary(), label, "seed", null);
        snapshot.Header.CreatedUtc = createdUtc;
        await service.SaveAsync(snapshot);
        return snapshot;
    }

    // ---------------------------------------------------------------- AttackExposure

    [Fact]
    public async Task AttackExposure_without_snapshots_keeps_report_and_links_to_snapshots()
    {
        using var client = await SignedIn(App(DashboardPermission.ViewExposureReport, DashboardPermission.CompareExposureReports));

        var html = await client.GetStringAsync("/AttackExposure");

        Assert.Contains("id=\"expCompareOpenBtn\"", html);
        Assert.Matches("id=\"expCompareOpenBtn\"[^>]*disabled", html);
        Assert.Contains("href=\"/Snapshots\"", html);
        Assert.Contains("No snapshots have been saved yet", html);
        Assert.DoesNotContain("id=\"expCompareSheet\"", html);
        Assert.DoesNotContain("id=\"expTrendToggle\"", html);
        Assert.Contains("class=\"atk-summary\"", html);
        Assert.Contains("class=\"atk-matrix\"", html);
    }

    [Fact]
    public async Task AttackExposure_defaults_to_latest_baseline_and_shows_trend_for_two_snapshots()
    {
        var app = App(DashboardPermission.ViewExposureReport, DashboardPermission.CompareExposureReports);
        using var client = await SignedIn(app);
        var older = await SeedSnapshot(app, "Older", new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var single = await client.GetStringAsync("/AttackExposure");
        Assert.DoesNotContain("id=\"expTrendToggle\"", single);
        Assert.Contains($"value=\"{older.Header.Id}\" selected=\"selected\"", single);

        var latest = await SeedSnapshot(app, "Latest", new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc));
        var html = await client.GetStringAsync("/AttackExposure");

        Assert.Contains("id=\"expCompareSheet\" role=\"dialog\"", html);
        Assert.Contains($"value=\"{latest.Header.Id}\" selected=\"selected\"", html);
        Assert.Contains("value=\"current\" selected=\"selected\"", html);
        Assert.Contains("id=\"expTrendToggle\" aria-pressed=\"true\" aria-controls=\"expTrendCard\"", html);
        Assert.Contains("id=\"expTrendCard\"", html);
        Assert.Contains("class=\"exp-trend\"", html);
    }

    [Fact]
    public async Task AttackExposure_compares_two_saved_snapshots_and_preserves_selection()
    {
        var app = App(DashboardPermission.ViewExposureReport, DashboardPermission.CompareExposureReports);
        using var client = await SignedIn(app);
        var older = await SeedSnapshot(app, "Older baseline", new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var latest = await SeedSnapshot(app, "Later target", new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc));

        var html = await client.GetStringAsync($"/AttackExposure?FromId={older.Header.Id}&ToId={latest.Header.Id}");

        Assert.Contains("id=\"expComparisonCard\"", html);
        Assert.Contains("Older baseline", html);
        Assert.Contains("Later target", html);
        Assert.Contains($"value=\"{older.Header.Id}\" selected=\"selected\"", html);
        Assert.Contains($"value=\"{latest.Header.Id}\" selected=\"selected\"", html);
    }

    [Fact]
    public async Task AttackExposure_compare_requires_permission_and_does_not_render_results_without_it()
    {
        var app = App(DashboardPermission.ViewExposureReport);
        using var client = await SignedIn(app);
        var snapshot = await SeedSnapshot(app, "Baseline", DateTime.UtcNow);

        var html = await client.GetStringAsync($"/AttackExposure?FromId={snapshot.Header.Id}&ToId=current");

        Assert.Matches("id=\"expCompareOpenBtn\"[^>]*disabled", html);
        Assert.Matches("id=\"expCompareBtn\"[^>]*disabled", html);
        Assert.DoesNotContain("id=\"expComparisonCard\"", html);
        Assert.Contains("class=\"atk-matrix\"", html);
    }

    [Fact]
    public async Task AttackExposure_comparison_is_closable_and_encodes_snapshot_labels()
    {
        var app = App(DashboardPermission.ViewExposureReport, DashboardPermission.CompareExposureReports);
        using var client = await SignedIn(app);
        var snapshot = await SeedSnapshot(app, "<b>Baseline</b>", DateTime.UtcNow);

        var html = await client.GetStringAsync($"/AttackExposure?FromId={snapshot.Header.Id}&ToId=current");

        Assert.Contains("id=\"expComparisonCard\"", html);
        Assert.Contains("href=\"/AttackExposure\"", html);
        Assert.Contains("&lt;b&gt;Baseline&lt;/b&gt;", html);
        Assert.DoesNotContain("<b>Baseline</b>", html);
        Assert.Contains("class=\"exp-cmp-tactics\"", html);
        var closed = await client.GetStringAsync("/AttackExposure");
        Assert.DoesNotContain("id=\"expComparisonCard\"", closed);
        Assert.Contains("class=\"atk-matrix\"", closed);
    }

    [Fact]
    public async Task AttackExposure_loads_for_user_with_view_permission()
    {
        using var client = await SignedIn(App(DashboardPermission.ViewExposureReport));

        var response = await client.GetAsync("/AttackExposure");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<html", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AttackExposure_redirects_to_app_without_view_permission()
    {
        using var client = await SignedIn(App(DashboardPermission.ViewAssessments));

        var response = await client.GetAsync("/AttackExposure");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.EndsWith("/app/", response.Headers.Location!.OriginalString);
    }

    [Theory]
    [InlineData("?FromId=missing&ToId=current")]
    [InlineData("?FromId=../appsettings&ToId=current")]
    public async Task AttackExposure_with_unknown_comparison_ids_still_loads(string query)
    {
        using var client = await SignedIn(App(DashboardPermission.ViewExposureReport, DashboardPermission.CompareExposureReports));

        var response = await client.GetAsync($"/AttackExposure{query}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ---------------------------------------------------------------- Privacy

    [Fact]
    public async Task Privacy_loads_when_signed_in()
    {
        using var client = await SignedIn(App());

        var response = await client.GetAsync("/Privacy");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<html", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        _app?.Dispose();
        _server.Dispose();
    }
}
