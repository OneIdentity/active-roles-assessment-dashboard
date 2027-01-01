using ActiveRoles.Dashboard.Services.Certificates;

namespace ActiveRoles.Dashboard.Models;

/// <summary>An endpoint whose presented certificate is checked by the certificate monitoring task.</summary>
public class MonitoredCertificateEndpoint
{
    /// <summary>Stable identifier; stored results are keyed by it.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Optional display name (e.g. "Active Roles database").</summary>
    public string Name { get; set; } = string.Empty;

    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 443;

    public CertificateEndpointProtocol Protocol { get; set; } = CertificateEndpointProtocol.Tls;

    /// <summary>
    /// Environment/forest tag (e.g. "prod.oneidentity.corp"). Results are grouped by it and never merged
    /// across environments; a scheduled task can be restricted to one environment.
    /// </summary>
    public string Environment { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? $"{Host}:{Port}" : Name;
}

/// <summary>Configuration for endpoint certificate monitoring (ActiveRoles:Certificates).</summary>
public class CertificateMonitoringConfig
{
    /// <summary>Certificates expiring within this many days are reported as expiring.</summary>
    public int WarningDays { get; set; } = CertificateInspector.DefaultWarningDays;

    public List<MonitoredCertificateEndpoint> Endpoints { get; set; } = new();

    public CertificateAlertConfig Alerts { get; set; } = new();
}

/// <summary>
/// Email alerts sent when a monitored endpoint's certificate status worsens (ActiveRoles:Certificates:Alerts).
/// </summary>
public class CertificateAlertConfig
{
    public bool Enabled { get; set; }

    /// <summary>Recipient addresses (one global list).</summary>
    public List<string> Recipients { get; set; } = new();

    /// <summary>
    /// Statuses that trigger an alert when an endpoint worsens into them. Null means the defaults
    /// (nullable because configuration binding appends to, rather than replaces, initialized lists).
    /// </summary>
    public List<CertificateStatus>? Statuses { get; set; }

    public static readonly IReadOnlyList<CertificateStatus> DefaultStatuses =
        [CertificateStatus.Expiring, CertificateStatus.NotYetValid, CertificateStatus.Error, CertificateStatus.Expired];

    public IReadOnlyCollection<CertificateStatus> EffectiveStatuses => Statuses ?? (IReadOnlyCollection<CertificateStatus>)DefaultStatuses;
}

/// <summary>Outbound notification channels (ActiveRoles:Notifications).</summary>
public class NotificationsConfig
{
    public SmtpConfig Smtp { get; set; } = new();
}

/// <summary>SMTP server used for email notifications.</summary>
public class SmtpConfig
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 25;
    public bool EnableSsl { get; set; } = true;
    public string Username { get; set; } = string.Empty;

    /// <summary>Data-Protection encrypted password; empty for anonymous relay.</summary>
    public string ProtectedPassword { get; set; } = string.Empty;

    public string From { get; set; } = string.Empty;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(From);
}

/// <summary>Latest stored check result for one monitored endpoint.</summary>
public class CertificateEndpointResult
{
    public string EndpointId { get; set; } = string.Empty;
    public string Environment { get; set; } = string.Empty;
    public CertificateInspectionResult Result { get; set; } = new();
}
