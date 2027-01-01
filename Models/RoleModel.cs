namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// The fixed set of dashboard roles. New roles cannot be added and existing roles cannot be
/// removed - the set is closed by the enum. Roles are evaluated in <see cref="DashboardRole"/>
/// precedence order (highest privilege first) against the configured role groups; see
/// <c>RolePermissionRegistry.EvaluationOrder</c>.
/// </summary>
public enum DashboardRole
{
    /// <summary>Full access to everything in the dashboard, including System settings.</summary>
    DashboardAdministrator = 0,

    /// <summary>See and do everything except viewing or changing System settings.</summary>
    Auditor = 1,

    /// <summary>See what their permissions allow and perform some functions.</summary>
    PowerUser = 2,

    /// <summary>See what their permissions allow and perform limited functions. The base role
    /// assigned when a user matches no role group.</summary>
    User = 3
}

/// <summary>
/// The fixed set of dashboard permissions. New permissions cannot be added and existing
/// permissions cannot be removed - the set is closed by the enum. Roles are composed of one
/// or more of these permissions (see <c>RolePermissionRegistry.DefaultMatrix</c>).
/// </summary>
public enum DashboardPermission
{
    ManageUserSettings = 0,
    ViewSystemSettings = 1,
    ManageSystemSettings = 2,
    ViewActiveRolesDashboard = 3,
    ViewActiveDirectoryDashboard = 4,
    ViewEntraIdDashboard = 5,
    ViewExchangeDashboard = 6,
    ViewLicensingDashboard = 7,
    UseDelegatedPermissionsForVisibility = 8,
    ViewSnapshots = 9,
    CompareSnapshots = 10,
    RunAndSaveSnapshots = 11,
    DeleteSnapshots = 12,
    ViewExposureReport = 13,
    CompareExposureReports = 14,
    ViewAssessments = 15,
    RunAndSaveAssessments = 16,
    CompareAssessments = 17,
    DeleteAssessments = 18,
    RebuildCache = 19,
    ExportAssessments = 20,
    ExportDashboardData = 21,
    RunActiveRolesPerformanceTests = 22,
    RunActiveDirectoryPerformanceTests = 23,
    RunEntraIdPerformanceTests = 24,
    RunExchangePerformanceTests = 25,
    ManageAssessmentUpdates = 26,
    UseGroupAnalyzer = 27,
    UsePermissionTracker = 28,
    ManageScheduledTasks = 29,
    ManageScheduledAssessmentTasks = 30,
    UseCertificateInspector = 31,
    ViewAdLdsDashboard = 32,
    RunAdLdsPerformanceTests = 33
}

/// <summary>
/// Static display/localization metadata for a <see cref="DashboardRole"/> or
/// <see cref="DashboardPermission"/>. The <see cref="ResourceKey"/> is the resx key used to
/// resolve a localized label; <see cref="DefaultName"/> is the English fallback.
/// </summary>
public sealed record RoleModelDisplay(string ResourceKey, string DefaultName);

/// <summary>
/// The authoritative, fixed registry of dashboard roles and permissions: the default
/// role -> permission matrix, the role evaluation (precedence) order, and display metadata.
/// Because the roles and permissions are closed enum sets, this registry guarantees that the
/// set can never be added to or removed from - only the per-role permission assignments are
/// editable (persisted encrypted, see <c>RoleService</c>). The Dashboard Administrator row is
/// fixed at full permissions and is never editable.
/// </summary>
public static class RolePermissionRegistry
{
    /// <summary>All roles, highest privilege first (canonical display order).</summary>
    public static readonly IReadOnlyList<DashboardRole> AllRoles = new[]
    {
        DashboardRole.DashboardAdministrator,
        DashboardRole.Auditor,
        DashboardRole.PowerUser,
        DashboardRole.User
    };

    /// <summary>All permissions in canonical display order (matches the enum order).</summary>
    public static readonly IReadOnlyList<DashboardPermission> AllPermissions =
        Enum.GetValues<DashboardPermission>();

