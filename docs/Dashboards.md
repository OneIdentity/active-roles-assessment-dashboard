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
selected from the latest cached managed-object statistics. The saved-selection
preview shows raw counts by source and combined for production and test sources,
with Entra cloud-only, hybrid, and guest counts shown independently. Sources not
selected as test sources are classified as production. Save changes to update the
preview. Users with full visibility of the Licensing dashboard also see the
**Licensing Statistics with classification** card at the bottom of the page; this
preview is not filtered by the dashboard domain and tenant selectors.

**These selections are preview only:** they do not yet change licensing
calculations, existing charts, KPIs, thresholds, snapshots, or exports. Test-source
exclusions are intended for licence counting, not operational dashboard counts;
use the dashboard domain and tenant selectors to filter those counts. The preview
is not a licence count: hybrid identities may overlap with AD users and have not
been correlated. A missing saved source, invalid or incomplete statistics, or
multiple runs sharing the latest timestamp prevents the preview from displaying
counts; check the reported issue and refresh statistics or remove an obsolete
selection as appropriate.
