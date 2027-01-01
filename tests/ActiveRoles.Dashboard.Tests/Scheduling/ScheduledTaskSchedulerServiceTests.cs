using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Services.Scheduling;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace ActiveRoles.Dashboard.Tests.Scheduling;

public class ScheduledTaskSchedulerServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sched-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 1, 15, 9, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private ScheduledTaskRunStore NewStore() => new(_root, NullLogger<ScheduledTaskRunStore>.Instance);

    [Fact]
    public void Run_store_persists_and_trims_history()
    {
        var store = NewStore();
        for (var i = 0; i < ScheduledTaskRunStore.MaxRecordsPerTask + 5; i++)
            store.Add(new ScheduledTaskRunRecord { TaskId = "a", StartedUtc = _clock.GetUtcNow().AddMinutes(i) });
        store.Add(new ScheduledTaskRunRecord { TaskId = "b", StartedUtc = _clock.GetUtcNow() });

        var reloaded = NewStore();
        Assert.Equal(ScheduledTaskRunStore.MaxRecordsPerTask, reloaded.GetHistory("a").Count);
        Assert.Equal(_clock.GetUtcNow().AddMinutes(ScheduledTaskRunStore.MaxRecordsPerTask + 4), reloaded.GetLastRun("a")!.StartedUtc);
        Assert.Single(reloaded.GetHistory("b"));
        Assert.Null(reloaded.GetLastRun("missing"));
    }

    private sealed class RecordingExecutor : IScheduledTaskExecutor
    {
        public ScheduledTaskType Type => ScheduledTaskType.Snapshot;
        public int Runs;
        public bool Fail;

        public Task<string?> ExecuteAsync(ScheduledTaskDefinition task, CancellationToken ct)
        {
            Interlocked.Increment(ref Runs);
            if (Fail)
                throw new InvalidOperationException("boom");
            return Task.FromResult<string?>("ok");
        }
    }

    private static ScheduledTaskDefinition Task1(string time = "10:00", string server = "") => new()
    {
        Id = "t1",
        Name = "Snapshot",
        Type = ScheduledTaskType.Snapshot,
        Schedule = new ScheduleDefinition { TimeOfDay = time },
        ExecutingServer = server
    };

    private (ScheduledTaskSchedulerService Scheduler, SupersetRebuildNotifier Notifier) Create(
        ActiveRolesConfig config, ScheduledTaskRunStore store, RecordingExecutor executor)
    {
        var monitor = Substitute.For<IOptionsMonitor<ActiveRolesConfig>>();
        monitor.CurrentValue.Returns(config);
        var notifier = new SupersetRebuildNotifier();
        var scheduler = new ScheduledTaskSchedulerService(monitor, store, [executor], notifier,
            NullLogger<ScheduledTaskSchedulerService>.Instance, _clock, machineName: "SRV1");
        return (scheduler, notifier);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException();
            await Task.Delay(25);
        }
    }

    private static Task Settle() => Task.Delay(300);

    [Fact]
    public async Task Task_runs_at_scheduled_time_and_records_history()
    {
        var config = new ActiveRolesConfig();
        config.ScheduledTasks.Tasks.Add(Task1());
        var store = NewStore();
        var executor = new RecordingExecutor();
        var (scheduler, _) = Create(config, store, executor);
        await scheduler.StartAsync(CancellationToken.None);
        await Settle();

        _clock.Advance(TimeSpan.FromMinutes(59));
        await Settle();
        Assert.Equal(0, executor.Runs);

        _clock.Advance(TimeSpan.FromMinutes(1));
        await WaitFor(() => store.GetLastRun("t1") is not null);
        Assert.Equal(1, executor.Runs);
        var record = store.GetLastRun("t1")!;
        Assert.Equal(ScheduledTaskOutcome.Succeeded, record.Outcome);
        Assert.Equal(ScheduledTaskTrigger.Schedule, record.Trigger);
        Assert.Equal("SRV1", record.Server);

        await scheduler.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Task_assigned_to_other_server_does_not_run()
    {
        var config = new ActiveRolesConfig();
        config.ScheduledTasks.Tasks.Add(Task1(server: "SRV2"));
        var executor = new RecordingExecutor();
        var (scheduler, _) = Create(config, NewStore(), executor);
        await scheduler.StartAsync(CancellationToken.None);
        await Settle();

        _clock.Advance(TimeSpan.FromHours(2));
        await Settle();
        Assert.Equal(0, executor.Runs);
        await scheduler.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Failure_is_recorded()
    {
        var config = new ActiveRolesConfig();
        config.ScheduledTasks.Tasks.Add(Task1());
        var store = NewStore();
        var executor = new RecordingExecutor { Fail = true };
        var (scheduler, _) = Create(config, store, executor);
        await scheduler.StartAsync(CancellationToken.None);

        scheduler.RunNow("t1");
        await WaitFor(() => store.GetLastRun("t1") is not null);
        var record = store.GetLastRun("t1")!;
        Assert.Equal(ScheduledTaskOutcome.Failed, record.Outcome);
        Assert.Equal(ScheduledTaskTrigger.Manual, record.Trigger);
        Assert.Equal("boom", record.Message);
        await scheduler.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Missed_occurrence_runs_once_at_startup_when_enabled()
    {
        var config = new ActiveRolesConfig();
        var task = Task1(time: "02:00");
        task.RunMissedOnStartup = true;
        config.ScheduledTasks.Tasks.Add(task);
        var store = NewStore();
        store.Add(new ScheduledTaskRunRecord { TaskId = "t1", StartedUtc = _clock.GetUtcNow().AddDays(-2) });
        var executor = new RecordingExecutor();
        var (scheduler, notifier) = Create(config, store, executor);

        await scheduler.StartAsync(CancellationToken.None);
        await Settle();
        Assert.Equal(0, executor.Runs);

        notifier.NotifyRebuilt();
        await WaitFor(() => store.GetHistory("t1").Count == 2);
        Assert.Equal(ScheduledTaskTrigger.MissedRun, store.GetLastRun("t1")!.Trigger);
        await Settle();
        Assert.Equal(1, executor.Runs);
        await scheduler.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Rebuild_runs_only_tasks_opted_in()
    {
        var config = new ActiveRolesConfig();
        var optedIn = Task1();
        optedIn.RunAfterCacheRebuild = true;
        config.ScheduledTasks.Tasks.Add(optedIn);
        var other = Task1();
        other.Id = "t2";
        config.ScheduledTasks.Tasks.Add(other);
        var store = NewStore();
        var executor = new RecordingExecutor();
        var (scheduler, notifier) = Create(config, store, executor);
        await scheduler.StartAsync(CancellationToken.None);
        await Settle();

        notifier.NotifyRebuilt();
        await WaitFor(() => store.GetLastRun("t1") is not null);
        await Settle();
        Assert.Equal(1, executor.Runs);
        Assert.Equal(ScheduledTaskTrigger.CacheRebuild, store.GetLastRun("t1")!.Trigger);
        Assert.Null(store.GetLastRun("t2"));
        await scheduler.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Missed_occurrence_is_skipped_when_not_enabled()
    {
        var config = new ActiveRolesConfig();
        config.ScheduledTasks.Tasks.Add(Task1(time: "02:00"));
        var store = NewStore();
        store.Add(new ScheduledTaskRunRecord { TaskId = "t1", StartedUtc = _clock.GetUtcNow().AddDays(-2) });
        var executor = new RecordingExecutor();
        var (scheduler, _) = Create(config, store, executor);

        await scheduler.StartAsync(CancellationToken.None);
        await Settle();
        Assert.Equal(0, executor.Runs);
        await scheduler.StopAsync(CancellationToken.None);
    }
}
