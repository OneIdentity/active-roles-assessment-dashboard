namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Custom LDAP filter overrides. Grouped under the "CustomFilters" configuration section.
/// Blank means "use the corresponding default filter".
/// </summary>
public class CustomFiltersConfig
{
    public string NoManagerUser { get; set; } = string.Empty;
    public string NoManagerServiceAccount { get; set; } = string.Empty;
}
