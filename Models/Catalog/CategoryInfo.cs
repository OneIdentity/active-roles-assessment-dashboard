using ActiveRoles.Dashboard.Services;

namespace ActiveRoles.Dashboard.Models;

public enum CategorySortOrder
{
    Custom,
    AtoZ,
    ZtoA,
    CustomThenAtoZ
}

public class CategoryInfo
{
    private readonly string _displayName = string.Empty;

    public string Key { get; init; } = string.Empty;

    /// <summary>
    /// Localized category name resolved at read-time (key <c>Cat_{Key}</c>) via
    /// <see cref="KpiLocalizer"/>, falling back to the literal set at initialization.
    /// </summary>
    public string DisplayName
    {
        get => KpiLocalizer.Localize($"Cat_{Key}", _displayName);
        init => _displayName = value;
    }

    public string DashboardKey { get; init; } = string.Empty;
    public int SortOrder { get; init; }
    public CategorySortOrder KpiSortOrder { get; init; } = CategorySortOrder.Custom;

    /// <summary>When true, this is a "Governance and Risk" category that aggregates KPIs flagged <see cref="KpiInfo.IsRiskKpi"/> from other categories on the same dashboard.</summary>
    public bool IsRiskCategory { get; init; }

    /// <summary>When true, this is an "Overview" category that floats to the very top of its dashboard (above Governance and Risk) and is default-expanded.</summary>
    public bool IsOverviewCategory { get; init; }

    public static readonly CategoryInfo Overview = new()
    {
        Key = "Overview",
        DisplayName = "Overview",
        DashboardKey = "Main",
        SortOrder = 0,
        IsOverviewCategory = true
    };

    public static readonly CategoryInfo ADOverview = new()
    {
        Key = "ADOverview",
        DisplayName = "Overview",
        DashboardKey = "ActiveDirectory",
        SortOrder = -1,
        IsOverviewCategory = true
    };

    public static readonly CategoryInfo EntraOverview = new()
    {
        Key = "EntraOverview",
        DisplayName = "Overview",
        DashboardKey = "EntraId",
        SortOrder = -1,
        IsOverviewCategory = true
    };

    public static readonly CategoryInfo ARConfiguration = new()
    {
        Key = "ARConfiguration",
        DisplayName = "Configuration",
        DashboardKey = "ActiveRoles",
        SortOrder = 0,
        KpiSortOrder = CategorySortOrder.CustomThenAtoZ
    };

    public static readonly CategoryInfo ARDelegation = new()
    {
        Key = "ARDelegation",
        DisplayName = "Delegation",
        DashboardKey = "ActiveRoles",
        SortOrder = 1,
        KpiSortOrder = CategorySortOrder.AtoZ
    };

    public static readonly CategoryInfo ARManagedDirectories = new()
    {
        Key = "ARManagedDirectories",
        DisplayName = "Managed Directories",
        DashboardKey = "ActiveRoles",
        SortOrder = 2,
        KpiSortOrder = CategorySortOrder.AtoZ
    };

    public static readonly CategoryInfo ARInfrastructure = new()
    {
        Key = "ARInfrastructure",
        DisplayName = "Infrastructure",
        DashboardKey = "ActiveRoles",
        SortOrder = 3,
        KpiSortOrder = CategorySortOrder.AtoZ
    };

    public static readonly CategoryInfo ARAutomation = new()
    {
        Key = "ARAutomation",
        DisplayName = "Automation",
        DashboardKey = "ActiveRoles",
        SortOrder = 4,
        KpiSortOrder = CategorySortOrder.AtoZ
    };

    public static readonly CategoryInfo ARGovernance = new()
    {
        Key = "ARGovernance",
        DisplayName = "Governance and Risk",
        DashboardKey = "ActiveRoles",
        SortOrder = -1,
        KpiSortOrder = CategorySortOrder.AtoZ,
        IsRiskCategory = true
    };

    public static readonly CategoryInfo ADGovernance = new()
    {
        Key = "ADGovernance",
        DisplayName = "Governance and Risk",
        DashboardKey = "ActiveDirectory",
        SortOrder = 0,
        KpiSortOrder = CategorySortOrder.AtoZ,
        IsRiskCategory = true
    };

