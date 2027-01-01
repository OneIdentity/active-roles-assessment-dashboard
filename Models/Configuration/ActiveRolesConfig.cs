using ActiveRoles.Dashboard.Services;

namespace ActiveRoles.Dashboard.Models;

public class ActiveRolesConfig
{
    public string WebInterfaceUrl { get; set; } = string.Empty;
    public string RstsUrl { get; set; } = string.Empty;

    // Full RSTS provider scope string sent as the OAuth2 'scope' parameter on the token request,
    // e.g. "rsts:sts:primaryproviderid:ad". Required only when the RSTS has more than one
    // authentication provider configured (the RSTS then cannot default to a single provider).
    // Everything up to the last colon is fixed; the trailing segment is the unique provider id
    // ("ad" for the default provider, or a GUID string for additional providers). When empty, no
    // 'scope' parameter is sent and the RSTS defaults to its single configured provider.
    public string RstsScope { get; set; } = string.Empty;

    public string ApiBaseUrl { get; set; } = string.Empty;
    public string Resource { get; set; } = string.Empty;
    public bool IgnoreSslErrors { get; set; }

    // Per-request timeout (seconds) for the Active Roles REST API HttpClient. Large
    // directories can take well over the HttpClient default of 100s to return the first
    // page of an expensive sub-scope search (e.g. all groups with membership attributes),
    // which surfaces as a TaskCanceledException. Raise this for large environments.
    public int ApiTimeoutSeconds { get; set; } = 300;

    // Default/upper bounds for the Active Roles REST API search page size.
    public const int DefaultPageSize = 500;
    public const int DefaultMaxPageSize = 2000;

    // Number of objects requested per page from the Active Roles REST API (1..MaxPageSize).
    public int PageSize { get; set; } = DefaultPageSize;

    // Upper bound for PageSize. Read-only in the UI; only editable in appsettings.json.
    public int MaxPageSize { get; set; } = DefaultMaxPageSize;

    // MaxPageSize falling back to the default when unset/invalid.
    public int EffectiveMaxPageSize => MaxPageSize > 0 ? MaxPageSize : DefaultMaxPageSize;

    // PageSize clamped to 1..EffectiveMaxPageSize, used when building REST API search requests.
    public int EffectivePageSize => Math.Clamp(PageSize > 0 ? PageSize : DefaultPageSize, 1, EffectiveMaxPageSize);

    // Default UI language / culture code applied before a user selects their own in Settings.
    public string DefaultLanguage { get; set; } = SupportedLanguage.DefaultCode;

