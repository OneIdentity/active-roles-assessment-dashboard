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
            Items = [new() { Category = "Domain", SourceGuid = Id, DisplayName = "Example domain", CollectionFailure = "false", CountsValid = true }]
        }] } };
        app.Services.GetRequiredService<DashboardCacheHolder>().Publish(new DashboardSupersetSnapshot(summary, DateTimeOffset.UtcNow));

        var html = await client.GetStringAsync("/Settings");
        Assert.Contains("Example domain", html);
        Assert.Contains("Preview only", html);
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
        form.Remove("ExcludedLicensingSources");
        var cleared = await client.PostAsync("/Settings", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        var after = await client.GetStringAsync("/Settings");
        Assert.Matches($"<input type=\"checkbox\" name=\"ExcludedLicensingSources\" value=\"Domain.{Id}\"\\s*/>", after);
    }
}