    public static readonly CategoryInfo PrivilegedGroups = new()
    {
        Key = "PrivilegedGroups",
        DisplayName = "Privileged Groups",
        DashboardKey = "ActiveDirectory",
        SortOrder = 1,
        KpiSortOrder = CategorySortOrder.AtoZ
    };

    public static readonly CategoryInfo ADUserAccountsCategory = new()
    {
        Key = "ADUserAccountsCategory",
        DisplayName = "User Accounts",
        DashboardKey = "ActiveDirectory",
        SortOrder = 2,
        KpiSortOrder = CategorySortOrder.AtoZ
    };

    public static readonly CategoryInfo ADGroupsCategory = new()
    {
        Key = "ADGroupsCategory",
        DisplayName = "Groups",
        DashboardKey = "ActiveDirectory",
        SortOrder = 3,
        KpiSortOrder = CategorySortOrder.AtoZ
    };

    public static readonly CategoryInfo PrivilegedUsers = new()
    {
        Key = "PrivilegedUsers",
        DisplayName = "Privileged Users",
        DashboardKey = "ActiveDirectory",
        SortOrder = 4,
        KpiSortOrder = CategorySortOrder.AtoZ
    };

    public static readonly CategoryInfo Infrastructure = new()
    {
        Key = "Infrastructure",
        DisplayName = "Infrastructure",
        DashboardKey = "ActiveDirectory",
        SortOrder = 5,
        KpiSortOrder = CategorySortOrder.AtoZ
    };

    public static readonly CategoryInfo ComputersCategory = new()
    {
        Key = "ComputersCategory",
        DisplayName = "Computers",
        DashboardKey = "ActiveDirectory",
        SortOrder = 6,
        KpiSortOrder = CategorySortOrder.AtoZ
    };

    public static readonly CategoryInfo NHIs = new()
    {
        Key = "NHIs",
        DisplayName = "NHIs",
        DashboardKey = "ActiveDirectory",
        SortOrder = 7,
        KpiSortOrder = CategorySortOrder.AtoZ
    };

    public static readonly CategoryInfo EntraIDGovernance = new()
    {
        Key = "EntraIDGovernance",
        DisplayName = "Governance and Risk",
        DashboardKey = "EntraId",
        SortOrder = 0,
        KpiSortOrder = CategorySortOrder.AtoZ,
        IsRiskCategory = true
    };

    public static readonly CategoryInfo EntraUserAccounts = new()
    {
        Key = "EntraUserAccounts",
        DisplayName = "User Accounts",
        DashboardKey = "EntraId",
        SortOrder = 1,
        KpiSortOrder = CategorySortOrder.AtoZ
    };

    public static readonly CategoryInfo EntraGroups = new()
    {
        Key = "EntraGroups",
        DisplayName = "Groups",
        DashboardKey = "EntraId",
        SortOrder = 2,
        KpiSortOrder = CategorySortOrder.AtoZ
    };

    public static readonly CategoryInfo Licensing = new()
    {
        Key = "Licensing",
        DisplayName = "Licensing",
        DashboardKey = "Licensing",
        SortOrder = 0
    };

    public static readonly CategoryInfo ExchangeOverview = new()
    {
        Key = "ExchangeOverview",
        DisplayName = "Overview",
        DashboardKey = "Exchange",
        SortOrder = -1,
        IsOverviewCategory = true
    };

    public static readonly CategoryInfo ExchangeGovernance = new()
    {
        Key = "ExchangeGovernance",
        DisplayName = "Governance and Risk",
        DashboardKey = "Exchange",
        SortOrder = 0,
        KpiSortOrder = CategorySortOrder.AtoZ,
        IsRiskCategory = true
    };

    public static readonly CategoryInfo ExchangeInfrastructure = new()
    {
        Key = "ExchangeInfrastructure",
        DisplayName = "Infrastructure",
        DashboardKey = "Exchange",
        SortOrder = 1,
        KpiSortOrder = CategorySortOrder.AtoZ
    };

    public static readonly CategoryInfo ExchangeMailboxes = new()
    {
        Key = "ExchangeMailboxes",
        DisplayName = "Mailboxes",
        DashboardKey = "Exchange",
        SortOrder = 2,
        KpiSortOrder = CategorySortOrder.AtoZ
    };

