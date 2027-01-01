namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Implemented by dashboard item types that represent an underlying directory object and can be
/// permission-scoped per user. Carries the object's effective Access Template Link GUIDs and its
/// structural class so the shared, service-account-collected superset can be filtered per viewer
/// without re-querying Active Roles. Populated during collection (see the enrichment step); items
/// that are pure aggregates (no underlying object) do not implement this.
/// </summary>
public interface IPermissionScoped
{
    /// <summary>
    /// The Access Template Link GUIDs effective on this object (join key into
    /// <see cref="Services.ArPermissionModel.LinksByGuid"/>). Kept out of serialized output.
    /// </summary>
    IReadOnlyCollection<string> EffectiveLinkGuids { get; }

    /// <summary>The object's structural class (e.g. <c>user</c>, <c>group</c>), lowercased.</summary>
    string ObjectClass { get; }
}
