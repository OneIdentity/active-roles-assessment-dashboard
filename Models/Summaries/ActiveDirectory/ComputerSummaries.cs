using System.Text.Json;
using System.Text.Json.Serialization;

namespace ActiveRoles.Dashboard.Models;

public class ComputersSummary
{
    public int TotalCount { get; set; }
    public List<JsonElement> Items { get; set; } = new();
    public string? Error { get; set; }

    /// <summary>Reduces this summary to items whose domain is in <paramref name="effectiveDomains"/>.</summary>
    public ComputersSummary Filter(ISet<string> effectiveDomains)
    {
        if (Error != null || effectiveDomains == null)
            return this;

        var items = Items.Where(i => effectiveDomains.Contains(SegmentAttributes.DomainOf(i))).ToList();
        return new ComputersSummary { TotalCount = items.Count, Items = items, Error = null };
    }
}

public class ComputerBreakdownSummary
{
    public int TotalCount { get; set; }
    public List<ComputerBreakdownInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

public class ComputerBreakdownInfo : IPermissionScoped
{
    public string Name { get; set; } = string.Empty;
    public string Domain { get; set; } = string.Empty;
    public string OperatingSystem { get; set; } = string.Empty;
    public string OperatingSystemVersion { get; set; } = string.Empty;
    public string FriendlyOSName { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;

    [JsonIgnore] public IReadOnlyCollection<string> EffectiveLinkGuids { get; set; } = System.Array.Empty<string>();
    [JsonIgnore] public string ObjectClass { get; set; } = string.Empty;
}
