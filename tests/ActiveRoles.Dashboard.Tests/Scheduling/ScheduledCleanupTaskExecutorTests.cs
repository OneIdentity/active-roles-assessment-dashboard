using ActiveRoles.Dashboard.Assessments;
using ActiveRoles.Dashboard.Collection;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Scheduling;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Services.Scheduling;
using ActiveRoles.Dashboard.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Time.Testing;

namespace ActiveRoles.Dashboard.Tests.Scheduling;

public class ScheduledCleanupTaskExecutorTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "sched-clean-" + Guid.NewGuid().ToString("N"));
    private readonly TestOptionsMonitor<ActiveRolesConfig> _monitor = new(new ActiveRolesConfig());
    private readonly SnapshotService _snapshots;
    private readonly AssessmentService _assessments;
    private readonly ScheduledCleanupTaskExecutor _executor;

    public ScheduledCleanupTaskExecutorTests()
    {
        Directory.CreateDirectory(_root);
        var env = new TestEnvironment(_root);
        _snapshots = new SnapshotService(env, _monitor, new KpiExclusionService(_monitor));
        _assessments = new AssessmentService(env, _monitor, new KpiThresholdService(_monitor), new KpiExclusionService(_monitor));
        _executor = new ScheduledCleanupTaskExecutor(_snapshots, _assessments, new FakeTimeProvider(new DateTimeOffset(Now)));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private static ScheduledTaskDefinition Task(params (string Key, string Value)[] parameters) => new()
    {
        Id = "c1",
        Name = "Retention",
        Type = ScheduledTaskType.Cleanup,
        Parameters = parameters.ToDictionary(p => p.Key, p => p.Value)
    };

    private async Task<string> AddSnapshot(int ageDays, bool scheduled = true)
    {
        var snapshot = _snapshots.Capture(new DashboardSummary(), "s", scheduled ? "Scheduled task: Nightly" : "DOMAIN\\alice", null);
        snapshot.Header.CreatedUtc = Now.AddDays(-ageDays);
        await _snapshots.SaveAsync(snapshot);
        return snapshot.Header.Id;
    }

    private async Task<string> AddAssessment(AssessmentType type, int ageDays, bool scheduled = true)
    {
        var result = _assessments.Evaluate(new DashboardSummary(), type, "a", scheduled ? "Scheduled task: Nightly" : "DOMAIN\\alice");
        result.GeneratedUtc = Now.AddDays(-ageDays);
        await _assessments.SaveAsync(result);
        return result.Id;
    }

    [Theory]
    [InlineData(null, "30", null)]
    [InlineData("Everything", "30", null)]
    [InlineData("Snapshots", null, null)]
    [InlineData("Snapshots", "0", null)]
    [InlineData("Snapshots", null, "-1")]
    [InlineData("Snapshots", "abc", null)]
    public void Invalid_parameters_are_rejected(string? target, string? maxAge, string? keep)
    {
        var parameters = new List<(string, string)>();
        if (target != null) parameters.Add(("Target", target));
        if (maxAge != null) parameters.Add(("MaxAgeDays", maxAge));
        if (keep != null) parameters.Add(("KeepLatest", keep));
        Assert.Throws<InvalidOperationException>(() => ScheduledCleanupTaskExecutor.ParseOptions(Task(parameters.ToArray())));
    }

    [Fact]
    public void ValidateParameters_reports_parse_errors()
    {
        var task = Task(("Target", "All"));
        Assert.NotEmpty(_executor.ValidateParameters(task));
        task.Parameters["KeepLatest"] = "5";
        Assert.Empty(_executor.ValidateParameters(task));
    }

    [Fact]
    public void Invalid_assessment_type_is_rejected() =>
        Assert.Throws<InvalidOperationException>(() => ScheduledCleanupTaskExecutor.ParseOptions(
            Task(("Target", "Assessments"), ("MaxAgeDays", "5"), ("AssessmentType", "Bogus"))));

    [Fact]
    public async Task Deletes_old_scheduled_snapshots_and_keeps_manual_ones()
    {
        var oldScheduled = await AddSnapshot(40);
        var recentScheduled = await AddSnapshot(5);
        var oldManual = await AddSnapshot(40, scheduled: false);

        var message = await _executor.ExecuteAsync(Task(("Target", "Snapshots"), ("MaxAgeDays", "30")), CancellationToken.None);

        var remaining = (await _snapshots.ListAsync()).Select(h => h.Id).ToHashSet();
        Assert.DoesNotContain(oldScheduled, remaining);
        Assert.Contains(recentScheduled, remaining);
        Assert.Contains(oldManual, remaining);
        Assert.Contains("1 snapshot(s) deleted", message);
    }

    [Fact]
    public async Task Include_manual_removes_user_created_items()
    {
        var oldManual = await AddSnapshot(40, scheduled: false);

        await _executor.ExecuteAsync(Task(("Target", "Snapshots"), ("MaxAgeDays", "30"), ("IncludeManual", "true")), CancellationToken.None);

        Assert.DoesNotContain(oldManual, (await _snapshots.ListAsync()).Select(h => h.Id));
    }

    [Fact]
    public async Task Keep_latest_protects_newest_items_even_when_old()
    {
        var ids = new List<string>();
        for (var age = 10; age <= 50; age += 10)
            ids.Add(await AddSnapshot(age));

        await _executor.ExecuteAsync(Task(("Target", "Snapshots"), ("MaxAgeDays", "1"), ("KeepLatest", "2")), CancellationToken.None);

        var remaining = (await _snapshots.ListAsync()).Select(h => h.Id).ToList();
        Assert.Equal(ids.Take(2).OrderBy(x => x), remaining.OrderBy(x => x));
    }

    [Fact]
    public async Task Assessment_keep_latest_applies_per_type_and_type_filter_is_respected()
    {
        var adOld = await AddAssessment(AssessmentType.ActiveDirectory, 20);
        var adNew = await AddAssessment(AssessmentType.ActiveDirectory, 1);
        var entraOld = await AddAssessment(AssessmentType.Entra, 20);

        await _executor.ExecuteAsync(Task(("Target", "Assessments"), ("KeepLatest", "1"), ("AssessmentType", "ActiveDirectory")), CancellationToken.None);

        var remaining = (await _assessments.ListAsync()).Select(h => h.Id).ToHashSet();
        Assert.DoesNotContain(adOld, remaining);
        Assert.Contains(adNew, remaining);
        Assert.Contains(entraOld, remaining);
    }

    [Fact]
    public async Task All_target_cleans_both_stores()
    {
        await AddSnapshot(40);
        await AddAssessment(AssessmentType.ActiveDirectory, 40);

        var message = await _executor.ExecuteAsync(Task(("Target", "All"), ("MaxAgeDays", "30")), CancellationToken.None);

        Assert.Empty(await _snapshots.ListAsync());
        Assert.Empty(await _assessments.ListAsync());
        Assert.Equal("1 snapshot(s) deleted, 1 assessment(s) deleted.", message);
    }

    private sealed class TestEnvironment(string root) : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = root;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "ActiveRoles.Dashboard";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = root;
        public string EnvironmentName { get; set; } = "Testing";
    }
}
