using System.Text.Json;
using ActiveRoles.Dashboard.Collection;
using ActiveRoles.Dashboard.Connector;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Definitions;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Sources.AdLds;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Services;

/// <summary>
/// The caller's resolved dashboard identity: Active Roles admin flag, dashboard role and the
/// effective permission set carried by that role.
/// </summary>
public sealed class DashboardAccess
{
    public bool IsActiveRolesAdmin { get; init; }
    public DashboardRole Role { get; init; } = DashboardRole.User;
    public IReadOnlySet<DashboardPermission> Permissions { get; init; } = new HashSet<DashboardPermission>();

    public bool HasPermission(DashboardPermission permission) => Permissions.Contains(permission);

    /// <summary>See <c>DashboardPageModel.UsesFullVisibility</c>.</summary>
    public bool UsesFullVisibility =>
        IsActiveRolesAdmin || !HasPermission(DashboardPermission.UseDelegatedPermissionsForVisibility);
}

/// <summary>The available and effective (resolved) segment selections for every dimension.</summary>
public sealed class SegmentSelectionView
{
    public IReadOnlyList<string> AvailableDomains { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> SelectedDomains { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> AvailableTenants { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> SelectedTenants { get; init; } = Array.Empty<string>();
    /// <summary>AD LDS partitions in the viewer's overview, identified by <see cref="AdLdsOverviewPartition.Id"/>.</summary>
    public IReadOnlyList<AdLdsOverviewPartition> AvailablePartitions { get; init; } = Array.Empty<AdLdsOverviewPartition>();
    public IReadOnlyList<string> SelectedPartitions { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Shared dashboard data/permission/segment logic used by both the Razor
/// <c>DashboardPageModel</c> and the <c>DashboardController</c> REST API, so the two hosts share a
/// single implementation of directory-facts resolution, per-user summary loading/caching,
/// Exchange/Licensing gating and segment filtering.
/// </summary>
public sealed class DashboardDataService
{
    private readonly ActiveRolesService _arService;
    private readonly UserSettingsService _userSettingsService;
    private readonly IOptionsMonitor<ActiveRolesConfig> _arConfig;
    private readonly DashboardCacheHolder _cache;
    private readonly PerUserDashboardFilter _perUserFilter;
    private readonly ServiceAccountTokenProvider _serviceAccountTokens;
    private readonly ArPermissionModelService _permissionModelService;
    private readonly PerUserSummaryCache _userSummaryCache;
    private readonly RoleService _roleService;
    private readonly DirectoryFactsResolver _directoryFacts;
    private readonly DefinitionKpiCalculator? _kpiCalculator;

    public DashboardDataService(
        ActiveRolesService arService,
        UserSettingsService userSettingsService,
        IOptionsMonitor<ActiveRolesConfig> arConfig,
        DashboardCacheHolder cache,
        PerUserDashboardFilter perUserFilter,
        ServiceAccountTokenProvider serviceAccountTokens,
        ArPermissionModelService permissionModelService,
        PerUserSummaryCache userSummaryCache,
        RoleService roleService,
        DirectoryFactsResolver directoryFacts,
        DefinitionKpiCalculator? kpiCalculator = null)
    {
        _arService = arService;
        _userSettingsService = userSettingsService;
        _arConfig = arConfig;
        _cache = cache;
        _perUserFilter = perUserFilter;
        _serviceAccountTokens = serviceAccountTokens;
        _permissionModelService = permissionModelService;
        _userSummaryCache = userSummaryCache;
        _roleService = roleService;
        _directoryFacts = directoryFacts;
        _kpiCalculator = kpiCalculator;
    }

    private static string UserKey(HttpContext http) => http.User.Identity?.Name ?? string.Empty;

    private sealed record CachedViewerSidSet(string Username, string[] Sids,
        bool UniqueUserSearchResult, bool TokenGroupsResponseWellFormed,
        string? DistinguishedName = null, string[]? PrincipalDns = null, bool PrincipalDnsComplete = false);

    private const string ViewerSidsSessionKey = "ViewerSidsV3";
    private const string PreviousViewerSidsSessionKey = "ViewerSidsV2";
    private const string LegacyViewerSidsSessionKey = "ViewerSids";

    public static string? GetAccessToken(HttpContext http) => http.Session.GetString("AccessToken");

    public static void ClearViewerSidSet(ISession session)
    {
        session.Remove(ViewerSidsSessionKey);
        session.Remove(PreviousViewerSidsSessionKey);
        session.Remove(LegacyViewerSidsSessionKey);
    }

    public string? GetCachedSummaryJson(HttpContext http) => _userSummaryCache.GetSummary(UserKey(http));

    /// <summary>
    /// Resolves the admin flag and dashboard role. Directory facts are evaluated once at login and
    /// again after a superset rebuild: the session values are preferred while they match the
    /// current directory-facts epoch, otherwise they are re-evaluated once and re-cached.
    /// </summary>
    public async Task<DashboardAccess> ResolveAccessAsync(HttpContext http, string token)
    {
        var username = UserKey(http);
        var currentEpoch = _directoryFacts.CurrentEpoch;
        var sessionEpoch = http.Session.GetString("DirectoryFactsEpoch");
        var sessionAdmin = http.Session.GetString("IsActiveRolesAdmin");
        var sessionRole = http.Session.GetString("DashboardRole");

        bool isAdmin;
        DashboardRole role;
        if (sessionEpoch == currentEpoch.ToString()
            && sessionAdmin != null
            && sessionRole != null
            && Enum.TryParse(sessionRole, out DashboardRole parsedRole))
        {
            isAdmin = bool.TryParse(sessionAdmin, out var val) && val;
            role = parsedRole;
        }
        else
        {
            var facts = await _directoryFacts.ResolveAsync(token, username);
            isAdmin = facts.IsActiveRolesAdmin;
            role = facts.Role;

            http.Session.SetString("IsActiveRolesAdmin", facts.IsActiveRolesAdmin.ToString());
            http.Session.SetString("DashboardRole", facts.Role.ToString());
            http.Session.SetString("DirectoryFactsEpoch", facts.Epoch.ToString());
        }

        return new DashboardAccess
        {
            IsActiveRolesAdmin = isAdmin,
            Role = role,
            Permissions = _roleService.GetPermissions(role)
        };
    }

    /// <summary>
    /// Resolves the current viewer's SID set via the service-account token, cached in session.
    /// Returns null for AR admins and when the permission model/service account is unavailable.
    /// </summary>
    public async Task<UserSidSet?> GetViewerSidSetAsync(HttpContext http, DashboardAccess access, CancellationToken ct = default)
    {
        if (access.IsActiveRolesAdmin)
            return null;

        var username = UserKey(http);
        if (string.IsNullOrWhiteSpace(username))
            return null;

        var cached = http.Session.GetString(ViewerSidsSessionKey);
        if (cached != null)
        {
            var stored = JsonSerializer.Deserialize<CachedViewerSidSet>(cached)
                ?? throw new InvalidDataException("The cached viewer SID set is invalid.");
            if (string.Equals(stored.Username, username, StringComparison.OrdinalIgnoreCase))
            {
                var set = new UserSidSet
                {
                    Username = username,
                    UniqueUserSearchResult = stored.UniqueUserSearchResult,
                    TokenGroupsResponseWellFormed = stored.TokenGroupsResponseWellFormed,
                    DistinguishedName = stored.DistinguishedName ?? string.Empty,
                    PrincipalDnsComplete = stored.PrincipalDnsComplete && stored.PrincipalDns is not null
                };
                set.Sids.UnionWith(stored.Sids);
                set.PrincipalDns.UnionWith(stored.PrincipalDns ?? []);
                return set;
            }
        }
        else if (http.Session.GetString(LegacyViewerSidsSessionKey) is { } legacy)
        {
            var sids = JsonSerializer.Deserialize<string[]>(legacy) ?? Array.Empty<string>();
            var set = new UserSidSet { Username = username };
            set.Sids.UnionWith(sids);
            return set;
        }

        var serviceToken = await _serviceAccountTokens.GetTokenAsync(ct);
        if (string.IsNullOrEmpty(serviceToken))
            return null;

        var resolved = await _permissionModelService.ResolveUserSidSetAsync(serviceToken, username, ct);
        var payload = new CachedViewerSidSet(username, resolved.Sids.ToArray(),
            resolved.UniqueUserSearchResult, resolved.TokenGroupsResponseWellFormed,
            resolved.DistinguishedName, resolved.PrincipalDns.ToArray(), resolved.PrincipalDnsComplete);
        http.Session.SetString(ViewerSidsSessionKey, JsonSerializer.Serialize(payload));
        return resolved;
    }

    /// <summary>See <c>DashboardPageModel.CanViewLicensingAsync</c>.</summary>
    public async Task<bool> CanViewLicensingAsync(HttpContext http, DashboardAccess access, CancellationToken ct = default)
    {
        if (access.HasPermission(DashboardPermission.ViewLicensingDashboard))
            return true;

        if (access.UsesFullVisibility)
            return true;

        var model = _cache.PermissionModel;
        var viewer = await GetViewerSidSetAsync(http, access, ct);
        return viewer is not null && model.GrantsLicensingVisibility(viewer);
    }

    /// <summary>See <c>DashboardPageModel.CanViewExchangeAsync</c>.</summary>
    public async Task<bool> CanViewExchangeAsync(HttpContext http, DashboardAccess access, CancellationToken ct = default)
    {
        var token = GetAccessToken(http);
        if (string.IsNullOrEmpty(token))
            return false;

        bool deployed;
        var cachedDeployed = _userSummaryCache.GetExchangeDeployed();
        if (cachedDeployed is bool knownDeployed)
        {
            deployed = knownDeployed;
        }
        else
        {
            deployed = await _arService.IsExchangeDeployedAsync(token);
            _userSummaryCache.SetExchangeDeployed(deployed);
        }

        if (!deployed)
            return false;

        if (access.HasPermission(DashboardPermission.ViewExchangeDashboard))
            return true;

        if (access.UsesFullVisibility)
            return true;

        var cachedMember = http.Session.GetString("IsExchangeAdmin");
        if (cachedMember != null)
            return bool.TryParse(cachedMember, out var v) && v;

        var username = UserKey(http);
        var isMember = !string.IsNullOrEmpty(username)
            && await _arService.IsUserExchangeAdminAsync(token, username);
        http.Session.SetString("IsExchangeAdmin", isMember.ToString());
        return isMember;
    }

    /// <summary>
    /// Returns the AD LDS inventory from the published service-account superset. Full-visibility
    /// roles (which also need <see cref="DashboardPermission.ViewAdLdsDashboard"/>) receive it
    /// unchanged; delegated viewers receive the projection allowed by their own Active Roles
    /// delegation. There is no on-demand collection: a missing superset is reported as an error.
    /// </summary>
    public async Task<AdLdsInventory> LoadAdLdsInventoryAsync(HttpContext http, DashboardAccess access)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(access);
        if (!CanRequestAdLdsInventory(access))
            throw new UnauthorizedAccessException("Full-visibility AD LDS inventory requires dashboard permission.");

        var snapshot = _cache.Current;
        if (snapshot is null)
            return new AdLdsInventory([], "The dashboard superset has not been collected yet.");
        if (snapshot.AdLdsInventory is not { } inventory)
            return new AdLdsInventory([], "AD LDS inventory is not available in the dashboard superset.");
        if (access.UsesFullVisibility)
            return inventory;

        var viewer = await GetViewerSidSetAsync(http, access, http.RequestAborted)
            ?? throw new InvalidOperationException("Cannot load delegated AD LDS inventory without a resolved viewer identity.");
        return AdLdsVisibility.Filter(inventory, viewer, snapshot.PermissionModel);
    }

    /// <summary>Full-visibility roles need the AD LDS permission; delegated viewers are filtered instead.</summary>
    public static bool CanRequestAdLdsInventory(DashboardAccess access) =>
        !access.UsesFullVisibility || access.HasPermission(DashboardPermission.ViewAdLdsDashboard);

    /// <summary>
    /// Live partition discovery for AD LDS diagnostics only, using the same fail-closed
    /// full-visibility gate as instance resolution.
    /// </summary>
    public async Task<AdLdsDiscoveryResult> LoadAdLdsPartitionsAsync(HttpContext http, DashboardAccess access) =>
        await _arService.GetAdLdsPartitionsAsync(await GetAdLdsTokenAsync(http, access));

    /// <summary>
    /// Resolves replica references for authorized AD LDS diagnostics. Callers must supply only
    /// references from fresh authorized discovery, never references supplied by a client.
    /// </summary>
    public async Task<IReadOnlyList<AdLdsInstance>> LoadAdLdsInstancesAsync(HttpContext http, DashboardAccess access,
        IReadOnlyCollection<AdLdsPartitionReference> partitions)
    {
        if (!access.HasPermission(DashboardPermission.RunAdLdsPerformanceTests))
            throw new UnauthorizedAccessException("AD LDS diagnostics require performance-test permission.");
        var token = await GetAdLdsTokenAsync(http, access);
        return await _arService.GetAdLdsInstancesAsync(token, partitions);
    }

    private async Task<string> GetAdLdsTokenAsync(HttpContext http, DashboardAccess access)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(access);
        if (!access.UsesFullVisibility || !access.HasPermission(DashboardPermission.ViewAdLdsDashboard))
            throw new UnauthorizedAccessException("AD LDS diagnostics require full visibility and dashboard permission.");

        var token = GetAccessToken(http);
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("An Active Roles session token is required to load AD LDS inventory.");
        return access.IsActiveRolesAdmin ? token : await _serviceAccountTokens.GetTokenAsync(http.RequestAborted);
    }

    /// <summary>
    /// Loads the FULL (permission-scoped, UNFILTERED) dashboard summary from the shared superset
    /// (or a direct per-user query when the cache is cold), and caches it plus the derived overview
    /// totals per user. The caller applies the active segment filter afterwards.
    /// </summary>
    public async Task<DashboardSummary> LoadFullSummaryAsync(HttpContext http, string token, DashboardAccess access, KpiSettings kpiSettings)
    {
        var key = UserKey(http);
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("Cannot load a dashboard summary without a viewer identity.");

        DashboardSummary summary;
        var snapshot = _cache.Current;
        if (snapshot is null)
        {
            var fallbackSettings = _userSettingsService.Load(key);
            summary = await _arService.GetDashboardSummaryAsync(token, kpiSettings, fallbackSettings);
            summary.ExchangeVisible = await CanViewExchangeAsync(http, access, http.RequestAborted);
        }
        else
        {
            var superset = snapshot.Summary;
            var model = snapshot.PermissionModel;
            if (access.UsesFullVisibility)
            {
                // Per-viewer copy: viewer flags, segment filtering and re-evaluation must never
                // change the shared superset served to other viewers.
                summary = superset.CopyForViewer();
                summary.LicensingVisible = true;
                if (!CanRequestAdLdsInventory(access))
                    WithoutAdLdsTotals(summary);
            }
            else
            {
                var viewer = await GetViewerSidSetAsync(http, access, http.RequestAborted)
                    ?? throw new InvalidOperationException("Cannot load a delegated dashboard summary without a resolved viewer identity.");
                summary = _perUserFilter.Filter(superset, viewer, model, DelegatedAdLdsTotals(snapshot.AdLdsInventory, viewer, model));
                summary.LicensingVisible = access.HasPermission(DashboardPermission.ViewLicensingDashboard)
                    || model.GrantsLicensingVisibility(viewer);
            }

            summary.ExchangeVisible = await CanViewExchangeAsync(http, access, http.RequestAborted);
        }

        _userSummaryCache.SetSummary(key, JsonSerializer.Serialize(summary.ToSessionCacheSafe()));
        _userSummaryCache.SetOverview(key, JsonSerializer.Serialize(new OverviewTotalsCache
        {
            ADUserAccounts = summary.ADUserAccounts,
            ADGroups = summary.ADGroups.WithoutMemberPayload(),
            Computers = summary.Computers,
            EntraTotals = summary.EntraTotals,
            AdLdsTotals = summary.AdLdsTotals
        }));

        return summary;
    }

    /// <summary>
    /// Removes AD LDS from a full-visibility viewer without the AD LDS dashboard permission and
    /// refreshes only the AD LDS hidden KPIs and the composites built on them.
    /// </summary>
    private void WithoutAdLdsTotals(DashboardSummary summary)
    {
        summary.AdLdsTotals = new AdLdsOverviewTotals();
        var context = DefinitionKpiCalculator.CreateContext(_arConfig.CurrentValue, DateTimeOffset.UtcNow, summary.ExcludeFromManagementLinkDns);
        _kpiCalculator?.Refresh(summary, context, summary.AdLdsTotals.ToDatasets(), AdLdsOverviewTotals.KpiIds);
    }

    /// <summary>
    /// AD LDS overview counts limited to the delegated viewer's visible objects. Missing or
    /// unusable visibility evidence leaves AD LDS out of the overview instead of failing it.
    /// </summary>
    private static AdLdsOverviewTotals DelegatedAdLdsTotals(AdLdsInventory? inventory, UserSidSet viewer, ArPermissionModel model)
    {
        if (inventory is null)
            return new AdLdsOverviewTotals { Error = "AD LDS inventory is not available in the dashboard superset." };
        try
        {
            return AdLdsKpiProjection.CreateOverviewTotals(AdLdsVisibility.Filter(inventory, viewer, model));
        }
        catch (InvalidOperationException ex)
        {
            return new AdLdsOverviewTotals { Error = ex.Message };
        }
    }

    /// <summary>
    /// True when a cached summary still reports Entra membership as pending but the shared
    /// collector has since finished, so the summary should be rebuilt from the superset.
    /// </summary>
    public bool ShouldReconcileMembership(DashboardSummary? summary)
    {
        var totals = summary?.EntraTotals;
        if (totals is null || !totals.MembershipDataPending)
            return false;

        var supersetTotals = _cache.Current?.Summary?.EntraTotals;
        return !_cache.MembershipLoading && supersetTotals is not null && supersetTotals.MembershipLoaded;
    }

    public void ClearCachedSummary(HttpContext http) => _userSummaryCache.Clear(UserKey(http));

    /// <summary>
    /// Main-dashboard load flow (mirrors <c>IndexModel.OnGetAsync</c>): prefer the warm per-user
    /// cache (reconciling pending Entra membership against a completed superset), otherwise load
    /// and cache the full summary. Returns the UNFILTERED summary.
    /// </summary>
    public async Task<DashboardSummary> LoadIndexSummaryAsync(HttpContext http, string token, DashboardAccess access, KpiSettings kpiSettings)
    {
        var cachedSummary = _userSummaryCache.GetSummaryModel(UserKey(http));
        if (cachedSummary != null)
        {
            if (!ShouldReconcileMembership(cachedSummary))
                return cachedSummary;

            ClearCachedSummary(http);
        }

        return await LoadFullSummaryAsync(http, token, access, kpiSettings);
    }

    /// <summary>
    /// Returns the summary with the session's active segment filter applied and KPIs re-evaluated,
    /// reusing an in-memory copy while the per-user cache entry and the filter are unchanged. The
    /// result may be shared between requests and must be treated as read-only.
    /// </summary>
    public async Task<DashboardSummary> LoadFilteredSummaryAsync(HttpContext http, string token, DashboardAccess access, KpiSettings kpiSettings)
    {
        var user = UserKey(http);
        var filterKey = http.Session.GetString(SegmentFilterSession.SessionKey) ?? string.Empty;
        var json = _userSummaryCache.GetSummary(user);
        if (json is not null
            && _userSummaryCache.GetFilteredSummary(user, json, filterKey) is { } cached
            && !ShouldReconcileMembership(cached))
            return cached;

        var summary = await LoadIndexSummaryAsync(http, token, access, kpiSettings);
        ApplyActiveSegmentFilter(http, summary);

        var source = _userSummaryCache.GetSummary(user);
        if (source is not null)
            _userSummaryCache.SetFilteredSummary(user, source, filterKey, summary);
        return summary;
    }

    /// <summary>
    /// Applies the session's active segment filter to <paramref name="summary"/> (in place),
    /// capturing available segments from the UNFILTERED summary first.
    /// </summary>
    public SegmentSelectionView ApplyActiveSegmentFilter(HttpContext http, DashboardSummary summary, string? onlyKpiId = null)
    {
        var filter = SegmentFilterSession.Get(http.Session);

        var availableDomains = summary.GetAdDomains();
        var availableTenants = summary.EntraTotals.Tenants
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var availablePartitions = (summary.AdLdsTotals?.Partitions ?? [])
            .OrderBy(p => p.DisplayName ?? p.NamingContext, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.ConfigurationNamingContext, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var view = new SegmentSelectionView
        {
            AvailableDomains = availableDomains,
            AvailableTenants = availableTenants,
            AvailablePartitions = availablePartitions,
            SelectedDomains = filter.DomainSelection.Resolve(availableDomains),
            SelectedTenants = filter.TenantSelection.Resolve(availableTenants),
            SelectedPartitions = filter.PartitionSelection.Resolve(availablePartitions.Select(p => p.Id))
        };

        summary.ApplySegmentFilter(filter);
        var context = DefinitionKpiCalculator.CreateContext(_arConfig.CurrentValue, DateTimeOffset.UtcNow, summary.ExcludeFromManagementLinkDns);
        if (onlyKpiId is null)
            _kpiCalculator?.Reevaluate(summary, context);
        else
            _kpiCalculator?.Reevaluate(summary, context, onlyKpiId);
        return view;
    }

    /// <summary>
    /// Persists a segment selection for one dimension ("Domain", "Tenant" or "Partition") to
    /// session, preserving the others. Names are stored raw; an empty selection is stored as an
    /// explicit "none".
    /// </summary>
    public SegmentFilterState SetSegmentFilter(HttpContext http, string dimension, IEnumerable<string>? segments)
    {
        var state = SegmentFilterSession.Get(http.Session);
        var selected = (segments ?? Enumerable.Empty<string>())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        switch (dimension)
        {
            case "Domain":
                state.Domains = selected;
                break;
            case "Tenant":
                state.Tenants = selected;
                break;
            case "Partition":
                state.Partitions = selected;
                break;
        }

        SegmentFilterSession.Set(http.Session, state);
        return state;
    }
}
