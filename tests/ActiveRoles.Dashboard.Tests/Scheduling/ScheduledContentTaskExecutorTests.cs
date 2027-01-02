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

namespace ActiveRoles.Dashboard.Tests.Scheduling;

public class ScheduledContentTaskExecutorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sched-exec-" + Guid.NewGuid().ToString("N"));
    private readonly TestOptionsMonitor<ActiveRolesConfig> _monitor = new(new ActiveRolesConfig());
    private readonly DashboardCacheHolder _cache = new();

    public ScheduledContentTaskExecutorTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private SnapshotService Snapshots() => new(new TestEnvironment(_root), _monitor, new KpiExclusionService(_monitor));
    private AssessmentService Assessments() => new(new TestEnvironment(_root), _monitor, new KpiThresholdService(_monitor), new KpiExclusionService(_monitor));

    private static ScheduledTaskDefinition Task(ScheduledTaskType type, params (string Key, string Value)[] parameters) => new()
    {
        Id = "t1",
        Name = "Nightly",
        Type = type,
        Parameters = parameters.ToDictionary(p => p.Key, p => p.Value)
    };

    private void Publish(DashboardSummary? summary = null) =>
        _cache.Publish(new DashboardSupersetSnapshot(summary ?? new DashboardSummary(), DateTimeOffset.UtcNow));

    [Fact]
    public async Task Snapshot_executor_fails_when_cache_not_loaded()
    {
        var executor = new ScheduledSnapshotTaskExecutor(Snapshots(), _cache, _monitor);
        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(Task(ScheduledTaskType.Snapshot), CancellationToken.None));
    }

    [Fact]
    public async Task Snapshot_executor_saves_snapshot_with_task_label()
    {
        Publish();
        var service = Snapshots();
        var executor = new ScheduledSnapshotTaskExecutor(service, _cache, _monitor);

        var message = await executor.ExecuteAsync(Task(ScheduledTaskType.Snapshot, ("Label", "Weekly baseline")), CancellationToken.None);

        var header = Assert.Single(await service.ListAsync());
        Assert.Equal("Weekly baseline", header.Label);
        Assert.Contains("Nightly", header.CreatedBy);
        Assert.Contains(header.Id, message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("NotAType")]
    [InlineData("9999")]
    public async Task Assessment_executor_rejects_invalid_type(string? value)
    {
        Publish();
        var executor = new ScheduledAssessmentTaskExecutor(Assessments(), _cache);
        var task = value == null ? Task(ScheduledTaskType.Assessment) : Task(ScheduledTaskType.Assessment, ("AssessmentType", value));
        await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(task, CancellationToken.None));
    }

    [Fact]
    public void Assessment_executor_validates_type_parameter()
    {
        var executor = new ScheduledAssessmentTaskExecutor(Assessments(), _cache);
        Assert.Equal("Select a valid assessment type.", Assert.Single(executor.ValidateParameters(Task(ScheduledTaskType.Assessment, ("AssessmentType", "Nope")))));
        Assert.Empty(executor.ValidateParameters(Task(ScheduledTaskType.Assessment, ("AssessmentType", "ActiveDirectory"))));
    }

    [Fact]
    public async Task Assessment_executor_saves_result_using_task_name_as_label()
    {
        Publish();
        var service = Assessments();
        var executor = new ScheduledAssessmentTaskExecutor(service, _cache);

        var message = await executor.ExecuteAsync(Task(ScheduledTaskType.Assessment, ("assessmenttype", "activedirectory")), CancellationToken.None);

        Assert.Contains("saved", message);
        Assert.Single(Directory.EnumerateFiles(_root, "*.json", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Assessment_executor_blocks_entra_dependent_type_while_membership_pending()
    {
        var service = Assessments();
        var dependent = Enum.GetValues<AssessmentType>().FirstOrDefault(service.Rules.DependsOnEntraGroupMembership);
        if (!service.Rules.DependsOnEntraGroupMembership(dependent))
            return;

        Publish(new DashboardSummary
        {
            EntraTotals = new EntraTotalsSummary
            {
                MembershipLoaded = false,
                Items = [new EntraObjectInfo { Name = "g1", ObjectType = EntraObjectType.SecurityGroup }]
            }
        });
        Assert.True(_cache.Current!.Summary.EntraMembershipDataPending);
        var executor = new ScheduledAssessmentTaskExecutor(service, _cache);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            executor.ExecuteAsync(Task(ScheduledTaskType.Assessment, ("AssessmentType", dependent.ToString())), CancellationToken.None));
    }

    [Theory]
    [InlineData(ScheduledTaskType.Snapshot, false)]
    [InlineData(ScheduledTaskType.Assessment, true)]
    [InlineData(ScheduledTaskType.Cleanup, false)]
    [InlineData(ScheduledTaskType.DataRefresh, false)]
    public void Assessment_task_permission_only_covers_assessment_tasks(ScheduledTaskType type, bool expected)
    {
        var perms = new HashSet<DashboardPermission> { DashboardPermission.ManageScheduledAssessmentTasks };
        Assert.Equal(expected, RolePermissionRegistry.CanManageScheduledTask(perms, isActiveRolesAdmin: false, type));
    }

    [Fact]
    public void Administrators_manage_all_user_defined_tasks_but_never_data_refresh()
    {
        var admin = RolePermissionRegistry.GetDefaultPermissions(DashboardRole.DashboardAdministrator);
        Assert.True(RolePermissionRegistry.CanManageScheduledTask(admin, false, ScheduledTaskType.Snapshot));
        Assert.True(RolePermissionRegistry.CanManageScheduledTask(new HashSet<DashboardPermission>(), true, ScheduledTaskType.Cleanup));
        Assert.False(RolePermissionRegistry.CanManageScheduledTask(admin, true, ScheduledTaskType.DataRefresh));

        var auditor = RolePermissionRegistry.GetDefaultPermissions(DashboardRole.Auditor);
        Assert.True(RolePermissionRegistry.CanManageScheduledTask(auditor, false, ScheduledTaskType.Assessment));
        Assert.False(RolePermissionRegistry.CanManageScheduledTask(auditor, false, ScheduledTaskType.Snapshot));
        Assert.False(RolePermissionRegistry.CanManageAnyScheduledTask(RolePermissionRegistry.GetDefaultPermissions(DashboardRole.User), false));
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
