namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Options for the group nesting KPIs. Groups nested deeper than the maximum depth are reported
/// by the Deep Group Nesting KPIs; multi-path analysis is skipped for graphs with more direct
/// membership edges than <see cref="MultiPathEdgeLimit"/>.
/// </summary>
public class GroupNestingConfig
{
    /// <summary>Maximum acceptable AD nesting depth; deeper groups are reported.</summary>
    public int ADMaxDepth { get; set; } = 5;

    /// <summary>Maximum acceptable Entra ID nesting depth; deeper cloud-only groups are reported.</summary>
    public int EntraMaxDepth { get; set; } = 3;

    /// <summary>Upper bound on direct membership edges for which multi-path analysis runs.</summary>
    public long MultiPathEdgeLimit { get; set; } = 2_000_000;

    /// <summary>Upper bound on reachable-member entries built by multi-path analysis (bounds memory).</summary>
    public long MultiPathWorkLimit { get; set; } = 10_000_000;
}
