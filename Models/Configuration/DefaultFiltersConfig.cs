namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Default LDAP filters for governance KPIs. Grouped under the "DefaultFilters"
/// configuration section. Custom overrides live on <see cref="ActiveRolesConfig"/>.
/// </summary>
public class DefaultFiltersConfig
{
    public string NoGroupOwner { get; set; } = "(&(objectClass=group)(!(managedBy=*))(!(edsvaSecondaryOwners=*))(!(edsvaCGIsControlledGroup=TRUE)))";
    public string NoManagerUser { get; set; } = "(&(objectClass=user)(objectCategory=person)(!(manager=*)))";
    public string NoManagerServiceAccount { get; set; } = "(&(objectClass=user)(objectCategory=person)(servicePrincipalName=*)(!(manager=*)))";
    public string ServiceAccounts { get; set; } = "(&(objectClass=user)(objectCategory=person)(servicePrincipalName=*))";
    public string GmsaServiceAccounts { get; set; } = "(objectClass=msDS-GroupManagedServiceAccount)";
    public string SmsaServiceAccounts { get; set; } = "(objectClass=msDS-ManagedServiceAccount)";
    public string UserAccountExpired { get; set; } = "(&(objectClass=user)(objectCategory=person)(edsvaAccountIsExpired=TRUE))";
    public string UserAccountLockedOut { get; set; } = "(&(objectClass=user)(objectCategory=person)(lockoutTime>=1))";
    public string EmptyGroups { get; set; } = "(&(objectClass=group)(!(member=*)))";
    public string ADUserAccounts { get; set; } = "(&(objectClass=user)(objectCategory=person))";
    public string ADGroups { get; set; } = "(objectClass=group)";

    /// <summary>
    /// Detects deployed Exchange mailbox/CAS servers: any <c>msExchExchangeServer</c> object that
    /// is NOT a pure transport (edge/hub) server (<c>msExchExchangeTransportServer</c>). Presence of
    /// at least one match makes the Exchange dashboard eligible to be shown.
    /// </summary>
    public string ExchangeServers { get; set; } = "(&(objectClass=msExchExchangeServer)(!(objectClass=msExchExchangeTransportServer)))";

    /// <summary>
    /// Base DN for the <see cref="ExchangeServers"/> detection search. Exchange server objects are
    /// stored in the Active Directory configuration partition
    /// (CN=Microsoft Exchange,CN=Services,CN=Configuration,DC=...), which Active Roles exposes under
    /// <c>CN=Active Directory</c>. Blank falls back to <c>DefaultActiveDirectoryDN</c>.
    /// </summary>
    public string ExchangeServersBaseDn { get; set; } = string.Empty;

    /// <summary>Resolves the "Organization Management" Exchange security group whose members may view the Exchange dashboard.</summary>
    public string ExchangeOrganizationManagement { get; set; } = "(&(objectClass=group)(name=Organization Management))";

    /// <summary>Resolves the "View-Only Organization Management" Exchange security group whose members may view the Exchange dashboard.</summary>
    public string ExchangeViewOnlyOrganizationManagement { get; set; } = "(&(objectClass=group)(name=View-Only Organization Management))";

    // ----- Exchange dashboard KPI filters (phase 1: counts) -----

    /// <summary>Mailbox databases (private message databases) in the organization.</summary>
    public string ExchangeMailboxDatabases { get; set; } = "(objectClass=msExchPrivateMDB)";

    /// <summary>Exchange servers holding the Mailbox role (msExchCurrentServerRoles bit 2).</summary>
    public string ExchangeMailboxServers { get; set; } = "(&(objectClass=msExchExchangeServer)(msExchCurrentServerRoles:1.2.840.113556.1.4.803:=2))";

    /// <summary>Database Availability Groups.</summary>
    public string ExchangeDAGs { get; set; } = "(objectClass=msExchMDBAvailabilityGroup)";

    /// <summary>Accepted (authoritative/relay) SMTP domains configured in the organization.</summary>
    public string ExchangeAcceptedDomains { get; set; } = "(objectClass=msExchAcceptedDomain)";

    /// <summary>User mailboxes (msExchRecipientTypeDetails = 1, UserMailbox).</summary>
    public string ExchangeUserMailboxes { get; set; } = "(&(objectClass=user)(homeMDB=*)(msExchRecipientTypeDetails=1))";

