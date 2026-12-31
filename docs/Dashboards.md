# Active Roles Dashboard — Dashboards, Categories & KPIs

[← Back to README](../README.md)

The dashboard has a **main dashboard** plus five product dashboards: Active Roles,
Active Directory, Entra ID, Exchange and Licensing. The main dashboard summarizes
key data; product dashboards present KPI cards, charts and available drilldowns.
The examples below are not an exhaustive KPI inventory: the current built-in
catalogue is in [`Definitions`](../Definitions), and administrators can add custom
definitions as described in [Definitions](Definitions.md).

Categories and KPIs can be enabled or disabled per user (see
[ConfigSettings.md](ConfigSettings.md#visibility)). Drilldown availability depends on
the KPI definition.

On the main dashboard, the **Users** and **Groups** totals and their source charts
combine Active Directory, Entra ID and AD LDS. AD LDS contributes application users
(bind proxies excluded) and groups from the AD LDS inventory in the shared snapshot,
so the main dashboard runs no extra AD LDS queries. AD LDS is included only for
viewers who can see the AD LDS dashboard; delegated viewers count only the AD LDS
objects visible to them. If AD LDS data is unavailable, or no partitions exist, it is
left out of the totals without an error, as with Entra ID. The segment filter has an
AD LDS partition selector alongside the domain and tenant selectors. AD LDS counts
also change the percentage denominators of thresholds based on these totals.

## Contents

- [Active Roles](#active-roles)
- [Active Directory](#active-directory)
- [Entra ID](#entra-id)
- [Exchange](#exchange)
- [Licensing](#licensing)

## Active Roles

Metrics on Active Roles configuration, delegation, managed directories,
infrastructure, automation, and governance and risk. Examples include access
templates and links, managed units, dynamic groups, workflows, and policy objects.
Viewing this dashboard requires the corresponding dashboard permission; see
[Roles and Permissions](RolesAndPermissions.md).

## Active Directory

Metrics on key Active Directory objects managed by Active Roles.

- **Computers** — Computer objects in Active Directory excluding Domain Controllers
	- Clients
	- Clients (other)
	- Servers
	- Servers (other)
	- Windows 10 22H2
	- Windows 11 22H2
	- Windows 11 23H2
	- Windows 11 Enterprise
	- Windows 11 Pro
	- Windows 7
	- Windows 8.1
	- Windows Server 2008 R2
	- Windows Server 2012 R2
	- Windows Server 2016
	- Windows Server 2019
	- Windows Server 2022
	- Windows Server 2025
- **Governance and Risk** — A view of KPIs that are interesting from a governance and risk perspective
	- Empty Groups
	- Expired Users
	- Never Logged In
	- No Group Owner
	- No Manager (Service Account)
	- No Manager (User)
	- Reversible Encryption
	- User Account Locked Out
- **Groups** — Group objects in Active Directory excluding dynamic groups
	- Distribution Groups
	- Domain Local Groups
	- Empty Groups
	- Global Groups
	- Mail-Enabled Security Groups
	- No Group Owner
	- Security Groups
	- Universal Groups
- **Infrastructure** — Key Active Directory infrastructure objects
	- Domain Controllers
	- OUs
	- Site Links
	- Sites
	- Subnets
- **Privileged Groups** — Membership (direct & indirect) of administrative groups
	- Account Operators
	- Administrators
	- Backup Operators
	- Domain Admins
	- Enterprise Admins
	- Schema Admins
	- Server Operators
- **Privileged Users** — User objects that have the adminCount attribute set to 1
	- Admin Count
- **User Accounts**
	- Cannot Change Password
	- Disabled
	- Do Not Require Kerberos Pre-Authentication
	- Enabled Users
	- Expired Users
	- Expiring Users
	- Must Change Password
	- Never Logged In
	- No Manager (Service Account)
	- No Manager (User)
	- Password Never Expires
	- Password Not Required
	- Reversible Encryption
	- Sensitive - Cannot be Delegated
	- Smart Card Required
	- Trusted For Delegation
	- Use DES Encryption
	- User Account Locked Out

## Entra ID

Metrics on key Entra ID objects managed by Active Roles.

- **Entra Groups** — Microsoft Entra (Azure AD) groups managed by Active Roles
- **Entra Identity Governance** — governance KPIs derived from Entra group membership
  (empty groups, groups with no owner, single-owner groups, guest-containing groups,
  and large groups). Membership/owner data is loaded in the background in batches;
  KPIs that depend on it are marked as pending until loading completes.

## Exchange

On-premises Exchange metrics, including infrastructure, mailboxes, distribution
groups, permissions, and governance and risk. Availability depends on Exchange
being detected and the user's dashboard access.

## Licensing

License usage data.

- **Managed Objects** — licensing-related KPIs

### Test-source preview

In System Settings, test domains, Entra tenants, and AD LDS partitions can be
selected from the latest cached managed-object statistics. Sources not selected
as test sources are classified as production. Save changes to apply selections.
Users with full visibility of the Licensing dashboard see aggregate raw counts
combined for production and test sources in the **Licensing Statistics with
classification** card at the bottom of the page. Per-source figures are available
through the **Source statistics** KPI details and standard report export. Entra
cloud-only, hybrid, and guest counts are shown independently. This preview is not
filtered by the dashboard domain and tenant selectors.

The classification card remains a raw-statistics preview, not a licence count.
Saved test-source selections also apply to the current correlated licensing count
and its current composition and entitlement charts described below; they do not
change operational KPIs, historical statistics, snapshots, or operational exports.
Use dashboard domain and tenant selectors to filter operational counts. Raw hybrid statistics may overlap with
AD users. A missing saved source, invalid or incomplete statistics, or
multiple runs sharing the latest timestamp prevents the preview from displaying
counts; check the reported issue and refresh statistics or remove an obsolete
selection as appropriate.

### Hybrid identity collection

The shared cache collects AD `objectGUID` and `ms-DS-ConsistencyGuid`, plus the
Active Roles Entra user attributes `edsvaAzureObjectId` and
`edsvaAzureOnPremImmutabaleId` (the spelling is intentional). Cloud Sync uses
`ms-DS-ConsistencyGuid` when present, otherwise `objectGUID`; the corresponding
Entra immutable ID is Base64-encoded. These identifiers do not require backsync
or matching UPNs. Rebuild the cache after updating to collect the additional
attributes.

### Current correlated licensing count

Full-visibility Licensing viewers see the current correlated count and four standard
KPI categories: **Observed identity classifications**, **Observed-inventory estimate**,
**Correlation diagnostics**, and **Source statistics**. The count includes managed enabled
AD and Entra users in production sources, plus production AD LDS partition statistics.
Guests are not included. This eligibility convention must be checked against the
customer's licence agreement; it does not replace operational KPIs or historical snapshots.
Per-source raw statistics are available through the **Source statistics** KPI details.

The composition chart displays mutually exclusive observed classifications: AD only,
Hybrid (both eligible sides anchor-matched and counted once), Cloud only, Hybrid
(other), and Ambiguous. An anchor match can persist even when the sync flag is false or
unavailable; it does not by itself prove current synchronization. An AD identity with
an anchor-matched Entra user of unknown eligibility remains AD only. Production AD LDS
statistics are shown separately. Cloud only includes users with both sync attributes
absent, based on the observed Active Roles response; hybrid other includes synced users
with no collected AD anchor match or users with a matched but ineligible AD counterpart.
These classifications are provisional: missing records, unsupported
sync conventions or a restricted query can change them. Ambiguous contains users
that cannot be assigned to the other categories, not every user whose classification
is provisional. The chart sums to the conservative observed-inventory estimate.
Configured entitlement comparisons use only the exact count and are unavailable when
it cannot be calculated. When only identity ambiguity prevents an exact count, the card displays a confirmed minimum and a
conservative observed-inventory estimate: each potentially eligible Entra user whose
identity or eligibility is unresolved is treated as an additional licence in the
estimate. Its uncertainty count can exceed the Ambiguous category because provisional
cloud-only and hybrid-other users can still have uncertain overlap. The minimum uses
confirmed eligible AD users, eligible Entra users with a
verified match to an ineligible AD user, explicitly unsynced Entra users without an
immutable ID, and production partition statistics. It assumes the stated Cloud Sync
and eligibility conventions. The estimate is not a guaranteed upper bound because
collection scope, missing records, unsupported sync conventions and licensing terms
can change the result. Structural collection and mapping errors withhold both values.
Verified eligible overlaps appear in Hybrid; additional Entra users are not necessarily
cloud-only. Check the category comparison against the licence agreement.

The **Observed excluded identities** chart shows provisional AD and Entra member-user
identities excluded by test-source selection, management exclusion, or disabled status.
Verified AD/Entra pairs count once, and a potentially eligible counterpart keeps the
identity out of this chart. Test-source status takes precedence over management
exclusion, which takes precedence over disabled status; an excluded verified pair uses
its AD reason. Missing or unmatched anchors can leave duplicate excluded identities or
unrecognized overlaps with the licensing count. Unknown eligibility, incomplete
collection and unsupported sync conventions can also change the result. The chart does
not include guests or AD LDS partition statistics. It is not a guaranteed count of all
excluded identities. The chart and KPI detail tables are available through the
standard dashboard report export. The managed-object trend remains raw historical
statistics, not a correlated count, and does not apply test-source selections.

Verified AD/Entra pairs count once when both sides are eligible production users.
If one side is test, disabled, or excluded from management, an eligible production
counterpart still counts. If both sides are ineligible, neither counts. Matching
uses the Cloud Sync convention above, not UPN, SAM account name, or Active Roles'
`edsaAzureIsHybridObject` flag. Other source-anchor conventions are not supported.

The calculation uses the unfiltered, permission-scoped cached user inventory.
AD users are matched to statistics by domain DN. Entra users are matched through
their discovered tenant name to a unique statistics entry whose display name and
configuration DN name agree; statistics tenant configuration DNs are not parents
of the user container DNs. The resulting source GUID determines test exclusion.
Ambiguous or missing tenant mappings, missing or malformed identifiers, duplicate
anchors, incomplete collection, and management-scope query failures withhold the
total and report issues instead of producing zero or an apparently exact count.
Missing, invalid or unmatched Entra anchors and unknown sync or enabled states
block the total for potentially eligible users, except that a unique AD anchor
match resolves an absent sync state. They remain diagnostic-only when the Entra
user is disabled, excluded from management, or from a test source. An eligible AD
counterpart is still counted independently. The **Correlation diagnostics** category
shows aggregate diagnostic KPIs. Details for user-based diagnostics list the matching
users with source and distinguished name; source-mapping diagnostics list the relevant
statistics sources. These diagnostics include production and test sources, may overlap,
and are not licence totals. The
**Additional users with uncertain eligibility or overlap** KPI opens a review table with user name, UPN, tenant,
distinguished name and specific review reasons. It contains the users counted as additional uncertainty, not every
identity whose provisional classification may be uncertain. An unmatched anchor does not
establish which AD domain owns the account. Nonzero statistics without mapped users can
reflect mapping, collection, non-user objects, or differences in collection time. EXO group
collection errors alone do not block user correlation. Current users and partition statistics
may have different collection times; no historical deduplicated count is inferred.

Viewers with dashboard export permission can use the standard report export for the
Licensing dashboard, category or KPI. Reports include the selected KPI details when
requested. Global licensing values and user-level review details require full visibility;
delegated-visibility users receive unavailable results rather than global counts. The
existing operational exports are unchanged.
