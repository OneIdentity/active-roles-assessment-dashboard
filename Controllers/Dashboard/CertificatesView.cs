namespace ActiveRoles.Dashboard.Controllers;

/// <summary>Latest result for one monitored endpoint.</summary>
public sealed class CertificateRow
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Environment { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; }
    public string Protocol { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    /// <summary>"Ok" | "Expiring" | "Expired" | "NotYetValid" | "Error" | "NotChecked".</summary>
    public string Status { get; set; } = string.Empty;
    public string? Subject { get; set; }
    public string? Issuer { get; set; }
    public DateTime? NotAfterUtc { get; set; }
    public int? DaysRemaining { get; set; }
    public bool? HostnameMatches { get; set; }
    public bool? SelfSigned { get; set; }
    public int ChainErrorCount { get; set; }
    public string? Error { get; set; }
    public DateTime? CheckedAtUtc { get; set; }
}

public sealed class CertificatesView
{
    public int WarningDays { get; set; }
    public int Total { get; set; }
    public int Ok { get; set; }
    public int Expiring { get; set; }
    public int Expired { get; set; }
    public int NotYetValid { get; set; }
    public int Unreachable { get; set; }
    public int NotChecked { get; set; }
    /// <summary>Checked endpoints whose certificate does not match the host name, is self-signed or has chain errors.</summary>
    public int TrustIssues { get; set; }
    /// <summary>Certificate KPIs rendered as standard KPI tiles (thresholds configurable via ActiveRoles:KpiThresholds).</summary>
    public List<ViewKpi> Kpis { get; set; } = new();
    public List<CertificateRow> Endpoints { get; set; } = new();
}
