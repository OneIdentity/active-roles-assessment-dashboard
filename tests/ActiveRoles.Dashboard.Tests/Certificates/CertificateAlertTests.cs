using System.Net;
using System.Net.Sockets;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Scheduling;
using ActiveRoles.Dashboard.Services.Certificates;
using ActiveRoles.Dashboard.Services.Notifications;
using ActiveRoles.Dashboard.Services.Scheduling;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Tests.Certificates;

public class CertificateAlertTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "certalert-" + Guid.NewGuid().ToString("N"));

    public CertificateAlertTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Theory]
    [InlineData(CertificateStatus.Ok, CertificateStatus.Expiring, true)]
    [InlineData(null, CertificateStatus.Expired, true)]
    [InlineData(null, CertificateStatus.Ok, false)]
    [InlineData(CertificateStatus.Expiring, CertificateStatus.Expiring, false)]
    [InlineData(CertificateStatus.Expired, CertificateStatus.Expiring, false)]
    [InlineData(CertificateStatus.Expiring, CertificateStatus.Error, true)]
    [InlineData(CertificateStatus.Error, CertificateStatus.Expired, true)]
    public void ShouldAlert_OnlyWhenWorsening(CertificateStatus? previous, CertificateStatus current, bool expected)
    {
        Assert.Equal(expected, CertificateAlertService.ShouldAlert(previous, current, CertificateAlertConfig.DefaultStatuses.ToList()));
    }

    [Fact]
    public void ShouldAlert_RespectsConfiguredStatuses()
    {
        var onlyExpired = new[] { CertificateStatus.Expired };
        Assert.False(CertificateAlertService.ShouldAlert(CertificateStatus.Ok, CertificateStatus.Expiring, onlyExpired));
        Assert.True(CertificateAlertService.ShouldAlert(CertificateStatus.Expiring, CertificateStatus.Expired, onlyExpired));
    }

    [Fact]
    public void EffectiveStatuses_DefaultsWhenUnset()
    {
        Assert.Equal(CertificateAlertConfig.DefaultStatuses, new CertificateAlertConfig().EffectiveStatuses);
        Assert.Empty(new CertificateAlertConfig { Statuses = new() }.EffectiveStatuses);
    }

    [Fact]
    public void BuildMessage_ContainsAllEndpointsWorstFirst()
    {
        var alerts = CertificateAlertService.SelectAlerts(new[]
        {
            Transition("web", CertificateStatus.Ok, CertificateStatus.Expiring),
            Transition("db", CertificateStatus.Ok, CertificateStatus.Expired),
            Transition("fine", CertificateStatus.Ok, CertificateStatus.Ok)
        }, new CertificateAlertConfig());

        Assert.Equal(new[] { "db", "web" }, alerts.Select(a => a.Endpoint.Name));
        var message = CertificateAlertService.BuildMessage(alerts, ["ops@example.com"]);
        Assert.Contains("2 certificate alerts", message.Subject);
        Assert.Contains("db", message.Body);
        Assert.Contains("Valid -> Expiring", message.Body);
        Assert.DoesNotContain("fine", message.Body);
    }

    [Fact]
    public async Task NotifyAsync_SendsOneDigest()
    {
        var sender = new FakeSender();
        var service = CreateService(Configured(), sender);

        var note = await service.NotifyAsync(new[]
        {
            Transition("a", null, CertificateStatus.Error),
            Transition("b", CertificateStatus.Ok, CertificateStatus.Expired)
        });

        var sent = Assert.Single(sender.Sent);
        Assert.Equal(["ops@example.com"], sent.To);
        Assert.Contains("2 endpoint(s)", note);
    }

    [Fact]
    public async Task NotifyAsync_DisabledOrNotConfigured_DoesNotSend()
    {
        var sender = new FakeSender();
        var disabled = Configured();
        disabled.Alerts.Enabled = false;
        Assert.Null(await CreateService(disabled, sender).NotifyAsync(new[] { Transition("a", null, CertificateStatus.Expired) }));

        var noRecipients = Configured();
        noRecipients.Alerts.Recipients.Clear();
        var note = await CreateService(noRecipients, sender).NotifyAsync(new[] { Transition("a", null, CertificateStatus.Expired) });
        Assert.Contains("not configured", note);
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task NotifyAsync_SendFailure_DoesNotThrow()
    {
        var sender = new FakeSender { Fail = true };
        var note = await CreateService(Configured(), sender).NotifyAsync(new[] { Transition("a", null, CertificateStatus.Expired) });
        Assert.Contains("failed", note);
    }

    [Fact]
    public async Task Execute_AlertsOnFirstFailureButNotOnRepeat()
    {
        var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var closedPort = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();

        var config = Configured();
        config.Endpoints.Add(new() { Id = "down", Host = "localhost", Port = closedPort });
        var sender = new FakeSender();
        var results = new CertificateResultStore(_dir, NullLogger<CertificateResultStore>.Instance);
        var executor = new ScheduledCertificateCheckTaskExecutor(new StaticOptions(config), new CertificateInspector(), results, CreateService(config, sender));
        var task = new ScheduledTaskDefinition { Type = ScheduledTaskType.CertificateCheck };
        task.Parameters[ScheduledCertificateCheckTaskExecutor.FailOnExpiredParameter] = "false";

        await executor.ExecuteAsync(task, CancellationToken.None);
        Assert.Single(sender.Sent);

        await executor.ExecuteAsync(task, CancellationToken.None);
        Assert.Single(sender.Sent);
    }

    [Fact]
    public void ParseRecipients_SplitsAndValidates()
    {
        var (valid, invalid) = SmtpEmailSender.ParseRecipients("a@example.com; b@example.com\nnot-an-address, A@example.com");
        Assert.Equal(["a@example.com", "b@example.com"], valid);
        Assert.Equal(["not-an-address"], invalid);
    }

    private static CertificateStatusTransition Transition(string name, CertificateStatus? previous, CertificateStatus current) =>
        new(new MonitoredCertificateEndpoint { Id = name, Name = name, Host = name + ".example.com" }, previous,
            new CertificateInspectionResult { Host = name + ".example.com", Status = current });

    private static CertificateMonitoringConfig Configured()
    {
        var config = new CertificateMonitoringConfig();
        config.Alerts.Enabled = true;
        config.Alerts.Recipients.Add("ops@example.com");
        return config;
    }

    private static CertificateAlertService CreateService(CertificateMonitoringConfig config, IEmailSender sender) =>
        new(new StaticOptions(config), sender, NullLogger<CertificateAlertService>.Instance);

    private sealed class FakeSender : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = new();
        public bool Fail { get; init; }
        public bool IsConfigured => true;

        public Task SendAsync(EmailMessage message, CancellationToken ct = default)
        {
            if (Fail) throw new InvalidOperationException("smtp down");
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class StaticOptions(CertificateMonitoringConfig value) : IOptionsMonitor<CertificateMonitoringConfig>
    {
        public CertificateMonitoringConfig CurrentValue => value;
        public CertificateMonitoringConfig Get(string? name) => value;
        public IDisposable? OnChange(Action<CertificateMonitoringConfig, string?> listener) => null;
    }
}
