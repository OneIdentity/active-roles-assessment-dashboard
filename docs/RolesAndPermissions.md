# Active Roles Dashboard — Roles & Permissions Reference

[← Back to README](../README.md)

This document describes the **role-based access control (RBAC)** model: the fixed set of **roles**, the fixed set of **permissions**, the **default role → permission matrix**, how a user's role is **resolved**, and where each permission is **enforced**.

> Source of truth: [`Models/RoleModel.cs`](../Models/RoleModel.cs) (the `DashboardRole` and `DashboardPermission` enums plus `RolePermissionRegistry`) and [`Services/RoleService.cs`](../Services/RoleService.cs) (role evaluation and the encrypted, editable matrix). The shared enforcement helpers live in [`Pages/DashboardPageModel.cs`](../Pages/DashboardPageModel.cs). The role matrix is edited on the **System settings** category of [`Pages/Settings.cshtml`](../Pages/Settings.cshtml).

---

## 1. Roles

Roles are a **closed enum set** — roles cannot be added or removed, only their permission assignments are editable. Roles are listed highest privilege first.

| Role | Description |
|------|-------------|
| **Dashboard Administrator** | Full access to everything, including System settings and the role matrix. This row is **fixed** and not editable. Active Roles administrators are always Dashboard Administrators. |
| **Auditor** | Sees and can do everything **except** managing System settings. Full read visibility across the environment (not scoped by delegation). |
| **Power User** | Sees what their delegated Active Roles permissions allow and can perform some functions. |
| **User** | The base role, assigned when a user matches no other role group. Sees what their delegated permissions allow and performs limited functions. |

### How a role is resolved

1. **Active Roles administrators** are always resolved as **Dashboard Administrator**, independently of any role group.
2. Otherwise the user is evaluated against the configured **role groups** in `EvaluationOrder` (Dashboard Administrator → Auditor → Power User). The **first** role whose group the user is a member of wins.
3. If the user matches no role group, they are assigned the base **User** role.

Group membership is resolved via the **service-account token** and cached in session alongside the resolved role and admin flag. A new sign-in fails if the service account is unavailable; the viewer's potentially restricted directory view is not used as a fallback. Both role and SID lookup search the full UPN or match `DOMAIN\name` against the returned account name and NetBIOS domain. Same-name accounts in other known domains do not create ambiguity for a qualified login; an unknown domain for a same-name candidate does. Bare names are accepted only when one matching user is returned across all pages and cannot themselves identify a domain. A new sign-in fails if the account cannot be uniquely resolved or a role-group lookup fails, rather than assigning the configurable User role or reusing cached privileges. Existing signed-in sessions retain their cached facts until the existing expiry or invalidation mechanism requires re-evaluation. Configure the service account to see all relevant accounts and verify that the configured RSTS provider authenticates the supplied qualifier as expected: matching directory attributes do not independently bind the result to the authenticated identity, and a successful response does not prove complete directory visibility or membership.

---

## 2. Delegated (per-user) visibility vs. full visibility

A key concept is the **`UseDelegatedPermissionsForVisibility`** permission:

- Roles **without** it (Dashboard Administrator, Auditor) see the **full, unfiltered superset** of dashboard data.
- Roles **with** it (Power User, User) see a **per-user projection** filtered to the data their own Active Roles delegation allows (their SID + nested group SIDs).

Delegated visibility of AD, Entra, AD LDS and Licensing objects is decided by the Active Roles List Object permission alone. An object is visible when a link the viewer is trusteed on grants List Object on its class and no such link denies List Object. Read Property permissions, including Read All Properties and Read objectClass, neither grant nor remove visibility, so a delegation without List Object shows nothing.

The shared visibility model handles missing or unrecognized class targets in template entries conservatively: an Allow does not grant visibility, and a Deny blocks visibility through any link for the affected object when the trustee matches. These entries are logged; delegated visibility may therefore be more restrictive, including for custom classes. An explicitly empty class target still applies to all classes. Domain permissions also apply to Domain-DNS objects, including AD LDS application partition roots; they do not themselves grant access to users or groups inside the partition.

