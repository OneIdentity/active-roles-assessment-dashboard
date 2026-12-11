# Scheduled Tasks

[Back to README](../README.md)

Scheduled Tasks runs recurring dashboard work while the application is running. Open **Scheduled Tasks** to create, edit, enable, disable, run or delete permitted tasks and inspect run history. The scheduler evaluates schedules in the server's local time zone; restarting or stopping the app interrupts background execution.

## Task types

| Type | Purpose |
| --- | --- |
| Data Refresh | Built-in daily refresh of the shared dashboard cache. It cannot be deleted or disabled; a full task manager can change its time or run it now. |
| Snapshot | Capture a snapshot from the shared superset. |
| Assessment | Run and save a selected assessment type. |
| Cleanup | Apply retention to snapshots and/or assessments. |
| Certificate Check | Inspect enabled monitored certificate endpoints; optionally restrict by environment. |

User-defined tasks can recur hourly, daily, weekly, monthly, quarterly or annually. Additional options include running after a successful cache rebuild and running once on startup when an occurrence was missed. The missed-run check requires a previous run in the task's history. Snapshot and Assessment tasks require a loaded shared superset. `ExecutingServer` can restrict a task to a named server; leave it empty for the current single-instance setup. The built-in refresh runs on every instance because each holds its own cache.

Cleanup requires an age limit and/or a count of the newest items to keep; the keep count for assessments is applied per assessment type. By default it deletes only scheduled results. Enabling **Include manual** also permits deletion of manually created results; review the target and retention settings carefully before running it.

Certificate Check defaults to reporting a failed run if any endpoint is expired, not yet valid or unreachable. An expiring certificate is reported separately. See [Tools](Tools.md#certificate-inspector) for endpoint management and alerts.

## Permissions and storage

**Manage scheduled tasks** allows management of user-defined tasks of all types and the built-in refresh time. **Manage scheduled assessment tasks** permits management of Assessment tasks only; it is granted to Auditors by default. Active Roles administrators have full access. See [Roles and Permissions](RolesAndPermissions.md).

Definitions are saved under `ActiveRoles:ScheduledTasks` in the settings file in use. The built-in refresh time is stored under `ActiveRoles:ScheduledTasks:DataRefresh:TimeOfDay`; when unset, the legacy `ActiveRoles:DataRefresh:DailyRefreshTime` remains the fallback. Run history is stored under `App_Data/ScheduledTasks`. [Deployment](Deployment.md) describes settings-file selection and state preservation.
