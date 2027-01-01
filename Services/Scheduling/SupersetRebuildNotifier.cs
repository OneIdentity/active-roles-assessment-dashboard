namespace ActiveRoles.Dashboard.Services.Scheduling;

/// <summary>
/// Signals completion of a successful shared-superset rebuild (startup, scheduled or manual) to
/// scheduled tasks configured with RunAfterCacheRebuild.
/// </summary>
public class SupersetRebuildNotifier
{
    public event Action? Rebuilt;

    public void NotifyRebuilt() => Rebuilt?.Invoke();
}
