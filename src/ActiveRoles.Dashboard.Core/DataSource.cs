using System.Text.Json.Serialization;

namespace ActiveRoles.Dashboard.Core;

/// <summary>Logical system a KPI or dataset describes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DataSource>))]
public enum DataSource
{
    ActiveDirectory,
    ActiveRoles,
    EntraId,
    Exchange,
    Licensing,
    AdLds
}
