using System.Globalization;
using System.Text;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Services.Notifications;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Services.Certificates;

/// <summary>One endpoint's status change observed during a check.</summary>
public sealed record CertificateStatusTransition(
    MonitoredCertificateEndpoint Endpoint,
    CertificateStatus? Previous,
    CertificateInspectionResult Current);

/// <summary>
/// Emails a digest of endpoints whose certificate status worsened into an alerting status.
/// Severity: Ok &lt; (not checked) &lt; Expiring &lt; NotYetValid &lt; Error (unreachable) &lt; Expired.
/// Improvements reset the baseline silently, so a later worsening alerts again.
/// </summary>
public sealed class CertificateAlertService
{
    private readonly IOptionsMonitor<CertificateMonitoringConfig> _config;
    private readonly IEmailSender _email;
    private readonly ILogger<CertificateAlertService> _logger;

    public CertificateAlertService(IOptionsMonitor<CertificateMonitoringConfig> config, IEmailSender email, ILogger<CertificateAlertService> logger)
    {
        _config = config;
        _email = email;
        _logger = logger;
    }

    /// <summary>Severity rank; null (never checked) ranks just above Ok.</summary>
    public static int Severity(CertificateStatus? status) => status switch
    {
        CertificateStatus.Ok => 0,
        null => 1,
        CertificateStatus.Expiring => 2,
        CertificateStatus.NotYetValid => 3,
        CertificateStatus.Error => 4,
        CertificateStatus.Expired => 5,
        _ => 0
    };

    /// <summary>True when the transition worsens into a status enabled for alerting.</summary>
    public static bool ShouldAlert(CertificateStatus? previous, CertificateStatus current, IReadOnlyCollection<CertificateStatus> alertStatuses) =>
        alertStatuses.Contains(current) && Severity(current) > Severity(previous);

    public static IReadOnlyList<CertificateStatusTransition> SelectAlerts(IEnumerable<CertificateStatusTransition> transitions, CertificateAlertConfig config) =>
        transitions.Where(t => ShouldAlert(t.Previous, t.Current.Status, config.EffectiveStatuses))
            .OrderByDescending(t => Severity(t.Current.Status))
            .ThenBy(t => t.Endpoint.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static string StatusLabel(CertificateStatus? status) => status switch
    {
        null => "Not checked",
        CertificateStatus.Ok => "Valid",
        CertificateStatus.Expiring => "Expiring",
        CertificateStatus.Expired => "Expired",
        CertificateStatus.NotYetValid => "Not yet valid",
        CertificateStatus.Error => "Unreachable",
        _ => status.ToString()!
    };

    public static EmailMessage BuildMessage(IReadOnlyList<CertificateStatusTransition> alerts, IReadOnlyList<string> recipients)
    {
        var worst = alerts.Max(a => Severity(a.Current.Status));
        var subject = alerts.Count == 1
            ? $"[Active Roles Dashboard] Certificate {StatusLabel(alerts[0].Current.Status).ToLowerInvariant()}: {alerts[0].Endpoint.DisplayName}"
            : $"[Active Roles Dashboard] {alerts.Count} certificate alerts ({StatusLabel(alerts.First(a => Severity(a.Current.Status) == worst).Current.Status).ToLowerInvariant()} and more)";

        var body = new StringBuilder();
        body.AppendLine("The certificate status of the following monitored endpoints has worsened:");
        body.AppendLine();
        foreach (var a in alerts)
        {
            var r = a.Current;
            var e = a.Endpoint;
            body.AppendLine($"* {e.DisplayName} ({e.Host}:{e.Port}, {e.Protocol}{(string.IsNullOrWhiteSpace(e.Environment) ? "" : ", " + e.Environment)})");
            body.AppendLine($"  Status: {StatusLabel(a.Previous)} -> {StatusLabel(r.Status)}");
            if (!string.IsNullOrWhiteSpace(r.Subject)) body.AppendLine($"  Subject: {r.Subject}");
            if (r.NotAfterUtc is { } notAfter)
                body.AppendLine($"  Expires: {notAfter.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC ({r.DaysRemaining} days)");
            if (!string.IsNullOrWhiteSpace(r.Error)) body.AppendLine($"  Error: {r.Error}");
            body.AppendLine();
        }
        body.AppendLine($"Checked at {DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC.");
        body.AppendLine("This message was sent by the Active Roles Dashboard certificate monitoring.");
        return new EmailMessage(recipients, subject, body.ToString());
    }

    /// <summary>
    /// Sends one digest email for the alerting transitions. Never throws: returns a short note for the
    /// run summary (null when nothing needed sending).
    /// </summary>
    public async Task<string?> NotifyAsync(IEnumerable<CertificateStatusTransition> transitions, CancellationToken ct = default)
    {
        var config = _config.CurrentValue.Alerts;
        if (!config.Enabled)
            return null;

        var alerts = SelectAlerts(transitions, config);
        if (alerts.Count == 0)
            return null;

        var recipients = config.Recipients.Where(r => !string.IsNullOrWhiteSpace(r)).ToList();
        if (recipients.Count == 0 || !_email.IsConfigured)
        {
            _logger.LogWarning("Certificate alert for {Count} endpoint(s) not sent: SMTP or recipients are not configured.", alerts.Count);
            return $"Alert not sent for {alerts.Count} endpoint(s): email is not configured.";
        }

        try
        {
            await _email.SendAsync(BuildMessage(alerts, recipients), ct);
            _logger.LogInformation("Certificate alert sent for {Count} endpoint(s) to {Recipients} recipient(s).", alerts.Count, recipients.Count);
            return $"Alert email sent for {alerts.Count} endpoint(s).";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Sending the certificate alert email failed.");
            return $"Alert email for {alerts.Count} endpoint(s) failed: {ex.Message}";
        }
    }
}
