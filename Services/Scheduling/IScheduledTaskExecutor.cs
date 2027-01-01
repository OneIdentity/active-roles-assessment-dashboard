using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;

namespace ActiveRoles.Dashboard.Services.Scheduling;

/// <summary>Executes one kind of scheduled task. Registered per <see cref="ScheduledTaskType"/>.</summary>
public interface IScheduledTaskExecutor
{
    ScheduledTaskType Type { get; }

    /// <summary>Runs the task. Returns an optional status message; throws on failure.</summary>
    Task<string?> ExecuteAsync(ScheduledTaskDefinition task, CancellationToken ct);

    /// <summary>Returns validation errors for the task's type-specific parameters; empty when valid.</summary>
    IReadOnlyList<string> ValidateParameters(ScheduledTaskDefinition task) => [];
}
