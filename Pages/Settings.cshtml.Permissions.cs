using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using Microsoft.AspNetCore.Mvc;

namespace ActiveRoles.Dashboard.Pages;

public partial class SettingsModel
{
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
}
