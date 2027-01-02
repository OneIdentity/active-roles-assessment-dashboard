using System.Net;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Scheduling;
using ActiveRoles.Dashboard.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;

namespace ActiveRoles.Dashboard.Tests.InfrastructureTests;

public class PackagedConfigurationTests
{
    [Fact]
    public void Packaged_settings_are_unconfigured_and_bind_cleanly()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(RepositoryPaths.PackagedAppSettings, optional: false)
            .Build();
        var settings = configuration.GetSection("ActiveRoles").Get<ActiveRolesConfig>();
        var certificates = configuration.GetSection("ActiveRoles:Certificates").Get<CertificateMonitoringConfig>() ?? new();
        var scheduledTasks = configuration.GetSection("ActiveRoles:ScheduledTasks").Get<ScheduledTasksConfig>() ?? new();
        var notifications = configuration.GetSection("ActiveRoles:Notifications").Get<NotificationsConfig>() ?? new();

        Assert.NotNull(settings);
        Assert.True(string.IsNullOrEmpty(settings.ApiBaseUrl));
        Assert.True(string.IsNullOrEmpty(settings.RstsUrl));
        Assert.True(string.IsNullOrEmpty(settings.WebInterfaceUrl));
        Assert.True(string.IsNullOrEmpty(settings.ServiceAccount.Username));
        Assert.True(string.IsNullOrEmpty(settings.ServiceAccount.ProtectedPassword));
        var roleGroups = configuration.GetSection("ActiveRoles:RoleGroups");
        Assert.Equal("ActiveDirectory", roleGroups["DirectoryType"]);
        Assert.Equal("", roleGroups["ActiveRolesAdmins"]);
        Assert.Equal("", roleGroups["DashboardAdmins"]);
        Assert.Equal("", roleGroups["Auditors"]);
        Assert.Equal("", roleGroups["PowerUsers"]);
        Assert.Equal(RoleGroupDirectoryType.ActiveDirectory, settings.RoleGroups.DirectoryType);
        Assert.True(string.IsNullOrEmpty(settings.RoleGroups.ActiveRolesAdmins));
        Assert.True(string.IsNullOrEmpty(settings.RoleGroups.DashboardAdmins));
        Assert.True(string.IsNullOrEmpty(settings.RoleGroups.Auditors));
        Assert.True(string.IsNullOrEmpty(settings.RoleGroups.PowerUsers));
        Assert.Equal(0, settings.Licensing.DomainObjects);
        Assert.Equal(0, settings.Licensing.PartitionObjects);
        Assert.Equal(0, settings.Licensing.AzureObjects);
        Assert.Equal(0, settings.Licensing.SaasObjects);
        Assert.Equal(0, settings.Licensing.TotalObjects);
        Assert.Empty(certificates.Endpoints);
        Assert.False(certificates.Alerts.Enabled);
        Assert.Empty(certificates.Alerts.Recipients);
        Assert.Equal(CertificateAlertConfig.DefaultStatuses, certificates.Alerts.EffectiveStatuses);
        Assert.Empty(scheduledTasks.Tasks);
        Assert.False(notifications.Smtp.IsConfigured);
        Assert.True(string.IsNullOrEmpty(notifications.Smtp.Host));
        Assert.True(string.IsNullOrEmpty(notifications.Smtp.From));
        Assert.True(string.IsNullOrEmpty(notifications.Smtp.Username));
        Assert.True(string.IsNullOrEmpty(notifications.Smtp.ProtectedPassword));
    }

    [Fact]
    public async Task Packaged_settings_start_the_setup_wizard()
    {
        using var app = new DashboardAppFactory(AppSettingsBuilder.Packaged().Build());
        using var client = app.CreateNonRedirectingClient();

        var response = await client.GetAsync("/Setup");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("id=\"setupForm\"", await response.Content.ReadAsStringAsync());
    }
}
