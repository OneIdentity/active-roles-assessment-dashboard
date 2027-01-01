using System.Text.Json;
using System.Text.Json.Serialization;
using ActiveRoles.Dashboard.Models.Reporting;

namespace ActiveRoles.Dashboard.Models;

public class DashboardSummary
{
    /// <summary>
    /// Member-count threshold at or above which an Entra group is treated as "large" for the
    /// Large Groups KPI. Populated from <c>ActiveRolesConfig.Entra.LargeGroupMemberThreshold</c>
    /// when the summary is built.
    /// </summary>
    public int EntraLargeGroupMemberThreshold { get; set; } = 100;

    /// <summary>
    /// Membership-rule count above which a dynamic group is treated as "expensive" for the
    /// Dynamic Groups drilldown. Populated from <c>ActiveRolesConfig.DynamicGroupExpensiveRuleThreshold</c>
    /// when the summary is built.
    /// </summary>
    public int DynamicGroupExpensiveRuleThreshold { get; set; } = 10;

    /// <summary>
    /// Returns a shallow copy of this summary that is safe to persist in the (size-sensitive)
    /// session store. The AD Groups collection has its bulky native <c>member</c> DN arrays
    /// stripped from each raw item (membership counts are preserved separately), which prevents
    /// the serialized session blob from bloating on large directories and losing the session
    /// (and its access token) on write. All other members are shared by reference and are only
    /// read during serialization, so the original instance is left unmodified.
    /// </summary>
    public DashboardSummary ToSessionCacheSafe()
    {
        var clone = (DashboardSummary)MemberwiseClone();
        clone.ADGroups = ADGroups.WithoutMemberPayload();
        clone.KpiResults = KpiResults;
        clone.CollectedDatasets = CollectedDatasets;

        // ExchangeKpis is populated by concurrent task continuations during collection. Take a
        // snapshot under the same lock used for those writes so the serialized copy is a stable,
        // fully-published view (and defensively drop any null/empty key, which System.Text.Json
        // would otherwise reject with ArgumentNullException).
        lock (ExchangeKpis)
        {
            clone.ExchangeKpis = ExchangeKpis
                .Where(kvp => !string.IsNullOrEmpty(kvp.Key))
                .ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.OrdinalIgnoreCase);
        }