When `edsvaEffectiveATEListXML` is available and its entries have supported syntax, the shared model evaluates the entries from the parent and nested Access Templates together; nested denies can therefore restrict existing AD visibility and nested allows can expand it. An unsupported or malformed effective entry makes the template unavailable for delegated evaluation, even if another entry grants access. The current supported format is conservative and may reject legitimate Active Roles entries; matching trustees cannot load delegated data until those entries can be interpreted safely. If the effective response is unavailable or invalid, the direct `edsaATEList` can still be collected for diagnostics but cannot safely exclude nested denies. A warning is logged and delegated visibility evaluation fails for an object with a matching trustee on that template rather than granting from the direct list. Evaluation also fails when an object's effective link is absent from the model, or a matching link's template is unavailable, rather than overlooking a possible deny. Objects are checked even when no known link matches the viewer; collection errors remain errors instead of being replaced by zero counts. These conditions can prevent delegated AD dashboards from loading until permission evidence is available; full-visibility roles are unaffected. Filtering a viewer without delegation now walks the collected objects, which may take longer on large inventories. XML shape checks do not prove semantic completeness.

The permission model also records whether observed link identities and trustee SIDs are well-formed and unambiguous. Viewer resolution rejects ambiguous or incomplete account searches instead of selecting the first match. It searches UPNs intact and verifies returned UPNs or, for `DOMAIN\name`, the returned account name and NetBIOS domain; missing or mismatched attributes prevent SID resolution. Bare names remain unqualified. Affected delegated viewers receive an error until account resolution succeeds. Viewer resolution records whether the search returned one matching user across complete response pages and whether the fetched `tokenGroups` attribute is well-formed; this evidence is retained with the session-cached SID set. When the subsequent object read includes an object GUID or SID, it must agree with the account search; ambiguous wrapped object responses fail. Missing identity attributes in that read are not proof of a match. A failed account object read, or missing or malformed `tokenGroups`, fails the lookup: no partial SID set is used or cached, and there is no `memberOf` fallback. An administrator can see the reason at `/diagnostics/validate-filter?username=DOMAIN\name`. Older cached SID sets have no such evidence. Successful sign-in clears the session's SID set and, for delegated viewers, their cached dashboard projection, so membership is resolved again. A missing viewer identity causes summary loading to fail instead of returning the service-account superset; per-user caching also rejects empty identities. These signals do not bind the result to a trusted authenticated identity claim, establish that all links were returned or that group membership or template interpretation is complete, or establish that individual attributes are readable.

Trustees that are not ordinary directory accounts are evaluated as follows. Everyone (`S-1-1-0`) and Authenticated Users (`S-1-5-11`) apply to every signed-in viewer, so default Active Roles links trusteed on them take part in visibility, and an unavailable template on such a link affects every delegated viewer. Self (`S-1-5-10`) applies only to the viewer's own account object. The Active Roles built-in placeholders under `CN=Well-Known Accounts by ActiveRoles Server,CN=Application Configuration,CN=Configuration` are resolved per object: Primary Owner (`S-1-107144191112803-1-1`) through `managedBy`, Secondary Owners (`-1-2`) through `edsvaSecondaryOwners` and Manager (`-1-3`) through `manager`. A placeholder matches when the attribute references the viewer, one of the viewer's groups or a foreign security principal for a SID the viewer holds. During collection the service account searches the AD and AD LDS directories for objects carrying the attribute, but only for placeholders used on links that can affect visibility. Viewer resolution additionally maps the viewer's account and `tokenGroups` SIDs to distinguished names. Domain SIDs and other directory-resolved trustees that are not in the viewer's token do not apply. Any trustee whose applicability cannot be determined, such as an unrecognized well-known SID, an incomplete owner search, Self without both distinguished names, or a placeholder on Active Roles configuration objects, never grants visibility. A possible List Object deny through such a trustee hides the object rather than failing the dashboard.


