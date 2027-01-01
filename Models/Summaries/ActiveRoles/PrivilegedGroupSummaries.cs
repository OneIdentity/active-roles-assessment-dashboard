using System.Text.Json.Serialization;

namespace ActiveRoles.Dashboard.Models;

public class PrivilegedGroupSummary
{
    public int TotalCount { get; set; }
    public List<PrivilegedGroupMemberInfo> Items { get; set; } = new();
    public string? Error { get; set; }

    // The privileged group object itself (used to launch the nested membership tree).
    public string? GroupDn { get; set; }
    public string? GroupName { get; set; }

    // True when at least one member is reached indirectly (via a nested group).
    public bool HasIndirectMembers => Items.Any(m => string.Equals(m.MembershipType, "Indirect", StringComparison.OrdinalIgnoreCase));
}

public class PrivilegedGroupMemberInfo : IPermissionScoped
{
    public string Name { get; set; } = string.Empty;
    public string Domain { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
    public string MembershipType { get; set; } = string.Empty; // "Direct" or "Indirect"
    public bool IsGroup { get; set; }

    [JsonIgnore] public IReadOnlyCollection<string> EffectiveLinkGuids { get; set; } = System.Array.Empty<string>();
    [JsonIgnore] public string ObjectClass { get; set; } = string.Empty;
}
