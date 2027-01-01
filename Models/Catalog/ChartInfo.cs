using ActiveRoles.Dashboard.Services;

namespace ActiveRoles.Dashboard.Models;

public enum ChartType
{
    Doughnut,
    Pie,
    Bar
}

/// <summary>
/// A single data point on a chart, sourced from an existing KPI's result.
/// </summary>
public class ChartSeriesItem
{
    /// <summary>The KPI key whose count provides this data point's value.</summary>
    public string KpiKey { get; init; } = string.Empty;

    /// <summary>Optional label override. Falls back to the KPI's Label when empty.</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>Optional CSS color name override. Falls back to the KPI's CssColor when empty.</summary>
    public string CssColor { get; init; } = string.Empty;
}

/// <summary>
/// Describes a chart rendered within a category, beneath the category's KPIs.
/// Charts derive their data from existing KPI results (no additional queries).
/// Not all categories have charts.
/// </summary>
public class ChartInfo
{
    private readonly string _title = string.Empty;

    public string Key { get; init; } = string.Empty;

    /// <summary>
    /// Localized chart title resolved at read-time (key <c>Chart_{Key}</c>) via
    /// <see cref="KpiLocalizer"/>, falling back to the literal set at initialization.
    /// </summary>
    public string Title
    {
        get => KpiLocalizer.Localize($"Chart_{Key}", _title);
        init => _title = value;
    }

    public string CategoryKey { get; init; } = string.Empty;
    public ChartType Type { get; init; } = ChartType.Doughnut;
    public int SortOrder { get; init; }

    /// <summary>The data points for this chart, each referencing a KPI by key.</summary>
    public IReadOnlyList<ChartSeriesItem> Series { get; init; } = [];

    /// <summary>
    /// When set, the chart is built from an Overview KPI's Active Directory vs Entra ID
    /// source split (via DashboardSummary.GetSourceSplit) instead of the Series list.
    /// </summary>
    public string SourceSplitKpiKey { get; init; } = string.Empty;

    /// <summary>
    /// Pixels each slice is pushed outward from the center, producing an "exploded" pie.
    /// 0 = no explosion.
    /// </summary>
    public int SliceOffset { get; init; }

    /// <summary>
    /// When true, this chart is locked to its declared Type (no donut/column toggle).
    /// Used for charts whose series are overlapping subsets, where a share-of-whole
    /// donut would be misleading.
    /// </summary>
    public bool DisableTypeToggle { get; init; }

    // Chart definitions.
    // Example: Computers category operating-system breakdown, derived from existing computer KPIs.
    public static readonly ChartInfo ComputerOsBreakdown = new()
    {
        Key = "ComputerOsBreakdown",
        Title = "Computers by Operating System",
        CategoryKey = "ComputersCategory",
        Type = ChartType.Doughnut,
        SortOrder = 0,
        Series =
        [
            new() { KpiKey = "WinServer2008R2" },
            new() { KpiKey = "WinServer2012R2" },
            new() { KpiKey = "WinServer2016" },
            new() { KpiKey = "WinServer2019" },
            new() { KpiKey = "WinServer2022" },
            new() { KpiKey = "WinServer2025" },
            new() { KpiKey = "ServerOther" },
            new() { KpiKey = "Win7" },
            new() { KpiKey = "Win81" },
            new() { KpiKey = "Win10_22H2" },
            new() { KpiKey = "Win11_22H2" },
            new() { KpiKey = "Win11_23H2" },
            new() { KpiKey = "Win11Enterprise" },
            new() { KpiKey = "Win11Pro" },
            new() { KpiKey = "ClientsOther" }
        ]
    };

    // Computers category: enabled vs disabled is a true partition of the total.
    public static readonly ChartInfo ComputerAccountStateBreakdown = new()
    {
        Key = "ComputerAccountStateBreakdown",
        Title = "Computers by Account State",
        CategoryKey = "ComputersCategory",
        Type = ChartType.Doughnut,
        SortOrder = 1,
        SliceOffset = 0,
        Series =
        [
            new() { KpiKey = "EnabledComputers", CssColor = "green" },
            new() { KpiKey = "DisabledComputers", CssColor = "red" }
        ]
    };

