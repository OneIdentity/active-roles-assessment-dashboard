
namespace ActiveRoles.Dashboard.Scheduling;

/// <summary>Reads optional string parameters from a scheduled task definition.</summary>
internal static class ScheduledTaskParameters
{
    public static string? Get(ScheduledTaskDefinition task, string key)
    {
        if (task.Parameters == null) return null;
        foreach (var (k, v) in task.Parameters)
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(v))
                return v.Trim();
        return null;
    }
}
