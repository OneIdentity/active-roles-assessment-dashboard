using ActiveRoles.Dashboard.Models;

namespace ActiveRoles.Dashboard.Services.Scheduling;

/// <summary>Executes one kind of scheduled task. Registered per <see cref="ScheduledTaskType"/>.</summary>
public interface IScheduledTaskExecutor
{
    ScheduledTaskType Type { get; }

    /// <summary>Runs the task. Returns an optional status message; throws on failure.</summary>
    Task<string?> ExecuteAsync(ScheduledTaskDefinition task, CancellationToken ct);
}
