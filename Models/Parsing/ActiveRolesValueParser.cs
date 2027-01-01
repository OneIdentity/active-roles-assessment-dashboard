using System.Globalization;

namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Pure parsers for Active Roles and directory attribute values. Shared by the dashboard collectors,
/// the definition expression functions and the standalone assessment tool.
/// </summary>
internal static class ActiveRolesValueParser
{
    internal static int CountMembershipRules(string conditionsList)
    {
        if (string.IsNullOrEmpty(conditionsList)) return 0;
        // Each rule is enclosed in [...], so count the opening brackets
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

    /// <summary>Extracts the first CN component from a distinguished name, falling back to the raw value.</summary>
    internal static string GetCnFromDn(string dn)
    {
        if (string.IsNullOrEmpty(dn))
            return dn;
        var match = System.Text.RegularExpressions.Regex.Match(dn, @"^CN=((?:\\.|[^,\\])+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? System.Text.RegularExpressions.Regex.Replace(match.Groups[1].Value, @"\\(.)", "$1") : dn;
    }

    internal static ManagedObjectDataPoint? ParseStatisticsRun(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return null;
        try
        {
            var doc = System.Xml.Linq.XDocument.Parse(xml);
            var ns = doc.Root?.GetDefaultNamespace() ?? System.Xml.Linq.XNamespace.None;
            var root = doc.Root;
            if (root == null) return null;

            var dataPoint = new ManagedObjectDataPoint();

            var runTimeAttr = root.Attribute("runTime");
            if (runTimeAttr != null && long.TryParse(runTimeAttr.Value, out var fileTime))
                dataPoint.RunTime = DateTime.FromFileTimeUtc(fileTime);
            else
                dataPoint.HasInvalidRunTime = true;

            dataPoint.ServiceName = root.Attribute("serviceName")?.Value ?? "";

            var allItems = new List<ManagedObjectItem>();

            foreach (var domain in root.Descendants(ns + "Domain"))
            {
                allItems.Add(new ManagedObjectItem
                {
                    DisplayName = domain.Element(ns + "DisplayName")?.Value ?? "",
                    Category = "Domain",
                    Count = int.TryParse(domain.Element(ns + "Count")?.Value, out var c) ? c : 0,
                    SourceGuid = domain.Element(ns + "Guid")?.Value ?? "",
                    DistinguishedName = domain.Element(ns + "DN")?.Value ?? "",
                    CollectionFailure = domain.Element(ns + "IsFailure")?.Value ?? "",
                    CountsValid = int.TryParse(domain.Element(ns + "Count")?.Value, out var domainCount) && domainCount >= 0
                });
            }

            foreach (var partition in root.Descendants(ns + "Partition"))
            {
                allItems.Add(new ManagedObjectItem
                {
                    DisplayName = partition.Element(ns + "DisplayName")?.Value ?? "",
                    Category = "Partition",
                    Count = int.TryParse(partition.Element(ns + "Count")?.Value, out var c) ? c : 0,
                    SourceGuid = partition.Element(ns + "Guid")?.Value ?? "",
                    DistinguishedName = partition.Element(ns + "DN")?.Value ?? "",
                    CollectionFailure = partition.Element(ns + "IsFailure")?.Value ?? "",
                    CountsValid = int.TryParse(partition.Element(ns + "Count")?.Value, out var partitionCount) && partitionCount >= 0
                });
            }

            foreach (var azure in root.Descendants(ns + "AzureCount"))
            {
                var cloudOnly = int.TryParse(azure.Element(ns + "CloudOnlyCount")?.Value, out var co) ? co : 0;
                var hybrid = int.TryParse(azure.Element(ns + "HybridCount")?.Value, out var hy) ? hy : 0;
                var guest = int.TryParse(azure.Element(ns + "GuestCount")?.Value, out var gu) ? gu : 0;
                allItems.Add(new ManagedObjectItem
                {
                    DisplayName = azure.Element(ns + "DisplayName")?.Value ?? "",
                    Category = "Azure",
                    Count = cloudOnly + hybrid + guest,
                    CloudOnlyCount = cloudOnly,
                    HybridCount = hybrid,
                    GuestCount = guest,
                    SourceGuid = azure.Element(ns + "Guid")?.Value ?? "",
                    DistinguishedName = azure.Element(ns + "DN")?.Value ?? "",
                    CollectionFailure = azure.Element(ns + "IsFailure")?.Value ?? "",
                    CountsValid = int.TryParse(azure.Element(ns + "CloudOnlyCount")?.Value, out var cloudCount) && cloudCount >= 0
                        && int.TryParse(azure.Element(ns + "HybridCount")?.Value, out var hybridCount) && hybridCount >= 0
                        && int.TryParse(azure.Element(ns + "GuestCount")?.Value, out var guestCount) && guestCount >= 0
                        && (long)cloudCount + hybridCount + guestCount <= int.MaxValue
                });
            }

            // SAAS objects (e.g. Starling Connect) are not relevant to Active Roles licensing,
            // so they are intentionally excluded from the managed-object statistics surface.

            dataPoint.Items = allItems;
            return dataPoint;
        }
        catch
        {
            return null;
        }
    }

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
        else
        {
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
}
