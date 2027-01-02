using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Definitions;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.AdLds;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Controllers;

/// <summary>Caller-scoped, on-demand AD LDS connectivity diagnostics.</summary>
[ApiController]
[Route("api/diagnostics/adlds")]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdLdsDiagnosticsController(
    DashboardDataService data,
    DiagnosticsTargetProvider targetProvider,
    DiagnosticsService diagnostics,
    PerformanceTrendStore trendStore,
    IOptionsMonitor<ActiveRolesConfig> config,
    ILogger<AdLdsDiagnosticsController> logger) : ControllerBase
{
    public sealed class Request
    {
        public List<AdLdsPartitionKey>? SelectedPartitions { get; set; }
        public List<string>? TargetIds { get; set; }
        public DiagnosticsTestType? TestType { get; set; }
        public int? PeriodHours { get; set; }
    }

    [HttpPost("targets")]
    public async Task<IActionResult> Targets([FromBody] Request request)
    {
        var (targets, error) = await ResolveTargetsAsync(request.SelectedPartitions);
        if (error is not null) return error;
        return Ok(targets!.Select(t => new
        {
            t.Id, t.Name, serverType = t.ServerType.ToString(),
            applicableTests = t.ApplicableTests.Select(x => x.ToString())
        }));
    }

    [HttpPost("trends")]
    public async Task<IActionResult> Trends([FromBody] Request request)
    {
        var (targets, error) = await ResolveTargetsAsync(request.SelectedPartitions);
        if (error is not null) return error;
        var options = config.CurrentValue.PerformanceTrending;
        var retention = options.RetentionWindow;
        var window = request.PeriodHours is > 0 && TimeSpan.FromHours(request.PeriodHours.Value) < retention
            ? TimeSpan.FromHours(request.PeriodHours.Value) : retention;
        var allowed = targets!.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var series = trendStore.GetSeries(DiagnosticsDashboard.AdLds, window, retention)
            .Where(s => allowed.Contains(s.TargetId)).ToList();
        var samples = series.SelectMany(s => s.Samples).ToList();
        return Ok(new
        {
            dashboard = DiagnosticsDashboard.AdLds.ToString(),
            intervalMinutes = options.EffectiveIntervalMinutes,
            retentionHours = options.RetentionHours,
            oldestSampleUtc = samples.Count > 0 ? (DateTimeOffset?)samples.Min(s => s.TimestampUtc) : null,
            newestSampleUtc = samples.Count > 0 ? (DateTimeOffset?)samples.Max(s => s.TimestampUtc) : null,
            series,
            samplingEnabled = options.Enabled,
            samplingFailed = trendStore.AdLdsSamplingFailed
        });
    }

    [HttpPost("run")]
    public async Task<IActionResult> Run([FromBody] Request request, CancellationToken cancellationToken)
    {
        var (targets, error) = await ResolveTargetsAsync(request.SelectedPartitions);
        if (error is not null) return error;
        if (request.TargetIds is not { Count: > 0 } || request.TargetIds.Any(string.IsNullOrWhiteSpace)
            || request.TargetIds.Distinct(StringComparer.Ordinal).Count() != request.TargetIds.Count
            || request.TargetIds.Any(id => !targets!.Any(t => t.Id == id)))
            return BadRequest(new { error = "The selected AD LDS targets are invalid or no longer available." });
        if (request.TestType is not null and not (DiagnosticsTestType.TcpConnect or DiagnosticsTestType.LdapBind))
            return BadRequest(new { error = "The selected AD LDS test is invalid." });

        var result = await diagnostics.RunAsync(new DiagnosticsRequest
        {
            Dashboard = DiagnosticsDashboard.AdLds,
            TargetIds = request.TargetIds,
            TestType = request.TestType
        }, targets!, cancellationToken);
        return Ok(new
        {
            dashboard = result.Dashboard.ToString(), result.StartedUtc, result.CompletedUtc,
            result.OkCount, result.WarnCount, result.FailCount,
            probes = result.Probes.Select(p => new
            {
                p.TargetId, p.TargetName, serverType = p.ServerType.ToString(), testType = p.TestType.ToString(),
                status = p.Status.ToString(), p.LatencyMs, p.Message
            })
        });
    }

    private async Task<(IReadOnlyList<DiagnosticsTarget>? Targets, IActionResult? Error)> ResolveTargetsAsync(
        IReadOnlyCollection<AdLdsPartitionKey>? selectedPartitions)
    {
        var token = DashboardDataService.GetAccessToken(HttpContext);
        if (string.IsNullOrWhiteSpace(token)) return (null, Unauthorized());
        var access = await data.ResolveAccessAsync(HttpContext, token);
        if (!access.UsesFullVisibility || !access.HasPermission(DashboardPermission.ViewAdLdsDashboard)
            || !access.HasPermission(DashboardPermission.RunAdLdsPerformanceTests))
            return (null, Forbid());

        var discovery = await data.LoadAdLdsPartitionsAsync(HttpContext, access);
        if (discovery.Error is not null)
            return (null, StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = discovery.Error }));
        var empty = new DatasetResult([], null);
        var inventory = new AdLdsInventory(discovery.Partitions.Select(p => new AdLdsPartitionInventory(p, empty, empty)).ToList(), null);
        var selected = AdLdsPartitionSelection.Apply(inventory, selectedPartitions);
        if (selected.DiscoveryError is not null) return (null, BadRequest(new { error = selected.DiscoveryError }));

        try
        {
            var instances = await data.LoadAdLdsInstancesAsync(HttpContext, access, selected.Partitions.Select(p => p.Partition).ToList());
            return (targetProvider.BuildAdLdsTargets(instances), null);
        }
        catch (Exception ex) when (ex is InvalidDataException or HttpRequestException or JsonException or TaskCanceledException)
        {
            if (HttpContext.RequestAborted.IsCancellationRequested) throw;
            logger.LogWarning(ex, "AD LDS diagnostics target discovery failed");
            return (null, StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = "AD LDS diagnostics targets could not be resolved." }));
        }
    }
}
