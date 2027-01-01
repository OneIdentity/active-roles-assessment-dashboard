using System.Text.Json;
using System.Text.Json.Serialization;

namespace ActiveRoles.Dashboard.Models;

/// <summary>Application user and group counts of one AD LDS application partition.</summary>
public class AdLdsOverviewPartition
{
    public string ConfigurationNamingContext { get; set; } = string.Empty;
    public string NamingContext { get; set; } = string.Empty;
    /// <summary>Partition root name, or null when it could not be read.</summary>
    public string? DisplayName { get; set; }
    public int ApplicationUsers { get; set; }
    public string? ApplicationUsersError { get; set; }
    public int Groups { get; set; }
    public string? GroupsError { get; set; }

    // Exposure metrics over application users (bind proxies excluded).
    public int AppPasswordNotRequired { get; set; }
    public string? AppPasswordNotRequiredError { get; set; }
    public int AppPasswordNeverExpires { get; set; }
    public string? AppPasswordNeverExpiresError { get; set; }
    public int AppPasswordExpired { get; set; }
    public string? AppPasswordExpiredError { get; set; }
    public int AppLockedUsers { get; set; }
    public string? AppLockedUsersError { get; set; }

    /// <summary>Opaque segment id combining the configuration and application partition.</summary>
    [JsonIgnore]
    public string Id => AdLdsOverviewTotals.PartitionId(ConfigurationNamingContext, NamingContext);
}

/// <summary>
/// AD LDS application users (bind proxies excluded) and groups per partition for the main
/// dashboard overview, plus the application-user counts used by the exposure report. Built from
/// the already-collected AD LDS inventory and kept as counts only, so the per-user summary cache
/// does not grow with the partition size. Without partitions the totals contribute nothing; an
/// error makes the overview and exposure report leave AD LDS out.
/// </summary>
public class AdLdsOverviewTotals
{
    public const string UsersDatasetId = "AdLdsOverviewUserCounts";
    public const string GroupsDatasetId = "AdLdsOverviewGroupCounts";
    public const string CountAttribute = "count";
    public const string SourceName = "AD LDS";

    public const string PasswordNotRequiredKpiId = "AdLdsExposurePasswordNotRequired";
    public const string PasswordNeverExpiresKpiId = "AdLdsExposurePasswordNeverExpires";
    public const string PasswordExpiredKpiId = "AdLdsExposurePasswordExpired";
    public const string LockedUsersKpiId = "AdLdsExposureLockedUsers";

    /// <summary>Hidden KPI fed by one per-partition count dataset.</summary>
    public sealed record Metric(string KpiId, string DatasetId, Func<AdLdsOverviewPartition, (int Count, string? Error)> Read);

    public static readonly IReadOnlyList<Metric> Metrics =
    [
        new("AdLdsOverviewUsers", UsersDatasetId, p => (p.ApplicationUsers, p.ApplicationUsersError)),
        new("AdLdsOverviewGroups", GroupsDatasetId, p => (p.Groups, p.GroupsError)),
        new(PasswordNotRequiredKpiId, "AdLdsExposurePasswordNotRequiredCounts", p => (p.AppPasswordNotRequired, p.AppPasswordNotRequiredError)),
        new(PasswordNeverExpiresKpiId, "AdLdsExposurePasswordNeverExpiresCounts", p => (p.AppPasswordNeverExpires, p.AppPasswordNeverExpiresError)),
        new(PasswordExpiredKpiId, "AdLdsExposurePasswordExpiredCounts", p => (p.AppPasswordExpired, p.AppPasswordExpiredError)),
        new(LockedUsersKpiId, "AdLdsExposureLockedUsersCounts", p => (p.AppLockedUsers, p.AppLockedUsersError))
    ];

    /// <summary>Ids of every hidden KPI built from these totals.</summary>
    public static string[] KpiIds => Metrics.Select(m => m.KpiId).ToArray();

    /// <summary>True when <paramref name="kpiKey"/> is one of the AD LDS hidden KPIs.</summary>
    public static bool IsKpi(string kpiKey) => Metrics.Any(m => string.Equals(m.KpiId, kpiKey, StringComparison.OrdinalIgnoreCase));

    public const string UnavailableError = "AD LDS is not available.";

    /// <summary>
    /// Reports the AD LDS KPIs as errors unless <paramref name="available"/>. With no partitions the
    /// KPIs sum to zero, which must not read as a clean result.
    /// </summary>
    public static Func<string, (int Count, string? Error)> Gate(Func<string, (int Count, string? Error)> lookup, bool available) =>
        available ? lookup : key => IsKpi(key) ? (0, UnavailableError) : lookup(key);

    /// <summary>True when at least one partition is present and discovery or visibility succeeded.</summary>
    [JsonIgnore]
    public bool IsAvailable => Error == null && Partitions.Count > 0;

    public List<AdLdsOverviewPartition> Partitions { get; set; } = new();

    /// <summary>Discovery or visibility failure that makes every AD LDS count unavailable.</summary>
    public string? Error { get; set; }

    public static string PartitionId(string configurationNamingContext, string namingContext) =>
        JsonSerializer.Serialize(new[] { configurationNamingContext, namingContext });

    /// <summary>Reduces the partitions to the resolved selection.</summary>
    public AdLdsOverviewTotals Filter(SegmentSelection selection)
    {
        if (Error != null)
            return this;
        var effective = new HashSet<string>(selection.Resolve(Partitions.Select(p => p.Id)), StringComparer.OrdinalIgnoreCase);
        if (effective.Count == Partitions.Count)
            return this;
        return new AdLdsOverviewTotals { Partitions = Partitions.Where(p => effective.Contains(p.Id)).ToList() };
    }

    public Definitions.DatasetResult UsersDataset() => Dataset(p => (p.ApplicationUsers, p.ApplicationUsersError));

    public Definitions.DatasetResult GroupsDataset() => Dataset(p => (p.Groups, p.GroupsError));

    /// <summary>Every AD LDS count dataset keyed by dataset id.</summary>
    public Dictionary<string, Definitions.DatasetResult> ToDatasets() =>
        Metrics.ToDictionary(m => m.DatasetId, m => Dataset(m.Read), StringComparer.OrdinalIgnoreCase);

    // Any failed partition fails the whole metric, as on the AD LDS dashboard.
    private Definitions.DatasetResult Dataset(Func<AdLdsOverviewPartition, (int Count, string? Error)> metric)
    {
        if (Error != null)
            return Definitions.DatasetResult.Failed(Error);
        var items = new List<JsonElement>(Partitions.Count);
        foreach (var partition in Partitions)
        {
            var (count, error) = metric(partition);
            if (error != null)
                return Definitions.DatasetResult.Failed(error);
            items.Add(JsonSerializer.SerializeToElement(new Dictionary<string, object>
            {
                ["partition"] = partition.NamingContext,
                ["configurationPartition"] = partition.ConfigurationNamingContext,
                [CountAttribute] = count
            }));
        }
        return new Definitions.DatasetResult(items, null);
    }
}
