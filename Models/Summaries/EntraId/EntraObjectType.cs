namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// The nine Azure/Entra object types
/// Each maps to a distinct Active Roles object class.
/// </summary>
public enum EntraObjectType
{
    Contact,
    GuestUser,
    User,
    DistributionGroup,
    DynamicDistributionGroup,
    Microsoft365Group,
    ResourceMailbox,
    SecurityGroup,
    SharedMailbox
}

/// <summary>Display names and Active Roles object classes for the Entra object types.</summary>
public static class EntraObjectTypeInfo
{
    public static IReadOnlyList<EntraObjectType> All { get; } = new[]
    {
        EntraObjectType.Contact,
        EntraObjectType.GuestUser,
        EntraObjectType.User,
        EntraObjectType.DistributionGroup,
        EntraObjectType.DynamicDistributionGroup,
        EntraObjectType.Microsoft365Group,
        EntraObjectType.ResourceMailbox,
        EntraObjectType.SecurityGroup,
        EntraObjectType.SharedMailbox
    };

    public static string DisplayName(EntraObjectType type) => type switch
    {
        EntraObjectType.Contact => "Contacts",
        EntraObjectType.GuestUser => "Guest Users",
        EntraObjectType.User => "Users",
        EntraObjectType.DistributionGroup => "Distribution Groups",
        EntraObjectType.DynamicDistributionGroup => "Dynamic Distribution Groups",
        EntraObjectType.Microsoft365Group => "Microsoft 365 Groups",
        EntraObjectType.ResourceMailbox => "Resource Mailboxes",
        EntraObjectType.SecurityGroup => "Security Groups",
        EntraObjectType.SharedMailbox => "Shared Mailboxes",
        _ => type.ToString()
    };

    /// <summary>
    /// The Active Roles object class returned by the REST API for this type.
    /// Note: distribution groups return the non-standard plural 'edsExoDistributionGroups'.
    /// Equipment mailboxes are not reliably represented, so resource mailboxes use the room class only.
    /// </summary>
    public static string ObjectClass(EntraObjectType type) => type switch
    {
        EntraObjectType.Contact => "edsAzureContact",
        EntraObjectType.GuestUser => "edsAzureGuestUser",
        EntraObjectType.User => "edsAzureUser",
        EntraObjectType.DistributionGroup => "edsExoDistributionGroups",
        EntraObjectType.DynamicDistributionGroup => "edsExoDynamicDistributionGroup",
        EntraObjectType.Microsoft365Group => "edsAzureO365Group",
        EntraObjectType.ResourceMailbox => "edsExoRoomMailbox",
        EntraObjectType.SecurityGroup => "edsAzureSecurityGroup",
        EntraObjectType.SharedMailbox => "edsExoSharedMailbox",
        _ => string.Empty
    };
}