    /// <summary>
    /// The fixed permission set for the Dashboard Administrator role: every permission EXCEPT
    /// <see cref="DashboardPermission.UseDelegatedPermissionsForVisibility"/>. Administrators see
    /// the full, unfiltered dashboard, so scoping visibility to their delegated Active Roles
    /// permissions does not apply to them.
    /// </summary>
    public static readonly IReadOnlySet<DashboardPermission> DashboardAdministratorPermissions =
        new HashSet<DashboardPermission>(AllPermissions
            .Where(p => p != DashboardPermission.UseDelegatedPermissionsForVisibility));

    /// <summary>
    /// Order in which a user's role is evaluated. The first role whose role group the user is a
    /// member of wins; if none match, the base <see cref="DashboardRole.User"/> role is assigned.
    /// Dashboard Administrator is resolved separately (Active Roles admins are always Dashboard
    /// Administrators), so only the group-backed roles appear here.
    /// </summary>
    public static readonly IReadOnlyList<DashboardRole> EvaluationOrder = new[]
    {
        DashboardRole.DashboardAdministrator,
        DashboardRole.Auditor,
        DashboardRole.PowerUser
    };

    /// <summary>
    /// The default role -> permission matrix, mirroring the initial mapping table. This is the
    /// fallback used when no persisted matrix exists and the source of truth for the fixed
    /// Dashboard Administrator row (which is always full permissions).
    /// </summary>
    public static readonly IReadOnlyDictionary<DashboardRole, IReadOnlySet<DashboardPermission>> DefaultMatrix =
        new Dictionary<DashboardRole, IReadOnlySet<DashboardPermission>>
        {
            [DashboardRole.DashboardAdministrator] = new HashSet<DashboardPermission>(DashboardAdministratorPermissions),
            [DashboardRole.Auditor] = new HashSet<DashboardPermission>
            {
                DashboardPermission.ManageUserSettings,
                DashboardPermission.ViewSystemSettings,
                DashboardPermission.ViewActiveRolesDashboard,
                DashboardPermission.ViewActiveDirectoryDashboard,
                DashboardPermission.ViewEntraIdDashboard,
                DashboardPermission.ViewExchangeDashboard,
                DashboardPermission.ViewLicensingDashboard,
                DashboardPermission.ViewAdLdsDashboard,
                DashboardPermission.ViewSnapshots,
                DashboardPermission.CompareSnapshots,
                DashboardPermission.RunAndSaveSnapshots,
                DashboardPermission.DeleteSnapshots,
                DashboardPermission.ViewExposureReport,
                DashboardPermission.CompareExposureReports,
                DashboardPermission.ViewAssessments,
                DashboardPermission.RunAndSaveAssessments,
                DashboardPermission.CompareAssessments,
                DashboardPermission.DeleteAssessments,
                DashboardPermission.ExportAssessments,
                DashboardPermission.ExportDashboardData,
                DashboardPermission.RebuildCache,
                DashboardPermission.ManageAssessmentUpdates,
                DashboardPermission.UseGroupAnalyzer,
                DashboardPermission.UsePermissionTracker,
                DashboardPermission.ManageScheduledAssessmentTasks,
                DashboardPermission.UseCertificateInspector
            },
            [DashboardRole.PowerUser] = new HashSet<DashboardPermission>
            {
                DashboardPermission.ManageUserSettings,
                DashboardPermission.ViewSystemSettings,
                DashboardPermission.UseDelegatedPermissionsForVisibility,
                DashboardPermission.ExportDashboardData
            },
            [DashboardRole.User] = new HashSet<DashboardPermission>
            {
                DashboardPermission.ManageUserSettings,
                DashboardPermission.UseDelegatedPermissionsForVisibility
            }
        };

    /// <summary>
    /// Permissions that manage content updates (Settings &gt; Updates). Holding any of these makes the
    /// Updates settings category visible; add future update-type permissions here.
    /// </summary>
    public static readonly IReadOnlySet<DashboardPermission> UpdatePermissions = new HashSet<DashboardPermission>
    {
        DashboardPermission.ManageAssessmentUpdates
    };

