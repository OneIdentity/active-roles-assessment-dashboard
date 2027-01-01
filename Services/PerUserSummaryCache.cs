using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using Microsoft.Extensions.Caching.Memory;

namespace ActiveRoles.Dashboard.Services;

/// <summary>
/// Per-user, server-side (in-process) cache for the two large dashboard blobs that used to be
/// stored in ASP.NET Core Session: the full per-user <c>DashboardSummary</c> and the lighter
/// <c>OverviewTotals</c>. Keeping these in Session made the session entry too large to round-trip
/// reliably, which caused the whole session (including the auth token) to be dropped on
/// navigation and signed users out. Session now holds only small keys; these bulky, already
/// permission-scoped projections live here instead.
///
/// Values are stored as JSON strings so the copy-semantics match the previous Session behaviour
/// exactly (deserialize yields a fresh object, never an alias of the shared superset snapshot).
/// Entries are keyed by the authenticated username and use a sliding expiration aligned with the
/// session idle timeout, so an idle user's entry simply rebuilds from the shared superset on the
/// next request rather than causing a sign-out.
///
/// NOTE: like <see cref="DashboardCacheHolder"/>, this is an in-process store and assumes a
/// single application instance (no web farm).
/// </summary>
public sealed class PerUserSummaryCache
{
    private readonly IMemoryCache _cache;