    // Optional per-KPI Medium/High thresholds (ActiveRoles:KpiThresholds:<KpiKey>). KPIs without
    // an entry keep their built-in assessment rule and MITRE mapping thresholds.
    public Dictionary<string, KpiThresholdConfig> KpiThresholds { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Optional exclusion patterns (ActiveRoles:KpiExclusions). Empty by default.
    public KpiExclusionConfig KpiExclusions { get; set; } = new();

    // Default base DNs for all KPI searches (grouped under the DefaultDNs section).
    public DefaultDnsConfig DefaultDNs { get; set; } = new();

    // Pass-through accessors preserve the historic flat property names used throughout the
    // codebase while the values are now bound from the nested ActiveRoles:DefaultDNs section.
    public string DefaultActiveDirectoryDN => DefaultDNs.ActiveDirectory;
    public string DefaultARConfigurationDN => DefaultDNs.ARConfiguration;
    public string DefaultAzureConfigurationDN => DefaultDNs.AzureConfiguration;

    // Maximum depth to expand when walking nested group membership (safety cap).
    public int MaxGroupTreeDepth { get; set; } = 10;

    // Directory where KPI snapshots are stored (relative paths are resolved under the content root).
    public string SnapshotDirectory { get; set; } = "App_Data/Snapshots";

    // Directory where saved assessment results are stored (relative paths are resolved under the content root).
    public string AssessmentDirectory { get; set; } = "App_Data/Assessments";

    // Default filters for governance KPIs (grouped under the DefaultFilters section).
    public DefaultFiltersConfig DefaultFilters { get; set; } = new();

    // Dashboard role/admin groups, stored by name with a single AD/Entra directory-type flag
    // (grouped under the RoleGroups section). The LDAP filter and search base DN are composed from
    // the group name + flag at search time.
    public RoleGroupsConfig RoleGroups { get; set; } = new();
    public List<string> DefaultADUserAccountAttributes { get; set; } = new();
    public List<string> CustomADUserAccountAttributes { get; set; } = new();

    // Number of days without an interactive logon after which an enabled account is
    // considered stale (used by the StaleUsers KPI and the HYG-StaleAccounts rule).
    public int StaleAccountThresholdDays { get; set; } = 90;

    // Number of days since the last password change after which an enabled account's
    // password is considered stale (used by the StalePasswords KPI).
    public int PasswordAgeThresholdDays { get; set; } = 365;

    // Number of membership rules above which a dynamic group is flagged as "expensive"
    // (evaluation cost grows with rule count). Surfaced in the Dynamic Groups drilldown.
    public int DynamicGroupExpensiveRuleThreshold { get; set; } = 10;

    // Entra group-membership loading and large-group tuning (grouped under the Entra section).
    public EntraConfig Entra { get; set; } = new();

    // Licensed entitlement thresholds for the Managed Objects (Licensing) KPI (grouped under
    // the Licensing section). Each value is the number of licensed managed objects for a
    // category; the Licensing dashboard compares the latest observed totals against these.
    // A value of 0 means "not configured" (no threshold line / no breach styling).
    // TotalObjects is the grand-total entitlement across all categories.
    public LicensingConfig Licensing { get; set; } = new();

    // Custom LDAP filter overrides (grouped under the CustomFilters section; blank = use the default filter).
    public CustomFiltersConfig CustomFilters { get; set; } = new();

    // Pass-through accessors preserve the historic flat property names used throughout the
    // codebase while the values are now bound from the nested CustomFilters section.
    public string CustomNoManagerUserFilter => CustomFilters.NoManagerUser;
    public string CustomNoManagerServiceAccountFilter => CustomFilters.NoManagerServiceAccount;

    // Service account used to collect the shared dashboard superset at application startup
    // and on scheduled/manual refresh. End-user tokens cannot read AR configuration
    // (Access Templates / AT Links), so a dedicated service account performs collection and
    // the per-user permission filtering is derived from its view.
    public ServiceAccountConfig ServiceAccount { get; set; } = new();

    // Background superset/data refresh scheduling. Kept separate from ServiceAccount
    // because it concerns the refresh schedule, not the collection credentials.
    public DataRefreshConfig DataRefresh { get; set; } = new();

    // Scheduled task definitions (system data refresh time + user-defined tasks). Run history is
    // persisted separately under App_Data, never in appsettings.
    public ScheduledTasksConfig ScheduledTasks { get; set; } = new();

    // Endpoint certificate monitoring (monitored endpoints + expiry threshold). Latest results are
    // persisted under App_Data\Certificates, never in appsettings.
    public CertificateMonitoringConfig Certificates { get; set; } = new();

    // Outbound notification channels (SMTP). The password is stored Data-Protection encrypted.
    public NotificationsConfig Notifications { get; set; } = new();

    // Automatic, interval-based capture of performance-probe latency for trend charts.
    // Collection reuses the service-account identity; samples are held in memory only.
    public PerformanceTrendingConfig PerformanceTrending { get; set; } = new();

    // Thresholds and limits for the group nesting KPIs (AD and Entra ID).
    public GroupNestingConfig GroupNesting { get; set; } = new();

    // Role/permission model. The per-role permission assignments are stored ENCRYPTED as a
    // single Data-Protection blob (see RoleService); the fixed roles/permissions themselves are
    // defined in code (RolePermissionRegistry) and cannot be added to or removed.
    public RolesConfig Roles { get; set; } = new();

    // Optional Google Analytics (GA4) usage tracking. Aggregate feature-usage only; no PII
    // (DNs, account names, group names) is ever transmitted. Grouped under the Analytics section.
    public AnalyticsConfig Analytics { get; set; } = new();
}