    /// <summary>
    /// Permissions added after role matrices were first persisted. A persisted matrix saved before a
    /// permission existed does not record it, so such permissions fall back to the role default.
    /// </summary>
    public static readonly IReadOnlySet<DashboardPermission> PermissionsAddedAfterMatrixV1 = new HashSet<DashboardPermission>
    {
        DashboardPermission.ManageAssessmentUpdates,
        DashboardPermission.UseGroupAnalyzer,
        DashboardPermission.UsePermissionTracker,
        DashboardPermission.ManageScheduledTasks,
        DashboardPermission.ManageScheduledAssessmentTasks,
        DashboardPermission.UseCertificateInspector,
        DashboardPermission.ViewAdLdsDashboard,
        DashboardPermission.RunAdLdsPerformanceTests
    };

    /// <summary>
    /// Permissions that grant access to an on-demand tool
    /// Tools menu visible; add future tool permissions here.
    /// </summary>
    public static readonly IReadOnlySet<DashboardPermission> ToolPermissions = new HashSet<DashboardPermission>
    {
        DashboardPermission.UseGroupAnalyzer,
        DashboardPermission.UsePermissionTracker,
        DashboardPermission.UseCertificateInspector
    };

    /// <summary>True when the user can see the Tools menu (holds at least one tool permission).</summary>
    public static bool CanViewTools(IReadOnlySet<DashboardPermission> permissions, bool isActiveRolesAdmin) =>
        isActiveRolesAdmin || permissions.Overlaps(ToolPermissions);

    /// <summary>True when the user may run the on-demand Group Analyzer tool.</summary>
    public static bool CanUseGroupAnalyzer(IReadOnlySet<DashboardPermission> permissions, bool isActiveRolesAdmin) =>
        isActiveRolesAdmin || permissions.Contains(DashboardPermission.UseGroupAnalyzer);

    /// <summary>True when the user may run the on-demand Permission Tracker tool.</summary>
    public static bool CanUsePermissionTracker(IReadOnlySet<DashboardPermission> permissions, bool isActiveRolesAdmin) =>
        isActiveRolesAdmin || permissions.Contains(DashboardPermission.UsePermissionTracker);

    /// <summary>True when the user may run the on-demand Certificate Inspector tool.</summary>
    public static bool CanUseCertificateInspector(IReadOnlySet<DashboardPermission> permissions, bool isActiveRolesAdmin) =>
        isActiveRolesAdmin || permissions.Contains(DashboardPermission.UseCertificateInspector);

    /// <summary>True when the user can see the Settings &gt; Updates category.</summary>
    public static bool CanViewUpdates(IReadOnlySet<DashboardPermission> permissions, bool isActiveRolesAdmin, DashboardRole role) =>
        isActiveRolesAdmin || role == DashboardRole.DashboardAdministrator || permissions.Overlaps(UpdatePermissions);

    /// <summary>True when the user can import, enable, disable or remove assessment update packs.</summary>
    public static bool CanManageAssessmentUpdates(IReadOnlySet<DashboardPermission> permissions, bool isActiveRolesAdmin) =>
        isActiveRolesAdmin || permissions.Contains(DashboardPermission.ManageAssessmentUpdates);

    /// <summary>
    /// True when the user may add or remove a user-defined scheduled task of the given type.
    /// Active Roles admins and holders of <see cref="DashboardPermission.ManageScheduledTasks"/>
    /// (Dashboard Administrators by default) manage every type; holders of
    /// <see cref="DashboardPermission.ManageScheduledAssessmentTasks"/> (Auditors by default)
    /// manage assessment tasks only. The system data refresh task is never user-managed.
    /// </summary>
    public static bool CanManageScheduledTask(IReadOnlySet<DashboardPermission> permissions, bool isActiveRolesAdmin, ScheduledTaskType type)
    {
        if (type == ScheduledTaskType.DataRefresh)
            return false;
        if (isActiveRolesAdmin || permissions.Contains(DashboardPermission.ManageScheduledTasks))
            return true;
        return type == ScheduledTaskType.Assessment
               && permissions.Contains(DashboardPermission.ManageScheduledAssessmentTasks);
    }

