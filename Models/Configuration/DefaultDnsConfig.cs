namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Default base DNs for KPI searches. Grouped under the "DefaultDNs" configuration section.
/// </summary>
public class DefaultDnsConfig
{
    // Single default base DN for all Active Directory KPI searches.
    public string ActiveDirectory { get; set; } = "CN=Active Directory";

    // Default base DN for Active Roles configuration objects.
    public string ARConfiguration { get; set; } = "CN=Configuration";

    // Base DN under which Active Roles exposes connected Azure/Entra tenants.
    // Each immediate child container is a tenant (e.g. CN=contoso.onmicrosoft.com,CN=Azure,CN=Configuration).
    public string AzureConfiguration { get; set; } = "CN=Azure,CN=Configuration";
}
