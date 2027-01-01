namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Licensed entitlement thresholds for the Managed Objects (Licensing) KPI. Grouped
/// under the "Licensing" configuration section. A value of 0 means "not configured".
/// </summary>
public class LicensingConfig
{
    public int DomainObjects { get; set; }
    public int PartitionObjects { get; set; }
    public int AzureObjects { get; set; }
    public int SaasObjects { get; set; }
    public int TotalObjects { get; set; }
    public Dictionary<string, string> ExcludedSources { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
