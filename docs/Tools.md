# Tools

[Back to README](../README.md)

The **Tools** navigation opens the first tool available to the signed-in user. Each tool has its own permission; Active Roles administrators can use all of them. The default Dashboard Administrator and Auditor roles have all three permissions. See [Roles and Permissions](RolesAndPermissions.md).

## Group Analyzer

**Tools > Group Analyzer** explores group nesting for one Active Directory or Entra ID group. Choose the source, enter a group name or distinguished name, optionally enter a user, and select **Analyze**. If multiple matches are found, select the intended group or user and analyze again.

The report shows nesting depth, circular relationships, parent and nested-group paths, and multiple paths. With a user selected, it also shows membership paths to the group. Results are limited to groups visible to the caller; searches return at most 50 candidates and path displays are capped at 200 paths. Entra results depend on loaded group membership; heed the page warning when membership data is unavailable or incomplete.

Requires **Use Group Analyzer**. This tool is separate from the Group Tree drilldown.

## Permission Tracker

**Tools > Permission Tracker** scans native Active Directory permissions and Active Roles Access Template delegations, with tree and table views, filters, and exports. Requires **Use Permission Tracker**. For scan scope, limits and retention, see [Permission Tracker](PermissionTracker.md).

## Certificate Inspector

**Tools > Certificate Inspector** checks the certificate presented by a host and port. Select **TLS** for direct TLS (for example HTTPS or LDAPS), or **SQL Server** for the SQL Server TDS pre-login handshake. The result includes validity dates, expiry status, hostname match, chain errors and certificate details; it does not contain private keys. The inspector accepts the handshake even when certificate validation fails so it can report the problem: an expiry status of **OK** alone does not establish trust or hostname validity.

The default expiry-warning window is 30 days. Users with **Use Certificate Inspector** can run an ad hoc inspection and view monitored endpoints. Adding, editing, removing, enabling, disabling or checking monitored endpoints requires that permission plus **Manage System settings** (or Active Roles administrator access).

For recurring checks, add monitored endpoints and create a **Certificate Check** task under [Scheduled Tasks](ScheduledTasks.md). Endpoints can be grouped by environment, and tasks can restrict checks to one environment. Latest results are stored under `App_Data/Certificates`; alerts for worsening status can be configured under Settings > System, together with SMTP. Alerts require recipients and a configured SMTP host and sender. Certificate inspection runs from the dashboard server, so that server must be able to reach the endpoint.
