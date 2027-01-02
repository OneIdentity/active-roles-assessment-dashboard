using ActiveRoles.Dashboard.Assessments;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Scheduling;

namespace ActiveRoles.Dashboard.Services.Scheduling;

/// <summary>
/// Retention cleanup for saved snapshots and assessments.
/// Parameters:
/// <list type="bullet">
/// <item><c>Target</c>: <c>Snapshots</c>, <c>Assessments</c> or <c>All</c> (required).</item>
/// <item><c>MaxAgeDays</c>: delete items older than this many days.</item>
/// <item><c>KeepLatest</c>: always keep this many newest items (per assessment type for assessments).</item>
/// <item><c>AssessmentType</c>: optionally restrict assessment cleanup to one type.</item>
/// <item><c>IncludeManual</c>: <c>true</c> to also delete user-created items; by default only items
/// produced by scheduled tasks are removed.</item>
/// </list>
/// At least one of <c>MaxAgeDays</c> or <c>KeepLatest</c> is required so a task can never delete everything.
/// </summary>
public sealed class ScheduledCleanupTaskExecutor : IScheduledTaskExecutor
{
    public const string TargetParameter = "Target";
    public const string MaxAgeDaysParameter = "MaxAgeDays";
    public const string KeepLatestParameter = "KeepLatest";
    public const string AssessmentTypeParameter = "AssessmentType";
    public const string IncludeManualParameter = "IncludeManual";

    private readonly SnapshotService _snapshots;
    private readonly AssessmentService _assessments;
    private readonly TimeProvider _time;

    public ScheduledCleanupTaskExecutor(SnapshotService snapshots, AssessmentService assessments, TimeProvider? time = null)
    {
        _snapshots = snapshots;
        _assessments = assessments;
        _time = time ?? TimeProvider.System;
    }

    public ScheduledTaskType Type => ScheduledTaskType.Cleanup;

    public sealed record CleanupOptions(bool Snapshots, bool Assessments, int? MaxAgeDays, int? KeepLatest, AssessmentType? AssessmentType, bool IncludeManual);

    public IReadOnlyList<string> ValidateParameters(ScheduledTaskDefinition task)
    {
        try { ParseOptions(task); return []; }
        catch (InvalidOperationException ex) { return [ex.Message]; }
    }

    /// <summary>Parses and validates the task parameters; throws <see cref="InvalidOperationException"/> when invalid.</summary>
    public static CleanupOptions ParseOptions(ScheduledTaskDefinition task)
    {
        var target = ScheduledTaskParameters.Get(task, TargetParameter)?.ToLowerInvariant();
        var (snapshots, assessments) = target switch
        {
            "snapshots" => (true, false),
            "assessments" => (false, true),
            "all" => (true, true),
            _ => throw new InvalidOperationException($"Task parameter '{TargetParameter}' must be Snapshots, Assessments or All.")
        };

        var maxAge = ParseNonNegative(task, MaxAgeDaysParameter, minimum: 1);
        var keep = ParseNonNegative(task, KeepLatestParameter, minimum: 0);
        if (maxAge == null && keep == null)
            throw new InvalidOperationException($"Specify '{MaxAgeDaysParameter}' and/or '{KeepLatestParameter}'.");

        AssessmentType? type = null;
        if (ScheduledTaskParameters.Get(task, AssessmentTypeParameter) != null)
        {
            type = ScheduledAssessmentTaskExecutor.ResolveAssessmentType(task)
                ?? throw new InvalidOperationException($"Task parameter '{AssessmentTypeParameter}' is not a valid assessment type.");
        }

        var includeManual = bool.TryParse(ScheduledTaskParameters.Get(task, IncludeManualParameter), out var b) && b;
        return new CleanupOptions(snapshots, assessments, maxAge, keep, type, includeManual);
    }

    private static int? ParseNonNegative(ScheduledTaskDefinition task, string key, int minimum)
    {
        var raw = ScheduledTaskParameters.Get(task, key);
        if (raw == null) return null;
        if (!int.TryParse(raw, out var value) || value < minimum)
            throw new InvalidOperationException($"Task parameter '{key}' must be a whole number of at least {minimum}.");
        return value;
    }

    public async Task<string?> ExecuteAsync(ScheduledTaskDefinition task, CancellationToken ct)
    {
        var options = ParseOptions(task);
        var now = _time.GetUtcNow().UtcDateTime;
        var parts = new List<string>();

        if (options.Snapshots)
        {
            var items = (await _snapshots.ListAsync())
                .Where(h => options.IncludeManual || IsScheduled(h.CreatedBy))
                .Select(h => (h.Id, Created: h.CreatedUtc, Group: string.Empty));
            var deleted = DeleteExpired(items, options, now, _snapshots.Delete, ct);
            parts.Add($"{deleted} snapshot(s) deleted");
        }

        if (options.Assessments)
        {
            var items = (await _assessments.ListAsync(options.AssessmentType))
                .Where(h => options.IncludeManual || IsScheduled(h.GeneratedBy))
                .Select(h => (h.Id, Created: h.GeneratedUtc, Group: h.Type.ToString()));
            var deleted = DeleteExpired(items, options, now, _assessments.Delete, ct);
            parts.Add($"{deleted} assessment(s) deleted");
        }

        return string.Join(", ", parts) + ".";
    }

    private static bool IsScheduled(string? createdBy) =>
        createdBy != null && createdBy.StartsWith(ScheduledSnapshotTaskExecutor.CreatedBy, StringComparison.Ordinal);

    private static int DeleteExpired(IEnumerable<(string Id, DateTime Created, string Group)> items, CleanupOptions options,
        DateTime nowUtc, Func<string, bool> delete, CancellationToken ct)
    {
        var cutoff = options.MaxAgeDays is int days ? nowUtc.AddDays(-days) : (DateTime?)null;
        var deleted = 0;
        foreach (var group in items.GroupBy(i => i.Group))
        {
            var ordered = group.OrderByDescending(i => i.Created).ToList();
            for (var index = 0; index < ordered.Count; index++)
            {
                ct.ThrowIfCancellationRequested();
                if (options.KeepLatest is int keep && index < keep) continue;
                if (cutoff is DateTime c && ordered[index].Created >= c) continue;
                if (delete(ordered[index].Id)) deleted++;
            }
        }
        return deleted;
    }
}
