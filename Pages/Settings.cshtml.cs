using System.Text.Json;
using System.Text.Json.Nodes;
using ActiveRoles.Dashboard.Assessments;
using ActiveRoles.Dashboard.Collection;
using ActiveRoles.Dashboard.Connector;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.Licensing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Pages;

[Authorize]
public partial class SettingsModel : PageModel
{
    private readonly IOptionsMonitor<ActiveRolesConfig> _arConfig;
    private readonly UserSettingsService _userSettingsService;
    private readonly IWebHostEnvironment _env;
    private readonly IConfiguration _configuration;
    private readonly IStringLocalizer<SettingsModel> _localizer;
    private readonly PerUserSummaryCache _summaryCache;
    private readonly ServiceAccountSecretProtector _secretProtector;
    private readonly ActiveRoles.Dashboard.Services.Notifications.SmtpSecretProtector _smtpProtector;
    private readonly ActiveRoles.Dashboard.Services.Notifications.SmtpEmailSender _emailSender;
    private readonly DashboardCacheHolder? _dashboardCache;
    private readonly IOptionsMonitor<NotificationsConfig> _notificationsConfig;
    private readonly IOptionsMonitor<CertificateMonitoringConfig> _certificatesConfig;

    public SettingsModel(IOptionsMonitor<ActiveRolesConfig> arConfig, UserSettingsService userSettingsService, IWebHostEnvironment env, IStringLocalizer<SettingsModel> localizer, PerUserSummaryCache summaryCache, ServiceAccountSecretProtector secretProtector, RoleService roleService, DirectoryFactsResolver directoryFacts,
        ActiveRoles.Dashboard.Definitions.DefinitionStore definitionStore, IHostApplicationLifetime lifetime,
        ActiveRoles.Dashboard.Definitions.DefinitionAdminService definitionAdmin,
        AssessmentUpdateStore assessmentUpdates,
        ActiveRoles.Dashboard.Services.Notifications.SmtpSecretProtector smtpProtector,
        ActiveRoles.Dashboard.Services.Notifications.SmtpEmailSender emailSender,
        IOptionsMonitor<NotificationsConfig> notificationsConfig,
        IOptionsMonitor<CertificateMonitoringConfig> certificatesConfig,
        IConfiguration configuration, DashboardCacheHolder? dashboardCache = null)
    {
        _notificationsConfig = notificationsConfig;
        _certificatesConfig = certificatesConfig;
        _dashboardCache = dashboardCache;
        _configuration = configuration;
        _smtpProtector = smtpProtector;
        _emailSender = emailSender;
        _assessmentUpdates = assessmentUpdates;
        _definitionAdmin = definitionAdmin;
        _definitionStore = definitionStore;
        _lifetime = lifetime;
        _arConfig = arConfig;
        _userSettingsService = userSettingsService;
        _env = env;
        _localizer = localizer;
        _summaryCache = summaryCache;
        _secretProtector = secretProtector;
        _roleService = roleService;
        _directoryFacts = directoryFacts;
    }

    private readonly RoleService _roleService;
    private readonly DirectoryFactsResolver _directoryFacts;
    private readonly ActiveRoles.Dashboard.Definitions.DefinitionStore _definitionStore;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ActiveRoles.Dashboard.Definitions.DefinitionAdminService _definitionAdmin;
    private readonly AssessmentUpdateStore _assessmentUpdates;

    [BindProperty]
    public string WebInterfaceUrl { get; set; } = string.Empty;

    [BindProperty]
    public int AutoRefreshMinutes { get; set; }

    [BindProperty]
    public string Language { get; set; } = SupportedLanguage.DefaultCode;

    public IReadOnlyList<SupportedLanguage> Languages => SupportedLanguage.All;

    public SupportedLanguage SelectedLanguage =>
        SupportedLanguage.All.FirstOrDefault(l => l.Code == Language) ?? SupportedLanguage.All[0];

    public SupportedLanguage SelectedDefaultLanguage =>
        SupportedLanguage.All.FirstOrDefault(l => l.Code == DefaultLanguage) ?? SupportedLanguage.All[0];

