namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Defines an LDAP search operation used to retrieve KPI data.
/// Tokens in BaseDn and Filter are resolved at runtime from ActiveRolesConfig.
/// </summary>
public class KpiSearchDefinition
{
    /// <summary>Base DN for the search. Supports tokens: {DefaultADDN}, {DefaultARConfigDN}, {Custom:PropertyName}</summary>
    public string BaseDn { get; init; } = string.Empty;

    /// <summary>LDAP filter. Supports tokens: {ConfigFilter:PropertyName} to reference ActiveRolesConfig filter properties.</summary>
    public string Filter { get; init; } = string.Empty;

    /// <summary>Search scope (typically "sub").</summary>
    public string Scope { get; init; } = "sub";

    /// <summary>Comma-separated list of attributes to return.</summary>
    public string Attributes { get; init; } = "name,distinguishedName";

    /// <summary>For privileged group KPIs: the well-known group name to search for.</summary>
    public string? GroupName { get; init; }

    /// <summary>
    /// When set, this search shares results with other KPIs using the same key.
    /// The service can execute the search once and distribute results to all KPIs referencing it.
    /// </summary>
    public string? SharedSearchKey { get; init; }

    /// <summary>Resolves the BaseDn token to a concrete value using the provided config.</summary>
    public string ResolveBaseDn(ActiveRolesConfig config)
    {
        if (BaseDn == "{DefaultADDN}") return config.DefaultActiveDirectoryDN;
        if (BaseDn == "{DefaultARConfigDN}") return config.DefaultARConfigurationDN;
        return BaseDn;
    }

    /// <summary>Resolves the Filter token to a concrete value using the provided config.</summary>
    public string ResolveFilter(ActiveRolesConfig config)
    {
        if (Filter.StartsWith("{ConfigFilter:") && Filter.EndsWith("}"))
        {
            var propName = Filter["{ConfigFilter:".Length..^1];
            var prop = typeof(DefaultFiltersConfig).GetProperty(propName);
            return prop?.GetValue(config.DefaultFilters)?.ToString() ?? Filter;
        }
        return Filter;
    }

    /// <summary>Resolves the Attributes token to a concrete value using the provided config.</summary>
    public string ResolveAttributes(ActiveRolesConfig config)
    {
        if (Attributes == "{ConfigAttributes:ADUserAccounts}")
        {
            return string.Join(",", config.DefaultADUserAccountAttributes.Concat(config.CustomADUserAccountAttributes).Distinct());
        }
        return Attributes;
    }
}
