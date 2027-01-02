using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ActiveRoles.Dashboard.Collection;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Tests.Settings;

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
        Assert.Matches("(?s)<div class=\"form-group-checkbox\">\\s*<label>\\s*<input type=\"checkbox\" name=\"ExcludedLicensingSources\"", html);
        Assert.Contains("View the saved source statistics on the Licensing dashboard", html);
        Assert.DoesNotContain("Saved source classification preview", html);
        Assert.DoesNotContain("Statistics by source", html);
        Assert.DoesNotContain("data-source-statistic=", html);
        Assert.DoesNotContain("data-source-key=", html);
        Assert.Matches($"<input type=\"checkbox\" name=\"ExcludedLicensingSources\" value=\"Domain.{Id}\"\\s*/>", html);
        Assert.Contains("<span>Example domain (Domain)</span>", html);
        Assert.DoesNotContain($"<code>Domain.{Id}</code>", html);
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
        form.Remove("ExcludedLicensingSources");
        var cleared = await client.PostAsync("/Settings", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        var after = await client.GetStringAsync("/Settings");
        Assert.Matches($"<input type=\"checkbox\" name=\"ExcludedLicensingSources\" value=\"Domain.{Id}\"\\s*/>", after);

        form["ExcludedLicensingSources"] = $"Partition.{Id}";
        var partitionSave = await client.PostAsync("/Settings", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.OK, partitionSave.StatusCode);
        var partitionSettings = await client.GetStringAsync("/Settings");
        Assert.Matches($"<input type=\"checkbox\" name=\"ExcludedLicensingSources\" value=\"Partition.{Id}\" checked=\"checked\"\\s*/>", partitionSettings);

        form["ExcludedLicensingSources"] = $"Azure.{Id}";
        var tenantSave = await client.PostAsync("/Settings", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.OK, tenantSave.StatusCode);
        var tenantSettings = await client.GetStringAsync("/Settings");
        Assert.Matches($"<input type=\"checkbox\" name=\"ExcludedLicensingSources\" value=\"Azure.{Id}\" checked=\"checked\"\\s*/>", tenantSettings);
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
        Assert.Contains("Missing domain", missing);
        Assert.Contains("Not found in the latest statistics", missing);
        Assert.Contains("value=\"Domain.22222222-2222-2222-2222-222222222222\"", missing);
        Assert.DoesNotContain("<code>Domain.22222222-2222-2222-2222-222222222222</code>", missing);
        Assert.DoesNotContain("data-source-statistic=", missing);

        summary.ManagedObjects!.Error = "Statistics failed";
        var failed = await client.GetStringAsync("/Settings");
        Assert.Contains("Statistics failed", failed);
        Assert.DoesNotContain("data-source-statistic=", failed);
    }

}
