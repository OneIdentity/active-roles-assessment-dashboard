using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.Licensing;

namespace ActiveRoles.Dashboard.Controllers;

public partial class DashboardController
{
    /// <summary>Server-side licensing calculations (formerly the legacy Razor Licensing page).</summary>
    private LicensingView BuildLicensing(DashboardSummary summary, bool includeSourceBreakdown)
    {
        var view = new LicensingView();
        var managed = summary.ManagedObjectStatistics;
        if (includeSourceBreakdown)
        {
            var projection = LicensingSourceExclusions.Project(managed, _arConfig.CurrentValue.Licensing.ExcludedSources);
            view.SourceBreakdown = new LicensingSourceBreakdown
            {
                Available = projection.Issues.Count == 0,
                Included = projection.Totals(false),
                Excluded = projection.Totals(true)
            };
        }
        if (managed.Error != null)
        {
            view.Error = managed.Error;
            return view;
        }

        // Historical trend: one series per source (domain total / partition total / tenant cloud-only).
        var points = managed.DataPoints.OrderBy(p => p.RunTime).ToList();
        view.TrendLabels = points.Select(p => p.RunTime.ToString("yyyy-MM-dd HH:mm")).ToList();
        var sources = points.SelectMany(p => p.Items)
            .Where(i => !string.Equals(i.Category, "SAAS", StringComparison.OrdinalIgnoreCase))
            .Select(i => (i.Category, i.DisplayName))
            .Distinct()
            .ToList();
        foreach (var (category, name) in sources)
        {
            var isAzure = string.Equals(category, "Azure", StringComparison.OrdinalIgnoreCase);
            view.Trend.Add(new LicensingTrendSeries
            {
                Name = name,
                Category = category,
                Values = points.Select(p =>
                {
                    var item = p.Items.FirstOrDefault(i => i.Category == category && i.DisplayName == name);
                    return item is null ? 0 : (isAzure ? item.CloudOnlyCount : item.Count);
                }).ToList()
            });
        }

        var cfg = _arConfig.CurrentValue.Licensing;
        var latest = points.LastOrDefault(p => p.Items.Count > 0) ?? points.LastOrDefault();
        if (latest != null)
        {
            int Total(string cat) => latest.Items
                .Where(i => string.Equals(i.Category, cat, StringComparison.OrdinalIgnoreCase)).Sum(i => i.Count);
            var domain = Total("Domain");
            var partition = Total("Partition");
            var azure = latest.Items
                .Where(i => string.Equals(i.Category, "Azure", StringComparison.OrdinalIgnoreCase)).Sum(i => i.CloudOnlyCount);
            var grand = domain + partition + azure;
            view.Thresholds =
            [
                new() { Key = "Domain", Total = domain, Threshold = Math.Max(0, cfg.DomainObjects) },
                new() { Key = "Partition", Total = partition, Threshold = Math.Max(0, cfg.PartitionObjects) },
                new() { Key = "Azure", Total = azure, Threshold = Math.Max(0, cfg.AzureObjects) },
                new() { Key = "Total", Total = grand, Threshold = Math.Max(0, cfg.TotalObjects) }
            ];
            view.OverThreshold = view.Thresholds.Any(t => t.Threshold > 0 && t.Total > t.Threshold);
        }

        // Composition (licensed) and excluded segments.
        var comp = view.Composition;
        var excl = view.Excluded;
        var addedDomainFromKpi = false;
        if (summary.EnabledUsers?.Items is { Count: > 0 } enabled)
        {
            foreach (var g in enabled.Where(i => i.IsManaged)
                .GroupBy(i => string.IsNullOrWhiteSpace(i.Domain) ? "(unknown)" : i.Domain)
                .OrderByDescending(g => g.Count()))
            {
                comp.Add(new() { Name = g.Key, Kind = "domain", Value = g.Count() });
                addedDomainFromKpi = true;
            }
            var adExcluded = enabled.Count(i => !i.IsManaged);
            if (adExcluded > 0)
                excl.Add(new() { Name = "Active Directory", Kind = "excluded-mgmt-ad", Value = adExcluded });
        }

        if (summary.DisabledUsers?.Items is { Count: > 0 } disabled)
        {
            foreach (var g in disabled
                .GroupBy(i => string.IsNullOrWhiteSpace(i.Domain) ? "(unknown)" : i.Domain)
                .OrderByDescending(g => g.Count()))
                excl.Add(new() { Name = g.Key, Kind = "domain-disabled", Value = g.Count() });
        }

        if (latest != null)
        {
            if (!addedDomainFromKpi)
            {
                foreach (var d in latest.Items
                    .Where(i => string.Equals(i.Category, "Domain", StringComparison.OrdinalIgnoreCase) && i.Count > 0)
                    .OrderByDescending(i => i.Count))
                    comp.Add(new() { Name = d.DisplayName, Kind = "domain", Value = d.Count });
            }

            var azureItems = latest.Items
                .Where(i => string.Equals(i.Category, "Azure", StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var t in azureItems.Where(i => i.CloudOnlyCount > 0).OrderByDescending(i => i.CloudOnlyCount))
                comp.Add(new() { Name = t.DisplayName, Kind = "tenant", Value = t.CloudOnlyCount });
            foreach (var t in azureItems.Where(i => i.HybridCount > 0).OrderByDescending(i => i.HybridCount))
                excl.Add(new() { Name = t.DisplayName, Kind = "tenant-hybrid", Value = t.HybridCount });
            foreach (var t in azureItems.Where(i => i.GuestCount > 0).OrderByDescending(i => i.GuestCount))
                excl.Add(new() { Name = t.DisplayName, Kind = "tenant-guest", Value = t.GuestCount });
        }

        if (summary.EntraTotals?.Error == null && summary.EntraTotals != null)
        {
            var entraExcluded = summary.EntraTotals.EntraUsers(onPremSynced: false).Items.Count(i => !i.IsManaged);
            if (entraExcluded > 0)
            {
                var remaining = entraExcluded;
                foreach (var seg in comp.Where(s => s.Kind == "tenant"))
                {
                    if (remaining <= 0) break;
                    var take = Math.Min(remaining, seg.Value);
                    seg.Value -= take;
                    remaining -= take;
                }
                comp.RemoveAll(s => s.Kind == "tenant" && s.Value <= 0);
                excl.Add(new() { Name = "Entra ID", Kind = "excluded-mgmt-cloud", Value = entraExcluded });
            }
        }

        return view;
    }
}
