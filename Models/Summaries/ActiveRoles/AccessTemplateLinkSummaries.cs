namespace ActiveRoles.Dashboard.Models;

public class AccessTemplateLinkSummary
{
    public int TotalCount { get; set; }
    public List<AccessTemplateLinkInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

public class AccessTemplateLinkInfo
{
    public string Name { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
    public string Trustee { get; set; } = string.Empty;
    public string DirectoryObject { get; set; } = string.Empty;
    public string AccessTemplate { get; set; } = string.Empty;

    /// <summary>True when the trustee resolves to a user account rather than a group.</summary>
    public bool IsUserTrustee { get; set; }

    /// <summary>True when the link is scoped at a domain root or the Active Directory root container.</summary>
    public bool IsRootScope { get; set; }

    /// <summary>
    /// True when the link is an Active Roles predefined/system link
    /// (edsaIsPredefined=TRUE and edsaSystemObject=TRUE), rather than a user-defined delegation.
    /// </summary>
    public bool IsPredefined { get; set; }

    /// <summary>
    /// Comma-separated list of key attributes that are missing, marking the link as orphaned.
    /// Empty when the link is healthy.
    /// </summary>
    public string MissingAttributes { get; set; } = string.Empty;
}