An internal AD LDS visibility filter projects the service-account inventory for a delegated viewer using the same Access Template rule as AD. A partition is visible only when its collected application root (not its configuration cross-reference) is visible; Domain permissions apply to the root. Hidden partitions are dropped with all their objects, even if objects inside them are delegated. Users, password users and groups in visible partitions are filtered individually. A missing link value means no visibility; malformed link values, invalid roots, duplicate partitions, incomplete link evidence or unusable matching templates are errors. A discovery error is returned without partition data, and failed datasets keep their error without items. The AD LDS dashboard endpoints apply this filter for delegated viewers. Projection is object-level only, as for AD: a viewer who can list an object sees the same collected fields as a full-visibility viewer, and Read Property permissions are not evaluated per attribute.

For the **Active Directory**, **Entra ID**, **Exchange**, and **Licensing** dashboards, a user may therefore gain visibility **either** through an explicit *View …dashboard* permission **or** through delegated/deployment visibility to some of that dashboard's data. This is why the visibility helpers fold both signals together.

---

## 3. Permissions

Permissions are a **closed enum set**. Each one gates a specific view or action and is enforced **server-side** (not just hidden in the UI).

The AD LDS tab is an inventory preview; exports, KPI search and privileged reporting are not yet implemented. Its `GET /api/dashboard/adlds/partitions` and `POST /api/dashboard/adlds/query` endpoints read the AD LDS inventory that the service account collects into the shared dashboard snapshot; they never collect on demand. Full-visibility roles, including Active Roles administrators, need the AD LDS view permission and receive the unfiltered inventory, so the service account must be able to read all intended AD LDS data. Delegated viewers receive the filtered projection described above, whether or not their role holds the view permission; the endpoints return 404 when no partition is visible to them, which hides the tab, as with AD. Until the snapshot is collected, or when it has no AD LDS inventory, the endpoints return HTTP 503; an unresolved delegated viewer identity or incomplete permission evidence is an error. Collection errors stored in the snapshot use the language active when it was collected. Successful empty discovery hides the tab; discovery errors are shown instead. Each query projects the snapshot; its optional partition selection, per-partition source charts and KPI detail use the same data, and a partition hidden from the viewer is rejected like an unknown partition. Partition names come from the application root object; if unavailable, the full DN is shown with a warning. Configured partition instances count replica-location references per partition, not verified live servers; missing replica locations make the KPI unavailable. The user account-state chart is shown only when both state counts are available. Governance currently highlights locked accounts, passwords not required and passwords that never expire; it is not a complete risk assessment. Discovery errors return HTTP 503 rather than an empty result, and failed metric values are null with an error. AD LDS partition selection is separate from the domain and tenant filters.

The Users category includes Account Options and Password Hygiene bar charts. Their population is selected-partition `user` objects, excluding computers and `msDS-BindProxy` objects via a separate directory search; they are not a count of all identities that can authenticate to AD LDS. Both charts show password-not-required and password-never-expires, and Password Hygiene additionally shows the `msDS-UserPasswordExpired` value. These measures can overlap and are not additive. The expired attribute reflects AD LDS password policy and must not be interpreted as a must-change-at-next-logon count. Missing, invalid or inconsistent attributes or a failed search make the affected chart unavailable, rather than zero. The chart search and the general user search are separate live requests and can observe changes between them. The filter and returned attribute behavior must be validated against the target Active Roles/AD LDS environment.

AD LDS on-demand diagnostics and trend reads additionally require the AD LDS performance permission. Target discovery uses the authorized inventory identity and resolves only replicas of the selected partitions; missing or invalid references, hosts or ports make discovery unavailable. TCP connectivity and LDAP bind/RootDSE tests use each instance's configured LDAP and SSL ports. LDAP bind uses the configured service account and LDAPS certificate validation follows the existing IgnoreSslErrors setting. A successful TCP connection alone does not establish authentication or directory health. On-demand results remain in the current page while switching dashboard tabs; they are not shared or retained across reloads. When performance trending is enabled, the existing background sampler uses the service account to discover all visible AD LDS partitions and probe their endpoints at the configured interval. Trend reads rediscover authorized targets and return only currently selected endpoints. The service account needs permission to discover those partitions and instances. Trends are held in memory, subject to the configured retention, and lost on restart; disabled sampling or discovery failures are reported in the chart and failures are logged.

