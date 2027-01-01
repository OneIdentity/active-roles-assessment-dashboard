using System.Text.Json.Serialization;

namespace ActiveRoles.Dashboard.Core;

/// <summary>Kinds of work a scheduled task can perform.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScheduledTaskType
{
    DataRefresh,
    Snapshot,
    Assessment,
    Cleanup,
    CertificateCheck
}
