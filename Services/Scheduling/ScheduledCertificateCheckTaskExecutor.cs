using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Scheduling;
using ActiveRoles.Dashboard.Services.Certificates;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Services.Scheduling;

/// <summary>
/// Checks the certificates presented by the monitored endpoints (ActiveRoles:Certificates:Endpoints)
/// and stores the latest result per endpoint.
/// Parameters:
/// <list type="bullet">
/// <item><c>Environment</c>: optionally restrict the run to endpoints tagged with this environment.</item>
/// <item><c>FailOnExpired</c>: <c>true</c> (default) marks the run as failed when any endpoint is expired
/// or unreachable, so it stands out in run history.</item>
/// </list>
/// </summary>
public sealed class ScheduledCertificateCheckTaskExecutor : IScheduledTaskExecutor
{
    public const string EnvironmentParameter = "Environment";
    public const string FailOnExpiredParameter = "FailOnExpired";
    private const int MaxParallel = 4;

    private readonly IOptionsMonitor<CertificateMonitoringConfig> _config;
    private readonly CertificateInspector _inspector;
    private readonly CertificateResultStore _results;
    private readonly CertificateAlertService? _alerts;

    public ScheduledCertificateCheckTaskExecutor(IOptionsMonitor<CertificateMonitoringConfig> config, CertificateInspector inspector, CertificateResultStore results, CertificateAlertService? alerts = null)
    {
        _config = config;
        _inspector = inspector;
        _results = results;
        _alerts = alerts;
    }

    public ScheduledTaskType Type => ScheduledTaskType.CertificateCheck;

    public sealed record CheckOptions(string? Environment, bool FailOnExpired);

    public IReadOnlyList<string> ValidateParameters(ScheduledTaskDefinition task)
    {
        try { ParseOptions(task); return []; }
        catch (InvalidOperationException ex) { return [ex.Message]; }
    }

    public static CheckOptions ParseOptions(ScheduledTaskDefinition task)
    {
        var failRaw = ScheduledTaskParameters.Get(task, FailOnExpiredParameter);
        bool fail = true;
        if (failRaw != null && !bool.TryParse(failRaw, out fail))
            throw new InvalidOperationException($"Task parameter '{FailOnExpiredParameter}' must be true or false.");
        return new CheckOptions(ScheduledTaskParameters.Get(task, EnvironmentParameter), fail);
    }

    /// <summary>Enabled endpoints in scope for the given environment filter (null = all).</summary>
    public static IReadOnlyList<MonitoredCertificateEndpoint> SelectEndpoints(CertificateMonitoringConfig config, string? environment) =>
        config.Endpoints
            .Where(e => e.Enabled && !string.IsNullOrWhiteSpace(e.Id))
            .Where(e => environment == null || string.Equals(e.Environment?.Trim(), environment, StringComparison.OrdinalIgnoreCase))
            .ToList();

    public async Task<string?> ExecuteAsync(ScheduledTaskDefinition task, CancellationToken ct)
    {
        var options = ParseOptions(task);
        var config = _config.CurrentValue;
        var endpoints = SelectEndpoints(config, options.Environment);
        if (endpoints.Count == 0)
            return "No monitored certificate endpoints in scope.";

        var warningDays = Math.Clamp(config.WarningDays, 1, 3650);
        var checkedResults = new List<CertificateInspectionResult>();
        var transitions = new List<CertificateStatusTransition>();
        var gate = new object();

        await Parallel.ForEachAsync(endpoints, new ParallelOptions { MaxDegreeOfParallelism = MaxParallel, CancellationToken = ct }, async (endpoint, token) =>
        {
            var previous = _results.Get(endpoint.Id)?.Result.Status;
            var result = await _inspector.InspectAsync(endpoint.Host, endpoint.Port, endpoint.Protocol, warningDays, ct: token);
            _results.Set(new CertificateEndpointResult { EndpointId = endpoint.Id, Environment = endpoint.Environment ?? string.Empty, Result = result });
            lock (gate)
            {
                checkedResults.Add(result);
                transitions.Add(new CertificateStatusTransition(endpoint, previous, result));
            }
        });

        _results.Prune(config.Endpoints.Select(e => e.Id));

        var summary = Summarize(checkedResults);
        if (_alerts != null && await _alerts.NotifyAsync(transitions, ct) is { } alertNote)
            summary += " " + alertNote;
        var bad = checkedResults.Count(r => r.Status is CertificateStatus.Expired or CertificateStatus.Error or CertificateStatus.NotYetValid);
        if (options.FailOnExpired && bad > 0)
            throw new InvalidOperationException(summary);
        return summary;
    }

    public static string Summarize(IReadOnlyCollection<CertificateInspectionResult> results)
    {
        int Count(CertificateStatus s) => results.Count(r => r.Status == s);
        return $"{results.Count} endpoint(s) checked: {Count(CertificateStatus.Ok)} valid, {Count(CertificateStatus.Expiring)} expiring, " +
               $"{Count(CertificateStatus.Expired)} expired, {Count(CertificateStatus.NotYetValid)} not yet valid, {Count(CertificateStatus.Error)} unreachable.";
    }
}