    // Groups category: breakdown of AD groups by group type.
    public static readonly ChartInfo GroupTypeBreakdown = new()
    {
        Key = "GroupTypeBreakdown",
        Title = "Groups by Type",
        CategoryKey = "ADGroupsCategory",
        Type = ChartType.Doughnut,
        SortOrder = 0,
        SliceOffset = 0,
        Series =
        [
            new() { KpiKey = "DistributionGroups", CssColor = "blue" },
            new() { KpiKey = "DomainLocalGroups", CssColor = "teal" },
            new() { KpiKey = "GlobalGroups", CssColor = "green" },
            new() { KpiKey = "MailEnabledSecurityGroups", CssColor = "amber" },
            new() { KpiKey = "SecurityGroups", CssColor = "purple" },
            new() { KpiKey = "UniversalGroups", CssColor = "slate" },
            new() { KpiKey = "GroupFamilies", CssColor = "orange" },
            new() { KpiKey = "DynamicGroups", CssColor = "red" }
        ]
    };

    // AD Groups category: group hygiene
    // so this is a column-only chart with the toggle disabled.
    public static readonly ChartInfo GroupHygiene = new()
    {
        Key = "GroupHygiene",
        Title = "Group Hygiene",
        CategoryKey = "ADGroupsCategory",
        Type = ChartType.Bar,
        SortOrder = 1,
        DisableTypeToggle = true,
        Series =
        [
            new() { KpiKey = "EmptyGroups", CssColor = "slate" },
            new() { KpiKey = "NoGroupOwner", CssColor = "amber" },
            new() { KpiKey = "CircularGroupNesting", CssColor = "red" },
            new() { KpiKey = "DeepGroupNesting", CssColor = "amber" },
            new() { KpiKey = "MultiPathGroupMemberships", CssColor = "amber" }
        ]
    };

    // AR Delegation category: delegation hygiene findings derived from Access Template Links and Access Templates.
    public static readonly ChartInfo ArDelegationHygiene = new()
    {
        Key = "ArDelegationHygiene",
        Title = "Delegation Hygiene",
        CategoryKey = "ARDelegation",
        Type = ChartType.Doughnut,
        SortOrder = 1,
        Series =
        [
            new() { KpiKey = "BroadDelegationLinks", CssColor = "red" },
            new() { KpiKey = "UserDelegationLinks", CssColor = "amber" },
            new() { KpiKey = "RootDelegationLinks", CssColor = "orange" },
            new() { KpiKey = "DenyAccessTemplates", CssColor = "purple" },
            new() { KpiKey = "OrphanAccessTemplateLinks", CssColor = "slate" }
        ]
    };

    // AR Automation category: policy compliance findings derived from existing risk KPIs.
    public static readonly ChartInfo ArPolicyCompliance = new()
    {
        Key = "ArPolicyCompliance",
        Title = "Policy Compliance",
        CategoryKey = "ARAutomation",
        Type = ChartType.Bar,
        SortOrder = 1,
        Series =
        [
            new() { KpiKey = "PolicyObjectsNoRules", CssColor = "orange" },
            new() { KpiKey = "UnlinkedPolicyObjects", CssColor = "amber" },
            new() { KpiKey = "OrphanPolicyObjectLinks", CssColor = "red" },
            new() { KpiKey = "DynamicGroupsBrokenRules", CssColor = "purple" },
            new() { KpiKey = "DynamicGroupsNoRules", CssColor = "orange" }
        ]
    };

    // AD User Accounts category: enabled vs disabled is a true partition of the total,
    // so it renders as a donut (with the standard donut/column toggle).
    public static readonly ChartInfo UserAccountStateBreakdown = new()
    {
        Key = "UserAccountStateBreakdown",
        Title = "Users by Account State",
        CategoryKey = "ADUserAccountsCategory",
        Type = ChartType.Doughnut,
        SortOrder = 0,
        SliceOffset = 0,
        Series =
        [
            new() { KpiKey = "EnabledUsers", CssColor = "green" },
            new() { KpiKey = "DisabledUsers", CssColor = "red" }
        ]
    };

    // AD User Accounts category: Must Change vs Cannot Change password are mutually
    // exclusive per account, so this is a donut (with the standard donut/column toggle).
    public static readonly ChartInfo UserPasswordControlBreakdown = new()
    {
        Key = "UserPasswordControlBreakdown",
        Title = "Password Change Control",
        CategoryKey = "ADUserAccountsCategory",
        Type = ChartType.Doughnut,
        SortOrder = 1,
        SliceOffset = 0,
        Series =
        [
            new() { KpiKey = "MustChangePassword", CssColor = "blue" },
            new() { KpiKey = "CannotChangePassword", CssColor = "slate" }
        ]
    };

