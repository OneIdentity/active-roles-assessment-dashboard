using System.Text.Json.Serialization;

namespace ActiveRoles.Dashboard.Core;

/// <summary>
/// The dashboard scope a diagnostics run is associated with. Determines which server
/// types and probe targets are eligible.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DiagnosticsDashboard
{
    ActiveRoles,
    ActiveDirectory,
    EntraId,
    Exchange,
    AdLds
}
