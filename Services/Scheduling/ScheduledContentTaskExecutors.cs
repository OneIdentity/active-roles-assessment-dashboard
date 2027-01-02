using ActiveRoles.Dashboard.Assessments;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Services.Scheduling;

/// <summary>
/// Captures and saves a KPI snapshot from the shared service-account dashboard cache.
/// Optional parameter <c>Label</c> overrides the snapshot label (defaults to the task name).
/// </summary>
public sealed class ScheduledSnapshotTaskExecutor : IScheduledTaskExecutor
{
    public const string LabelParameter = "Label";
    public const string CreatedBy = "Scheduled task";

    private readonly SnapshotService _snapshots;
    private readonly DashboardCacheHolder _cache;
    private readonly IOptionsMonitor<ActiveRolesConfig> _config;

    public ScheduledSnapshotTaskExecutor(SnapshotService snapshots, DashboardCacheHolder cache, IOptionsMonitor<ActiveRolesConfig> config)
    {
        _snapshots = snapshots;
        _cache = cache;
        _config = config;
    }

    public ScheduledTaskType Type => ScheduledTaskType.Snapshot;

    public async Task<string?> ExecuteAsync(ScheduledTaskDefinition task, CancellationToken ct)
    {
        var summary = _cache.Current?.Summary
            ?? throw new InvalidOperationException("Dashboard data is not loaded yet; snapshot was not captured.");

        var label = ScheduledTaskParameters.Get(task, LabelParameter) ?? task.Name;
        var snapshot = _snapshots.Capture(summary, label, $"{CreatedBy}: {task.Name}", _config.CurrentValue.WebInterfaceUrl);
        ct.ThrowIfCancellationRequested();
        await _snapshots.SaveAsync(snapshot);

        var note = summary.EntraMembershipDataPending ? " " + DashboardSummary.EntraMembershipPendingWarning : string.Empty;
        return $"Snapshot {snapshot.Header.Id} captured ({snapshot.Header.KpiCount} KPIs).{note}";
    }
}

/// <summary>
/// Evaluates and saves an assessment from the shared service-account dashboard cache.
/// Required parameter <c>AssessmentType</c> (an <see cref="AssessmentType"/> name);
/// optional <c>Label</c>.
/// </summary>
public sealed class ScheduledAssessmentTaskExecutor : IScheduledTaskExecutor
{
    public const string AssessmentTypeParameter = "AssessmentType";
    public const string LabelParameter = "Label";

    private readonly AssessmentService _assessments;
    private readonly DashboardCacheHolder _cache;

    public ScheduledAssessmentTaskExecutor(AssessmentService assessments, DashboardCacheHolder cache)
    {
        _assessments = assessments;
        _cache = cache;
    }

    public ScheduledTaskType Type => ScheduledTaskType.Assessment;

    /// <summary>Parses the task's assessment type, or returns null when missing/invalid.</summary>
    public static AssessmentType? ResolveAssessmentType(ScheduledTaskDefinition task)
    {
        var raw = ScheduledTaskParameters.Get(task, AssessmentTypeParameter);
        return raw != null
               && Enum.TryParse<AssessmentType>(raw, ignoreCase: true, out var type)
               && Enum.IsDefined(type)
               && !int.TryParse(raw, out _)
            ? type
            : null;
    }

    public IReadOnlyList<string> ValidateParameters(ScheduledTaskDefinition task) =>
        ResolveAssessmentType(task) == null ? ["Select a valid assessment type."] : [];

    public async Task<string?> ExecuteAsync(ScheduledTaskDefinition task, CancellationToken ct)
    {
        var type = ResolveAssessmentType(task)
            ?? throw new InvalidOperationException(
                $"Task parameter '{AssessmentTypeParameter}' is missing or not a valid assessment type.");

        var summary = _cache.Current?.Summary
            ?? throw new InvalidOperationException("Dashboard data is not loaded yet; assessment was not run.");

        if (_assessments.Rules.DependsOnEntraGroupMembership(type) && summary.EntraMembershipDataPending)
            throw new InvalidOperationException(
                $"The {AssessmentTypeInfo.DisplayName(type)} assessment depends on Entra group membership, which is still loading.");

        var label = ScheduledTaskParameters.Get(task, LabelParameter) ?? task.Name;
        var result = _assessments.Evaluate(summary, type, label, $"{ScheduledSnapshotTaskExecutor.CreatedBy}: {task.Name}");
        ct.ThrowIfCancellationRequested();
        await _assessments.SaveAsync(result);

        return $"{AssessmentTypeInfo.DisplayName(type)} assessment {result.Id} saved (grade {result.Grade}).";
    }
}

internal static class ScheduledTaskParameters
{
    public static string? Get(ScheduledTaskDefinition task, string key)
    {
        if (task.Parameters == null) return null;
        foreach (var (k, v) in task.Parameters)
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(v))
                return v.Trim();
        return null;
    }
}