    // AD User Accounts category: Trusted for Delegation vs Sensitive (cannot be delegated)
    // are mutually exclusive per account, so this is a donut (with the donut/column toggle).
    public static readonly ChartInfo UserDelegationBreakdown = new()
    {
        Key = "UserDelegationBreakdown",
        Title = "Delegation Control",
        CategoryKey = "ADUserAccountsCategory",
        Type = ChartType.Doughnut,
        SortOrder = 2,
        SliceOffset = 0,
        Series =
        [
            new() { KpiKey = "TrustedForDelegation", CssColor = "green" },
            new() { KpiKey = "SensitiveCannotDelegate", CssColor = "slate" }
        ]
    };

    // AD User Accounts category: hybrid (synced to Entra) vs on-prem-only is a true partition
    // of the user total, so it renders as a donut (with the standard donut/column toggle).
    public static readonly ChartInfo UserHybridStateBreakdown = new()
    {
        Key = "UserHybridStateBreakdown",
        Title = "Users by Sync State",
        CategoryKey = "ADUserAccountsCategory",
        Type = ChartType.Doughnut,
        SortOrder = 4,
        SliceOffset = 0,
        Series =
        [
            new() { KpiKey = "HybridUsers", CssColor = "teal" },
            new() { KpiKey = "OnPremOnlyUsers", CssColor = "slate" }
        ]
    };

    // AD User Accounts category: remaining account options are overlapping subsets
    // (not a partition), so this is a column-only chart with the toggle disabled.
    public static readonly ChartInfo UserAccountOptions = new()
    {
        Key = "UserAccountOptions",
        Title = "Account Options",
        CategoryKey = "ADUserAccountsCategory",
        Type = ChartType.Bar,
        SortOrder = 3,
        DisableTypeToggle = true,
        Series =
        [
            new() { KpiKey = "ExpiringUsers", CssColor = "orange" },
            new() { KpiKey = "PasswordNeverExpires", CssColor = "purple" },
            new() { KpiKey = "PasswordNotRequired", CssColor = "amber" },
            new() { KpiKey = "SmartCardRequired", CssColor = "teal" },
            new() { KpiKey = "UserReversibleEncryption", CssColor = "red" },
            new() { KpiKey = "UseDesEncryption", CssColor = "orange" },
            new() { KpiKey = "NoKerberosPreauth", CssColor = "pink" }
        ]
    };

    // AD User Accounts category: password hygiene indicators can overlap per account
    // (not a partition), so this is a column-only chart with the toggle disabled.
    public static readonly ChartInfo UserPasswordHygiene = new()
    {
        Key = "UserPasswordHygiene",
        Title = "Password Hygiene",
        CategoryKey = "ADUserAccountsCategory",
        Type = ChartType.Bar,
        SortOrder = 4,
        DisableTypeToggle = true,
        Series =
        [
            new() { KpiKey = "StalePasswords", CssColor = "amber" },
            new() { KpiKey = "PasswordNeverExpires", CssColor = "purple" },
            new() { KpiKey = "PasswordNotRequired", CssColor = "orange" },
            new() { KpiKey = "UserReversibleEncryption", CssColor = "red" },
            new() { KpiKey = "MustChangePassword", CssColor = "blue" }
        ]
    };

    // Overview: exploded pie charts splitting each total by data source (AD vs Entra ID).
    public static readonly ChartInfo OverviewUsersBySource = new()
    {
        Key = "OverviewUsersBySource",
        Title = "Users by Source",
        CategoryKey = "Overview",
        Type = ChartType.Pie,
        SortOrder = 0,
        SliceOffset = 16,
        SourceSplitKpiKey = "ADUserAccounts"
    };

    public static readonly ChartInfo OverviewGroupsBySource = new()
    {
        Key = "OverviewGroupsBySource",
        Title = "Groups by Source",
        CategoryKey = "Overview",
        Type = ChartType.Pie,
        SortOrder = 1,
        SliceOffset = 16,
        SourceSplitKpiKey = "ADGroups"
    };

    public static readonly ChartInfo OverviewComputersBySource = new()
    {
        Key = "OverviewComputersBySource",
        Title = "Computers / Devices by Source",
        CategoryKey = "Overview",
        Type = ChartType.Pie,
        SortOrder = 2,
        SliceOffset = 16,
        SourceSplitKpiKey = "Computers"
    };

