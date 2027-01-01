namespace ActiveRoles.Dashboard.Models;

public class VirtualAttributeSummary
{
    public int TotalCount { get; set; }
    public List<VirtualAttributeInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

public class VirtualAttributeInfo
{
    public string Name { get; set; } = string.Empty;
    public string LdapDisplayName { get; set; } = string.Empty;
    public bool IsMultivalued { get; set; } = false;
    public bool IsBuiltIn { get; set; } = false;
    public string Guid { get; set; } = string.Empty;
}
