namespace ActiveRoles.Dashboard.Models;

public class GroupFamilySummary
{
    public int TotalCount { get; set; }
    public List<GroupFamilyInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

public class GroupFamilyInfo
{
    public string Name { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
}
