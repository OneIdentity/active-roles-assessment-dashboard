using System.Text.Json.Serialization;

namespace ActiveRoles.Dashboard.Models;

public class ServerSummary
{
    public int TotalCount { get; set; }
    public List<ServerInfo> Items { get; set; } = new();
    public string? Error { get; set; }
}

public class ServerInfo : IPermissionScoped
{
    public string ServerName { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public bool VerboseLogging { get; set; } = false;
    public string Guid { get; set; } = string.Empty;

    [JsonIgnore] public IReadOnlyCollection<string> EffectiveLinkGuids { get; set; } = System.Array.Empty<string>();
    [JsonIgnore] public string ObjectClass { get; set; } = string.Empty;
}
