using ActiveRoles.Dashboard.Connector;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Scheduling;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services.Scheduling;
using ActiveRoles.Dashboard.Sources.AdLds;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Services;

/// <summary>
/// Background service that owns the lifecycle of the shared dashboard superset. It performs the
/// initial collection at application startup (using the service-account identity), then refreshes
/// daily at the configured local time, and on-demand when an Active Roles admin triggers a manual
/// refresh from the main dashboard. Collection and refresh never block HTTP request threads; the
/// previous snapshot keeps being served until a new one is published.
/// </summary>
public class SupersetLoaderHostedService : BackgroundService
{
    private readonly DashboardCacheHolder _cache;
    private readonly ServiceAccountTokenProvider _tokenProvider;
    private readonly ActiveRolesService _arService;
    private readonly ArPermissionModelService _permissionModelService;
    private readonly PerUserSummaryCache _userCache;
    private readonly IOptionsMonitor<ActiveRolesConfig> _config;
    private readonly ILogger<SupersetLoaderHostedService> _logger;
    private readonly TimeProvider _time;
    private readonly IOptionsMonitor<ScheduledTasksConfig> _scheduledTasks;
    private readonly ScheduledTaskRunStore _runStore;
    private readonly SupersetRebuildNotifier _rebuildNotifier;

    // Signalled
    private readonly SemaphoreSlim _manualRefresh = new(0);