    public static readonly CategoryInfo ExchangeGroups = new()
    {
        Key = "ExchangeGroups",
        DisplayName = "Distribution Groups",
        DashboardKey = "Exchange",
        SortOrder = 3,
        KpiSortOrder = CategorySortOrder.AtoZ
    };

    public static readonly CategoryInfo ExchangePermissions = new()
    {
        Key = "ExchangePermissions",
        DisplayName = "Permissions",
        DashboardKey = "Exchange",
        SortOrder = 4,
        KpiSortOrder = CategorySortOrder.AtoZ
    };

    /// <summary>Effective categories. Replaced at startup from the loaded definitions (see <see cref="Definitions.DefinitionCatalog"/>).</summary>
    public static IReadOnlyList<CategoryInfo> All { get; private set; } = [Overview, ADOverview, EntraOverview, ARConfiguration, ARDelegation, ARManagedDirectories, ARInfrastructure, ARAutomation, ARGovernance, ADGovernance, PrivilegedGroups, ADUserAccountsCategory, ADGroupsCategory, PrivilegedUsers, Infrastructure, ComputersCategory, NHIs, EntraIDGovernance, EntraUserAccounts, EntraGroups, Licensing, ExchangeOverview, ExchangeGovernance, ExchangeInfrastructure, ExchangeMailboxes, ExchangeGroups, ExchangePermissions];

    private static Dictionary<string, CategoryInfo> ByKey = All.ToDictionary(c => c.Key, StringComparer.OrdinalIgnoreCase);

    internal static void Replace(IReadOnlyList<CategoryInfo> categories)
    {
        All = categories;
        ByKey = categories.ToDictionary(c => c.Key, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Resolves a category by its key, or null when unknown.</summary>
    public static CategoryInfo? FromKey(string key) => ByKey.TryGetValue(key, out var category) ? category : null;

    /// <summary>Resolves a category by key from the effective (definition-backed) list; unknown keys yield a key-only placeholder.</summary>
    public static CategoryInfo Get(string key) => FromKey(key) ?? new CategoryInfo { Key = key, DisplayName = key };

    public static IReadOnlyList<CategoryInfo> ForDashboard(DashboardInfo dashboard)
    {
        var categories = All.Where(c => c.DashboardKey == dashboard.Key);
        var ordered = dashboard.CategoryOrder switch
        {
            CategorySortOrder.AtoZ => categories.OrderBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(),
            CategorySortOrder.ZtoA => categories.OrderByDescending(c => c.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(),
            _ => categories.OrderBy(c => c.SortOrder).ToList()
        };

        // Float the "Overview" category to the very top, then "Governance and Risk",
        // regardless of the chosen ordering, so Overview leads and Governance follows as
        // the two default-expanded categories.
        return ordered
            .OrderByDescending(c => c.IsOverviewCategory)
            .ThenByDescending(c => c.IsRiskCategory)
            .ToList();
    }

    /// <summary>
    /// Returns the categories that can be exported from a given dashboard. The main
    /// dashboard ("Main") is an aggregate hub, so its export spans its own Overview plus
    /// every child dashboard (Active Roles, Active Directory, Entra ID, Licensing) in
    /// canonical order. Any other dashboard exports only its own categories.
    /// </summary>
    public static IReadOnlyList<CategoryInfo> ForExport(string dashboardKey)
    {
        static IEnumerable<CategoryInfo> OrderedFor(string key) =>
            All.Where(c => c.DashboardKey == key)
                .OrderByDescending(c => c.IsOverviewCategory)
                .ThenByDescending(c => c.IsRiskCategory)
                .ThenBy(c => c.SortOrder);

        if (dashboardKey == "Main")
        {
            // "Main" first (the aggregate Overview), then each child dashboard in the
            // canonical DashboardInfo.All order.
            var keys = new List<string> { "Main" };
            keys.AddRange(DashboardInfo.All.Select(d => d.Key));

            return keys
                .Distinct()
                .SelectMany(OrderedFor)
                .ToList();
        }

        return OrderedFor(dashboardKey).ToList();
    }
}
