using System.Text.Json.Nodes;

namespace ActiveRolesDashboard.Services;

/// <summary>Writes validated licensing source selections into the existing configuration document.</summary>
public static class LicensingSourceSettings
{
    public static void Write(JsonObject activeRoles, LicensingSourceSelection selection)
    {
        ArgumentNullException.ThrowIfNull(activeRoles);
        ArgumentNullException.ThrowIfNull(selection);
        if (selection.Issues.Count != 0)
            throw new InvalidOperationException("Invalid licensing source selections cannot be saved.");

        var licensing = activeRoles["Licensing"] as JsonObject;
        if (activeRoles["Licensing"] is not null && licensing is null)
            throw new InvalidDataException("ActiveRoles:Licensing must be a JSON object.");

        var exclusions = new JsonObject();
        foreach (var (key, name) in selection.ExcludedSources)
        {
            if (!LicensingSourceExclusions.TryKey(key, out var canonical))
                throw new InvalidDataException($"Invalid licensing source identifier: {key}");
            if (exclusions.ContainsKey(canonical))
                throw new InvalidDataException($"Duplicate licensing source identifier: {canonical}");
            exclusions.Add(canonical, name);
        }
        if (licensing is null)
        {
            licensing = new JsonObject();
            activeRoles["Licensing"] = licensing;
        }
        licensing["ExcludedSources"] = exclusions;
    }
}