        return clone;
    }

    /// <summary>
    /// Returns a shallow per-viewer copy whose result dictionaries are independent, so applying a
    /// segment filter, re-evaluating KPIs or setting viewer flags never changes this (shared) instance.
    /// </summary>
    public DashboardSummary CopyForViewer()
    {
        var clone = (DashboardSummary)MemberwiseClone();
        clone.KpiResults = KpiResults;
        clone.CollectedDatasets = CollectedDatasets;
        clone.DefinitionDetailTables = DefinitionDetailTables;
        lock (ExchangeKpis)
        {
            clone.ExchangeKpis = new Dictionary<string, GovernanceKpiSummary>(ExchangeKpis, StringComparer.OrdinalIgnoreCase);
        }
        return clone;
    }

    /// <summary>
    /// Shared staleness guard: true when this summary's Entra group membership has not finished
    /// loading, so the membership-dependent Entra Groups KPIs (Empty Groups, No Group Owner,
    /// Guest-Containing Groups, Single-Owner Groups, Large Groups) may be inaccurate. Consumed by
    /// the Snapshots, Assessments, and MITRE Exposure pages to warn before persisting or scoring
    /// a summary captured before lazy membership completed.
    /// </summary>
    public bool EntraMembershipDataPending => EntraTotals?.MembershipDataPending ?? false;

    /// <summary>Human-readable warning shown when <see cref="EntraMembershipDataPending"/> is true.</summary>
    public const string EntraMembershipPendingWarning =
        "Entra group membership is still loading. Group-membership KPIs (Empty Groups, No Group Owner, " +
        "Guest-Containing Groups, Single-Owner Groups, Large Groups) may be inaccurate until loading completes.";

    /// <summary>
    /// Definition datasets keyed by dataset id. Search datasets that are still collected by the
    /// hand-written code are exposed as views over the typed summaries, so segment and per-user
    /// filtering applied to those summaries is reflected here. Datasets collected generically are
    /// added through <see cref="CollectedDatasets"/>. Not serialized: the items are already persisted
    /// through the typed summaries.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyDictionary<string, Definitions.DatasetResult> Datasets
    {
        get
        {
            var map = new Dictionary<string, Definitions.DatasetResult>(CollectedDatasets, StringComparer.OrdinalIgnoreCase);
            map["ADUserAccounts"] = new(ADUserAccounts.Items, ADUserAccounts.Error);
            map["ADGroups"] = new(ADGroups.ToDatasetItems(), ADGroups.Error);
            map["Computers"] = new(Computers.Items, Computers.Error);
            if (EntraTotals is not null)
                map[EntraTotalsSummary.DatasetId] = new(EntraTotals.ToDatasetItems(), EntraTotals.Error);
            foreach (var (id, dataset) in (AdLdsTotals ?? new AdLdsOverviewTotals()).ToDatasets())
                map[id] = dataset;
            return map;
        }
    }

    /// <summary>
    /// Datasets collected generically from the definitions, keyed by dataset id. Serialized so the
    /// cached superset can be re-filtered and re-evaluated per viewer.
    /// </summary>
    public Dictionary<string, Definitions.DatasetResult> CollectedDatasets
    {
        get => _collectedDatasets;
        set => _collectedDatasets = new(value ?? [], StringComparer.OrdinalIgnoreCase);
    }

    private Dictionary<string, Definitions.DatasetResult> _collectedDatasets = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Values of definition-driven KPIs, keyed by KPI id. Populated by the definition evaluator for
    /// KPIs whose evaluation is an expression; legacy KPIs remain available through
    /// <see cref="GetKpiResult"/>.
    /// </summary>
    public Dictionary<string, Definitions.KpiResult> KpiResults
    {
        get => _kpiResults;
        set => _kpiResults = new(value ?? [], StringComparer.OrdinalIgnoreCase);
    }

    private Dictionary<string, Definitions.KpiResult> _kpiResults = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Detail tables of definition KPIs that declare drilldown columns, keyed by KPI id. Built on
    /// first access from the items selected by the evaluation. Not serialized: they are rebuilt
    /// whenever the KPIs are (re-)evaluated.
    /// </summary>
    [JsonIgnore]
    public Dictionary<string, Lazy<ReportTable>> DefinitionDetailTables
    {
        get => _definitionDetailTables;
        set => _definitionDetailTables = new(value ?? [], StringComparer.OrdinalIgnoreCase);
    }

    private Dictionary<string, Lazy<ReportTable>> _definitionDetailTables = new(StringComparer.OrdinalIgnoreCase);

    public ADUserAccountsSummary ADUserAccounts { get; set; } = new();
    public DomainSummary Domains { get; set; } = new();
    public ServerSummary Servers { get; set; } = new();
    public DynamicGroupSummary DynamicGroups { get; set; } = new();
    public GroupFamilySummary GroupFamilies { get; set; } = new();
    public ConfigDatabaseSummary ConfigDatabases { get; set; } = new();
    public ManagedObjectSummary ManagedObjects { get; set; } = new();

    /// <summary>
    /// Managed object statistics for the Licensing view, built from the generically collected
    /// <c>ManagedObjects</c> dataset when available; otherwise the typed summary.
    /// </summary>
    [JsonIgnore]
    public ManagedObjectSummary ManagedObjectStatistics
    {
        get
        {
            if (!CollectedDatasets.TryGetValue("ManagedObjects", out var ds))
                return ManagedObjects;
            if (ds.Error != null)
                return new ManagedObjectSummary { Error = ds.Error };
            var runs = ds.Items
                .Select(i => Services.ActiveRolesService.ParseStatisticsRun(SegmentAttributes.AttrOf(i, "edsaStatisticsCountXML")))
                .ToList();
            return new ManagedObjectSummary
            {
                TotalCount = ds.Items.Count,
                InvalidRunCount = runs.Count(r => r is null),
                DataPoints = runs.OfType<ManagedObjectDataPoint>().OrderBy(dp => dp.RunTime).ToList()
            };
        }
    }
    public ADUserAccountDetailSummary NeverLoggedIn { get; set; } = new();
    public GovernanceKpiSummary NoManagerUser { get; set; } = new();
    public ADUserAccountDetailSummary ExpiredUsers { get; set; } = new();
    public ADUserAccountDetailSummary PasswordNeverExpires { get; set; } = new();
    public GovernanceKpiSummary ReversibleEncryption { get; set; } = new();
    public GovernanceKpiSummary CircularGroupNesting { get; set; } = new();
    public ADUserAccountDetailSummary AdminCount { get; set; } = new();
    public ADUserAccountDetailSummary EnabledUsers { get; set; } = new();
    public ADUserAccountDetailSummary DisabledUsers { get; set; } = new();

    /// <summary>Number of effective (non-blocking) "Exclude from Managed Scope" policy links resolved. Zero means nothing is excluded from management.</summary>
    public int ExcludeFromManagementLinkCount { get; set; }

    /// <summary>The effective "Exclude from Managed Scope" policy link DNs used to decide managed status.</summary>
    public List<string> ExcludeFromManagementLinkDns { get; set; } = [];

    public string? LicensingScopeError { get; set; } = "Management scope has not been verified; rebuild the cache.";

    public ADUserAccountDetailSummary MustChangePassword { get; set; } = new();
    public ADUserAccountDetailSummary StalePasswords { get; set; } = new();
    public ADUserAccountDetailSummary PasswordNotRequired { get; set; } = new();
    public ADUserAccountDetailSummary SmartCardRequired { get; set; } = new();
    public ADUserAccountDetailSummary CannotChangePassword { get; set; } = new();
    public ADUserAccountDetailSummary NoKerberosPreauth { get; set; } = new();
    public ADUserAccountDetailSummary UserReversibleEncryption { get; set; } = new();
    public ADUserAccountDetailSummary SensitiveCannotDelegate { get; set; } = new();
    public ADUserAccountDetailSummary TrustedForDelegation { get; set; } = new();
    public ADUserAccountDetailSummary UseDesEncryption { get; set; } = new();
    public ADUserAccountDetailSummary DeprovisionedUsers { get; set; } = new();
    public ADUserAccountDetailSummary SpnUserAccounts { get; set; } = new();
    public ADUserAccountDetailSummary StaleUsers { get; set; } = new();
    public ADUserAccountDetailSummary HybridUsers { get; set; } = new();
    public ADUserAccountDetailSummary OnPremOnlyUsers { get; set; } = new();
    public ExpiringUsersSummary ExpiringUsers { get; set; } = new();
    public ADGroupsSummary ADGroups { get; set; } = new();
    public ComputersSummary Computers { get; set; } = new();
    public EntraTotalsSummary EntraTotals { get; set; } = new();

    /// <summary>AD LDS counts contributing to the main overview, already scoped to the viewer.</summary>
    public AdLdsOverviewTotals AdLdsTotals { get; set; } = new();
    public DomainControllersSummary DomainControllers { get; set; } = new();
    public ComputerBreakdownSummary ComputerClients { get; set; } = new();
    public ComputerBreakdownSummary ComputerServers { get; set; } = new();
    public ComputerBreakdownSummary UnconstrainedComputers { get; set; } = new();
    public ComputerBreakdownSummary WinServer2008R2 { get; set; } = new();
    public ComputerBreakdownSummary WinServer2012R2 { get; set; } = new();
    public ComputerBreakdownSummary WinServer2016 { get; set; } = new();
    public ComputerBreakdownSummary WinServer2019 { get; set; } = new();
    public ComputerBreakdownSummary WinServer2022 { get; set; } = new();
    public ComputerBreakdownSummary WinServer2025 { get; set; } = new();
    public ComputerBreakdownSummary ServerOther { get; set; } = new();
    public ComputerBreakdownSummary Win7 { get; set; } = new();
    public ComputerBreakdownSummary Win81 { get; set; } = new();
    public ComputerBreakdownSummary Win10_22H2 { get; set; } = new();
    public ComputerBreakdownSummary Win11_22H2 { get; set; } = new();
    public ComputerBreakdownSummary Win11_23H2 { get; set; } = new();
    public ComputerBreakdownSummary Win11Enterprise { get; set; } = new();
    public ComputerBreakdownSummary Win11Pro { get; set; } = new();
    public ComputerBreakdownSummary ClientsOther { get; set; } = new();
    public ComputerBreakdownSummary StaleComputers { get; set; } = new();
    public ComputerBreakdownSummary EnabledComputers { get; set; } = new();
    public ComputerBreakdownSummary DisabledComputers { get; set; } = new();
    public ComputerBreakdownSummary NeverLoggedOnComputers { get; set; } = new();

    /// <summary>
    /// Exchange (on-prem) KPI results, keyed by <see cref="KpiInfo.Key"/> (e.g. "ExchangeUserMailboxesKpi").
    /// Each entry is a generic count + drilldown summary supporting per-AD-domain segmentation via
    /// <see cref="GovernanceKpiInfo.Domain"/>. Populated only for KPIs enabled in <see cref="KpiSettings"/>.
    /// </summary>
    public Dictionary<string, GovernanceKpiSummary> ExchangeKpis { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns the Exchange KPI summary for the given key, or an empty summary when absent.</summary>
    public GovernanceKpiSummary ExchangeKpi(string key) =>
        ExchangeKpis.TryGetValue(key, out var s) ? s : new GovernanceKpiSummary();

    /// <summary>
    /// Aggregated count of Entra group-like objects (Security, Microsoft 365,
    /// Distribution, and Dynamic Distribution groups) across all tenants.
    /// </summary>
    public int EntraGroupsTotal =>
        EntraTotals.CountFor(EntraObjectType.SecurityGroup)
        + EntraTotals.CountFor(EntraObjectType.Microsoft365Group)
        + EntraTotals.CountFor(EntraObjectType.DistributionGroup)
        + EntraTotals.CountFor(EntraObjectType.DynamicDistributionGroup);

    /// <summary>
    /// Per-tenant group counts (sum of the four Entra group object types) in discovered-tenant
    /// order, restricted to the effective/selected tenant set. Used for the Entra dashboard's
    /// "Groups by Source" chart so it breaks down by selected tenant.
    /// </summary>
    private IReadOnlyList<(string Tenant, int Count)> EntraGroupsByTenant()
    {
        var acc = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in EntraTotals.Tenants) acc[t] = 0;
        foreach (var type in new[]
                 {
                     EntraObjectType.SecurityGroup,
                     EntraObjectType.Microsoft365Group,
                     EntraObjectType.DistributionGroup,
                     EntraObjectType.DynamicDistributionGroup
                 })
        {
            foreach (var (tenant, count) in EntraTotals.CountForByTenant(type))
            {
                if (acc.ContainsKey(tenant)) acc[tenant] += count;
            }
        }
        return EntraTotals.Tenants.Select(t => (t, acc.TryGetValue(t, out var c) ? c : 0)).ToList();
    }

    /// <summary>
    /// The set of AD domains (NetBIOS names) available for segment filtering, derived from
    /// the raw items of the AD Overview summaries. This is the AD analogue of
    /// <see cref="EntraTotalsSummary.Tenants"/> and is the source list a domain multi-select
    /// binds to. Order is stable and duplicates/blank domains are removed.
    /// </summary>
    public IReadOnlyList<string> GetAdDomains()
    {
        var domains = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Collect(IEnumerable<JsonElement> items)
        {
            foreach (var item in items)
            {
                var domain = SegmentAttributes.DomainOf(item);
                if (!string.IsNullOrWhiteSpace(domain) && seen.Add(domain))
                    domains.Add(domain);
            }
        }

        if (ADUserAccounts.Error == null) Collect(ADUserAccounts.Items);
        if (ADGroups.Error == null) Collect(ADGroups.Items);
        if (Computers.Error == null) Collect(Computers.Items);

        domains.Sort(StringComparer.OrdinalIgnoreCase);
        return domains;
    }

    /// <summary>
    /// Groups the supplied AD Overview items by domain (NetBIOS name), ordered by the
    /// current available-domain list, returning zero for domains with no items. Used by the
    /// AD dashboard's source-split charts so they break down by selected domain, mirroring
    /// the Entra dashboard's per-tenant breakdown. On a null/errored summary returns [].
    /// </summary>
    private IReadOnlyList<(string Domain, int Count)> AdCountByDomain(IReadOnlyList<JsonElement>? items, Func<JsonElement, bool>? predicate = null)
    {
        if (items == null) return Array.Empty<(string, int)>();
        var source = predicate == null ? items : items.Where(predicate);
        var counts = source
            .Select(SegmentAttributes.DomainOf)
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .GroupBy(d => d, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        // Order by the domains present in this reduced summary (post-filter these are the
        // effective/selected domains), matching how Entra orders by effective tenant.
        var ordered = counts.Keys.OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
        return ordered.Select(d => (d, counts[d])).ToList();
    }

    /// <summary>
    /// Applies an AD domain segment selection in place across the AD Overview summaries.
    /// This is the single server-side AD filter choke point: it resolves the selection
    /// against the available domains (empty ? all), then reduces the user, group, and
    /// computer summaries to the effective domain set. Both live tiles and the per-segment
    /// export consume the reduced summaries, so the filtering rule lives in one place.
    /// Returns the resolved effective domains for callers that need to echo the selection.
    /// </summary>
    public IReadOnlyList<string> FilterByDomain(SegmentSelection selection)
    {
        var effective = selection.Resolve(GetAdDomains());
        var effectiveSet = new HashSet<string>(effective, StringComparer.OrdinalIgnoreCase);

        ADUserAccounts = ADUserAccounts.Filter(effectiveSet);
        ADGroups = ADGroups.Filter(effectiveSet);
        Computers = Computers.Filter(effectiveSet);

        return effective;
    }

    /// <summary>
    /// True when the applied AD domain selection resolves to at least one domain, i.e. the
    /// AD tile and AD dashboard section should be shown. Defaults to true until a filter is
    /// applied. Set by <see cref="ApplySegmentFilter"/>.
    /// </summary>
    public bool AdVisible { get; private set; } = true;

    /// <summary>
    /// True when the applied Entra tenant selection resolves to at least one tenant, i.e. the
    /// Entra tile and Entra dashboard section should be shown. Defaults to true until a filter
    /// is applied. Set by <see cref="ApplySegmentFilter"/>.
    /// </summary>
    public bool EntraVisible { get; private set; } = true;

    /// <summary>
    /// True when the viewer is permitted to see the Licensing dashboard, i.e. they have List Object
    /// on <c>edsManagedObjectStatisticsData</c> objects. Defaults to true (admins / cache-cold direct queries see it); the per-user
    /// projection sets it from the Active Roles permission model. Used to hide the Licensing tile
    /// and dashboard for viewers without that delegated read access.
    /// </summary>
    public bool LicensingVisible { get; set; } = true;

    /// <summary>
    /// True when the current viewer is permitted to see the Exchange dashboard: the organization
    /// must have Exchange deployed (<see cref="ExchangeDeployed"/>) AND the viewer must be an Active
    /// Roles admin or a member of an Exchange administrative security group ("Organization
    /// Management" / "View-Only Organization Management"). Defaults to false so the tile and
    /// dashboard stay hidden unless explicitly granted; set by the per-user gate in the page model.
    /// </summary>
    public bool ExchangeVisible { get; set; }

    /// <summary>
    /// True when the directory contains at least one <c>msExchExchangeServer</c> that is not a
    /// pure transport server (<c>msExchExchangeTransportServer</c>), i.e. Exchange is deployed.
    /// This is an organization-wide signal (independent of the viewer) and is a precondition for
    /// <see cref="ExchangeVisible"/>. Defaults to false until the detection query runs.
    /// </summary>
    public bool ExchangeDeployed { get; set; }

    /// <summary>
    /// Applies both dimensions of a persisted <see cref="SegmentFilterState"/> to this
    /// summary: AD domains via <see cref="FilterByDomain"/> and Entra tenants via
    /// <see cref="EntraTotalsSummary.Filter"/>. This is the shared entry point the
    /// dashboard pages and the export controller both call, so filtering behaviour is
    /// identical for live rendering and export. It also records <see cref="AdVisible"/> and
    /// <see cref="EntraVisible"/> so callers can omit the tile / dashboard / export section
    /// when a dimension resolves to no segments.
    /// </summary>
    public void ApplySegmentFilter(SegmentFilterState filter)
    {
        if (filter == null)
            return;

        var effectiveDomains = FilterByDomain(filter.DomainSelection);
        EntraTotals = EntraTotals.Filter(filter.TenantSelection);
        AdLdsTotals = (AdLdsTotals ?? new AdLdsOverviewTotals()).Filter(filter.PartitionSelection);

        AdVisible = effectiveDomains.Count > 0;
        EntraVisible = EntraTotals.Tenants.Count > 0;

        // Definition KPI values were computed over the unfiltered datasets. Mark them stale so a
        // missed re-evaluation shows up as an error instead of a wrong (unfiltered) value.
        foreach (var id in KpiResults.Keys.ToList())
            KpiResults[id] = Definitions.KpiResult.Failed(StaleKpiResultError);
        foreach (var id in DefinitionDetailTables.Keys.ToList())
            DefinitionDetailTables[id] = new Lazy<ReportTable>(new ReportTable { Error = StaleKpiResultError });
    }

    public const string StaleKpiResultError = "Definition result was not re-evaluated after the segment filter was applied";

    public const string KpiNotEvaluatedError = "KPI not evaluated";

    /// <summary>
    /// Returns the count and error for any KPI by key from the definition evaluation
    /// (<see cref="KpiResults"/>). KPIs that were not evaluated report <see cref="KpiNotEvaluatedError"/>.
    /// </summary>
    public (int Count, string? Error) GetKpiResult(string kpiKey) =>
        KpiResults.TryGetValue(kpiKey, out var result)
            ? ((int)result.Value, result.Error)
            : (0, KpiNotEvaluatedError);

    /// <summary>
    /// Returns the Active Directory vs Entra ID breakdown for a combined Overview KPI.
    /// Used to build source-based (AD/Entra) pie charts. Returns an empty list for
    /// KPIs that are not source-split.
    /// </summary>
    public IReadOnlyList<(string Source, int Count)> GetSourceSplit(string kpiKey) => kpiKey switch
    {
        "ADUserAccounts" =>
        [
            ("Active Directory", ADUserAccounts.Error != null ? 0 : ADUserAccounts.TotalCount),
            ("Entra ID", EntraTotals.Error != null ? 0 : EntraTotals.CountFor(EntraObjectType.User)),
            .. AdLdsSplit(AdLdsTotals?.UsersDataset())
        ],
        "ADGroups" =>
        [
            ("Active Directory", ADGroups.Error != null ? 0 : ADGroups.TotalCount),
            ("Entra ID", EntraTotals.Error != null ? 0 : EntraGroupsTotal),
            .. AdLdsSplit(AdLdsTotals?.GroupsDataset())
        ],
        "Computers" =>
        [
            ("Active Directory", Computers.Error != null ? 0 : Computers.TotalCount)
        ],

        // Exchange Overview mailbox total broken down by AD domain (from the generically-stored
        // ExchangeTotalMailboxes result). Each GovernanceKpiInfo carries a Domain (edsaDomainNetbiosName).
        "ExchangeTotalMailboxes" => !ExchangeKpis.TryGetValue("ExchangeTotalMailboxes", out var exMbx) || exMbx.Error != null
            ? []
            : exMbx.Items
                .GroupBy(i => string.IsNullOrWhiteSpace(i.Domain) ? "(unknown)" : i.Domain)
                .OrderByDescending(g => g.Count())
                .Select(g => (g.Key, g.Count()))
                .ToList(),

        // Single-source Overview splits: the AD dashboard breaks its Overview totals down
        // by selected domain (mirroring the Entra dashboard's per-tenant breakdown); the
        // Entra dashboard breaks down by selected tenant.
        "AdOverviewUsers" => ADUserAccounts.Error != null
            ? []
            : AdCountByDomain(ADUserAccounts.Items).Select(d => (d.Domain, d.Count)).ToList(),
        "AdOverviewGroups" => ADGroups.Error != null
            ? []
            : AdCountByDomain(ADGroups.Items,
                    i => !string.Equals(SegmentAttributes.AttrOf(i, "edsvaGFIsGroupFamily"), "TRUE", StringComparison.OrdinalIgnoreCase))
                .Select(d => (d.Domain, d.Count)).ToList(),
        "AdOverviewComputers" => Computers.Error != null
            ? []
            : AdCountByDomain(Computers.Items).Select(d => (d.Domain, d.Count)).ToList(),
        "EntraOverviewUsers" => EntraTotals.Error != null
            ? []
            : EntraTotals.CountForByTenant(EntraObjectType.User)
                .Select(t => (t.Tenant, t.Count))
                .ToList(),
        "EntraOverviewGroups" => EntraTotals.Error != null
            ? []
            : EntraGroupsByTenant().ToList(),
        _ => []
    };

    // AD LDS appears only when partitions exist and the count is available, so environments
    // without AD LDS (or with failed collection) get no empty slice.
    private static IEnumerable<(string Source, int Count)> AdLdsSplit(Definitions.DatasetResult? dataset) =>
        dataset is { Error: null, Items.Count: > 0 }
            ? [(AdLdsOverviewTotals.SourceName, dataset.Items.Sum(i => i.GetProperty(AdLdsOverviewTotals.CountAttribute).GetInt32()))]
            : [];

    /// <summary>
    /// Returns a detail table (columns + rows) for a KPI, for use in exports.
    /// Only data columns are included; UI action/button columns are intentionally omitted.
    /// Returns null when the KPI has no row-based detail (e.g. pure count/breakdown tiles).
    /// </summary>
    /// <summary>
    /// Detail table of a KPI: the definition-driven table when the KPI declares drilldown columns,
    /// otherwise the table built from the typed summaries.
    /// </summary>
    public ReportTable? GetKpiDetailTable(string kpiKey) =>
        DefinitionDetailTables.TryGetValue(kpiKey, out var table) ? table.Value : GetLegacyKpiDetailTable(kpiKey);

    /// <summary>Detail table built from the hand-written typed summaries (used for parity checks).</summary>
    public ReportTable? GetLegacyKpiDetailTable(string kpiKey)
    {
        // Strongly-typed AD user-account detail summaries (Name / Domain / Distinguished Name).
        ReportTable? UserDetail(ADUserAccountDetailSummary s) => new()
        {
            Columns = ["Name", "Domain", "Distinguished Name"],
            Rows = s.Items.Select(i => (IReadOnlyList<string>)[i.Name, i.Domain, i.Dn]).ToList(),
            Error = s.Error
        };

        // AD user detail including a Managed column (Name / Domain / Distinguished Name / Managed).
        // Used for licensing-relevant drilldowns where managed-scope exclusion is meaningful.
        ReportTable? UserDetailManaged(ADUserAccountDetailSummary s) => new()
        {
            Columns = ["Name", "Domain", "Distinguished Name", "Managed"],
            Rows = s.Items.Select(i => (IReadOnlyList<string>)[i.Name, i.Domain, i.Dn, i.IsManaged.ToString()]).ToList(),
            Error = s.Error
        };

        // AD user detail including Description (Name / Distinguished Name / Description).
        ReportTable? UserDetailWithDescription(ADUserAccountDetailSummary s) => new()
        {
            Columns = ["Name", "Distinguished Name", "Description"],
            Rows = s.Items.Select(i => (IReadOnlyList<string>)[i.Name, i.Dn, i.Description]).ToList(),
            Error = s.Error
        };

        // AD hybrid user detail including the correlated Entra object id (Name / Domain / Distinguished Name / Synced To).
        ReportTable? UserDetailSynced(ADUserAccountDetailSummary s) => new()
        {
            Columns = ["Name", "Domain", "Distinguished Name", "Synced To"],
            Rows = s.Items.Select(i => (IReadOnlyList<string>)[i.Name, i.Domain, i.Dn, i.SyncedIdentity]).ToList(),
            Error = s.Error
        };

        // Governance-style detail summaries (Name / Domain / Distinguished Name).
        ReportTable? GovDetail(GovernanceKpiSummary s) => new()
        {
            Columns = ["Name", "Domain", "Distinguished Name"],
            Rows = s.Items.Select(i => (IReadOnlyList<string>)[i.Name, i.Domain, i.Dn]).ToList(),
            Error = s.Error
        };

        // Privileged group membership (Name / Domain / Membership Type / Distinguished Name).

        // AD group detail (Name / Direct / Indirect / Distinguished Name).

        // Entra user-account detail (Name / Tenant / Distinguished Name / Enabled).
        ReportTable? EntraUserDetail(EntraUserDetailSummary s) => new()
        {
            Columns = ["Name", "Tenant", "Distinguished Name", "Enabled"],
            Rows = s.Items.Select(i => (IReadOnlyList<string>)[i.Name, i.Tenant, i.Dn, i.Enabled.ToString()]).ToList(),
            Error = s.Error
        };

        // Entra user-account detail including a Managed column (Name / Tenant / Distinguished Name / Enabled / Managed).
        ReportTable? EntraUserDetailManaged(EntraUserDetailSummary s) => new()
        {
            Columns = ["Name", "Tenant", "Distinguished Name", "Enabled", "Managed"],
            Rows = s.Items.Select(i => (IReadOnlyList<string>)[i.Name, i.Tenant, i.Dn, i.Enabled.ToString(), i.IsManaged.ToString()]).ToList(),
            Error = s.Error
        };

        // Entra hybrid user-account detail, adds the Synced From column (source directory).
        ReportTable? EntraUserDetailSynced(EntraUserDetailSummary s) => new()
        {
            Columns = ["Name", "Tenant", "Distinguished Name", "Enabled", "Synced From"],
            Rows = s.Items.Select(i => (IReadOnlyList<string>)[i.Name, i.Tenant, i.Dn, i.Enabled.ToString(), i.SyncedIdentity]).ToList(),
            Error = s.Error
        };

        // Entra external user-account detail, adds the resolved Home Tenant column.
        ReportTable? EntraExternalUserDetail(EntraUserDetailSummary s) => new()
        {
            Columns = ["Name", "Tenant", "Home Tenant", "Distinguished Name", "Enabled"],
            Rows = s.Items.Select(i => (IReadOnlyList<string>)[i.Name, i.Tenant, i.HomeTenant, i.Dn, i.Enabled.ToString()]).ToList(),
            Error = s.Error
        };

        // Entra group detail (Name / Tenant / Distinguished Name).
        ReportTable? EntraGroupDetail(EntraGroupDetailSummary s) => new()
        {
            Columns = ["Name", "Tenant", "Distinguished Name"],
            Rows = s.Items.Select(i => (IReadOnlyList<string>)[i.Name, i.Tenant, i.Dn]).ToList(),
            Error = s.Error
        };

        return kpiKey switch
        {
            // AD User Accounts category (derived detail lists)
            "EnabledUsers" => UserDetailManaged(EnabledUsers),
            "DisabledUsers" => UserDetailManaged(DisabledUsers),
            "ManagedEnabledUsers" => UserDetailManaged(new ADUserAccountDetailSummary { Items = EnabledUsers.Items.Where(i => i.IsManaged).ToList(), TotalCount = EnabledUsers.Items.Count(i => i.IsManaged), Error = EnabledUsers.Error }),
            "HybridUsers" => UserDetailSynced(HybridUsers),
            "OnPremOnlyUsers" => UserDetail(OnPremOnlyUsers),
            "MustChangePassword" => UserDetail(MustChangePassword),
            "StalePasswords" => UserDetail(StalePasswords),
            "PasswordNotRequired" => UserDetail(PasswordNotRequired),
            "SmartCardRequired" => UserDetail(SmartCardRequired),
            "CannotChangePassword" => UserDetail(CannotChangePassword),
            "NoKerberosPreauth" => UserDetail(NoKerberosPreauth),
            "UserReversibleEncryption" => UserDetail(UserReversibleEncryption),
            "SensitiveCannotDelegate" => UserDetail(SensitiveCannotDelegate),
            "TrustedForDelegation" => UserDetail(TrustedForDelegation),
            "SpnUserAccounts" => UserDetail(SpnUserAccounts),
            "StaleUsers" => UserDetail(StaleUsers),
            "UseDesEncryption" => UserDetail(UseDesEncryption),
            "DeprovisionedUsers" => UserDetailWithDescription(DeprovisionedUsers),
            "PasswordNeverExpires" => UserDetail(PasswordNeverExpires),
            "NeverLoggedIn" => UserDetail(NeverLoggedIn),
            "ExpiredUsers" => UserDetail(ExpiredUsers),
            "AdminCount" => UserDetail(AdminCount),
            "ExpiringUsers" => new ReportTable
            {
                Columns = ["Name", "Domain", "Expiry Date", "Days Until Expiry"],
                Rows = ExpiringUsers.Items.Select(i => (IReadOnlyList<string>)
                    [i.Name, i.Domain, i.ExpiryDate.ToString("yyyy-MM-dd"), i.DaysUntilExpiry.ToString()]).ToList(),
                Error = ExpiringUsers.Error
            },

            // Entra User Accounts category (derived from Entra user objects)
            "EntraEnabledUsers" => EntraUserDetailManaged(EntraTotals.EntraUsers(enabled: true)),
            "EntraDisabledUsers" => EntraUserDetailManaged(EntraTotals.EntraUsers(enabled: false)),
            "EntraManagedUsers" => EntraUserDetailManaged(new EntraUserDetailSummary { Items = EntraTotals.EntraUsers(enabled: true).Items.Where(i => i.IsManaged).ToList(), Error = EntraTotals.Error }),
            "EntraNoManagerUser" => EntraUserDetail(EntraTotals.EntraUsers(noManager: true)),
            "EntraGuestUsers" => EntraUserDetail(EntraTotals.GuestUsers()),
            "EntraInternalUsers" => EntraUserDetail(EntraTotals.EntraUsersByOrigin(external: false)),
            "EntraExternalUsers" => EntraExternalUserDetail(EntraTotals.EntraUsersByOrigin(external: true)),
            "EntraHybridUsers" => EntraUserDetailSynced(EntraTotals.EntraUsers(onPremSynced: true)),
            "EntraCloudOnlyUsers" => EntraUserDetail(EntraTotals.EntraUsers(onPremSynced: false)),

            // Entra Groups category (derived from Entra group objects)
            "EntraDistributionGroups" => EntraGroupDetail(EntraTotals.EntraObjectsOf(EntraObjectType.DistributionGroup)),
            "EntraDynamicDistributionGroups" => EntraGroupDetail(EntraTotals.EntraObjectsOf(EntraObjectType.DynamicDistributionGroup)),
            "EntraMicrosoft365Groups" => EntraGroupDetail(EntraTotals.EntraObjectsOf(EntraObjectType.Microsoft365Group)),
            "EntraSecurityGroups" => EntraGroupDetail(EntraTotals.EntraObjectsOf(EntraObjectType.SecurityGroup)),
            "EntraEmptyGroups" => EntraGroupDetail(EntraTotals.EntraEmptyGroups()),
            "EntraNoGroupOwner" => EntraGroupDetail(EntraTotals.EntraNoGroupOwnerGroups()),
            "EntraGuestContainingGroups" => EntraGroupDetail(EntraTotals.EntraGuestContainingGroups()),
            "EntraPublicGroups" => EntraGroupDetail(EntraTotals.EntraPublicGroups()),
            "EntraOnPremSyncedGroups" => EntraGroupDetail(EntraTotals.EntraOnPremSyncedGroups()),
            "EntraSingleOwnerGroups" => EntraGroupDetail(EntraTotals.EntraSingleOwnerGroups()),
            "EntraLargeGroups" => EntraGroupDetail(EntraTotals.EntraLargeGroups(EntraLargeGroupMemberThreshold)),

            // AD Governance category
            "NoManagerUser" => GovDetail(NoManagerUser),
            "ReversibleEncryption" => GovDetail(ReversibleEncryption),
            "CircularGroupNesting" => GovDetail(CircularGroupNesting),

            // Privileged groups

            // AD Groups category

            // Infrastructure
            "DomainControllers" => new ReportTable
            {
                Columns = ["Name", "Domain", "Site", "Distinguished Name"],
                Rows = DomainControllers.Items.Select(i => (IReadOnlyList<string>)[i.Name, i.Domain, i.SiteName, i.Dn]).ToList(),
                Error = DomainControllers.Error
            },

            // Computers category (OS breakdown detail)
            "ComputerClients" => ComputerDetail(ComputerClients),
            "UnconstrainedComputers" => ComputerDetail(UnconstrainedComputers),
            "ComputerServers" => ComputerDetail(ComputerServers),
            "WinServer2008R2" => ComputerDetail(WinServer2008R2),
            "WinServer2012R2" => ComputerDetail(WinServer2012R2),
            "WinServer2016" => ComputerDetail(WinServer2016),
            "WinServer2019" => ComputerDetail(WinServer2019),
            "WinServer2022" => ComputerDetail(WinServer2022),
            "WinServer2025" => ComputerDetail(WinServer2025),
            "ServerOther" => ComputerDetail(ServerOther),
            "Win7" => ComputerDetail(Win7),
            "Win81" => ComputerDetail(Win81),
            "Win10_22H2" => ComputerDetail(Win10_22H2),
            "Win11_22H2" => ComputerDetail(Win11_22H2),
            "Win11_23H2" => ComputerDetail(Win11_23H2),
            "Win11Enterprise" => ComputerDetail(Win11Enterprise),
            "Win11Pro" => ComputerDetail(Win11Pro),
            "ClientsOther" => ComputerDetail(ClientsOther),
            "EnabledComputers" => ComputerDetail(EnabledComputers),
            "DisabledComputers" => ComputerDetail(DisabledComputers),
            "StaleComputers" => ComputerDetail(StaleComputers),
            "NeverLoggedOnComputers" => ComputerDetail(NeverLoggedOnComputers),

            // AR Configuration
            "Domains" => new ReportTable
            {
                Columns = ["Name", "DNS Name", "Distinguished Name"],
                Rows = Domains.Items.Select(i => (IReadOnlyList<string>)[i.Name, i.DnsName, i.Dn]).ToList(),
                Error = Domains.Error
            },
            "Servers" => new ReportTable
            {
                Columns = ["Server Name", "Version"],
                Rows = Servers.Items.Select(i => (IReadOnlyList<string>)[i.ServerName, i.Version]).ToList(),
                Error = Servers.Error
            },
            "DynamicGroups" => new ReportTable
            {
                Columns = ["Name", "Distinguished Name"],
                Rows = DynamicGroups.Items.Select(i => (IReadOnlyList<string>)[i.Name, i.Dn]).ToList(),
                Error = DynamicGroups.Error
            },
            "ConfigDatabases" => new ReportTable
            {
                Columns = ["SQL Alias", "Database Name", "Database Type", "Replication Support", "Replication Role"],
                Rows = ConfigDatabases.Items.Select(i => (IReadOnlyList<string>)[i.SqlAlias, i.DatabaseName, i.DatabaseType, i.ReplicationSupport, i.ReplicationRole.ToString()]).ToList(),
                Error = ConfigDatabases.Error
            },
            "GroupFamilies" => ArNameDnDetail(GroupFamilies.Items.Select(i => (i.Name, i.Dn)), GroupFamilies.Error),

            _ when ExchangeKpis.TryGetValue(kpiKey, out var ex) => ExchangeDetail(ex),

            _ => null
        };

        // Exchange KPIs are collected data-driven into ExchangeKpis (keyed by KpiInfo.Key). Permission
        // KPIs (Send As, Full Access, Send on Behalf) also carry resolved trustees.
        static ReportTable ExchangeDetail(GovernanceKpiSummary s)
        {
            var items = s.Items;
            var hasTrustee = items.Any(i => !string.IsNullOrEmpty(i.Trustee));
            return new ReportTable
            {
                Columns = hasTrustee ? ["Name", "Domain", "Trustee", "Distinguished Name"] : ["Name", "Domain", "Distinguished Name"],
                Rows = items.Select(i => hasTrustee
                    ? (IReadOnlyList<string>)[i.Name, i.Domain, i.Trustee, i.Dn]
                    : (IReadOnlyList<string>)[i.Name, i.Domain, i.Dn]).ToList(),
                Error = s.Error
            };
        }

        static ReportTable ArNameDnDetail(IEnumerable<(string Name, string Dn)> items, string? error) => new()
        {
            Columns = ["Name", "Distinguished Name"],
            Rows = items.Select(i => (IReadOnlyList<string>)[i.Name, i.Dn]).ToList(),
            Error = error
        };

        static ReportTable ArTemplateDetail(AccessTemplateSummary s) => new()
        {
            Columns = ["Name", "Container", "Built-in", "Distinguished Name"],
            Rows = s.Items.Select(i => (IReadOnlyList<string>)[i.Name, i.Parent, i.IsBuiltIn.ToString(), i.Dn]).ToList(),
            Error = s.Error
        };

        static ReportTable ArPolicyDetail(PolicyObjectSummary s) => new()
        {
            Columns = ["Name", "Rules", "Built-in", "Distinguished Name"],
            Rows = s.Items.Select(i => (IReadOnlyList<string>)[i.Name, i.RuleCount.ToString(), i.IsBuiltIn.ToString(), i.Dn]).ToList(),
            Error = s.Error
        };
    }

    private static ReportTable ComputerDetail(ComputerBreakdownSummary s) => new()
    {
        Columns = ["Name", "Domain", "Operating System", "Distinguished Name"],
        Rows = s.Items.Select(i => (IReadOnlyList<string>)
            [i.Name, i.Domain, string.IsNullOrEmpty(i.FriendlyOSName) ? i.OperatingSystem : i.FriendlyOSName, i.Dn]).ToList(),
        Error = s.Error
    };
}