| Permission | Governs | Enforced at |
|------------|---------|-------------|
| **Manage User settings** | View and change the *User settings* category (language, KPI visibility, auto-refresh). | `Settings` page (view + POST). |
| **View System settings** | View the *System settings* category (read-only). | `Settings` page. |
| **Manage System settings** | Modify the *System settings* category (REST API, filters, licensing, thresholds). | `Settings` page (POST). |
| **View Active Roles dashboard** | See the Active Roles configuration dashboard. | Tile visibility + direct-URL guard. |
| **View Active Directory dashboard** | See the AD dashboard (or delegated AD data). | Tile visibility + direct-URL guard. |
| **View AD LDS dashboard** | See the AD LDS inventory preview. | Discovery and query endpoints for full-visibility roles; delegated viewers are filtered instead. |
| **View Entra Id dashboard** | See the Entra ID dashboard (or delegated Entra data). | Tile visibility + direct-URL guard. |
| **View Exchange dashboard** | See the Exchange dashboard (requires Exchange deployed + view/admin/delegated). | Tile visibility + direct-URL guard. |
| **View Licensing dashboard** | See the Licensing dashboard (or delegated licensing data). | Tile visibility + direct-URL guard. |
| **Use delegated permissions to determine dashboard visibility** | Scope dashboard data to the user's own Active Roles delegation instead of the full superset. | Summary projection (per-user SID filter). |
| **View snapshots** | See the Snapshots button and page. | Toolbar + direct-URL guard. |
| **Compare snapshots** | Compare two snapshots (or a baseline vs. live). | Compare controls + comparison handler. |
| **Run & Save snapshots** | Capture and persist new snapshots. | Capture control + `OnPostCapture`. |
| **Delete snapshots** | Delete saved snapshots. | Delete control + `OnPostDelete`. |
| **View Exposure report** | See the MITRE ATT&CK Exposure button and page. | Toolbar + direct-URL guard. |
| **Compare Exposure reports** | Compare exposure reports. | Compare controls + comparison handler. |
| **View Assessments** | See the Assessments button and page. | Toolbar + direct-URL guard. |
| **Run & Save assessments** | Run and persist new assessments. | Run control + `OnPostRun`. |
| **Compare assessments** | Compare assessments. | Compare controls + comparison handler. |
| **Delete assessments** | Delete saved assessments. | Delete control + `OnPostDelete`. |
| **Export assessments** | Export a saved assessment as a document. | Export control + `OnPostExport`. |
| **Rebuild cache** | Trigger a manual rebuild of the shared service-account cache. | Rebuild button + `OnPostRefresh`. Active Roles admins always may. |
| **Export Dashboard Data** | Export dashboard/category/KPI data. Export options are further filtered to the dashboards the user may view. | Export button + `/Export` controller (403 on violation). |
| **Run performance tests** | Run diagnostics for the corresponding Active Roles, Active Directory, Entra ID or Exchange dashboard; each has its own permission. | Diagnostics controls and endpoints. |
| **Run AD LDS performance tests** | Run on-demand AD LDS connectivity tests. | AD LDS diagnostics endpoints; also requires full visibility and the AD LDS view permission. |
| **Manage assessment updates** | Import and manage assessment update packs. | Settings > Updates. |
| **Use Group Analyzer** | Explore visible group nesting and membership paths. | Tools menu and Group Analyzer page. |
| **Use Permission Tracker** | Run the on-demand Permission Tracker and export its results. See [PermissionTracker.md](PermissionTracker.md). | Tools menu and Permission Tracker handlers. |
| **Use Certificate Inspector** | Inspect endpoint certificates and view monitored results. Managing endpoints also requires Manage System settings or Active Roles administrator access. | Tools menu and Certificate Inspector handlers. |
| **Manage scheduled tasks** | Manage user-defined tasks and the built-in refresh time. | Scheduled Tasks handlers. |
| **Manage scheduled assessment tasks** | Manage scheduled Assessment tasks only. | Scheduled Tasks handlers. |

