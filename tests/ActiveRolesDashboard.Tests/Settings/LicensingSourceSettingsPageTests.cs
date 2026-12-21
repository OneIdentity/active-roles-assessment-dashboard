using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ActiveRolesDashboard.Models;
using ActiveRolesDashboard.Services;
using ActiveRolesDashboard.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ActiveRolesDashboard.Tests.Settings;

public class LicensingSourceSettingsPageTests
{
    private const string Id = "11111111-1111-1111-1111-111111111111";

    [Fact]
    public async Task Settings_renders_inventory_and_persists_validated_selection()
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        var permissions = JsonSerializer.Serialize(new Dictionary<string, List<string>>
        {
            [nameof(DashboardRole.User)] = [nameof(DashboardPermission.ManageSystemSettings)]
        });
        using var app = new DashboardAppFactory(activeRoles: server)
        {
            ConfigureServices = services => services.AddSingleton<IPostConfigureOptions<ActiveRolesConfig>>(sp =>
                new PostConfigureOptions<ActiveRolesConfig>(Options.DefaultName,
                    config => config.Roles.ProtectedMatrix = sp.GetRequiredService<RolePermissionProtector>().Protect(permissions)))
        };
        using var client = app.CreateNonRedirectingClient();
        using var login = new HttpRequestMessage(HttpMethod.Post, "/Login")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Username"] = FakeActiveRolesServer.ValidUser,
                ["Password"] = FakeActiveRolesServer.ValidPassword
            })
        };
        login.Headers.Accept.ParseAdd("application/json");
        Assert.Contains("/app/", await (await client.SendAsync(login)).Content.ReadAsStringAsync());
        var summary = new DashboardSummary { ManagedObjects = new ManagedObjectSummary { DataPoints = [new()
        {
            Items =
            [
                new() { Category = "Domain", SourceGuid = Id, DisplayName = "Example domain", CollectionFailure = "false", CountsValid = true, Count = 10 },
                new() { Category = "Partition", SourceGuid = Id, DisplayName = "LDS", CollectionFailure = "false", CountsValid = true, Count = 7 },
                new() { Category = "Azure", SourceGuid = Id, DisplayName = "Tenant", CollectionFailure = "false", CountsValid = true, Count = 9, CloudOnlyCount = 3, HybridCount = 4, GuestCount = 2 }
            ]
        }] } };
        app.Services.GetRequiredService<DashboardCacheHolder>().Publish(new DashboardSupersetSnapshot(summary, DateTimeOffset.UtcNow));

        var html = await client.GetStringAsync("/Settings");
        Assert.Contains("Example domain", html);
        Assert.Contains("Preview only", html);
        Assert.Contains("not licence counts", html);
        Assert.Contains("<th scope=\"col\">Production Sources</th>", html);
        Assert.Contains("<th scope=\"col\">Test Sources</th>", html);
        AssertPreviewRow(html, "domain", 10, 0);
        AssertPreviewRow(html, "partition", 7, 0);
        AssertPreviewRow(html, "cloud-only", 3, 0);
        AssertPreviewRow(html, "hybrid", 4, 0);
        AssertPreviewRow(html, "guest", 2, 0);
        AssertSourceRow(html, $"Domain.{Id}", "Example domain", "Production Sources", "10", "—", "—", "—");
        AssertSourceRow(html, $"Partition.{Id}", "LDS", "Production Sources", "7", "—", "—", "—");
        AssertSourceRow(html, $"Azure.{Id}", "Tenant", "Production Sources", "—", "3", "4", "2");
        Assert.Matches($"<input type=\"checkbox\" name=\"ExcludedLicensingSources\" value=\"Domain.{Id}\"\\s*/>", html);
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(token.Success);

        var form = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token.Groups[1].Value,
            ["ApiBaseUrl"] = server.ApiBaseUrl,
            ["RstsUrl"] = server.RstsUrl,
            ["LicensingSourcesSubmitted"] = "true",
            ["ExcludedLicensingSources"] = $"Domain.{Id}"
        };
        var response = await client.PostAsync("/Settings", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = app.ContentRoot.ReadAppSettings()["ActiveRoles"]!["Licensing"]!["ExcludedSources"]!;
        Assert.Equal("Example domain", (string?)saved[$"Domain.{Id}"]);
        Assert.Equal("Example domain", app.Services.GetRequiredService<IOptionsMonitor<ActiveRolesConfig>>().CurrentValue.Licensing.ExcludedSources[$"Domain.{Id}"]);

        form["ExcludedLicensingSources"] = "Domain.22222222-2222-2222-2222-222222222222";
        var before = app.ContentRoot.ReadAppSettings().ToJsonString();
        var invalid = await client.PostAsync("/Settings", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
        Assert.Contains("no longer available", await invalid.Content.ReadAsStringAsync());
        Assert.Equal(before, app.ContentRoot.ReadAppSettings().ToJsonString());

        var reloaded = await client.GetStringAsync("/Settings");
        Assert.Matches($"<input type=\"checkbox\" name=\"ExcludedLicensingSources\" value=\"Domain.{Id}\" checked=\"checked\"\\s*/>", reloaded);
        AssertPreviewRow(reloaded, "domain", 0, 10);
        AssertPreviewRow(reloaded, "hybrid", 4, 0);
        AssertSourceRow(reloaded, $"Domain.{Id}", "Example domain", "Test Sources", "10", "—", "—", "—");
        AssertSourceRow(reloaded, $"Azure.{Id}", "Tenant", "Production Sources", "—", "3", "4", "2");
        form.Remove("ExcludedLicensingSources");
        var cleared = await client.PostAsync("/Settings", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        var after = await client.GetStringAsync("/Settings");
        Assert.Matches($"<input type=\"checkbox\" name=\"ExcludedLicensingSources\" value=\"Domain.{Id}\"\\s*/>", after);
        AssertPreviewRow(after, "domain", 10, 0);
        AssertSourceRow(after, $"Domain.{Id}", "Example domain", "Production Sources", "10", "—", "—", "—");

        form["ExcludedLicensingSources"] = $"Partition.{Id}";
        var partitionSave = await client.PostAsync("/Settings", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.OK, partitionSave.StatusCode);
        var partitionPreview = await client.GetStringAsync("/Settings");
        AssertPreviewRow(partitionPreview, "partition", 0, 7);
        AssertPreviewRow(partitionPreview, "domain", 10, 0);
        AssertSourceRow(partitionPreview, $"Partition.{Id}", "LDS", "Test Sources", "7", "—", "—", "—");

        form["ExcludedLicensingSources"] = $"Azure.{Id}";
        var tenantSave = await client.PostAsync("/Settings", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.OK, tenantSave.StatusCode);
        var tenantPreview = await client.GetStringAsync("/Settings");
        AssertPreviewRow(tenantPreview, "partition", 7, 0);
        AssertPreviewRow(tenantPreview, "domain", 10, 0);
        AssertPreviewRow(tenantPreview, "cloud-only", 0, 3);
        AssertPreviewRow(tenantPreview, "hybrid", 0, 4);
        AssertPreviewRow(tenantPreview, "guest", 0, 2);
        AssertSourceRow(tenantPreview, $"Azure.{Id}", "Tenant", "Test Sources", "—", "3", "4", "2");
        form.Remove("ExcludedLicensingSources");
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/Settings", new FormUrlEncodedContent(form))).StatusCode);

        var duplicate = new ManagedObjectDataPoint { RunTime = summary.ManagedObjects.DataPoints[0].RunTime };
        summary.ManagedObjects.DataPoints.Add(duplicate);
        var ambiguous = await client.GetStringAsync("/Settings");
        Assert.Contains("latest timestamp", ambiguous);
        Assert.DoesNotContain("data-source-key=", ambiguous);
        form["ExcludedLicensingSources"] = $"Domain.{Id}";
        var beforeAmbiguousSave = app.ContentRoot.ReadAppSettings().ToJsonString();
        var rejected = await client.PostAsync("/Settings", new FormUrlEncodedContent(form));
        Assert.Contains("latest timestamp", await rejected.Content.ReadAsStringAsync());
        Assert.Equal(beforeAmbiguousSave, app.ContentRoot.ReadAppSettings().ToJsonString());
        summary.ManagedObjects.DataPoints.Remove(duplicate);

        app.Services.GetRequiredService<IOptionsMonitor<ActiveRolesConfig>>().CurrentValue.Licensing.ExcludedSources[$"Domain.22222222-2222-2222-2222-222222222222"] = "Missing domain";
        var missing = await client.GetStringAsync("/Settings");
        Assert.Contains("Source statistics preview is unavailable", missing);
        Assert.Contains("Missing domain", missing);
        Assert.DoesNotContain("data-source-statistic=", missing);

        summary.ManagedObjects!.Error = "Statistics failed";
        var failed = await client.GetStringAsync("/Settings");
        Assert.Contains("Statistics failed", failed);
        Assert.DoesNotContain("data-source-statistic=", failed);
    }

    private static void AssertPreviewRow(string html, string name, int included, int excluded)
    {
        Assert.Matches($"<tr data-source-statistic=\"{name}\">\\s*<th[^>]*>[^<]*</th>\\s*<td>{included}</td>\\s*<td>{excluded}</td>", html);
    }

    private static void AssertSourceRow(string html, string key, string name, params string[] expectedCells)
    {
        var row = Regex.Match(html, $"<tr data-source-key=\"{Regex.Escape(key)}\">(.*?)</tr>", RegexOptions.Singleline);
        Assert.True(row.Success, $"Source row not found: {key}");
        Assert.Contains(name, row.Groups[1].Value);
        var cells = Regex.Matches(row.Groups[1].Value, "<td>(.*?)</td>", RegexOptions.Singleline)
            .Select(match => WebUtility.HtmlDecode(match.Groups[1].Value.Trim()));
        Assert.Equal(expectedCells, cells);
    }
}
