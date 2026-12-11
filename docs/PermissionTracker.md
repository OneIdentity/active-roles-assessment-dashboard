# Permission Tracker

The Permission Tracker (**Tools > Permission Tracker**) shows who has which rights in your
environment. It reports two sources:

- **Active Directory** – the native ACLs (`nTSecurityDescriptor`) on directory objects.
- **Active Roles** – the delegation defined by Access Template Links.

Entra ID support is planned for a later release.

## Access

Requires the **Use Permission Tracker** permission (granted by default to Dashboard
Administrators and Auditors). Active Roles administrators always have access. See
[RolesAndPermissions.md](RolesAndPermissions.md).

Active Directory data is read with **your own** Active Roles session, so you only see
the ACLs you are allowed to read. Access Template Links are read with the service
account because end-user tokens cannot read the Active Roles configuration.

## Running a scan

| Option | Description |
| --- | --- |
| Base DN | Starting point for the Active Directory scan. Leave empty to use the configured default Active Directory DN. It does not restrict Active Roles link collection. |
| Active Directory / Active Roles | Select Active Directory to scan native ACLs and collect Active Roles delegations, or Active Roles to collect delegations only. |
| All objects | Off (default): containers and key security objects only. On: every object, which is much slower. |

Scans run in the background; you can leave the page and come back. Each user can run one
scan at a time, and results are kept in memory for `ResultRetentionMinutes`. They are
not saved to disk and are lost when the application restarts.

- **Confirmation** – if the Active Directory scan would read more objects than `ConfirmationThreshold`, it
  pauses and asks you to confirm before reading permissions.
- **Limit** – the Active Directory scan reads permissions for at most `MaxObjects` objects.
  Results above the limit are marked **Truncated**. Active Roles link collection is separate.
- **Cancel** – stops the scan and keeps whatever was collected so far (partial results).
- Objects whose permissions could not be read are listed with the error instead of
  failing the scan.

## Viewing results

Each source has a **tree** view (objects by directory hierarchy) and a **table** view.
The Active Directory view separates the domain and configuration partitions. Table views
limit each displayed set to 2,000 rows; this display limit is separate from the scan limit.

| Filter | Effect |
| --- | --- |
| High-risk only | Shows only sensitive rights such as Full Control, Write DACL, Write Owner and Reset Password. Off by default. |
| Hide default | Hides Active Directory entries from the class's default security descriptor. On by default. |
| Hide inherited | Hides inherited Active Directory entries. On by default. |
| Hide Exchange | Hides Active Directory entries for Exchange setup groups. On by default. |
| Hide built-in | Hides Active Directory entries for well-known built-in trustees. Off by default. |
| Show Active Roles delegations | Shows Active Roles delegations alongside Active Directory entries. On by default. |

## Export

Finished scans can be exported to **Excel**, **PDF** or **Word** using the toolbar.
Exports include both collected sources, even when the Active Roles overlay is hidden,
and apply the risk and Active Directory filters above. They include a summary per source,
objects that could not be read, and a note if the scan was truncated. The table display
limit does not limit export rows. CSV export is not available.

## Configuration

Optional `PermissionTracker` section in `appsettings.json`:

| Setting | Default | Description |
| --- | --- | --- |
| `MaxConcurrentScans` | `2` | Scans that may run at the same time across all users. Further scans wait. |
| `ParallelReadsPerScan` | `4` | Concurrent security-descriptor reads per scan. |
| `ConfirmationThreshold` | `5000` | Object count above which the user must confirm the scan. |
| `MaxObjects` | `50000` | Hard limit on objects per scan. |
| `ResultRetentionMinutes` | `60` | How long finished scan results are kept in memory. |

```json
"PermissionTracker": {
  "MaxConcurrentScans": 2,
  "ConfirmationThreshold": 5000
}
```