    // Aligned with the session IdleTimeout (see AddSession in Program.cs).
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);

    // Monotonic "directory facts" epoch. Incremented whenever the shared superset is (re)published,
    // signalling that directory-derived per-user facts (the Active Roles admin flag and dashboard
    // role) may be stale and must be re-evaluated. Cached admin/role values carry the epoch at which
    // they were resolved and are treated as absent once the epoch advances. This gives O(1) global
    // invalidation across all users without enumerating cache keys.
    private long _directoryFactsEpoch;

    // Monotonic "user data" epoch. Incremented when a scheduled or manual superset rebuild is
    // published so every user's cached summary/overview projection is treated as absent and is
    // rebuilt from the new superset on next use (O(1), without enumerating cache keys).
    private long _userDataEpoch;

    public PerUserSummaryCache(IMemoryCache cache) => _cache = cache;

    /// <summary>
    /// Invalidates every user's cached summary and overview blobs. Called after a scheduled or
    /// manual superset rebuild (not the initial startup build, when no user data exists yet).
    /// </summary>
    public void InvalidateAllUserData() => Interlocked.Increment(ref _userDataEpoch);

    private long UserDataEpoch => Interlocked.Read(ref _userDataEpoch);

    /// <summary>
    /// The current directory-facts epoch. Callers that persist the admin flag / role elsewhere
    /// (e.g. in Session) should record this alongside the value and discard the value when the
    /// epoch no longer matches <see cref="DirectoryFactsEpoch"/>.
    /// </summary>
    public long DirectoryFactsEpoch => Interlocked.Read(ref _directoryFactsEpoch);

    /// <summary>
    /// Advances the directory-facts epoch, invalidating every user's cached admin flag and role so
    /// they are re-evaluated on next use. Called after a superset (re)build.
    /// </summary>
    public void InvalidateDirectoryFacts() => Interlocked.Increment(ref _directoryFactsEpoch);

    /// <summary>Gets the cached full dashboard summary JSON for the user, or null if absent.</summary>
    public string? GetSummary(string user) => Read(SummaryKey(user));

    /// <summary>
    /// Gets the cached full dashboard summary for the user, or null if absent. An entry that can
    /// no longer be deserialized is dropped (with the overview) so callers rebuild it from the
    /// shared superset instead of failing the request.
    /// </summary>
    public DashboardSummary? GetSummaryModel(string user)
    {
        var json = GetSummary(user);
        if (string.IsNullOrEmpty(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<DashboardSummary>(json) ?? new DashboardSummary();
        }
        catch (JsonException)
        {
            ClearUserData(user);
            return null;
        }
    }

    /// <summary>Stores the full dashboard summary JSON for the user.</summary>
    public void SetSummary(string user, string json) => Write(SummaryKey(user), json);

    /// <summary>
    /// Gets the segment-filtered, evaluated summary previously built from <paramref name="sourceJson"/>
    /// for <paramref name="filterKey"/>. Returns null once the source summary entry is replaced,
    /// cleared or invalidated, so the in-memory object never outlives the JSON it was built from.
    /// The returned instance is shared and must be treated as read-only.
    /// </summary>
    public DashboardSummary? GetFilteredSummary(string user, string sourceJson, string filterKey) =>
        _cache.TryGetValue(FilteredKey(user), out (string Source, string Filter, DashboardSummary Summary) e)
        && ReferenceEquals(e.Source, sourceJson) && e.Filter == filterKey ? e.Summary : null;

    /// <summary>Stores the segment-filtered, evaluated summary built from <paramref name="sourceJson"/>.</summary>
    public void SetFilteredSummary(string user, string sourceJson, string filterKey, DashboardSummary summary) =>
        _cache.Set(FilteredKey(user), (sourceJson, filterKey, summary), new MemoryCacheEntryOptions { SlidingExpiration = Lifetime });

    /// <summary>Gets the cached overview totals JSON for the user, or null if absent.</summary>
    public string? GetOverview(string user) => Read(OverviewKey(user));

    /// <summary>Stores the overview totals JSON for the user.</summary>
    public void SetOverview(string user, string json) => Write(OverviewKey(user), json);

    /// <summary>
    /// Gets the cached "is Active Roles administrator" flag for the user, or null if not yet
    /// resolved. Cached at app scope (not Session) so it survives logout/login and the directory
    /// membership check runs at most once per cache lifetime rather than on every login.
    /// </summary>
    public bool? GetAdmin(string user) => _cache.TryGetValue(AdminKey(user), out (long Epoch, bool Value) e) && e.Epoch == DirectoryFactsEpoch ? e.Value : null;

    /// <summary>Stores the resolved "is Active Roles administrator" flag for the user.</summary>
    public void SetAdmin(string user, bool isAdmin) =>
        _cache.Set(AdminKey(user), (DirectoryFactsEpoch, isAdmin), new MemoryCacheEntryOptions { SlidingExpiration = Lifetime });

    /// <summary>
    /// Gets the cached resolved dashboard role name for the user, or null if not yet resolved.
    /// Cached at app scope (not Session) alongside the admin flag so the role-group membership
    /// checks run at most once per cache lifetime rather than on every login.
    /// </summary>
    public string? GetRole(string user) => _cache.TryGetValue(RoleKey(user), out (long Epoch, string? Value) e) && e.Epoch == DirectoryFactsEpoch ? e.Value : null;

    /// <summary>Stores the resolved dashboard role name for the user.</summary>
    public void SetRole(string user, string role) =>
        _cache.Set(RoleKey(user), (DirectoryFactsEpoch, role), new MemoryCacheEntryOptions { SlidingExpiration = Lifetime });

    /// <summary>
    /// Gets the cached organization-wide "is Exchange deployed" flag, or null if not yet resolved.
    /// Cached at app scope (not per-user) since Exchange deployment is the same for every viewer.
    /// </summary>
    public bool? GetExchangeDeployed() => _cache.TryGetValue(ExchangeDeployedKey, out bool value) ? value : null;

    /// <summary>Stores the resolved organization-wide "is Exchange deployed" flag.</summary>
    public void SetExchangeDeployed(bool deployed) =>
        _cache.Set(ExchangeDeployedKey, deployed, new MemoryCacheEntryOptions { SlidingExpiration = Lifetime });

    /// <summary>Drops both cached blobs for the user (e.g. on an admin-triggered refresh).</summary>
    public void Clear(string user)
    {
        _cache.Remove(SummaryKey(user));
        _cache.Remove(OverviewKey(user));
        _cache.Remove(AdminKey(user));
        _cache.Remove(RoleKey(user));
    }

    /// <summary>
    /// Drops only the two large, permission-scoped data blobs (summary + overview) for the user,
    /// leaving the resolved directory facts (admin flag / role) intact. At login this allows
    /// role changes and refreshed delegated membership to take effect on the next projection.
    /// </summary>
    public void ClearUserData(string user)
    {
        _cache.Remove(SummaryKey(user));
        _cache.Remove(OverviewKey(user));
    }

    private const string ExchangeDeployedKey = "org-exchange-deployed";

    private string? Read(string key) =>
        _cache.TryGetValue(key, out (long Epoch, string Json) e) && e.Epoch == UserDataEpoch ? e.Json : null;

    private void Write(string key, string json) =>
        _cache.Set(key, (UserDataEpoch, json), new MemoryCacheEntryOptions { SlidingExpiration = Lifetime });

    private static string SummaryKey(string user) => $"pu-summary::{Normalize(user)}";

    private static string OverviewKey(string user) => $"pu-overview::{Normalize(user)}";

    private static string FilteredKey(string user) => $"pu-filtered::{Normalize(user)}";

    private static string AdminKey(string user) => $"pu-admin::{Normalize(user)}";

    private static string RoleKey(string user) => $"pu-role::{Normalize(user)}";

    private static string Normalize(string user)
    {
        if (string.IsNullOrWhiteSpace(user))
            throw new InvalidOperationException("A viewer identity is required for per-user caching.");
        return user.ToLowerInvariant();
    }
}