    [BindProperty]
    public int EntraLargeGroupMemberThreshold { get; set; }

    [BindProperty]
    public int DynamicGroupExpensiveRuleThreshold { get; set; }

    [BindProperty]
    public KpiSettings KpiSettings { get; set; } = new();

    [BindProperty]
    public string CustomNoManagerUserFilter { get; set; } = string.Empty;
    [BindProperty]
    public string CustomNoManagerServiceAccountFilter { get; set; } = string.Empty;

    // REST API Configuration (restart required)
    [BindProperty]
    public string ApiBaseUrl { get; set; } = string.Empty;
    [BindProperty]
    public string RstsUrl { get; set; } = string.Empty;
    [BindProperty]
    public string Resource { get; set; } = string.Empty;
    [BindProperty]
    public bool IgnoreSslErrors { get; set; }
    [BindProperty]
    public int PageSize { get; set; } = ActiveRolesConfig.DefaultPageSize;

    // Read-only upper bound for PageSize (edited only in appsettings.json).
    public int MaxPageSize => _arConfig.CurrentValue.EffectiveMaxPageSize;

    public string? PageSizeError { get; set; }

    // Google Analytics (GA4) usage tracking (admin-only).
    [BindProperty]
    public bool AnalyticsEnabled { get; set; }
    [BindProperty]
    public string AnalyticsMeasurementId { get; set; } = string.Empty;

    // Default Filters
    [BindProperty]
    public string DefaultNoGroupOwnerFilter { get; set; } = string.Empty;
    [BindProperty]
    public string DefaultNoManagerUserFilter { get; set; } = string.Empty;
    [BindProperty]
    public string DefaultNoManagerServiceAccountFilter { get; set; } = string.Empty;
    [BindProperty]
    public string DefaultUserAccountExpiredFilter { get; set; } = string.Empty;
    [BindProperty]
    public string DefaultUserAccountLockedOutFilter { get; set; } = string.Empty;
    [BindProperty]
    public string DefaultEmptyGroupsFilter { get; set; } = string.Empty;
    [BindProperty]
    public string DefaultADUserAccountsFilter { get; set; } = string.Empty;
    [BindProperty]
    public string DefaultADGroupsFilter { get; set; } = string.Empty;

    // Role/admin groups (stored by NAME under the RoleGroups section) plus the AD/Entra flag.
    [BindProperty]
    public RoleGroupDirectoryType RoleGroupsDirectoryType { get; set; } = RoleGroupDirectoryType.ActiveDirectory;
    [BindProperty]
    public string ActiveRolesAdminsGroup { get; set; } = string.Empty;
    [BindProperty]
    public string DashboardAdminsGroup { get; set; } = string.Empty;
    [BindProperty]
    public string AuditorsGroup { get; set; } = string.Empty;
    [BindProperty]
    public string PowerUsersGroup { get; set; } = string.Empty;

    // App-wide default language (distinct from the per-user Language setting)
    [BindProperty]
    public string DefaultLanguage { get; set; } = string.Empty;

    // KPI Configuration - custom AD user account attributes (newline/comma separated in the UI)
    [BindProperty]
    public string CustomADUserAccountAttributes { get; set; } = string.Empty;

    // Service Account Credentials (restart required)
    [BindProperty]
    public string ServiceAccountUsername { get; set; } = string.Empty;
    [BindProperty]
    public string ServiceAccountPassword { get; set; } = string.Empty;

    // Data Refresh (restart required)
    [BindProperty]
    public bool LoadOnStartup { get; set; }

    // Performance Tests (automatic performance-trending sampler)
    [BindProperty]
    public bool PerfTrendingEnabled { get; set; }
    [BindProperty]
    public int PerfTrendingIntervalMinutes { get; set; }
    [BindProperty]
    public int PerfTrendingRetentionHours { get; set; }

    // Group nesting KPI thresholds
    [BindProperty]
    public int GroupNestingADMaxDepth { get; set; }
    [BindProperty]
    public int GroupNestingEntraMaxDepth { get; set; }
    [BindProperty]
    public long GroupNestingMultiPathEdgeLimit { get; set; }
    [BindProperty]
    public long GroupNestingMultiPathWorkLimit { get; set; }