    // Single-source Overview charts for the Active Directory dashboard (AD-only slice).
    public static readonly ChartInfo AdOverviewUsersChart = new()
    {
        Key = "AdOverviewUsersChart",
        Title = "Users by Source",
        CategoryKey = "ADOverview",
        Type = ChartType.Pie,
        SortOrder = 0,
        SliceOffset = 16,
        SourceSplitKpiKey = "AdOverviewUsers"
    };

    public static readonly ChartInfo AdOverviewGroupsChart = new()
    {
        Key = "AdOverviewGroupsChart",
        Title = "Groups by Source",
        CategoryKey = "ADOverview",
        Type = ChartType.Pie,
        SortOrder = 1,
        SliceOffset = 16,
        SourceSplitKpiKey = "AdOverviewGroups"
    };

    public static readonly ChartInfo AdOverviewComputersChart = new()
    {
        Key = "AdOverviewComputersChart",
        Title = "Computers / Devices by Source",
        CategoryKey = "ADOverview",
        Type = ChartType.Pie,
        SortOrder = 2,
        SliceOffset = 16,
        SourceSplitKpiKey = "AdOverviewComputers"
    };

    // Single-source Overview charts for the Entra ID dashboard (Entra-only slice).
    public static readonly ChartInfo EntraOverviewUsersChart = new()
    {
        Key = "EntraOverviewUsersChart",
        Title = "Users by Source",
        CategoryKey = "EntraOverview",
        Type = ChartType.Pie,
        SortOrder = 0,
        SliceOffset = 16,
        SourceSplitKpiKey = "EntraOverviewUsers"
    };

    public static readonly ChartInfo EntraOverviewGroupsChart = new()
    {
        Key = "EntraOverviewGroupsChart",
        Title = "Groups by Source",
        CategoryKey = "EntraOverview",
        Type = ChartType.Pie,
        SortOrder = 1,
        SliceOffset = 16,
        SourceSplitKpiKey = "EntraOverviewGroups"
    };

    // Entra User Accounts category: enabled vs disabled is a true partition of the total,
    // so it renders as a donut (with the standard donut/column toggle), mirroring AD.
    public static readonly ChartInfo EntraUserAccountStateBreakdown = new()
    {
        Key = "EntraUserAccountStateBreakdown",
        Title = "Users by Account State",
        CategoryKey = "EntraUserAccounts",
        Type = ChartType.Doughnut,
        SortOrder = 0,
        SliceOffset = 0,
        Series =
        [
            new() { KpiKey = "EntraEnabledUsers", CssColor = "green" },
            new() { KpiKey = "EntraDisabledUsers", CssColor = "red" }
        ]
    };

    // Entra User Accounts category: internal vs external is a true partition of the user
    // total (by #EXT# origin), so it renders as a donut with the standard donut/column toggle.
    public static readonly ChartInfo EntraUserOriginBreakdown = new()
    {
        Key = "EntraUserOriginBreakdown",
        Title = "Users by Origin",
        CategoryKey = "EntraUserAccounts",
        Type = ChartType.Doughnut,
        SortOrder = 1,
        SliceOffset = 0,
        Series =
        [
            new() { KpiKey = "EntraInternalUsers", CssColor = "teal" },
            new() { KpiKey = "EntraExternalUsers", CssColor = "pink" }
        ]
    };

    // Entra User Accounts category: hybrid (synced from AD) vs cloud-only is a true partition
    // of the user total, so it renders as a donut with the standard donut/column toggle.
    public static readonly ChartInfo EntraUserHybridStateBreakdown = new()
    {
        Key = "EntraUserHybridStateBreakdown",
        Title = "Users by Sync State",
        CategoryKey = "EntraUserAccounts",
        Type = ChartType.Doughnut,
        SortOrder = 2,
        SliceOffset = 0,
        Series =
        [
            new() { KpiKey = "EntraHybridUsers", CssColor = "teal" },
            new() { KpiKey = "EntraCloudOnlyUsers", CssColor = "blue" }
        ]
    };

