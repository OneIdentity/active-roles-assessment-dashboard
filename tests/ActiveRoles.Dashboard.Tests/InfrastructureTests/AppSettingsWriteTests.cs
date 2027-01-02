using System.Text.Json.Nodes;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Scheduling;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Services.Certificates;
using ActiveRoles.Dashboard.Services.Scheduling;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using NSubstitute;

namespace ActiveRoles.Dashboard.Tests.InfrastructureTests;

public sealed class AppSettingsWriteTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ard-settings-" + Guid.NewGuid().ToString("N"));
    private string BasePath => Path.Combine(_directory, "appsettings.json");
    private string EnvironmentPath => Path.Combine(_directory, "appsettings.Development.json");

    public AppSettingsWriteTests()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(BasePath, "{\"ActiveRoles\":{\"Certificates\":{\"Endpoints\":[]},\"ScheduledTasks\":{\"Tasks\":[]}}}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Stores_write_to_selected_file_and_reload(bool hasEnvironmentFile)
    {
        if (hasEnvironmentFile)
            File.WriteAllText(EnvironmentPath, "{\"Unrelated\":\"preserved\"}");
        var before = File.ReadAllText(BasePath);
        var environment = Substitute.For<IWebHostEnvironment>();
        environment.ContentRootPath.Returns(_directory);
        environment.EnvironmentName.Returns("Development");
        var configuration = new ConfigurationBuilder().SetBasePath(_directory)
            .AddJsonFile("appsettings.json", false, false)
            .AddJsonFile("appsettings.Development.json", true, false).Build();
        var certificates = new CertificateEndpointStore(environment, configuration);
        var tasks = new ScheduledTaskDefinitionStore(environment, configuration, []);

        var endpoint = certificates.Save(new MonitoredCertificateEndpoint { Host = "example.test" });
        certificates.SetWarningDays(42);
        var task = tasks.Save(new ScheduledTaskDefinition
        {
            Name = "Cleanup", Type = ScheduledTaskType.Cleanup,
            Parameters = new() { ["Target"] = "All", ["KeepLatest"] = "5" }
        });
        tasks.SetDataRefreshTime("04:05");

        var selected = hasEnvironmentFile ? EnvironmentPath : BasePath;
        var json = JsonNode.Parse(File.ReadAllText(selected))!;
        Assert.Equal(endpoint.Id, (string?)json["ActiveRoles"]!["Certificates"]!["Endpoints"]![0]!["Id"]);
        Assert.Equal(42, (int?)json["ActiveRoles"]!["Certificates"]!["WarningDays"]);
        Assert.Equal(task.Id, (string?)json["ActiveRoles"]!["ScheduledTasks"]!["Tasks"]![0]!["Id"]);
        Assert.Equal("04:05", (string?)json["ActiveRoles"]!["ScheduledTasks"]!["DataRefresh"]!["TimeOfDay"]);
        Assert.Equal("example.test", configuration["ActiveRoles:Certificates:Endpoints:0:Host"]);
        Assert.Equal("Cleanup", configuration["ActiveRoles:ScheduledTasks:Tasks:0:Name"]);
        if (hasEnvironmentFile)
        {
            Assert.Equal(before, File.ReadAllText(BasePath));
            Assert.Equal("preserved", (string?)json["Unrelated"]);
        }
        else
        {
            Assert.False(File.Exists(EnvironmentPath));
        }

        Assert.True(certificates.Delete(endpoint.Id));
        Assert.True(tasks.Delete(task.Id));
        Assert.Empty(configuration.GetSection("ActiveRoles:Certificates:Endpoints").GetChildren());
        Assert.Empty(configuration.GetSection("ActiveRoles:ScheduledTasks:Tasks").GetChildren());
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