    /// <summary>Lowest sampling interval permitted, surfaced as the input minimum and hint.</summary>
    public int PerfTrendingMinimumInterval => PerformanceTrendingConfig.MinimumIntervalMinutes;

    // Licensing Thresholds
    [BindProperty]
    public int LicensedDomainObjects { get; set; }
    [BindProperty]
    public int LicensedPartitionObjects { get; set; }
    [BindProperty]
    public int LicensedAzureObjects { get; set; }
    [BindProperty]
    public int LicensedSaasObjects { get; set; }
    [BindProperty]
    public int LicensedTotalObjects { get; set; }

    [BindProperty] public bool LicensingSourcesSubmitted { get; set; }
    [BindProperty] public List<string> ExcludedLicensingSources { get; set; } = [];
    public LicensingSourceInventory? LicensingSources { get; private set; }
    public IReadOnlyList<string> LicensingSourceErrors { get; private set; } = [];

    private void LoadLicensingSources()
    {
        var statistics = _dashboardCache?.Current?.Summary.ManagedObjectStatistics ?? new ManagedObjectSummary();
        var excluded = _arConfig.CurrentValue.Licensing.ExcludedSources;
        LicensingSources = LicensingSourceExclusions.Inventory(statistics, excluded);
    }

    public ActiveRolesConfig Defaults => _arConfig.CurrentValue;

    public bool SettingsChanged { get; set; }
    public bool IsActiveRolesAdmin { get; set; }
    public bool RestartRequired { get; set; }

    public string? Message { get; set; }

    public async Task OnGet()
    {
        await ResolvePermissionsAsync();
        var config = _arConfig.CurrentValue;
        WebInterfaceUrl = config.WebInterfaceUrl;
        RoleMatrix = _roleService.GetMatrix();
        if (CanViewSystemSettings) LoadLicensingSources();
        LoadAssessmentUpdates();
        var username = User.Identity?.Name ?? "";
        var userSettings = _userSettingsService.Load(username);

        AutoRefreshMinutes = userSettings.AutoRefreshMinutes;
        KpiSettings = userSettings.KpiSettings;
        Language = SupportedLanguage.All.Any(l => l.Code == userSettings.Language)
            ? userSettings.Language
            : SupportedLanguage.DefaultCode;

        // Load KPI configuration from appsettings
        CustomNoManagerUserFilter = config.CustomNoManagerUserFilter;
        CustomNoManagerServiceAccountFilter = config.CustomNoManagerServiceAccountFilter;
        EntraLargeGroupMemberThreshold = config.Entra.LargeGroupMemberThreshold;
        DynamicGroupExpensiveRuleThreshold = config.DynamicGroupExpensiveRuleThreshold;
        LoadKpiThresholdRows(config);
        LoadKpiExclusionRows(config);

        // REST API Configuration
        ApiBaseUrl = config.ApiBaseUrl;
        RstsUrl = config.RstsUrl;
        Resource = config.Resource;
        IgnoreSslErrors = config.IgnoreSslErrors;
        PageSize = config.EffectivePageSize;

        // Google Analytics (GA4) usage tracking
        AnalyticsEnabled = config.Analytics.Enabled;
        AnalyticsMeasurementId = config.Analytics.MeasurementId;

        // Default Filters
        DefaultNoGroupOwnerFilter = config.DefaultFilters.NoGroupOwner;
        DefaultNoManagerUserFilter = config.DefaultFilters.NoManagerUser;
        DefaultNoManagerServiceAccountFilter = config.DefaultFilters.NoManagerServiceAccount;
        DefaultUserAccountExpiredFilter = config.DefaultFilters.UserAccountExpired;
        DefaultUserAccountLockedOutFilter = config.DefaultFilters.UserAccountLockedOut;
        DefaultEmptyGroupsFilter = config.DefaultFilters.EmptyGroups;
        DefaultADUserAccountsFilter = config.DefaultFilters.ADUserAccounts;
        DefaultADGroupsFilter = config.DefaultFilters.ADGroups;

        // Role/admin groups (by name) + directory-type flag
        RoleGroupsDirectoryType = config.RoleGroups.DirectoryType;
        ActiveRolesAdminsGroup = config.RoleGroups.ActiveRolesAdmins;
        DashboardAdminsGroup = config.RoleGroups.DashboardAdmins;
        AuditorsGroup = config.RoleGroups.Auditors;
        PowerUsersGroup = config.RoleGroups.PowerUsers;

        // App-wide default language
        DefaultLanguage = config.DefaultLanguage;

        // KPI Configuration - custom AD user account attributes (one per line for editing)
        CustomADUserAccountAttributes = string.Join("\n", config.CustomADUserAccountAttributes);

        // Service Account Credentials (password is never rendered back to the client)
        ServiceAccountUsername = config.ServiceAccount.Username;
        ServiceAccountPassword = string.Empty;

        LoadNotificationSettings(_notificationsConfig.CurrentValue, _certificatesConfig.CurrentValue);
        LoadOnStartup = config.DataRefresh.LoadOnStartup;

        // Performance Tests (automatic performance-trending sampler)
        PerfTrendingEnabled = config.PerformanceTrending.Enabled;
        PerfTrendingIntervalMinutes = config.PerformanceTrending.SnapshotIntervalMinutes;
        PerfTrendingRetentionHours = config.PerformanceTrending.RetentionHours;

        GroupNestingADMaxDepth = config.GroupNesting.ADMaxDepth;
        GroupNestingEntraMaxDepth = config.GroupNesting.EntraMaxDepth;
        GroupNestingMultiPathEdgeLimit = config.GroupNesting.MultiPathEdgeLimit;
        GroupNestingMultiPathWorkLimit = config.GroupNesting.MultiPathWorkLimit;

        // Licensing Thresholds
        LicensedDomainObjects = config.Licensing.DomainObjects;
        LicensedPartitionObjects = config.Licensing.PartitionObjects;
        LicensedAzureObjects = config.Licensing.AzureObjects;
        LicensedSaasObjects = config.Licensing.SaasObjects;
        LicensedTotalObjects = config.Licensing.TotalObjects;
        LoadDefinitionStatus();
    }