    /// <summary>True when the user can manage at least one kind of scheduled task.</summary>
    public static bool CanManageAnyScheduledTask(IReadOnlySet<DashboardPermission> permissions, bool isActiveRolesAdmin) =>
        isActiveRolesAdmin
        || permissions.Contains(DashboardPermission.ManageScheduledTasks)
        || permissions.Contains(DashboardPermission.ManageScheduledAssessmentTasks);

    /// <summary>Display/localization metadata per role.</summary>
    public static readonly IReadOnlyDictionary<DashboardRole, RoleModelDisplay> RoleDisplay =
        new Dictionary<DashboardRole, RoleModelDisplay>
        {
            [DashboardRole.DashboardAdministrator] = new("Role_DashboardAdministrator", "Dashboard Administrator"),
            [DashboardRole.Auditor] = new("Role_Auditor", "Auditor"),
            [DashboardRole.PowerUser] = new("Role_PowerUser", "Power User"),
            [DashboardRole.User] = new("Role_User", "User")
        };

    /// <summary>Display/localization metadata per permission.</summary>
    public static readonly IReadOnlyDictionary<DashboardPermission, RoleModelDisplay> PermissionDisplay =
        new Dictionary<DashboardPermission, RoleModelDisplay>
        {
            [DashboardPermission.ManageUserSettings] = new("Perm_ManageUserSettings", "Manage User settings"),
            [DashboardPermission.ViewSystemSettings] = new("Perm_ViewSystemSettings", "View System settings"),
            [DashboardPermission.ManageSystemSettings] = new("Perm_ManageSystemSettings", "Manage System settings"),
            [DashboardPermission.ViewActiveRolesDashboard] = new("Perm_ViewActiveRolesDashboard", "View Active Roles dashboard"),
            [DashboardPermission.ViewActiveDirectoryDashboard] = new("Perm_ViewActiveDirectoryDashboard", "View Active Directory dashboard"),
            [DashboardPermission.ViewEntraIdDashboard] = new("Perm_ViewEntraIdDashboard", "View Entra Id dashboard"),
            [DashboardPermission.ViewExchangeDashboard] = new("Perm_ViewExchangeDashboard", "View Exchange dashboard"),
            [DashboardPermission.ViewLicensingDashboard] = new("Perm_ViewLicensingDashboard", "View Licensing dashboard"),
            [DashboardPermission.UseDelegatedPermissionsForVisibility] = new("Perm_UseDelegatedPermissionsForVisibility", "Use delegated permissions to determine dashboard visibility"),
            [DashboardPermission.ViewSnapshots] = new("Perm_ViewSnapshots", "View snapshots"),
            [DashboardPermission.CompareSnapshots] = new("Perm_CompareSnapshots", "Compare snapshots"),
            [DashboardPermission.RunAndSaveSnapshots] = new("Perm_RunAndSaveSnapshots", "Run & Save snapshots"),
            [DashboardPermission.DeleteSnapshots] = new("Perm_DeleteSnapshots", "Delete snapshots"),
            [DashboardPermission.ViewExposureReport] = new("Perm_ViewExposureReport", "View Exposure report"),
            [DashboardPermission.CompareExposureReports] = new("Perm_CompareExposureReports", "Compare Exposure reports"),
            [DashboardPermission.ViewAssessments] = new("Perm_ViewAssessments", "View Assessments"),
            [DashboardPermission.RunAndSaveAssessments] = new("Perm_RunAndSaveAssessments", "Run & Save assessments"),
            [DashboardPermission.CompareAssessments] = new("Perm_CompareAssessments", "Compare assessments"),
            [DashboardPermission.DeleteAssessments] = new("Perm_DeleteAssessments", "Delete assessments"),
            [DashboardPermission.ExportAssessments] = new("Perm_ExportAssessments", "Export assessments"),
            [DashboardPermission.ExportDashboardData] = new("Perm_ExportDashboardData", "Export Dashboard Data"),
            [DashboardPermission.RebuildCache] = new("Perm_RebuildCache", "Rebuild cache"),
            [DashboardPermission.RunActiveRolesPerformanceTests] = new("Perm_RunActiveRolesPerformanceTests", "Run Active Roles performance tests"),
            [DashboardPermission.RunActiveDirectoryPerformanceTests] = new("Perm_RunActiveDirectoryPerformanceTests", "Run Active Directory performance tests"),
            [DashboardPermission.RunEntraIdPerformanceTests] = new("Perm_RunEntraIdPerformanceTests", "Run Entra Id performance tests"),
            [DashboardPermission.RunExchangePerformanceTests] = new("Perm_RunExchangePerformanceTests", "Run Exchange performance tests"),
            [DashboardPermission.ManageAssessmentUpdates] = new("Perm_ManageAssessmentUpdates", "Manage assessment updates"),
            [DashboardPermission.UseGroupAnalyzer] = new("Perm_UseGroupAnalyzer", "Use Group Analyzer"),
            [DashboardPermission.UsePermissionTracker] = new("Perm_UsePermissionTracker", "Use Permission Tracker"),
            [DashboardPermission.ManageScheduledTasks] = new("Perm_ManageScheduledTasks", "Manage scheduled tasks"),
            [DashboardPermission.ManageScheduledAssessmentTasks] = new("Perm_ManageScheduledAssessmentTasks", "Manage scheduled assessment tasks"),
            [DashboardPermission.UseCertificateInspector] = new("Perm_UseCertificateInspector", "Use Certificate Inspector"),
            [DashboardPermission.ViewAdLdsDashboard] = new("Perm_ViewAdLdsDashboard", "View AD LDS dashboard"),
            [DashboardPermission.RunAdLdsPerformanceTests] = new("Perm_RunAdLdsPerformanceTests", "Run AD LDS performance tests")
        };

