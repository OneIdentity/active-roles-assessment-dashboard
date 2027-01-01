namespace ActiveRoles.Dashboard.Models;

public class AccessTemplateSummary
{
    public int TotalCount { get; set; }
    public List<AccessTemplateInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

public class AccessTemplateInfo
{
    public string Name { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
    public string Parent { get; set; } = string.Empty;
    public string Guid { get; set; } = string.Empty;
    public bool IsBuiltIn { get; set; } = false;
}