    public async Task<IActionResult> OnPost()
    {
        await ResolvePermissionsAsync();

        // Server-side authorization: a user with no settings permission cannot change anything,
        // even by POSTing directly to the page. Re-render with the access-denied state.
        if (!CanAccessSettings)
        {
            Message = _localizer["AccessDenied"];
            return Page();
        }

        LicensingSourceSelection? sourceSelection = null;
        if (CanManageSystemSettings && LicensingSourcesSubmitted)
        {
            LoadLicensingSources();
            sourceSelection = LicensingSourceExclusions.Select(LicensingSources!, ExcludedLicensingSources ?? []);
            LicensingSourceErrors = sourceSelection.Issues;
            if (LicensingSourceErrors.Count > 0)
                return Page();
        }
        else if (CanViewSystemSettings)
        {
            LoadLicensingSources();
        }

        if (AutoRefreshMinutes < 0)
            AutoRefreshMinutes = 0;

        if (EntraLargeGroupMemberThreshold < 1)
            EntraLargeGroupMemberThreshold = 1;

        if (DynamicGroupExpensiveRuleThreshold < 1)
            DynamicGroupExpensiveRuleThreshold = 1;

        // REST API page size must be within 1..MaxPageSize; keep the current value when invalid.
        if (PageSize < 1 || PageSize > MaxPageSize)
        {
            PageSizeError = string.Format(_localizer["Error_PageSizeRange"].Value, MaxPageSize);
            PageSize = _arConfig.CurrentValue.EffectivePageSize;
        }

        // Clamp licensing thresholds to non-negative values.
        LicensedDomainObjects = Math.Max(0, LicensedDomainObjects);
        LicensedPartitionObjects = Math.Max(0, LicensedPartitionObjects);
        LicensedAzureObjects = Math.Max(0, LicensedAzureObjects);
        LicensedSaasObjects = Math.Max(0, LicensedSaasObjects);
        LicensedTotalObjects = Math.Max(0, LicensedTotalObjects);

        // Clamp performance-trending settings. The sampler enforces a hard minimum interval
        // (EffectiveIntervalMinutes) regardless; retention must be at least one hour.
        PerfTrendingIntervalMinutes = Math.Max(PerformanceTrendingConfig.MinimumIntervalMinutes, PerfTrendingIntervalMinutes);
        PerfTrendingRetentionHours = Math.Max(1, PerfTrendingRetentionHours);

        GroupNestingADMaxDepth = Math.Max(1, GroupNestingADMaxDepth);
        GroupNestingEntraMaxDepth = Math.Max(1, GroupNestingEntraMaxDepth);
        GroupNestingMultiPathEdgeLimit = Math.Max(0, GroupNestingMultiPathEdgeLimit);
        GroupNestingMultiPathWorkLimit = Math.Max(1, GroupNestingMultiPathWorkLimit);

        // Detect changes to connection settings that only take effect after a restart.
        var config = _arConfig.CurrentValue;
        RestartRequired = CanManageSystemSettings && (
            !string.Equals((ApiBaseUrl ?? "").Trim(), config.ApiBaseUrl ?? "", StringComparison.Ordinal) ||
            !string.Equals((RstsUrl ?? "").Trim(), config.RstsUrl ?? "", StringComparison.Ordinal) ||
            !string.Equals((Resource ?? "").Trim(), config.Resource ?? "", StringComparison.Ordinal) ||
            IgnoreSslErrors != config.IgnoreSslErrors ||
            !string.Equals((ServiceAccountUsername ?? "").Trim(), config.ServiceAccount.Username ?? "", StringComparison.Ordinal) ||
            !string.IsNullOrEmpty(ServiceAccountPassword));

        var username = User.Identity?.Name ?? "";
        var postedThresholds = KpiThresholdRows.ToList();
        var postedGlobalExclusions = GlobalKpiExclusions;
        var postedExclusions = KpiExclusionRows.ToList();

        // User settings (Language
        if (CanManageUserSettings)
        {
            var selectedLanguage = SupportedLanguage.All.Any(l => l.Code == Language)
                ? Language
                : SupportedLanguage.DefaultCode;
            var userSettings = new UserSettings
            {
                AutoRefreshMinutes = AutoRefreshMinutes,
                KpiSettings = KpiSettings,
                Language = selectedLanguage
            };
            _userSettingsService.Save(username, userSettings);

            // Also store in session for the dashboard to pick up immediately
            HttpContext.Session.SetInt32("AutoRefreshMinutes", AutoRefreshMinutes);
            HttpContext.Session.SetString("KpiSettings", JsonSerializer.Serialize(KpiSettings));

            // Clear cached dashboard data since settings changed
            _summaryCache.Clear(username);
        }

        // System settings (REST API, filters, licensing, etc.) require ManageSystemSettings. The
        // Role/permission matrix is stricter still: only Dashboard/Active Roles admins may persist
        // it, so pass that flag through to SaveAppSettings.
        if (CanManageSystemSettings)
        {
            ValidateNotificationSettings();
            SaveAppSettings(persistRoleMatrix: IsActiveRolesAdmin, sourceSelection);
            if (sourceSelection is not null)
            {
                _summaryCache.InvalidateAllUserData();
                LoadLicensingSources();
            }
        }

        LoadKpiThresholdRows(_arConfig.CurrentValue);
        foreach (var row in KpiThresholdRows)
        {
            var posted = postedThresholds.FirstOrDefault(p => string.Equals(p.Key, row.Key, StringComparison.OrdinalIgnoreCase));
            if (posted == null) continue;
            row.Mode = posted.Mode;
            row.Medium = posted.Medium;
            row.High = posted.High;
            row.IsCustomized = posted.Mode != KpiThresholdMode.Count || posted.Medium != row.DefaultMedium || posted.High != row.DefaultHigh;
        }

        if (CanManageSystemSettings)
        {
            var globalSet = new HashSet<string>(SplitPatterns(postedGlobalExclusions), StringComparer.OrdinalIgnoreCase);
            LoadKpiExclusionRows(_arConfig.CurrentValue);
            GlobalKpiExclusions = string.Join("\n", globalSet);
            foreach (var row in KpiExclusionRows)
            {
                var posted = postedExclusions.FirstOrDefault(p => string.Equals(p.Key, row.Key, StringComparison.OrdinalIgnoreCase));
                if (posted == null) continue;
                row.Patterns = string.Join("\n", SplitPatterns(posted.Patterns).Where(p => !globalSet.Contains(p)));
            }
        }
        else
        {
            LoadKpiExclusionRows(_arConfig.CurrentValue);
        }

        SettingsChanged = true;
        Message = _localizer["SavedSuccessfully"];
        if (KpiThresholdErrors.Count > 0)
            Message += " " + string.Join(" ", KpiThresholdErrors);
        if (KpiExclusionErrors.Count > 0)
            Message += " " + string.Join(" ", KpiExclusionErrors);
        if (PageSizeError != null)
            Message += " " + PageSizeError;
        if (NotificationErrors.Count > 0)
            Message += " " + string.Join(" ", NotificationErrors);

        return Page();
    }

