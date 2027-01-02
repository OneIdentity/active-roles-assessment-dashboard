using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Scheduling;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Tests.Settings;

public class SettingsFileWriteTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task System_settings_write_only_to_selected_file(bool hasEnvironmentFile)
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        var permissions = JsonSerializer.Serialize(new Dictionary<string, List<string>>
        {
            [nameof(DashboardRole.User)] = [nameof(DashboardPermission.ManageSystemSettings), nameof(DashboardPermission.ManageUserSettings)]
        });
        using var app = new DashboardAppFactory(activeRoles: server)
        {
            ConfigureServices = services => services.AddSingleton<IPostConfigureOptions<ActiveRolesConfig>>(sp =>
                new PostConfigureOptions<ActiveRolesConfig>(Options.DefaultName,
                    config => config.Roles.ProtectedMatrix = sp.GetRequiredService<RolePermissionProtector>().Protect(permissions)))
        };
        var envPath = Path.Combine(app.ContentRoot.Path, "appsettings.Testing.json");
        if (hasEnvironmentFile)
            File.WriteAllText(envPath, "{\"Unrelated\":\"preserved\"}");
        var before = File.ReadAllText(app.ContentRoot.AppSettingsPath);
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
        var html = await client.GetStringAsync("/Settings");
        Assert.Matches("<select id=\"RoleGroupsDirectoryType\"[^>]*class=\"settings-select\"", html);
        foreach (var id in new[] { "Language", "DefaultLanguage" })
        {
            var select = Regex.Match(html, $"<select id=\"{id}\"[^>]*>(.*?)</select>", RegexOptions.Singleline);
            Assert.True(select.Success, $"Missing {id} language selector");
            Assert.Matches("<option value=\"en-US\"[^>]*data-flag=\"/img/flags/en-US.svg\"[^>]*>US English</option>", select.Value);
        }
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(token.Success);

        var response = await client.PostAsync("/Settings", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token.Groups[1].Value,
            ["ApiBaseUrl"] = server.ApiBaseUrl,
            ["RstsUrl"] = server.RstsUrl,
            ["RoleGroupsDirectoryType"] = "1",
            ["Language"] = "en-US",
            ["DefaultLanguage"] = "en-US",
            ["SmtpHost"] = "mail.example.test",
            ["SmtpFrom"] = "dashboard@example.test",
            ["SmtpPort"] = "25",
            ["CertAlertsEnabled"] = "true",
            ["CertAlertRecipients"] = "ops@example.test"
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var selected = hasEnvironmentFile ? envPath : app.ContentRoot.AppSettingsPath;
        var json = JsonNode.Parse(File.ReadAllText(selected))!;
        Assert.Equal("Entra", (string?)json["ActiveRoles"]!["RoleGroups"]!["DirectoryType"]);
        Assert.Equal("mail.example.test", (string?)json["ActiveRoles"]!["Notifications"]!["Smtp"]!["Host"]);
        Assert.Equal("ops@example.test", (string?)json["ActiveRoles"]!["Certificates"]!["Alerts"]!["Recipients"]![0]);
        var live = app.Services.GetRequiredService<IOptionsMonitor<ActiveRolesConfig>>().CurrentValue;
        Assert.Equal("mail.example.test", app.Services.GetRequiredService<IOptionsMonitor<NotificationsConfig>>().CurrentValue.Smtp.Host);
        Assert.Equal("ops@example.test", Assert.Single(app.Services.GetRequiredService<IOptionsMonitor<CertificateMonitoringConfig>>().CurrentValue.Alerts.Recipients));
        Assert.Equal("en-US", (string?)json["ActiveRoles"]!["DefaultLanguage"]);
        Assert.Equal("en-US", live.DefaultLanguage);
        Assert.Equal("en-US", app.Services.GetRequiredService<UserSettingsService>().Load(FakeActiveRolesServer.ValidUser).Language);
        if (hasEnvironmentFile)
        {
            Assert.Equal(before, File.ReadAllText(app.ContentRoot.AppSettingsPath));
            Assert.Equal("preserved", (string?)json["Unrelated"]);
        }
        else
        {
            Assert.False(File.Exists(envPath));
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task Data_refresh_startup_save_preserves_schedule(bool hasEnvironmentFile, bool hasScheduledTime, bool loadOnStartup)
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        var settings = AppSettingsBuilder.Default(server)
            .Set("ActiveRoles:DataRefresh:DailyRefreshTime", "03:15")
            .Remove("ActiveRoles:DataRefresh:LoadOnStartup");
        if (hasScheduledTime)
            settings.Set("ActiveRoles:ScheduledTasks:DataRefresh:TimeOfDay", "04:45");
        else
            settings.Remove("ActiveRoles:ScheduledTasks:DataRefresh");

        var permissions = JsonSerializer.Serialize(new Dictionary<string, List<string>>
        {
            [nameof(DashboardRole.User)] = [nameof(DashboardPermission.ManageSystemSettings)]
        });
        using var app = new DashboardAppFactory(settings.Build(), server)
        {
            ConfigureFakeServiceAccount = true,
            ConfigureServices = services => services.AddSingleton<IPostConfigureOptions<ActiveRolesConfig>>(sp =>
                new PostConfigureOptions<ActiveRolesConfig>(Options.DefaultName,
                    config => config.Roles.ProtectedMatrix = sp.GetRequiredService<RolePermissionProtector>().Protect(permissions)))
        };
        var envPath = Path.Combine(app.ContentRoot.Path, "appsettings.Testing.json");
        if (hasEnvironmentFile)
        {
            var scheduled = hasScheduledTime ? ",\"ScheduledTasks\":{\"DataRefresh\":{\"TimeOfDay\":\"04:45\"}}" : "";
            File.WriteAllText(envPath, "{\"ActiveRoles\":{\"DataRefresh\":{\"DailyRefreshTime\":\"03:15\"}" + scheduled + "}}");
        }

        var baseBefore = File.ReadAllText(app.ContentRoot.AppSettingsPath);
        var selected = hasEnvironmentFile ? envPath : app.ContentRoot.AppSettingsPath;
        var before = JsonNode.Parse(File.ReadAllText(selected))!;
        var scheduleBefore = before["ActiveRoles"]!["ScheduledTasks"]?.DeepClone();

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
        var html = await client.GetStringAsync("/Settings");
        Assert.DoesNotContain("DailyRefreshTime", html);
        Assert.Matches("<input type=\"checkbox\" name=\"LoadOnStartup\" value=\"true\"[^>]*checked", html);
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(token.Success);

        var response = await client.PostAsync("/Settings", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token.Groups[1].Value,
            ["ApiBaseUrl"] = server.ApiBaseUrl,
            ["RstsUrl"] = server.RstsUrl,
            ["LoadOnStartup"] = loadOnStartup ? "true" : "false",
            ["DailyRefreshTime"] = "12:34"
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = JsonNode.Parse(File.ReadAllText(selected))!;
        Assert.Equal(loadOnStartup, (bool?)after["ActiveRoles"]!["DataRefresh"]!["LoadOnStartup"]);
        Assert.Equal("03:15", (string?)after["ActiveRoles"]!["DataRefresh"]!["DailyRefreshTime"]);
        Assert.True(JsonNode.DeepEquals(scheduleBefore, after["ActiveRoles"]!["ScheduledTasks"]));
        var live = app.Services.GetRequiredService<IOptionsMonitor<ActiveRolesConfig>>().CurrentValue;
        Assert.Equal(loadOnStartup, live.DataRefresh.LoadOnStartup);
        Assert.Equal(hasScheduledTime ? "04:45" : "03:15",
            ActiveRoles.Dashboard.Scheduling.ScheduledTaskConfiguration.ResolveDataRefreshTime(
                app.Services.GetRequiredService<IOptionsMonitor<ScheduledTasksConfig>>().CurrentValue, live.DataRefresh));
        if (hasEnvironmentFile)
            Assert.Equal(baseBefore, File.ReadAllText(app.ContentRoot.AppSettingsPath));
    }
}
