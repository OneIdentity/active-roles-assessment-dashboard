using System.Text.Json;
using System.Text.Json.Nodes;
using ActiveRolesDashboard.Models;
using ActiveRolesDashboard.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace ActiveRolesDashboard.Pages;

[Authorize]
public class SettingsModel : PageModel
{
    private readonly IOptionsMonitor<ActiveRolesConfig> _arConfig;
    private readonly UserSettingsService _userSettingsService;
    private readonly IWebHostEnvironment _env;
    private readonly IConfiguration _configuration;
    private readonly IStringLocalizer<SettingsModel> _localizer;
    private readonly PerUserSummaryCache _summaryCache;
    private readonly ServiceAccountSecretProtector _secretProtector;
    private readonly ActiveRolesDashboard.Services.Notifications.SmtpSecretProtector _smtpProtector;
    private readonly ActiveRolesDashboard.Services.Notifications.SmtpEmailSender _emailSender;
    private readonly DashboardCacheHolder? _dashboardCache;

    public SettingsModel(IOptionsMonitor<ActiveRolesConfig> arConfig, UserSettingsService userSettingsService, IWebHostEnvironment env, IStringLocalizer<SettingsModel> localizer, PerUserSummaryCache summaryCache, ServiceAccountSecretProtector secretProtector, RoleService roleService, DirectoryFactsResolver directoryFacts,
        ActiveRolesDashboard.Models.Definitions.DefinitionStore definitionStore, IHostApplicationLifetime lifetime,
        ActiveRolesDashboard.Services.Definitions.DefinitionAdminService definitionAdmin,
        AssessmentUpdateStore assessmentUpdates,
        ActiveRolesDashboard.Services.Notifications.SmtpSecretProtector smtpProtector,
        ActiveRolesDashboard.Services.Notifications.SmtpEmailSender emailSender,
        IConfiguration configuration, DashboardCacheHolder? dashboardCache = null)
    {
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
    private readonly ActiveRolesDashboard.Models.Definitions.DefinitionStore _definitionStore;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ActiveRolesDashboard.Services.Definitions.DefinitionAdminService _definitionAdmin;
    private readonly AssessmentUpdateStore _assessmentUpdates;

    /// <summary>Installed assessment update packs (Settings &gt; Updates &gt; Assessments).</summary>
    public IReadOnlyList<AssessmentUpdatePackInfo> AssessmentUpdatePacks { get; private set; } = [];

    /// <summary>Validation result of the last uploaded pack (preview or import).</summary>
    public ActiveRolesDashboard.Models.AssessmentUpdates.AssessmentUpdateValidationResult? AssessmentUpdateResult { get; private set; }

    /// <summary>True when the last upload was only previewed (not installed).</summary>
    public bool AssessmentUpdatePreviewOnly { get; private set; }

    public string? AssessmentUpdateMessage { get; private set; }

    private void LoadAssessmentUpdates()
    {
        if (!CanManageAssessmentUpdates) return;
        AssessmentUpdatePacks = _assessmentUpdates.BuildRuleSet().Packs;
    }

    public async Task<IActionResult> OnPostAssessmentUpdateUploadAsync(IFormFile? packFile, bool install)
    {
        await ResolvePermissionsAsync();
        if (!CanManageAssessmentUpdates)
            return Forbid();

        if (packFile == null || packFile.Length == 0)
        {
            AssessmentUpdateMessage = _localizer["Updates_NoFile"];
        }
        else if (packFile.Length > ActiveRolesDashboard.Models.AssessmentUpdates.AssessmentUpdateValidator.MaxPackBytes)
        {
            AssessmentUpdateMessage = _localizer["Updates_TooLarge"];
        }
        else
        {
            using var reader = new StreamReader(packFile.OpenReadStream());
            var json = await reader.ReadToEndAsync();
            AssessmentUpdateResult = _assessmentUpdates.Import(json, User.Identity?.Name, commit: install);
            AssessmentUpdatePreviewOnly = !install;
            if (install && AssessmentUpdateResult.IsValid)
                AssessmentUpdateMessage = _localizer["Updates_Installed", AssessmentUpdateResult.Pack!.Id, AssessmentUpdateResult.Pack.Version];
        }
        await OnGet();
        return Page();
    }

    public async Task<IActionResult> OnPostAssessmentUpdateToggleAsync(string id, bool enabled)
    {
        await ResolvePermissionsAsync();
        if (!CanManageAssessmentUpdates)
            return Forbid();
        if (_assessmentUpdates.SetEnabled(id, enabled, User.Identity?.Name))
            AssessmentUpdateMessage = _localizer[enabled ? "Updates_Enabled" : "Updates_Disabled", id];
        await OnGet();
        return Page();
    }

    public async Task<IActionResult> OnPostAssessmentUpdateRemoveAsync(string id)
    {
        await ResolvePermissionsAsync();
        if (!CanManageAssessmentUpdates)
            return Forbid();
        if (_assessmentUpdates.Remove(id))
            AssessmentUpdateMessage = _localizer["Updates_Removed", id];
        await OnGet();
        return Page();
    }

    public async Task<IActionResult> OnPostAssessmentUpdateRevertAllAsync()
    {
        await ResolvePermissionsAsync();
        if (!CanManageAssessmentUpdates)
            return Forbid();
        _assessmentUpdates.RevertAll(User.Identity?.Name);
        AssessmentUpdateMessage = _localizer["Updates_Reverted"];
        await OnGet();
        return Page();
    }

    /// <summary>Custom and built-in definitions shown in the admin list.</summary>
    public IReadOnlyList<ActiveRolesDashboard.Services.Definitions.DefinitionEntry> DefinitionEntries { get; private set; } = [];

    public string? DefinitionMessage { get; private set; }

    public IReadOnlyList<string> DefinitionErrors { get; private set; } = [];

    public async Task<IActionResult> OnPostRemoveDefinitionAsync(ActiveRolesDashboard.Services.Definitions.DefinitionKind kind, string id)
    {
        await ResolvePermissionsAsync();
        if (!IsActiveRolesAdmin)
            return Forbid();

        DefinitionErrors = _definitionAdmin.Remove(kind, id);
        if (DefinitionErrors.Count == 0)
            DefinitionMessage = _localizer["Definitions_Removed", id];
        await OnGet();
        return Page();
    }

    /// <summary>Removes editable <c>Kind:Id:File</c> selections as one validated change.</summary>
    public async Task<IActionResult> OnPostRemoveDefinitionsAsync(string[]? selectedDefinitions)
    {
        await ResolvePermissionsAsync();
        if (!IsActiveRolesAdmin)
            return Forbid();

        var selectionBindingFailed = ModelState.Any(entry =>
            (string.Equals(entry.Key, nameof(selectedDefinitions), StringComparison.OrdinalIgnoreCase) ||
             entry.Key.StartsWith(nameof(selectedDefinitions) + "[", StringComparison.OrdinalIgnoreCase)) &&
            entry.Value?.Errors.Count > 0);
        DefinitionErrors = selectionBindingFailed
            ? ["Invalid definition selection."]
            : _definitionAdmin.RemoveMany(selectedDefinitions);
        if (DefinitionErrors.Count == 0)
            DefinitionMessage = _localizer["Definitions_RemovedSelected"];
        await OnGet();
        return Page();
    }

    /// <summary>State of the KPI definition override files (Active Roles administrators only).</summary>
    public DefinitionOverrideStatus? Definitions { get; private set; }

    /// <summary>True after an Apply and restart request was accepted; the host is stopping.</summary>
    public bool DefinitionsRestarting { get; private set; }

    public sealed record DefinitionOverrideStatus(
        bool OverridesApplied,
        IReadOnlyList<string> LoadedErrors,
        bool HasPendingChanges,
        IReadOnlyList<string> Files,
        IReadOnlyList<string> PendingErrors);

    private void LoadDefinitionStatus()
    {
        if (!IsActiveRolesAdmin) return;
        var pending = _definitionStore.HasPendingChanges;
        Definitions = new DefinitionOverrideStatus(
            _definitionStore.OverridesApplied,
            _definitionStore.OverrideErrors,
            pending,
            _definitionStore.CurrentOverrideFiles,
            pending ? _definitionStore.ValidateCurrentOverrides() : []);
        DefinitionEntries = _definitionAdmin.List();
        if (TempData["DefinitionMessage"] is string saved)
            DefinitionMessage ??= saved;
    }

    /// <summary>
    /// Stops the application so the hosting environment (IIS / Windows service) restarts it and
    /// loads the changed definition override files. Refused when the pending files are invalid.
    /// </summary>
    public async Task<IActionResult> OnPostApplyDefinitionsAsync()
    {
        await ResolvePermissionsAsync();
        if (!IsActiveRolesAdmin)
            return Forbid();

        LoadDefinitionStatus();
        if (Definitions is { HasPendingChanges: true, PendingErrors.Count: 0 })
        {
            DefinitionsRestarting = true;
            Response.OnCompleted(() => { _lifetime.StopApplication(); return Task.CompletedTask; });
        }
        await OnGet();
        return Page();
    }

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

    /// <summary>Editable per-KPI Medium/High thresholds (ActiveRoles:KpiThresholds).</summary>
    [BindProperty]
    public List<KpiThresholdRow> KpiThresholdRows { get; set; } = new();

    /// <summary>Validation errors for KPI threshold rows (rows with errors are not saved).</summary>
    public List<string> KpiThresholdErrors { get; } = new();

    public class KpiThresholdRow
    {
        public string Key { get; set; } = string.Empty;
        public KpiThresholdMode Mode { get; set; } = KpiThresholdMode.Count;
        public double Medium { get; set; }
        public double High { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public int DefaultMedium { get; set; }
        public int DefaultHigh { get; set; }
        public bool IsCustomized { get; set; }
    }

    private void LoadKpiThresholdRows(ActiveRolesConfig config)
    {
        KpiThresholdRows = KpiThresholdDefaults.BuiltIn
            .Select(kv =>
            {
                config.KpiThresholds.TryGetValue(kv.Key, out var configured);
                if (configured?.Validate() != null) configured = null;
                return new KpiThresholdRow
                {
                    Key = kv.Key,
                    DisplayName = KpiInfo.All.FirstOrDefault(k => string.Equals(k.Key, kv.Key, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? kv.Key,
                    DefaultMedium = kv.Value.Medium,
                    DefaultHigh = kv.Value.High,
                    Mode = configured?.Mode ?? KpiThresholdMode.Count,
                    Medium = configured?.Medium ?? kv.Value.Medium,
                    High = configured?.High ?? kv.Value.High,
                    IsCustomized = configured != null
                };
            })
            .OrderBy(r => r.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Builds the KpiThresholds JSON section. Only rows that differ from the built-in Count defaults
    /// are persisted; invalid rows are reported and keep their previously saved value.
    /// </summary>
    private JsonObject BuildKpiThresholdsJson(ActiveRolesConfig config)
    {
        var section = new JsonObject();
        foreach (var (key, value) in config.KpiThresholds.Where(kv => !KpiThresholdDefaults.BuiltIn.ContainsKey(kv.Key)))
        {
            var preserved = new JsonObject { ["Mode"] = value.Mode.ToString(), ["Medium"] = value.Medium, ["High"] = value.High };
            if (!string.IsNullOrWhiteSpace(value.TotalKpiKey)) preserved["TotalKpiKey"] = value.TotalKpiKey;
            section[key] = preserved;
        }
        foreach (var row in KpiThresholdRows)
        {
            if (!KpiThresholdDefaults.BuiltIn.TryGetValue(row.Key, out var builtIn)) continue;
            var candidate = new KpiThresholdConfig { Mode = row.Mode, Medium = row.Medium, High = row.High };
            if (config.KpiThresholds.TryGetValue(row.Key, out var existing))
                candidate.TotalKpiKey = existing.TotalKpiKey;
            var error = candidate.Validate();
            if (error != null)
            {
                var name = KpiInfo.All.FirstOrDefault(k => string.Equals(k.Key, row.Key, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? row.Key;
                KpiThresholdErrors.Add($"{name}: {error}");
                if (config.KpiThresholds.TryGetValue(row.Key, out var previous) && previous.Validate() == null)
                    candidate = previous;
                else
                    continue;
            }
            if (candidate.Mode == KpiThresholdMode.Count
                && candidate.Medium == builtIn.Medium && candidate.High == builtIn.High)
                continue;
            var entry = new JsonObject
            {
                ["Mode"] = candidate.Mode.ToString(),
                ["Medium"] = candidate.Medium,
                ["High"] = candidate.High
            };
            if (!string.IsNullOrWhiteSpace(candidate.TotalKpiKey))
                entry["TotalKpiKey"] = candidate.TotalKpiKey;
            section[row.Key] = entry;
        }
        return section;
    }

    /// <summary>Global exclusion patterns, one per line (ActiveRoles:KpiExclusions:Global).</summary>
    [BindProperty]
    public string GlobalKpiExclusions { get; set; } = string.Empty;

    /// <summary>Per-KPI exclusion patterns (ActiveRoles:KpiExclusions:PerKpi).</summary>
    [BindProperty]
    public List<KpiExclusionRow> KpiExclusionRows { get; set; } = new();

    /// <summary>Validation messages for KPI exclusions (duplicates of global patterns are dropped).</summary>
    public List<string> KpiExclusionErrors { get; } = new();

    public class KpiExclusionRow
    {
        public string Key { get; set; } = string.Empty;
        public string Patterns { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
    }

    private static List<string> SplitPatterns(string? text) =>
        KpiExclusionConfig.Normalize((text ?? string.Empty).Split('\n'));

    private void LoadKpiExclusionRows(ActiveRolesConfig config)
    {
        var cfg = config.KpiExclusions ?? new KpiExclusionConfig();
        GlobalKpiExclusions = string.Join("\n", KpiExclusionConfig.Normalize(cfg.Global));
        KpiExclusionRows = KpiInfo.All
            .Where(k => k.HasDrilldown)
            .Select(k =>
            {
                var perKpi = cfg.PerKpi?.FirstOrDefault(kv => string.Equals(kv.Key, k.Key, StringComparison.OrdinalIgnoreCase)).Value;
                return new KpiExclusionRow
                {
                    Key = k.Key,
                    DisplayName = k.DisplayName,
                    Patterns = string.Join("\n", KpiExclusionConfig.Normalize(perKpi))
                };
            })
            .OrderBy(r => r.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Builds the KpiExclusions JSON section from the posted values. Per-KPI patterns that duplicate a
    /// global pattern are dropped and reported. Per-KPI entries for KPIs not shown in the UI are preserved.
    /// </summary>
    private JsonObject BuildKpiExclusionsJson(ActiveRolesConfig config)
    {
        var global = SplitPatterns(GlobalKpiExclusions);
        var globalSet = new HashSet<string>(global, StringComparer.OrdinalIgnoreCase);
        var perKpi = new JsonObject();

        var shownKeys = new HashSet<string>(KpiExclusionRows.Select(r => r.Key), StringComparer.OrdinalIgnoreCase);
        foreach (var (key, patterns) in config.KpiExclusions?.PerKpi ?? new())
        {
            if (shownKeys.Contains(key)) continue;
            var kept = KpiExclusionConfig.Normalize(patterns).Where(p => !globalSet.Contains(p)).ToList();
            if (kept.Count > 0) perKpi[key] = new JsonArray(kept.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray());
        }

        foreach (var row in KpiExclusionRows)
        {
            if (string.IsNullOrWhiteSpace(row.Key)) continue;
            var patterns = SplitPatterns(row.Patterns);
            var duplicates = patterns.Where(globalSet.Contains).ToList();
            if (duplicates.Count > 0)
            {
                var name = KpiInfo.All.FirstOrDefault(k => string.Equals(k.Key, row.Key, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? row.Key;
                KpiExclusionErrors.Add(string.Format(_localizer["Error_ExclusionDuplicatesGlobal"], name, string.Join(", ", duplicates)));
                patterns = patterns.Where(p => !globalSet.Contains(p)).ToList();
            }
            if (patterns.Count > 0)
                perKpi[row.Key] = new JsonArray(patterns.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray());
        }

        return new JsonObject
        {
            ["Global"] = new JsonArray(global.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray()),
            ["PerKpi"] = perKpi
        };
    }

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

    // Email notifications (SMTP). The password is never rendered back to the client.
    [BindProperty] public string SmtpHost { get; set; } = string.Empty;
    [BindProperty] public int SmtpPort { get; set; } = 25;
    [BindProperty] public bool SmtpEnableSsl { get; set; } = true;
    [BindProperty] public string SmtpUsername { get; set; } = string.Empty;
    [BindProperty] public string SmtpPassword { get; set; } = string.Empty;
    [BindProperty] public bool SmtpClearPassword { get; set; }
    [BindProperty] public string SmtpFrom { get; set; } = string.Empty;
    public bool SmtpHasPassword { get; private set; }

    // Certificate alerts
    [BindProperty] public bool CertAlertsEnabled { get; set; }
    [BindProperty] public string CertAlertRecipients { get; set; } = string.Empty;
    [BindProperty] public List<ActiveRolesDashboard.Services.Certificates.CertificateStatus> CertAlertStatuses { get; set; } = new();
    public List<string> NotificationErrors { get; private set; } = new();
    public string? TestEmailError { get; private set; }

    public static IReadOnlyList<ActiveRolesDashboard.Services.Certificates.CertificateStatus> AlertableStatuses => CertificateAlertConfig.DefaultStatuses;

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
    public LicensingSourceProjection? LicensingSourcePreview { get; private set; }
    public IReadOnlyList<string> LicensingSourceErrors { get; private set; } = [];

    private void LoadLicensingSources()
    {
        var statistics = _dashboardCache?.Current?.Summary.ManagedObjectStatistics ?? new ManagedObjectSummary();
        var excluded = _arConfig.CurrentValue.Licensing.ExcludedSources;
        LicensingSources = LicensingSourceExclusions.Inventory(statistics, excluded);
        LicensingSourcePreview = LicensingSourceExclusions.Project(statistics, excluded);
    }

    /// <summary>
    /// Posted permission grants encoded as "Role:Permission" tokens (one per selected checkbox).
    /// The Dashboard Administrator role is fixed to full permissions and is ignored on save.
    /// </summary>
    [BindProperty]
    public List<string> RolePermissionGrants { get; set; } = new();

    /// <summary>Current effective role/permission matrix (loaded from encrypted config, merged with defaults).</summary>
    public IReadOnlyDictionary<DashboardRole, IReadOnlySet<DashboardPermission>> RoleMatrix { get; private set; }
        = new Dictionary<DashboardRole, IReadOnlySet<DashboardPermission>>();

    public IReadOnlyList<DashboardRole> DisplayRoles => RolePermissionRegistry.AllRoles;
    public IReadOnlyList<DashboardPermission> DisplayPermissions => RolePermissionRegistry.AllPermissions;

    public string RoleName(DashboardRole role) => RolePermissionRegistry.RoleDisplay[role].DefaultName;
    public string PermissionName(DashboardPermission permission) => RolePermissionRegistry.PermissionDisplay[permission].DefaultName;

    public bool IsRoleFixed(DashboardRole role) => role == DashboardRole.DashboardAdministrator;

    public ActiveRolesConfig Defaults => _arConfig.CurrentValue;

    public bool SettingsChanged { get; set; }
    public bool IsActiveRolesAdmin { get; set; }
    public bool RestartRequired { get; set; }

    /// <summary>The current user's resolved effective permission set (from their dashboard role).</summary>
    public IReadOnlySet<DashboardPermission> Permissions { get; private set; } =
        new HashSet<DashboardPermission>();

    /// <summary>True when the user may open the Settings page at all (any settings permission).</summary>
    public bool CanAccessSettings => RolePermissionRegistry.CanAccessSettings(Permissions);

    /// <summary>True when the user may view/change the User settings category.</summary>
    public bool CanManageUserSettings => RolePermissionRegistry.CanManageUserSettings(Permissions);

    /// <summary>True when the user may view the System settings category (view or manage).</summary>
    public bool CanViewSystemSettings => RolePermissionRegistry.CanViewSystemSettings(Permissions);

    /// <summary>True when the user may modify the System settings category.</summary>
    public bool CanManageSystemSettings => RolePermissionRegistry.CanManageSystemSettings(Permissions);

    /// <summary>The current user's resolved dashboard role.</summary>
    public DashboardRole CurrentRole { get; private set; } = DashboardRole.User;

    /// <summary>True when the Settings &gt; Updates category is visible to the user.</summary>
    public bool CanViewUpdates => RolePermissionRegistry.CanViewUpdates(Permissions, IsActiveRolesAdmin, CurrentRole);

    /// <summary>True when the user may manage assessment update packs.</summary>
    public bool CanManageAssessmentUpdates => RolePermissionRegistry.CanManageAssessmentUpdates(Permissions, IsActiveRolesAdmin);

    /// <summary>
    /// Resolves the current user's Active Roles admin flag, dashboard role, and effective
    /// permission set, populating <see cref="IsActiveRolesAdmin"/> and <see cref="Permissions"/>.
    /// Mirrors the epoch-aware session logic in <c>DashboardPageModel.InitializePageAsync</c> so
    /// the Settings page enforces the same role facts server-side.
    /// </summary>
    private async Task ResolvePermissionsAsync()
    {
        var username = User.Identity?.Name ?? "";
        var token = HttpContext.Session.GetString("AccessToken");

        var currentEpoch = _directoryFacts.CurrentEpoch;
        var sessionEpoch = HttpContext.Session.GetString("DirectoryFactsEpoch");
        var sessionAdmin = HttpContext.Session.GetString("IsActiveRolesAdmin");
        var sessionRole = HttpContext.Session.GetString("DashboardRole");

        DashboardRole role;
        if (sessionEpoch == currentEpoch.ToString()
            && sessionAdmin != null
            && sessionRole != null
            && Enum.TryParse(sessionRole, out DashboardRole parsedRole))
        {
            IsActiveRolesAdmin = bool.TryParse(sessionAdmin, out var val) && val;
            role = parsedRole;
        }
        else if (!string.IsNullOrEmpty(token))
        {
            var facts = await _directoryFacts.ResolveAsync(token, username);
            IsActiveRolesAdmin = facts.IsActiveRolesAdmin;
            role = facts.Role;

            HttpContext.Session.SetString("IsActiveRolesAdmin", facts.IsActiveRolesAdmin.ToString());
            HttpContext.Session.SetString("DashboardRole", facts.Role.ToString());
            HttpContext.Session.SetString("DirectoryFactsEpoch", facts.Epoch.ToString());
        }
        else
        {
            // No token available; fall back to the least-privileged base role.
            IsActiveRolesAdmin = false;
            role = DashboardRole.User;
        }

        CurrentRole = role;
        Permissions = _roleService.GetPermissions(role);
    }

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

        LoadNotificationSettings(config);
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

    private void LoadNotificationSettings(ActiveRolesConfig config)
    {
        var smtp = config.Notifications.Smtp;
        SmtpHost = smtp.Host;
        SmtpPort = smtp.Port;
        SmtpEnableSsl = smtp.EnableSsl;
        SmtpUsername = smtp.Username;
        SmtpPassword = string.Empty;
        SmtpFrom = smtp.From;
        SmtpHasPassword = !string.IsNullOrEmpty(smtp.ProtectedPassword);

        var alerts = config.Certificates.Alerts;
        CertAlertsEnabled = alerts.Enabled;
        CertAlertRecipients = string.Join("\n", alerts.Recipients);
        CertAlertStatuses = alerts.EffectiveStatuses.ToList();
    }

    /// <summary>Normalizes posted SMTP/alert values; invalid entries are dropped and reported.</summary>
    private void ValidateNotificationSettings()
    {
        SmtpHost = SmtpHost?.Trim() ?? string.Empty;
        SmtpUsername = SmtpUsername?.Trim() ?? string.Empty;
        SmtpFrom = SmtpFrom?.Trim() ?? string.Empty;
        if (SmtpPort < 1 || SmtpPort > 65535)
        {
            NotificationErrors.Add(_localizer["Error_SmtpPortRange"]);
            SmtpPort = _arConfig.CurrentValue.Notifications.Smtp.Port;
        }
        if (SmtpFrom.Length > 0 && !System.Net.Mail.MailAddress.TryCreate(SmtpFrom, out _))
        {
            NotificationErrors.Add(string.Format(_localizer["Error_InvalidEmail"].Value, SmtpFrom));
            SmtpFrom = _arConfig.CurrentValue.Notifications.Smtp.From;
        }
        var (valid, invalid) = ActiveRolesDashboard.Services.Notifications.SmtpEmailSender.ParseRecipients(CertAlertRecipients);
        foreach (var bad in invalid)
            NotificationErrors.Add(string.Format(_localizer["Error_InvalidEmail"].Value, bad));
        CertAlertRecipients = string.Join("\n", valid);
        CertAlertStatuses = (CertAlertStatuses ?? new()).Where(AlertableStatuses.Contains).Distinct().ToList();
    }

    private void SaveNotificationSettings(JsonObject activeRoles)
    {
        var notifications = activeRoles["Notifications"]?.AsObject();
        if (notifications is null)
        {
            notifications = new JsonObject();
            activeRoles["Notifications"] = notifications;
        }
        var smtp = notifications["Smtp"]?.AsObject();
        if (smtp is null)
        {
            smtp = new JsonObject();
            notifications["Smtp"] = smtp;
        }
        smtp["Host"] = SmtpHost;
        smtp["Port"] = SmtpPort;
        smtp["EnableSsl"] = SmtpEnableSsl;
        smtp["Username"] = SmtpUsername;
        smtp["From"] = SmtpFrom;
        // A blank password keeps the stored one; the explicit clear option removes it.
        if (!string.IsNullOrEmpty(SmtpPassword))
            smtp["ProtectedPassword"] = _smtpProtector.Protect(SmtpPassword);
        else if (SmtpClearPassword)
            smtp["ProtectedPassword"] = "";

        var certificates = activeRoles["Certificates"]?.AsObject();
        if (certificates is null)
        {
            certificates = new JsonObject();
            activeRoles["Certificates"] = certificates;
        }
        certificates["Alerts"] = new JsonObject
        {
            ["Enabled"] = CertAlertsEnabled,
            ["Recipients"] = new JsonArray(SplitPatterns(CertAlertRecipients).Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()),
            ["Statuses"] = new JsonArray(CertAlertStatuses.Select(s => (JsonNode)JsonValue.Create(s.ToString())!).ToArray())
        };
    }

    /// <summary>Sends a test email using the posted (unsaved) SMTP settings to the posted recipients.</summary>
    public async Task<IActionResult> OnPostSendTestEmailAsync(CancellationToken ct)
    {
        await ResolvePermissionsAsync();
        if (!CanManageSystemSettings)
        {
            Message = _localizer["AccessDenied"];
            return Page();
        }

        var postedPassword = SmtpPassword;
        var postedHost = SmtpHost; var postedPort = SmtpPort; var postedSsl = SmtpEnableSsl;
        var postedUser = SmtpUsername; var postedFrom = SmtpFrom; var postedRecipients = CertAlertRecipients;
        var postedClear = SmtpClearPassword; var postedEnabled = CertAlertsEnabled; var postedStatuses = CertAlertStatuses;
        await OnGet();
        SmtpHost = postedHost; SmtpPort = postedPort; SmtpEnableSsl = postedSsl;
        SmtpUsername = postedUser; SmtpFrom = postedFrom; CertAlertRecipients = postedRecipients;
        SmtpPassword = postedPassword; SmtpClearPassword = postedClear;
        CertAlertsEnabled = postedEnabled; CertAlertStatuses = postedStatuses;
        ValidateNotificationSettings();

        // Persist the notification settings so they survive the re-rendered form (which never
        // echoes the password back) and application restarts.
        if (NotificationErrors.Count == 0)
        {
            PersistNotificationSettings();
            SmtpHasPassword = !string.IsNullOrEmpty(postedPassword) || (!postedClear && SmtpHasPassword);
        }

        var stored = _arConfig.CurrentValue.Notifications.Smtp;
        var smtp = new SmtpConfig
        {
            Host = SmtpHost, Port = SmtpPort, EnableSsl = SmtpEnableSsl, Username = SmtpUsername, From = SmtpFrom,
            ProtectedPassword = string.IsNullOrEmpty(postedPassword) ? stored.ProtectedPassword : _smtpProtector.Protect(postedPassword)
        };
        var recipients = SplitPatterns(CertAlertRecipients).ToList();
        if (NotificationErrors.Count > 0)
            TestEmailError = string.Join(" ", NotificationErrors);
        else if (!smtp.IsConfigured || recipients.Count == 0)
            TestEmailError = _localizer["TestEmail_NotConfigured"];
        else
        {
            try
            {
                await _emailSender.SendAsync(smtp, new ActiveRolesDashboard.Services.Notifications.EmailMessage(recipients,
                    "[Active Roles Dashboard] Test email", "This is a test message from the Active Roles Dashboard notification settings."), ct);
                Message = _localizer["TestEmail_Sent"];
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                TestEmailError = string.Format(_localizer["TestEmail_Failed"].Value, ex.Message);
            }
        }
        return Page();
    }

    private void PersistNotificationSettings()
    {
        var appSettingsPath = AppSettingsPath.Resolve(_env);
        var jsonNode = JsonNode.Parse(System.IO.File.ReadAllText(appSettingsPath), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        var root = jsonNode as JsonObject ?? throw new InvalidDataException($"Settings file '{appSettingsPath}' must contain a JSON object.");
        if (root["ActiveRoles"] is null)
            root["ActiveRoles"] = new JsonObject();
        var activeRoles = root["ActiveRoles"] as JsonObject ?? throw new InvalidDataException($"ActiveRoles in '{appSettingsPath}' must be a JSON object.");
        SaveNotificationSettings(activeRoles);
        System.IO.File.WriteAllText(appSettingsPath, jsonNode.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
        (_configuration as IConfigurationRoot)?.Reload();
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