    /// <summary>
    /// Backoff used while no snapshot has ever been published (e.g. the Active Roles service is
    /// still starting after a VM resume). The last value repeats until the first build succeeds.
    /// </summary>
    internal static readonly TimeSpan[] InitialBuildRetryDelays =
    [
        TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5)
    ];

    private int _initialBuildFailures;

    public SupersetLoaderHostedService(
        DashboardCacheHolder cache,
        ServiceAccountTokenProvider tokenProvider,
        ActiveRolesService arService,
        ArPermissionModelService permissionModelService,
        PerUserSummaryCache userCache,
        IOptionsMonitor<ActiveRolesConfig> config,
        IOptionsMonitor<ScheduledTasksConfig> scheduledTasks,
        ILogger<SupersetLoaderHostedService> logger,
        ScheduledTaskRunStore runStore,
        SupersetRebuildNotifier rebuildNotifier,
        TimeProvider? time = null)
    {
        _scheduledTasks = scheduledTasks;
        _time = time ?? TimeProvider.System;
        _runStore = runStore;
        _rebuildNotifier = rebuildNotifier;
        _cache = cache;
        _tokenProvider = tokenProvider;
        _arService = arService;
        _permissionModelService = permissionModelService;
        _userCache = userCache;
        _config = config;
        _logger = logger;
    }

    /// <summary>Requests an out-of-band refresh (invoked by an AR admin from the main dashboard).</summary>
    public void TriggerManualRefresh()
    {
        // Release only if not already signalled, to avoid unbounded count growth.
        if (_manualRefresh.CurrentCount == 0)
            _manualRefresh.Release();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var dataRefresh = _config.CurrentValue.DataRefresh;

        if (dataRefresh.LoadOnStartup && IsConfigured())
        {
            await RefreshAsync(ScheduledTaskTrigger.Startup, stoppingToken).ConfigureAwait(false);
        }
        else if (!IsConfigured())
        {
            _logger.LogInformation(
                "Skipping startup superset collection: Active Roles is not configured yet (ApiBaseUrl is empty). " +
                "The cache will build once setup is completed and a refresh is triggered.");
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeUntilNextDailyRefresh();
            var retry = NextInitialBuildRetryDelay();
            if (retry is { } r && r < delay)
            {
                delay = r;
                _logger.LogWarning("Initial superset build has not succeeded; retrying in {Delay}.", delay);
            }
            else
            {
                _logger.LogInformation("Next scheduled superset refresh in {Delay} (at {Time} local).",
                    delay, ScheduledTaskConfiguration.ResolveDataRefreshTime(_scheduledTasks.CurrentValue, _config.CurrentValue.DataRefresh));
            }

            // Wait until either the daily time elapses or a manual refresh is triggered.
            var manualTask = _manualRefresh.WaitAsync(stoppingToken);
            var delayTask = Task.Delay(delay, _time, stoppingToken);
            var completed = await Task.WhenAny(manualTask, delayTask).ConfigureAwait(false);

            if (stoppingToken.IsCancellationRequested)
                break;

            var trigger = ScheduledTaskTrigger.Schedule;
            if (completed == manualTask)
            {
                trigger = ScheduledTaskTrigger.Manual;
                _logger.LogInformation("Manual superset refresh triggered.");
            }

            await RefreshAsync(trigger, stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task RefreshAsync(ScheduledTaskTrigger trigger, CancellationToken ct)
    {
        var startedUtc = _time.GetUtcNow();
        var succeeded = await CollectAsync(ct).ConfigureAwait(false);
        if (succeeded is null)
            return;

        _runStore.Add(new ScheduledTaskRunRecord
        {
            TaskId = ScheduledTaskConfiguration.DataRefreshTaskId,
            Trigger = trigger,
            Server = Environment.MachineName,
            StartedUtc = startedUtc,
            CompletedUtc = _time.GetUtcNow(),
            Outcome = succeeded.Value ? ScheduledTaskOutcome.Succeeded : ScheduledTaskOutcome.Failed,
            Message = succeeded.Value ? null : _cache.LastError
        });

        if (succeeded.Value)
        {
            try
            {
                _rebuildNotifier.NotifyRebuilt();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "A SupersetRebuilt subscriber failed.");
            }
        }
    }

    /// <summary>
    /// Collects and publishes the superset. Returns true on success, false on failure, and null
    /// when collection was skipped because the app is not configured.
    /// </summary>
    private async Task<bool?> CollectAsync(CancellationToken ct)
    {
        // Do not attempt any collection until the app has been configured through the setup wizard.
        // Without an ApiBaseUrl there is nothing to connect to, and the preflight would fault the
        // cache with a misleading "unreachable" error instead of a clean "not configured" state.
        if (!IsConfigured())
        {
            _logger.LogInformation(
                "Superset refresh skipped: Active Roles is not configured yet (ApiBaseUrl is empty).");
            return null;
        }

        var isInitialBuild = _cache.Current is null;
        _cache.MarkLoading();
        try
        {
            _logger.LogInformation("Starting service-account superset collection.");
            var token = await _tokenProvider.GetTokenAsync(ct).ConfigureAwait(false);

            // Preflight: confirm the Active Roles REST API is reachable before running the full
            // (expensive) collection. If the service is down, fault fast with a clear message
            // instead of grinding through retries on every KPI query. The previous snapshot (if
            // any) keeps being served because MarkFaulted preserves it.
            var connectivityError = await _arService.TestConnectionAsync(token, ct).ConfigureAwait(false);
            if (connectivityError != null)
            {
                _logger.LogError("Superset collection aborted: {Error}", connectivityError);
                _cache.MarkFaulted(connectivityError);
                _tokenProvider.Invalidate();
                return false;
            }

            // Keep AD LDS collection failures in its inventory instead of failing the AD superset.
            // Collected first so its counts join the main overview in the single superset evaluation.
            var adLdsInventory = await _arService.GetAdLdsInventoryAsync(token).ConfigureAwait(false);

            // Collect the unfiltered superset with the service-account identity.
            var summary = await _arService.GetDashboardSummaryAsync(token,
                adLdsTotals: AdLdsKpiProjection.CreateOverviewTotals(adLdsInventory)).ConfigureAwait(false);

            // Capture the permission model (AT links + template read grants) from the same view.
            // It is built after every visibility-filtered collection so its owner-reference index
            // covers each collected object; an object it has not seen would be read as unowned.
            var permissionModel = await _permissionModelService.BuildAsync(token, ct).ConfigureAwait(false);

            // Publish the base superset FIRST - BEFORE loading Entra group membership - so the
            // "Building cache..." overlay clears and the dashboard renders as soon as the core data
            // is ready. Membership is the dominant collection cost; blocking the publish on it would
            // keep users waiting on the overlay for the entire membership load. The snapshot's
            // summary object is the same reference held by the cache, so enriching its EntraTotals
            // in place below progressively updates what admins/Entra-visible viewers see, and the
            // membership progress badge counts down live.
            var snapshot = new DashboardSupersetSnapshot(summary, DateTimeOffset.UtcNow, adLdsInventory, permissionModel);
            _cache.Publish(snapshot);
            _logger.LogInformation("Superset published at {Time:o} (Entra membership loading next).", snapshot.CollectedAtUtc);

            // A (re)built superset is the second lifecycle point (after login) at which per-user
            // directory facts are re-evaluated. Advancing the epoch invalidates every user's cached
            // admin flag / dashboard role so they are recomputed on their next request.
            _userCache.InvalidateDirectoryFacts();

            // Scheduled/manual rebuilds also discard every user's cached dashboard data so viewers
            // pick up the new superset on their next request. The initial startup build is skipped:
            // no per-user data can exist before the first superset is published.
            if (!isInitialBuild)
            {
                _userCache.InvalidateAllUserData();
                _logger.LogInformation("Per-user dashboard caches invalidated after superset rebuild.");
            }

            // Enrich Entra group membership once, into the already-published shared superset, so it
            // is computed a single time at startup/refresh rather than lazily per user session. This
            // eventually sets EntraTotals.MembershipLoaded = true so viewers see membership fully
            // available (badge shows nothing remaining) and the client-side batch loader is a no-op.
            //
            // Loading is done in slices so live progress can be reported to the cache holder. That
            // lets a user who logs in WHILE membership is still loading see a real server-side
            // countdown (groups remaining) instead of falling back to per-session client loading.
            var entra = summary.EntraTotals;
            var groupCount = entra.Items.Count(i => ActiveRolesService.IsEntraGroupType(i.ObjectType));
            if (groupCount > 0)
            {
                _logger.LogInformation("Loading Entra group membership into superset ({Count} groups).", groupCount);
                _cache.BeginMembershipLoading(groupCount);
                try
                {
                    var sliceSize = Math.Max(1, _config.CurrentValue.Entra.MembershipBatchSize);
                    for (var skip = 0; skip < groupCount; skip += sliceSize)
                    {
                        ct.ThrowIfCancellationRequested();
                        await _arService
                            .LoadEntraGroupMembershipAsync(token, entra, skip, sliceSize)
                            .ConfigureAwait(false);
                        _cache.ReportMembershipProgress(entra.MembershipLoadedCount);
                    }
                }
                finally
                {
                    _cache.EndMembershipLoading();
                }
                _logger.LogInformation(
                    "Entra group membership loaded into superset ({Count} groups).",
                    entra.MembershipLoadedCount);
            }

            _logger.LogInformation("Superset collection fully complete at {Time:o}.", DateTimeOffset.UtcNow);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Superset collection failed.");
            _cache.MarkFaulted(ex.Message);
            _tokenProvider.Invalidate();
            return false;
        }
    }

    /// <summary>
    /// Returns the backoff delay for retrying the initial build, or null when no retry is due:
    /// either a snapshot already exists (scheduled/manual refreshes keep serving it), the app is
    /// not configured, or the last attempt did not fail.
    /// </summary>
    private TimeSpan? NextInitialBuildRetryDelay()
    {
        if (_cache.Current is not null || !IsConfigured() || _cache.State != CacheState.Faulted)
        {
            _initialBuildFailures = 0;
            return null;
        }

        var index = Math.Min(_initialBuildFailures, InitialBuildRetryDelays.Length - 1);
        _initialBuildFailures++;
        return InitialBuildRetryDelays[index];
    }

    /// <summary>
    /// Returns true once the app has the minimum configuration required to collect data.
    /// setup wizard has written an ApiBaseUrl there is nothing to connect to, so collection is
    /// deferred rather than faulted.
    /// </summary>
    private bool IsConfigured()
        => !string.IsNullOrWhiteSpace(_config.CurrentValue.ApiBaseUrl);

    /// <summary>
    /// Computes the delay until the next occurrence of the system data refresh task (daily, local
    /// time). Falls back to 24h if the configured value cannot be parsed.
    /// </summary>
    private TimeSpan TimeUntilNextDailyRefresh()
    {
        var schedule = ScheduledTaskConfiguration.DataRefreshSchedule(_scheduledTasks.CurrentValue, _config.CurrentValue.DataRefresh);
        var now = _time.GetUtcNow();
        if (ScheduleCalculator.NextOccurrence(schedule, now, _time.LocalTimeZone) is not { } next)
        {
            _logger.LogWarning("Invalid data refresh time '{Value}'; defaulting to 24h interval.", schedule.TimeOfDay);
            return TimeSpan.FromHours(24);
        }

        return next - now;
    }
}