    private void SaveAppSettings(bool persistRoleMatrix, LicensingSourceSelection? sourceSelection = null)
    {
        var appSettingsPath = AppSettingsPath.Resolve(_env);
        var json = System.IO.File.ReadAllText(appSettingsPath);
        var jsonNode = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        if (jsonNode is not JsonObject)
            throw new InvalidDataException($"Settings file '{appSettingsPath}' must contain a JSON object.");
        if (jsonNode is JsonObject root)
        {
            if (root["ActiveRoles"] is null)
                root["ActiveRoles"] = new JsonObject();
            if (root["ActiveRoles"] is not JsonObject)
                throw new InvalidDataException($"ActiveRoles in '{appSettingsPath}' must be a JSON object.");
            if (root["ActiveRoles"] is JsonObject activeRoles)
            {
                activeRoles["WebInterfaceUrl"] = WebInterfaceUrl?.Trim() ?? "";

                // Custom LDAP filter overrides live under the nested CustomFilters section.
                var customFilters = activeRoles["CustomFilters"]?.AsObject();
                if (customFilters is null)
                {
                    customFilters = new JsonObject();
                    activeRoles["CustomFilters"] = customFilters;
                }
                customFilters["NoManagerUser"] = CustomNoManagerUserFilter?.Trim() ?? "";
                customFilters["NoManagerServiceAccount"] = CustomNoManagerServiceAccountFilter?.Trim() ?? "";

                // Entra membership tuning (stored in its own Entra section).
                var entra = activeRoles["Entra"]?.AsObject();
                if (entra is null)
                {
                    entra = new JsonObject();
                    activeRoles["Entra"] = entra;
                }
                entra["LargeGroupMemberThreshold"] = EntraLargeGroupMemberThreshold;

                // Dynamic Groups "expensive" rule-count threshold (flat ActiveRoles property).
                activeRoles["DynamicGroupExpensiveRuleThreshold"] = DynamicGroupExpensiveRuleThreshold;

                // Per-KPI Medium/High thresholds (only values differing from built-in defaults).
                var kpiThresholds = BuildKpiThresholdsJson(_arConfig.CurrentValue);
                activeRoles["KpiThresholds"] = kpiThresholds;

                // KPI exclusion patterns (global + per-KPI, no per-KPI duplicates of global).
                var kpiExclusions = BuildKpiExclusionsJson(_arConfig.CurrentValue);
                activeRoles["KpiExclusions"] = kpiExclusions;

                // REST API Configuration (takes effect after a restart)
                activeRoles["ApiBaseUrl"] = ApiBaseUrl?.Trim() ?? "";
                activeRoles["RstsUrl"] = RstsUrl?.Trim() ?? "";
                activeRoles["Resource"] = Resource?.Trim() ?? "";
                activeRoles["IgnoreSslErrors"] = IgnoreSslErrors;
                activeRoles["PageSize"] = PageSize;
                activeRoles["MaxPageSize"] ??= MaxPageSize;

                // Google Analytics (GA4) usage tracking. ConsentGiven mirrors the admin's
                // enable decision here (the toggle is the organizational consent action).
                var analytics = activeRoles["Analytics"]?.AsObject();
                if (analytics is null)
                {
                    analytics = new JsonObject();
                    activeRoles["Analytics"] = analytics;
                }
                analytics["Enabled"] = AnalyticsEnabled;
                analytics["MeasurementId"] = AnalyticsMeasurementId?.Trim() ?? "";
                analytics["ConsentGiven"] = AnalyticsEnabled;

                // Default Filters (stored in their own DefaultFilters section).
                var defaultFilters = activeRoles["DefaultFilters"]?.AsObject();
                if (defaultFilters is null)
                {
                    defaultFilters = new JsonObject();
                    activeRoles["DefaultFilters"] = defaultFilters;
                }
                defaultFilters["NoGroupOwner"] = DefaultNoGroupOwnerFilter?.Trim() ?? "";
                defaultFilters["NoManagerUser"] = DefaultNoManagerUserFilter?.Trim() ?? "";
                defaultFilters["NoManagerServiceAccount"] = DefaultNoManagerServiceAccountFilter?.Trim() ?? "";
                defaultFilters["UserAccountExpired"] = DefaultUserAccountExpiredFilter?.Trim() ?? "";
                defaultFilters["UserAccountLockedOut"] = DefaultUserAccountLockedOutFilter?.Trim() ?? "";
                defaultFilters["EmptyGroups"] = DefaultEmptyGroupsFilter?.Trim() ?? "";
                defaultFilters["ADUserAccounts"] = DefaultADUserAccountsFilter?.Trim() ?? "";
                defaultFilters["ADGroups"] = DefaultADGroupsFilter?.Trim() ?? "";

                // Role/admin groups stored by NAME under the RoleGroups section, plus the AD/Entra flag.
                var roleGroups = activeRoles["RoleGroups"]?.AsObject();
                if (roleGroups is null)
                {
                    roleGroups = new JsonObject();
                    activeRoles["RoleGroups"] = roleGroups;
                }
                roleGroups["DirectoryType"] = RoleGroupsDirectoryType.ToString();
                roleGroups["ActiveRolesAdmins"] = ActiveRolesAdminsGroup?.Trim() ?? "";
                roleGroups["DashboardAdmins"] = DashboardAdminsGroup?.Trim() ?? "";
                roleGroups["Auditors"] = AuditorsGroup?.Trim() ?? "";
                roleGroups["PowerUsers"] = PowerUsersGroup?.Trim() ?? "";

                // Role/permission matrix. Rebuild from posted "Role:Permission" grants, ignoring
                // unknown tokens. The Dashboard Administrator role is fixed to full permissions
                // and cannot be edited; ProtectMatrix re-forces it regardless of posted values.
                // Only Dashboard/Active Roles admins may persist the matrix, so skip this write
                // entirely for non-admins (their POST cannot alter role assignments).
                if (persistRoleMatrix)
                {
                    var newMatrix = new Dictionary<DashboardRole, IReadOnlySet<DashboardPermission>>();
                    foreach (var role in RolePermissionRegistry.AllRoles)
                    {
                        newMatrix[role] = new HashSet<DashboardPermission>();
                    }
                    foreach (var grant in RolePermissionGrants ?? new List<string>())
                    {
                        if (string.IsNullOrWhiteSpace(grant)) continue;
                        var parts = grant.Split(':', 2);
                        if (parts.Length != 2) continue;
                        if (Enum.TryParse<DashboardRole>(parts[0], out var role) &&
                            Enum.TryParse<DashboardPermission>(parts[1], out var permission) &&
                            newMatrix.TryGetValue(role, out var set) && set is HashSet<DashboardPermission> hs)
                        {
                            hs.Add(permission);
                        }
                    }
                    var rolesSection = activeRoles["Roles"]?.AsObject();
                    if (rolesSection is null)
                    {
                        rolesSection = new JsonObject();
                        activeRoles["Roles"] = rolesSection;
                    }
                    rolesSection["ProtectedMatrix"] = _roleService.ProtectMatrix(newMatrix);
                }

                // App-wide default language
                activeRoles["DefaultLanguage"] = DefaultLanguage?.Trim() ?? "";

                // KPI Configuration - custom AD user account attributes (stored as a JSON array)
                var attrArray = new JsonArray();
                foreach (var attr in (CustomADUserAccountAttributes ?? "")
                        .Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    attrArray.Add(attr);
                }
                activeRoles["CustomADUserAccountAttributes"] = attrArray;

                // Licensing Thresholds (stored in their own Licensing section).
                var licensing = activeRoles["Licensing"]?.AsObject();
                if (licensing is null)
                {
                    licensing = new JsonObject();
                    activeRoles["Licensing"] = licensing;
                }
                licensing["DomainObjects"] = Math.Max(0, LicensedDomainObjects);
                licensing["PartitionObjects"] = Math.Max(0, LicensedPartitionObjects);
                licensing["AzureObjects"] = Math.Max(0, LicensedAzureObjects);
                licensing["SaasObjects"] = Math.Max(0, LicensedSaasObjects);
                licensing["TotalObjects"] = Math.Max(0, LicensedTotalObjects);
                if (sourceSelection is not null)
                    LicensingSourceSettings.Write(activeRoles, sourceSelection, _arConfig.CurrentValue.Licensing.ExcludedSources);

                // Data Refresh startup behaviour is independent of the scheduled task time.
                var dataRefresh = activeRoles["DataRefresh"]?.AsObject();
                if (dataRefresh is null)
                {
                    dataRefresh = new JsonObject();
                    activeRoles["DataRefresh"] = dataRefresh;
                }
                dataRefresh["LoadOnStartup"] = LoadOnStartup;

                // Performance Tests (automatic performance-trending sampler) in its own section.
                var perfTrending = activeRoles["PerformanceTrending"]?.AsObject();
                if (perfTrending is null)
                {
                    perfTrending = new JsonObject();
                    activeRoles["PerformanceTrending"] = perfTrending;
                }
                perfTrending["Enabled"] = PerfTrendingEnabled;
                perfTrending["SnapshotIntervalMinutes"] = Math.Max(PerformanceTrendingConfig.MinimumIntervalMinutes, PerfTrendingIntervalMinutes);
                perfTrending["RetentionHours"] = Math.Max(1, PerfTrendingRetentionHours);

                var groupNesting = activeRoles["GroupNesting"]?.AsObject();
                if (groupNesting is null)
                {
                    groupNesting = new JsonObject();
                    activeRoles["GroupNesting"] = groupNesting;
                }
                groupNesting["ADMaxDepth"] = GroupNestingADMaxDepth;
                groupNesting["EntraMaxDepth"] = GroupNestingEntraMaxDepth;
                groupNesting["MultiPathEdgeLimit"] = GroupNestingMultiPathEdgeLimit;
                groupNesting["MultiPathWorkLimit"] = GroupNestingMultiPathWorkLimit;

                // Service Account Credentials. The username is stored as-is; the password is
                // encrypted via Data Protection and only overwritten when a new value is supplied
                // (a blank password field leaves the existing protected password unchanged).
                var serviceAccount = activeRoles["ServiceAccount"]?.AsObject();
                if (serviceAccount is null)
                {
                    serviceAccount = new JsonObject();
                    activeRoles["ServiceAccount"] = serviceAccount;
                }
                serviceAccount["Username"] = ServiceAccountUsername?.Trim() ?? "";
                if (!string.IsNullOrEmpty(ServiceAccountPassword))
                {
                    serviceAccount["ProtectedPassword"] = _secretProtector.Protect(ServiceAccountPassword);
                }

                SaveNotificationSettings(activeRoles);
            }
            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };
            System.IO.File.WriteAllText(appSettingsPath, jsonNode.ToJsonString(options));
            (_configuration as IConfigurationRoot)?.Reload();
        }
    }
}
