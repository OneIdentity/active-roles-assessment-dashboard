using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.AssessmentTool.Engine;

/// <summary>Fixed, in-memory options; nothing is read from or written to disk.</summary>
internal sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
{
    public T CurrentValue => value;
    public T Get(string? name) => value;
    public IDisposable? OnChange(Action<T, string?> listener) => null;
}
