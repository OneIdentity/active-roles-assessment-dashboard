using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.AdLds;
using Microsoft.AspNetCore.Mvc;

namespace ActiveRoles.Dashboard.Controllers;

public partial class DashboardController
{
    [HttpGet("adlds/partitions")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> GetAdLdsPartitions()
    {
        var token = DashboardDataService.GetAccessToken(HttpContext);
        if (string.IsNullOrWhiteSpace(token)) return Unauthorized();
        var access = await _data.ResolveAccessAsync(HttpContext, token);
        if (!DashboardDataService.CanRequestAdLdsInventory(access))
            return NotFound();

        var inventory = await _data.LoadAdLdsInventoryAsync(HttpContext, access);
        if (inventory.DiscoveryError is not null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = inventory.DiscoveryError });
        if (!access.UsesFullVisibility && inventory.Partitions.Count == 0)
            return NotFound();
        return Ok(new { partitions = inventory.Partitions.Select(p => new AdLdsPartitionKey(p.Partition.ConfigurationNamingContext, p.Partition.NamingContext)) });
    }

    [HttpPost("adlds/query")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> QueryAdLds([FromBody] AdLdsQueryRequest request)
    {
        var token = DashboardDataService.GetAccessToken(HttpContext);
        if (string.IsNullOrWhiteSpace(token)) return Unauthorized();
        var access = await _data.ResolveAccessAsync(HttpContext, token);
        if (!DashboardDataService.CanRequestAdLdsInventory(access))
            return NotFound();

        var inventory = await _data.LoadAdLdsInventoryAsync(HttpContext, access);
        if (inventory.DiscoveryError is not null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = inventory.DiscoveryError });
        if (!access.UsesFullVisibility && inventory.Partitions.Count == 0)
            return NotFound();

        var selected = AdLdsPartitionSelection.Apply(inventory, request.SelectedPartitions);
        if (selected.DiscoveryError is not null)
            return BadRequest(new { error = selected.DiscoveryError });

        var metrics = AdLdsKpiProjection.Create(selected);
        AdLdsKpiProjection.Metric? detail = null;
        if (request.DetailKpiKey is not null && !metrics.TryGetValue(request.DetailKpiKey, out detail))
            return BadRequest(new { error = "Unknown AD LDS KPI." });

        return Ok(new
        {
            availablePartitions = inventory.Partitions.Select(p =>
            {
                var (name, error) = AdLdsInventoryCollector.ReadPartitionName(p);
                return new { configurationNamingContext = p.Partition.ConfigurationNamingContext, namingContext = p.Partition.NamingContext, displayName = name, nameError = error };
            }).ToList(),
            metrics = metrics.ToDictionary(pair => pair.Key, pair => new
            {
                value = pair.Value.Result.Error is null ? (long?)pair.Value.Result.Value : null,
                error = pair.Value.Result.Error
            }),
            partitionSummaries = selected.Partitions.Select(partition =>
            {
                var values = AdLdsKpiProjection.Create(new AdLdsInventory([partition], null));
                return new
                {
                    partition = new AdLdsPartitionKey(partition.Partition.ConfigurationNamingContext, partition.Partition.NamingContext),
                    users = new { value = values["AdLdsTotalUsers"].Result.Error is null ? (long?)values["AdLdsTotalUsers"].Result.Value : null, error = values["AdLdsTotalUsers"].Result.Error },
                    groups = new { value = values["AdLdsTotalGroups"].Result.Error is null ? (long?)values["AdLdsTotalGroups"].Result.Value : null, error = values["AdLdsTotalGroups"].Result.Error }
                };
            }).ToList(),
            detail = detail?.Table
        });
    }
}
