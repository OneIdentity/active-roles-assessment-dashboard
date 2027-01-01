using System.Collections.Concurrent;
using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Services.Scheduling;

/// <summary>
/// Background scheduler for user-defined scheduled tasks (ActiveRoles:ScheduledTasks:Tasks).
/// Tasks execute one at a time, so the same task can never overlap itself. Each task fires at
/// its schedule's next occurrence, optionally after every successful superset rebuild, and
/// optionally once at startup when an occurrence was missed while the app was down. Tasks
/// assigned to another server (ExecutingServer) are ignored. The built-in daily data refresh is
/// driven by <see cref="SupersetLoaderHostedService"/>, which shares the same calculator and
/// run history.
/// </summary>
public class ScheduledTaskSchedulerService : BackgroundService
{
    /// <summary>Upper bound on a single wait so configuration edits are always picked up.</summary>
    internal static readonly TimeSpan MaxWait = TimeSpan.FromHours(1);

    private readonly IOptionsMonitor<ScheduledTasksConfig> _config;
    private readonly ScheduledTaskRunStore _runStore;
    private readonly Dictionary<ScheduledTaskType, IScheduledTaskExecutor> _executors;
    private readonly ILogger<ScheduledTaskSchedulerService> _logger;
    private readonly TimeProvider _time;
    private readonly string _machineName;

    private readonly SemaphoreSlim _wake = new(0);
    private readonly Dictionary<string, (string Signature, DateTimeOffset? Next)> _nextDue = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<(string TaskId, ScheduledTaskTrigger Trigger)> _pending = new();
    private readonly object _supersetGate = new();
    private readonly List<string> _deferredMissed = new();
    private bool _supersetLoaded;

    /// <summary>Task types whose executors read the dashboard superset and cannot run before it is loaded.</summary>
    internal static bool RequiresSuperset(ScheduledTaskType type) =>
        type is ScheduledTaskType.Snapshot or ScheduledTaskType.Assessment;

    public ScheduledTaskSchedulerService(
        IOptionsMonitor<ScheduledTasksConfig> config,
        ScheduledTaskRunStore runStore,
        IEnumerable<IScheduledTaskExecutor> executors,
        SupersetRebuildNotifier rebuildNotifier,
        ILogger<ScheduledTaskSchedulerService> logger,
        TimeProvider? time = null,
        string? machineName = null)
    {
        _config = config;
        _runStore = runStore;
        _executors = executors.ToDictionary(e => e.Type);
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _machineName = machineName ?? Environment.MachineName;

        rebuildNotifier.Rebuilt += OnSupersetRebuilt;
        _config.OnChange(_ => Wake());
    }

    /// <summary>Queues an immediate run of a task (e.g. "Run now" from the UI).</summary>
    public void RunNow(string taskId)
    {
        _pending.Enqueue((taskId, ScheduledTaskTrigger.Manual));
        Wake();
    }

    // Rebuild notifications arrive on the loader's thread; only queue work and wake the loop.
    private void OnSupersetRebuilt()
    {
        lock (_supersetGate)
        {
            _supersetLoaded = true;
            foreach (var id in _deferredMissed)
                _pending.Enqueue((id, ScheduledTaskTrigger.MissedRun));
            _deferredMissed.Clear();
        }
        foreach (var task in EligibleTasks().Where(t => t.RunAfterCacheRebuild))
            _pending.Enqueue((task.Id, ScheduledTaskTrigger.CacheRebuild));
        Wake();
    }

