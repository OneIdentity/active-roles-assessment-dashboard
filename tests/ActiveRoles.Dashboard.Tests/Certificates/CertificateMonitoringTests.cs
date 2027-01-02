using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Scheduling;
using ActiveRoles.Dashboard.Services.Certificates;
using ActiveRoles.Dashboard.Services.Scheduling;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Tests.Certificates;

public class CertificateMonitoringTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "certmon-" + Guid.NewGuid().ToString("N"));

    public CertificateMonitoringTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Theory]
    [InlineData("", 443, false)]
    [InlineData("sql01.example.com", 1433, true)]
    [InlineData("10.0.0.5", 443, true)]
    [InlineData("bad host", 443, false)]
    [InlineData("sql01", 0, false)]
    [InlineData("sql01", 70000, false)]
    public void Validate_ChecksHostAndPort(string host, int port, bool valid)
    {
        var errors = CertificateEndpointStore.Validate(new MonitoredCertificateEndpoint { Host = host, Port = port });
        Assert.Equal(valid, errors.Count == 0);
    }

    [Fact]
    public void EndpointStore_SavesUpdatesAndDeletes()
    {
        var path = Path.Combine(_dir, "appsettings.json");
        File.WriteAllText(path, "{ \"ActiveRoles\": { \"Other\": 1 } }");
        var store = new CertificateEndpointStore(path);

        var saved = store.Save(new MonitoredCertificateEndpoint { Host = " sql01 ", Port = 1433, Protocol = CertificateEndpointProtocol.SqlServer, Environment = "prod" });
        Assert.False(string.IsNullOrEmpty(saved.Id));
        var json = File.ReadAllText(path);
        Assert.Contains("\"SqlServer\"", json);
        Assert.Contains("\"sql01\"", json);
        Assert.Contains("\"Other\": 1", json);
        Assert.DoesNotContain("DisplayName", json);

        saved.Enabled = false;
        store.Save(saved);
        Assert.Single(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!["ActiveRoles"]!["Certificates"]!["Endpoints"]!.AsArray());

        Assert.True(store.Delete(saved.Id));
        Assert.False(store.Delete(saved.Id));
    }

    [Fact]
    public void ResultStore_PersistsLatestAndPrunes()
    {
        var store = new CertificateResultStore(_dir, NullLogger<CertificateResultStore>.Instance);
        store.Set(new CertificateEndpointResult { EndpointId = "a", Result = new CertificateInspectionResult { Host = "a", Status = CertificateStatus.Ok } });
        store.Set(new CertificateEndpointResult { EndpointId = "a", Result = new CertificateInspectionResult { Host = "a", Status = CertificateStatus.Expired } });
        store.Set(new CertificateEndpointResult { EndpointId = "b", Result = new CertificateInspectionResult { Host = "b" } });

        var reloaded = new CertificateResultStore(_dir, NullLogger<CertificateResultStore>.Instance);
        Assert.Equal(CertificateStatus.Expired, reloaded.Get("a")!.Result.Status);
        reloaded.Prune(new[] { "a" });
        Assert.Null(reloaded.Get("b"));
        Assert.Single(reloaded.GetAll());
    }

    [Fact]
    public void SelectEndpoints_FiltersDisabledAndEnvironment()
    {
        var config = new CertificateMonitoringConfig
        {
            Endpoints =
            {
                new() { Id = "1", Host = "a", Environment = "prod" },
                new() { Id = "2", Host = "b", Environment = "test" },
                new() { Id = "3", Host = "c", Environment = "prod", Enabled = false }
            }
        };
        Assert.Equal(2, ScheduledCertificateCheckTaskExecutor.SelectEndpoints(config, null).Count);
        Assert.Equal("1", Assert.Single(ScheduledCertificateCheckTaskExecutor.SelectEndpoints(config, "PROD")).Id);
    }

    [Fact]
    public void ParseOptions_ValidatesFailOnExpired()
    {
        var task = new ScheduledTaskDefinition { Type = ScheduledTaskType.CertificateCheck };
        Assert.True(ScheduledCertificateCheckTaskExecutor.ParseOptions(task).FailOnExpired);
        task.Parameters[ScheduledCertificateCheckTaskExecutor.FailOnExpiredParameter] = "maybe";
        Assert.Throws<InvalidOperationException>(() => ScheduledCertificateCheckTaskExecutor.ParseOptions(task));
        var executor = new ScheduledCertificateCheckTaskExecutor(new StaticOptions(new CertificateMonitoringConfig()), new CertificateInspector(), null!);
        Assert.Equal("Task parameter 'FailOnExpired' must be true or false.", Assert.Single(executor.ValidateParameters(task)));
    }

    [Fact]
    public async Task Execute_StoresResultsAndFailsWhenUnreachable()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var openPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cert = CreateCert();
        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var ssl = new SslStream(client.GetStream());
            await ssl.AuthenticateAsServerAsync(cert);
        });

        var closedListener = new TcpListener(IPAddress.Loopback, 0);
        closedListener.Start();
        var closedPort = ((IPEndPoint)closedListener.LocalEndpoint).Port;
        closedListener.Stop();

        var config = new CertificateMonitoringConfig();
        config.Endpoints.Add(new() { Id = "ok", Host = "localhost", Port = openPort, Environment = "lab" });
        config.Endpoints.Add(new() { Id = "down", Host = "localhost", Port = closedPort, Environment = "lab" });
        var results = new CertificateResultStore(_dir, NullLogger<CertificateResultStore>.Instance);
        var executor = new ScheduledCertificateCheckTaskExecutor(new StaticOptions(config), new CertificateInspector(), results);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            executor.ExecuteAsync(new ScheduledTaskDefinition { Type = ScheduledTaskType.CertificateCheck }, CancellationToken.None));
        Assert.Contains("1 unreachable", ex.Message);
        Assert.Equal(CertificateStatus.Ok, results.Get("ok")!.Result.Status);
        Assert.Equal("lab", results.Get("ok")!.Environment);
        Assert.Equal(CertificateStatus.Error, results.Get("down")!.Result.Status);
        await serverTask.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static X509Certificate2 CreateCert()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        req.CertificateExtensions.Add(san.Build());
        using var c = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(365));
        return X509CertificateLoader.LoadPkcs12(c.Export(X509ContentType.Pfx), null);
    }

    private sealed class StaticOptions(CertificateMonitoringConfig value) : IOptionsMonitor<CertificateMonitoringConfig>
    {
        public CertificateMonitoringConfig CurrentValue => value;
        public CertificateMonitoringConfig Get(string? name) => value;
        public IDisposable? OnChange(Action<CertificateMonitoringConfig, string?> listener) => null;
    }
}