    // Entra Groups category: a breakdown of the group population by group type, rendered as a
    // donut (with the standard donut/column toggle), mirroring the AD Groups by Type chart.
    public static readonly ChartInfo EntraGroupTypeBreakdown = new()
    {
        Key = "EntraGroupTypeBreakdown",
        Title = "Groups by Type",
        CategoryKey = "EntraGroups",
        Type = ChartType.Doughnut,
        SortOrder = 0,
        SliceOffset = 0,
        Series =
        [
            new() { KpiKey = "EntraDistributionGroups", CssColor = "blue" },
            new() { KpiKey = "EntraDynamicDistributionGroups", CssColor = "teal" },
            new() { KpiKey = "EntraMicrosoft365Groups", CssColor = "purple" },
            new() { KpiKey = "EntraSecurityGroups", CssColor = "green" }
        ]
    };

    // Exchange Mailboxes category: composition of the mailbox population by mailbox type.
    // These are mutually exclusive per mailbox, so it renders as a donut (donut/column toggle).
    public static readonly ChartInfo ExchangeMailboxTypeBreakdown = new()
    {
        Key = "ExchangeMailboxTypeBreakdown",
        Title = "Mailboxes by Type",
        CategoryKey = "ExchangeMailboxes",
        Type = ChartType.Doughnut,
        SortOrder = 0,
        SliceOffset = 0,
        Series =
        [
            new() { KpiKey = "ExchangeUserMailboxesKpi", CssColor = "blue" },
            new() { KpiKey = "ExchangeSharedMailboxesKpi", CssColor = "green" },
            new() { KpiKey = "ExchangeRoomMailboxesKpi", CssColor = "teal" },
            new() { KpiKey = "ExchangeEquipmentMailboxesKpi", CssColor = "amber" }
        ]
    };

    // Exchange Groups category: composition of the mail-enabled group population by group type.
    public static readonly ChartInfo ExchangeGroupTypeBreakdown = new()
    {
        Key = "ExchangeGroupTypeBreakdown",
        Title = "Mail-Enabled Groups by Type",
        CategoryKey = "ExchangeGroups",
        Type = ChartType.Doughnut,
        SortOrder = 0,
        SliceOffset = 0,
        Series =
        [
            new() { KpiKey = "ExchangeDistributionGroupsKpi", CssColor = "blue" },
            new() { KpiKey = "ExchangeMailEnabledSecurityGroupsKpi", CssColor = "green" },
            new() { KpiKey = "ExchangeDynamicDistributionGroupsKpi", CssColor = "teal" }
        ]
    };

    // Exchange Overview category: total mailboxes broken down by AD domain (per-domain split of
    // the ExchangeTotalMailboxes KPI, mirroring the AD Overview per-domain breakdown).
    public static readonly ChartInfo ExchangeMailboxesByDomain = new()
    {
        Key = "ExchangeMailboxesByDomain",
        Title = "Mailboxes by Domain",
        CategoryKey = "ExchangeOverview",
        Type = ChartType.Pie,
        SortOrder = 0,
        SliceOffset = 16,
        SourceSplitKpiKey = "ExchangeTotalMailboxes"
    };

    /// <summary>Effective charts. Replaced at startup from the loaded definitions.</summary>
    public static IReadOnlyList<ChartInfo> All { get; internal set; } =
    [
        ComputerOsBreakdown, ComputerAccountStateBreakdown,
        GroupTypeBreakdown, GroupHygiene,
        ArPolicyCompliance, ArDelegationHygiene,
        UserAccountStateBreakdown, UserPasswordControlBreakdown, UserDelegationBreakdown, UserHybridStateBreakdown, UserAccountOptions, UserPasswordHygiene,
        OverviewUsersBySource, OverviewGroupsBySource, OverviewComputersBySource,
        AdOverviewUsersChart, AdOverviewGroupsChart, AdOverviewComputersChart,
        EntraOverviewUsersChart, EntraOverviewGroupsChart,
        EntraUserAccountStateBreakdown, EntraUserOriginBreakdown, EntraUserHybridStateBreakdown, EntraGroupTypeBreakdown,
        ExchangeMailboxTypeBreakdown, ExchangeGroupTypeBreakdown, ExchangeMailboxesByDomain
    ];


    public static IReadOnlyList<ChartInfo> ForCategory(CategoryInfo category) =>
        All.Where(c => c.CategoryKey == category.Key)
           .OrderBy(c => c.SortOrder)
           .ToList();

    public static IReadOnlyList<ChartInfo> ForCategory(string categoryKey) =>
        All.Where(c => c.CategoryKey == categoryKey)
           .OrderBy(c => c.SortOrder)
           .ToList();
}
