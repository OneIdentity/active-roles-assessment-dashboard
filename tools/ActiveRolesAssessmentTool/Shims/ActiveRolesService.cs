using System.Globalization;
using ActiveRoles.Dashboard.Models;

namespace ActiveRoles.Dashboard.Services;

/// <summary>
/// Tool-only stand-in exposing the pure parsing helpers of the dashboard's ActiveRolesService
/// that the linked definition and model code call. The dashboard class itself is not linked
/// because it carries the Active Roles REST client and COM dependencies.
/// Keep these bodies identical to Services/ActiveRolesService.cs.
/// </summary>
internal static class ActiveRolesService
{
    internal static int CountMembershipRules(string conditionsList)
    {
        if (string.IsNullOrEmpty(conditionsList)) return 0;
        int count = 0;
        foreach (var c in conditionsList)
        {
            if (c == '[') count++;
        }
        return count;
    }

    private static DateTime? ParseFileTime(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!long.TryParse(raw, out var ticks) || ticks <= 0) return null;
        try { return DateTime.FromFileTimeUtc(ticks); }
        catch { return null; }
    }

    internal static DateTime? ParseArTime(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dto))
            return dto.UtcDateTime;
        return ParseFileTime(raw);
    }

    internal static ReplicationRole ParseReplicationRole(string? value) =>
        int.TryParse(value, out var n) && Enum.IsDefined(typeof(ReplicationRole), n)
            ? (ReplicationRole)n
            : ReplicationRole.Undefined;

    internal static string MapScriptType(string scriptType)
    {
        if (string.IsNullOrWhiteSpace(scriptType)) return "Unknown";
        return scriptType.Trim() switch
        {
            "0" => "PolicyScript",
            "1" => "ScheduledTaskScript",
            "2" => "LibraryScript",
            _ => scriptType.Trim()
        };
    }

    internal static bool ParseArBool(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var v = value.Trim();
        return v.Equals("TRUE", StringComparison.OrdinalIgnoreCase) || v == "1";
    }

    internal static string GetCnFromDn(string dn)
    {
        if (string.IsNullOrEmpty(dn))
            return dn;
        var match = System.Text.RegularExpressions.Regex.Match(dn, @"^CN=((?:\\.|[^,\\])+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? System.Text.RegularExpressions.Regex.Replace(match.Groups[1].Value, @"\\(.)", "$1") : dn;
    }

    /// <summary>Active Roles statistics are not available outside Active Roles.</summary>
    internal static ManagedObjectDataPoint? ParseStatisticsRun(string xml) => null;

    internal static int CountApeRules(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return 0;
        try
        {
            var doc = System.Xml.Linq.XDocument.Parse(xml);
            return doc.Descendants("APE").Count();
        }
        catch
        {
            return 0;
        }
    }

    internal static string GetFriendlyOSName(string operatingSystem, string operatingSystemVersion)
    {
        bool isServer = operatingSystem.Contains("server", StringComparison.OrdinalIgnoreCase);

        if (isServer)
        {
            return operatingSystemVersion switch
            {
                "6.1" => "Windows Server 2008 R2",
                "6.3" => "Windows Server 2012 R2",
                "10.0 (14393)" => "Windows Server 2016",
                "10.0 (17763)" => "Windows Server 2019",
                "10.0 (20348)" => "Windows Server 2022",
                "10.0 (26100)" => "Windows Server 2025",
                _ => operatingSystem
            };
        }

        return operatingSystemVersion switch
        {
            "6.1" => "Windows 7",
            "6.3" => "Windows 8.1",
            "10.0 (19045)" => "Windows 10 22H2",
            "10.0 (22621)" => "Windows 11 22H2",
            "10.0 (22631)" => "Windows 11 23H2",
            "10.0 (26200)" => "Windows 11 Enterprise",
            "10.0 (26100)" => "Windows 11 Pro",
            _ => operatingSystem
        };
    }
}
