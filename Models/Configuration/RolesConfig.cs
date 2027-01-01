using ActiveRoles.Dashboard.Services;

namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Persistence container for the editable role/permission matrix. The matrix is serialized to
/// JSON and stored ENCRYPTED via ASP.NET Core Data Protection in <see cref="ProtectedMatrix"/>
/// (see <c>RoleService</c> for encode/decode). The fixed roles and permissions themselves are
/// defined in code (<c>RolePermissionRegistry</c>); only the per-role permission assignments are
/// editable, and the Dashboard Administrator row is always full permissions. When
/// <see cref="ProtectedMatrix"/> is empty the default matrix from the registry is used.
/// </summary>
public class RolesConfig
{
    /// <summary>
    /// The role -> permission matrix serialized to JSON and protected via Data Protection.
    /// Empty means "not configured" - the code default matrix is used.
    /// </summary>
    public string ProtectedMatrix { get; set; } = string.Empty;
}