> **Refreshing a dashboard** (the header Refresh button) is a plain page reload and requires **no** dedicated permission — anyone who can view a dashboard may refresh it. This is distinct from **Rebuild cache**, which re-queries the whole environment.

---

## 4. Default role → permission matrix

This is the **default** assignment used when no persisted matrix exists. Administrators may edit every row **except Dashboard Administrator** via the System settings category. The persisted matrix is stored **encrypted**.

Legend: ● = granted by default, — = not granted.

| Permission | Dashboard Administrator | Auditor | Power User | User |
|------------|:----------------------:|:-------:|:----------:|:----:|
| Manage User settings | ● | ● | ● | ● |
| View System settings | ● | ● | ● | — |
| Manage System settings | ● | — | — | — |
| View Active Roles dashboard | ● | ● | — | — |
| View Active Directory dashboard | ● | ● | — | — |
| View AD LDS dashboard (preview) | ● | ● | — | — |
| View Entra Id dashboard | ● | ● | — | — |
| View Exchange dashboard | ● | ● | — | — |
| View Licensing dashboard | ● | ● | — | — |
| Use delegated permissions for visibility | — | — | ● | ● |
| View snapshots | ● | ● | — | — |
| Compare snapshots | ● | ● | — | — |
| Run & Save snapshots | ● | ● | — | — |
| Delete snapshots | ● | ● | — | — |
| View Exposure report | ● | ● | — | — |
| Compare Exposure reports | ● | ● | — | — |
| View Assessments | ● | ● | — | — |
| Run & Save assessments | ● | ● | — | — |
| Compare assessments | ● | ● | — | — |
| Delete assessments | ● | ● | — | — |
| Export assessments | ● | ● | — | — |
| Rebuild cache | ● | ● | — | — |
| Export Dashboard Data | ● | ● | ● | — |
| Run performance tests (each existing dashboard) | ● | — | — | — |
| Run AD LDS performance tests | ● | — | — | — |
| Manage assessment updates | ● | ● | — | — |
| Use Group Analyzer | ● | ● | — | — |
| Use Permission Tracker | ● | ● | — | — |
| Use Certificate Inspector | ● | ● | — | — |
| Manage scheduled tasks | ● | — | — | — |
| Manage scheduled assessment tasks | ● | ● | — | — |

Notes:

- **Dashboard Administrator** receives **every** permission **except** *Use delegated permissions for visibility* — administrators see the full, unfiltered environment, so delegated scoping does not apply to them.
- **Auditor** has full read/act visibility across the environment but **cannot manage System settings** and does not use delegated scoping.
- **Power User** and **User** rely on **delegated visibility** — they see dashboards only where they have some in-scope data. Assessments (as sensitive, environment-wide reports) are deliberately **not** granted to them; dashboard data export **is** granted to Power Users but constrained to the dashboards they can view.
- **Delete snapshots / assessments** are granted to Auditor by default; administrators may revoke them if a stricter, admin-only deletion policy is preferred.

---

## 5. Enforcement model

Permissions are enforced with **defense in depth**:

1. **UI gating** — buttons/links are hidden or disabled when the permission is absent (e.g. the Export, Snapshots, Assessments, and Rebuild Cache toolbar icons).
2. **Direct-URL protection** — page `OnGet` handlers redirect or `Forbid()` when a user navigates directly to a page they lack permission for.
3. **Action gating** — POST handlers (capture, run, delete, export, rebuild) re-check the permission, so a crafted request cannot bypass the hidden UI.
4. **Content scoping** — where a feature aggregates multiple dashboards (dashboard export), the content is filtered to the dashboards the user is permitted to view, and the server re-validates the requested scope (`403` on violation).

The Settings POST handler is the canonical example: it rejects entirely without any settings permission, saves *User settings* only with **Manage User settings**, saves *System settings* only with **Manage System settings**, and persists the **role matrix** only for **Active Roles administrators**.

---

## 6. Editing the matrix

The per-role permission assignments (every row except Dashboard Administrator) are edited on the **System settings** category of the Settings page and persisted **encrypted** via `RoleService`. Changing a role's permissions takes effect on the affected users' next role resolution.
