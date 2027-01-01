namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Entra group-membership loading and large-group tuning. Grouped under the "Entra"
/// configuration section.
/// </summary>
public class EntraConfig
{
    /// <summary>
    /// Maximum number of concurrent per-group membership fetches when lazily loading
    /// Entra group membership (the 'member' attribute) for the Entra Groups hygiene KPIs.
    /// </summary>
    public int MembershipFetchConcurrency { get; set; } = 8;

    /// <summary>
    /// Number of groups the client requests per batch when lazily loading Entra group
    /// membership. Smaller batches make the header progress badge decrement more smoothly
    /// at the cost of more round-trips; larger batches reduce round-trips.
    /// </summary>
    public int MembershipBatchSize { get; set; } = 40;

    /// <summary>
    /// Delay in milliseconds before the "loading group membership" start toast is shown.
    /// The toast is only displayed if membership loading is still in progress after this
    /// delay, so fast loads do not flash a transient message.
    /// </summary>
    public int MembershipToastDelayMs { get; set; } = 500;

    /// <summary>
    /// Member-count threshold at or above which an Entra group is considered "large"
    /// (oversized) for the Large Groups hygiene KPI. Derived from the lazily-loaded
    /// 'member' attribute, so it does not add per-group lookup latency.
    /// </summary>
    public int LargeGroupMemberThreshold { get; set; } = 100;
}
