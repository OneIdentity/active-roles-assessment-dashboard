using ActiveRolesDashboard.Services.Certificates;

namespace ActiveRolesDashboard.Models;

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
}

/// <summary>Latest stored check result for one monitored endpoint.</summary>
public class CertificateEndpointResult
{
    public string EndpointId { get; set; } = string.Empty;
    public string Environment { get; set; } = string.Empty;
    public CertificateInspectionResult Result { get; set; } = new();
}