    /// <summary>
    /// True when the supplied permission set grants access to the Settings page at all: any of
    /// <see cref="DashboardPermission.ManageUserSettings"/>, <see cref="DashboardPermission.ViewSystemSettings"/>,
    /// or <see cref="DashboardPermission.ManageSystemSettings"/>. Dashboard/Active Roles admins
    /// carry these via their fixed permission set, so this single predicate also covers them.
    /// </summary>
    public static bool CanAccessSettings(IReadOnlySet<DashboardPermission> permissions) =>
        permissions.Contains(DashboardPermission.ManageUserSettings)
        || permissions.Contains(DashboardPermission.ViewSystemSettings)
        || permissions.Contains(DashboardPermission.ManageSystemSettings)
        || permissions.Overlaps(UpdatePermissions);

    /// <summary>True when the user may view and change the User settings category.</summary>
    public static bool CanManageUserSettings(IReadOnlySet<DashboardPermission> permissions) =>
        permissions.Contains(DashboardPermission.ManageUserSettings);

    /// <summary>True when the user may view the System settings category (view or manage).</summary>
    public static bool CanViewSystemSettings(IReadOnlySet<DashboardPermission> permissions) =>
        permissions.Contains(DashboardPermission.ViewSystemSettings)
        || permissions.Contains(DashboardPermission.ManageSystemSettings);

    /// <summary>True when the user may modify the System settings category.</summary>
    public static bool CanManageSystemSettings(IReadOnlySet<DashboardPermission> permissions) =>
        permissions.Contains(DashboardPermission.ManageSystemSettings);

    /// <summary>
    /// Returns the default permission set for a role (a defensive copy). Falls back to an empty
    /// set for any unmapped role (should not occur for the fixed enum set).
    /// </summary>
    public static IReadOnlySet<DashboardPermission> GetDefaultPermissions(DashboardRole role) =>
        DefaultMatrix.TryGetValue(role, out var perms)
            ? new HashSet<DashboardPermission>(perms)
            : new HashSet<DashboardPermission>();

