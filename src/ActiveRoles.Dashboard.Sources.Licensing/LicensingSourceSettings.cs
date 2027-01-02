using System.Text.Json.Nodes;

namespace ActiveRoles.Dashboard.Sources.Licensing;

/// <summary>Writes validated licensing source selections into the existing configuration document.</summary>
public static class LicensingSourceSettings
{
    public static void Write(JsonObject activeRoles, LicensingSourceSelection selection, IReadOnlyDictionary<string, string>? previous = null)
    {
        ArgumentNullException.ThrowIfNull(activeRoles);
        ArgumentNullException.ThrowIfNull(selection);
        if (selection.Issues.Count != 0)
            throw new InvalidOperationException("Invalid licensing source selections cannot be saved.");

        var licensing = activeRoles["Licensing"] as JsonObject;
        if (activeRoles["Licensing"] is not null && licensing is null)
            throw new InvalidDataException("ActiveRoles:Licensing must be a JSON object.");

        var exclusions = new JsonObject();
        var previousKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in (previous ?? new Dictionary<string, string>()).Keys)
        {
            if (!LicensingSourceExclusions.TryKey(key, out var canonical))
                throw new InvalidDataException($"Invalid licensing source identifier: {key}");
            previousKeys.TryAdd(canonical, key);
            exclusions.Add(key, string.Empty);
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, name) in selection.ExcludedSources)
        {
            if (!LicensingSourceExclusions.TryKey(key, out var canonical) || string.IsNullOrWhiteSpace(name))
                throw new InvalidDataException($"Invalid licensing source identifier or name: {key}");
            if (!seen.Add(canonical))
                throw new InvalidDataException($"Duplicate licensing source identifier: {canonical}");
            exclusions[previousKeys.GetValueOrDefault(canonical, canonical)] = name;
        }
        if (licensing is null)
        {
            licensing = new JsonObject();
            activeRoles["Licensing"] = licensing;
        }
        licensing["ExcludedSources"] = exclusions;
    }
}