    /// <summary>Shared mailboxes (msExchRecipientTypeDetails = 4, SharedMailbox).</summary>
    public string ExchangeSharedMailboxes { get; set; } = "(&(objectClass=user)(msExchRecipientTypeDetails=4))";

    /// <summary>Room resource mailboxes (msExchRecipientTypeDetails = 16, RoomMailbox).</summary>
    public string ExchangeRoomMailboxes { get; set; } = "(&(objectClass=user)(msExchRecipientTypeDetails=16))";

    /// <summary>Equipment resource mailboxes (msExchRecipientTypeDetails = 32, EquipmentMailbox).</summary>
    public string ExchangeEquipmentMailboxes { get; set; } = "(&(objectClass=user)(msExchRecipientTypeDetails=32))";

    /// <summary>Mail users / mail-enabled users (msExchRecipientTypeDetails = 128, MailUser).</summary>
    public string ExchangeMailUsers { get; set; } = "(&(objectClass=user)(msExchRecipientTypeDetails=128))";

    /// <summary>Mail contacts (msExchRecipientTypeDetails = 64, MailContact).</summary>
    public string ExchangeMailContacts { get; set; } = "(&(objectClass=contact)(msExchRecipientTypeDetails=64))";

    /// <summary>Distribution groups (msExchRecipientDisplayType = 1, DistributionGroup). Uses the reliably-populated display-type attribute; msExchRecipientTypeDetails is frequently unset on on-prem groups.</summary>
    public string ExchangeDistributionGroups { get; set; } = "(&(objectClass=group)(mailNickname=*)(msExchRecipientDisplayType=1))";

    /// <summary>Mail-enabled security groups (msExchRecipientDisplayType = 1073741833, MailUniversalSecurityGroup).</summary>
    public string ExchangeMailEnabledSecurityGroups { get; set; } = "(&(objectClass=group)(mailNickname=*)(msExchRecipientDisplayType=1073741833))";

    /// <summary>Dynamic distribution groups.</summary>
    public string ExchangeDynamicDistributionGroups { get; set; } = "(objectClass=msExchDynamicDistributionList)";

    // ----- Exchange dashboard KPI filters (phase 2: governance and risk) -----

    /// <summary>Mail-enabled groups with no owner (managedBy) set.</summary>
    public string ExchangeGroupsNoOwner { get; set; } = "(&(objectClass=group)(mailNickname=*)(!(managedBy=*)))";

    /// <summary>Distribution groups with no members.</summary>
    public string ExchangeEmptyDistributionGroups { get; set; } = "(&(objectClass=group)(mailNickname=*)(msExchRecipientDisplayType=1)(!(member=*)))";

    /// <summary>Mailboxes with no manager assigned.</summary>
    public string ExchangeMailboxNoManager { get; set; } = "(&(objectClass=user)(homeMDB=*)(!(manager=*)))";

    /// <summary>Orphaned mailboxes: a mailbox on a disabled account (userAccountControl bit 2).</summary>
    public string ExchangeOrphanedMailboxes { get; set; } = "(&(objectClass=user)(homeMDB=*)(userAccountControl:1.2.840.113556.1.4.803:=2))";

    /// <summary>
    /// Mailboxes without litigation hold enabled, evaluated via the Active Roles virtual
    /// attribute <c>edsva-MsExch-LitigationHoldEnabled</c>. Treats an absent value as "not on hold".
    /// </summary>
    public string ExchangeLitigationHoldDisabled { get; set; } = "(&(objectClass=user)(homeMDB=*)(|(!(edsva-MsExch-LitigationHoldEnabled=*))(edsva-MsExch-LitigationHoldEnabled=FALSE)))";

    // ----- Exchange dashboard KPI filters (permissions) -----

    /// <summary>Mailboxes that grant Full Access to one or more delegates (msExchDelegateListLink populated).</summary>
    public string ExchangeFullAccessDelegates { get; set; } = "(&(objectClass=user)(homeMDB=*)(msExchDelegateListLink=*))";

    /// <summary>Mailboxes that grant Send on Behalf to one or more delegates (publicDelegates populated).</summary>
    public string ExchangeSendOnBehalf { get; set; } = "(&(objectClass=user)(homeMDB=*)(publicDelegates=*))";
}