    /// <summary>
    /// True when the supplied permission set (or Active Roles admin) may export dashboard data at
    /// all. Governs the Export toolbar button and the server-side export handler.
    /// </summary>
    public static bool CanExportDashboardData(IReadOnlySet<DashboardPermission> permissions, bool isActiveRolesAdmin) =>
        isActiveRolesAdmin || permissions.Contains(DashboardPermission.ExportDashboardData);

    /// <summary>
    /// Maps a diagnostics dashboard scope to the performance permission that governs it.
    /// </summary>
    public static DashboardPermission PerformancePermissionFor(DiagnosticsDashboard dashboard) => dashboard switch
    {
        DiagnosticsDashboard.ActiveRoles => DashboardPermission.RunActiveRolesPerformanceTests,
        DiagnosticsDashboard.ActiveDirectory => DashboardPermission.RunActiveDirectoryPerformanceTests,
        DiagnosticsDashboard.EntraId => DashboardPermission.RunEntraIdPerformanceTests,
        DiagnosticsDashboard.Exchange => DashboardPermission.RunExchangePerformanceTests,
        DiagnosticsDashboard.AdLds => DashboardPermission.RunAdLdsPerformanceTests,
        _ => DashboardPermission.RunActiveRolesPerformanceTests
    };

    /// <summary>
    /// True when the supplied permission set (or Active Roles admin) may run the on-demand
    /// performance / connectivity diagnostics for the given dashboard scope. Each dashboard's
    /// performance permission is granted to Dashboard Administrators by default. Governs the
    /// Performance Tests panel and the server-side diagnostics endpoints.
    /// </summary>
    public static bool CanRunPerformanceTests(IReadOnlySet<DashboardPermission> permissions, bool isActiveRolesAdmin, DiagnosticsDashboard dashboard) =>
        isActiveRolesAdmin || permissions.Contains(PerformancePermissionFor(dashboard));

    /// <summary>
    /// Computes the set of dashboard keys (as used by <c>DashboardInfo.Key</c> plus the aggregate
    /// "Main" hub) that the current user may export, reusing the same visibility rules that govern
    /// the dashboards themselves. Active Directory / Entra ID / Exchange / Licensing visibility is
    /// read from the (already permission-scoped) <paramref name="summary"/> flags, which fold in the
    /// role View permission, Active Roles admin, and delegated/deployment signals. The "Main"
    /// aggregate is always included when the user can export at all (it is filtered per child at
    /// build time). Returns an empty set when the user cannot export.
    /// </summary>
    public static IReadOnlySet<string> GetExportableDashboardKeys(
        IReadOnlySet<DashboardPermission> permissions,
        bool isActiveRolesAdmin,
        bool adVisible,
        bool entraVisible,
        bool exchangeVisible,
        bool licensingVisible)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!CanExportDashboardData(permissions, isActiveRolesAdmin))
            return keys;

        // The aggregate main hub is exportable whenever the user can export at all; its child
        // dashboards are filtered individually below.
        keys.Add("Main");

        if (isActiveRolesAdmin || permissions.Contains(DashboardPermission.ViewActiveRolesDashboard))
            keys.Add("ActiveRoles");
        if (isActiveRolesAdmin || permissions.Contains(DashboardPermission.ViewActiveDirectoryDashboard) || adVisible)
            keys.Add("ActiveDirectory");
        if (isActiveRolesAdmin || permissions.Contains(DashboardPermission.ViewEntraIdDashboard) || entraVisible)
            keys.Add("EntraId");
        if (exchangeVisible)
            keys.Add("Exchange");
        if (isActiveRolesAdmin || permissions.Contains(DashboardPermission.ViewLicensingDashboard) || licensingVisible)
            keys.Add("Licensing");

        return keys;
    }
}