    private void Wake()
    {
        if (_wake.CurrentCount == 0)
            _wake.Release();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RunMissedOccurrencesAsync(stoppingToken).ConfigureAwait(false);

        while (!stoppingToken.IsCancellationRequested)
        {
            await DrainPendingAsync(stoppingToken).ConfigureAwait(false);

            var now = _time.GetUtcNow();
            var tasks = EligibleTasks().ToList();
            RefreshNextDue(tasks, now);

            foreach (var task in tasks)
            {
                if (_nextDue[task.Id].Next is { } due && due <= now)
                {
                    await RunAsync(task, ScheduledTaskTrigger.Schedule, stoppingToken).ConfigureAwait(false);
                    _nextDue[task.Id] = (_nextDue[task.Id].Signature, NextOccurrence(task, _time.GetUtcNow()));
                }
            }

            var delay = ComputeDelay(_time.GetUtcNow());
            try
            {
                await Task.WhenAny(_wake.WaitAsync(stoppingToken), Task.Delay(delay, _time, stoppingToken)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task RunMissedOccurrencesAsync(CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        foreach (var task in EligibleTasks().Where(t => t.RunMissedOnStartup))
        {
            var last = _runStore.GetLastRun(task.Id);
            if (last is null)
                continue;
            if (NextOccurrence(task, last.StartedUtc) is { } missed && missed <= now)
            {
                if (RequiresSuperset(task.Type))
                {
                    lock (_supersetGate)
                    {
                        if (!_supersetLoaded)
                        {
                            _logger.LogInformation("Scheduled task '{Name}' missed its run at {Missed:o}; it will run once dashboard data is loaded.", task.Name, missed);
                            _deferredMissed.Add(task.Id);
                            continue;
                        }
                    }
                }
                _logger.LogInformation("Scheduled task '{Name}' missed its run at {Missed:o}; running now.", task.Name, missed);
                await RunAsync(task, ScheduledTaskTrigger.MissedRun, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task DrainPendingAsync(CancellationToken ct)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (_pending.TryDequeue(out var item))
        {
            // Coalesce duplicate requests for the same task within one drain.
            if (!seen.Add(item.TaskId))
                continue;
            var task = EligibleTasks().FirstOrDefault(t => string.Equals(t.Id, item.TaskId, StringComparison.OrdinalIgnoreCase));
            if (task is not null)
                await RunAsync(task, item.Trigger, ct).ConfigureAwait(false);
        }
    }

    private void RefreshNextDue(List<ScheduledTaskDefinition> tasks, DateTimeOffset now)
    {
        var ids = tasks.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var stale in _nextDue.Keys.Where(k => !ids.Contains(k)).ToList())
            _nextDue.Remove(stale);

        foreach (var task in tasks)
        {
            var signature = JsonSerializer.Serialize(task.Schedule);
            if (!_nextDue.TryGetValue(task.Id, out var entry) || entry.Signature != signature)
                _nextDue[task.Id] = (signature, NextOccurrence(task, now));
        }
    }

    private TimeSpan ComputeDelay(DateTimeOffset now)
    {
        var earliest = _nextDue.Values.Where(v => v.Next.HasValue).Select(v => v.Next!.Value).DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
        if (earliest == DateTimeOffset.MaxValue)
            return MaxWait;
        var delay = earliest - now;
        if (delay < TimeSpan.Zero)
            return TimeSpan.Zero;
        return delay < MaxWait ? delay : MaxWait;
    }

    private DateTimeOffset? NextOccurrence(ScheduledTaskDefinition task, DateTimeOffset after)
        => ScheduleCalculator.NextOccurrence(task.Schedule, after, _time.LocalTimeZone);

    private IEnumerable<ScheduledTaskDefinition> EligibleTasks()
        => _config.CurrentValue.Tasks.Where(t =>
            t.Enabled
            && !string.IsNullOrWhiteSpace(t.Id)
            && t.Type != ScheduledTaskType.DataRefresh
            && ScheduledTaskConfiguration.RunsOnThisServer(t.ExecutingServer, _machineName));

    private async Task RunAsync(ScheduledTaskDefinition task, ScheduledTaskTrigger trigger, CancellationToken ct)
    {
        var record = new ScheduledTaskRunRecord
        {
            TaskId = task.Id,
            Trigger = trigger,
            Server = _machineName,
            StartedUtc = _time.GetUtcNow()
        };

        try
        {
            if (!_executors.TryGetValue(task.Type, out var executor))
            {
                record.Outcome = ScheduledTaskOutcome.Skipped;
                record.Message = $"No executor is available for task type {task.Type}.";
                _logger.LogWarning("Scheduled task '{Name}' skipped: {Message}", task.Name, record.Message);
            }
            else
            {
                _logger.LogInformation("Running scheduled task '{Name}' ({Type}, trigger {Trigger}).", task.Name, task.Type, trigger);
                record.Message = await executor.ExecuteAsync(task, ct).ConfigureAwait(false);
                record.Outcome = ScheduledTaskOutcome.Succeeded;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Scheduled task '{Name}' failed.", task.Name);
            record.Outcome = ScheduledTaskOutcome.Failed;
            record.Message = ex.Message;
        }

        record.CompletedUtc = _time.GetUtcNow();
        _runStore.Add(record);
    }
}
