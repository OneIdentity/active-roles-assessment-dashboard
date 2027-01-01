using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Models.Definitions;
using Xunit;

namespace ActiveRoles.Dashboard.Tests.Definitions;

[Collection(DefinitionCatalogCollection.Name)]
public sealed class DefinitionCatalogTests
{
    [Fact]
    public void Embedded_definitions_project_to_the_compiled_in_lists()
    {
        var legacyKpis = DefinitionCatalog.LegacyKpis.ToList();
        var legacyCategories = DefinitionCatalog.LegacyCategories.ToList();
        var legacyCharts = DefinitionCatalog.LegacyCharts.ToList();
        var registry = new DefinitionStore(DefinitionStore.LoadEmbedded(typeof(DefinitionStore).Assembly), null).Registry;

        try
        {
            DefinitionCatalog.Apply(registry);

            // Items defined only in the embedded files (such as the Licensing detail categories) have no
            // compiled-in counterpart; every compiled-in item must still project unchanged and in order.
            var categoryKeys = Keys(legacyCategories.Select(c => c.Key));
            Assert.Equal(Describe(legacyCategories), Describe(CategoryInfo.All.Where(c => categoryKeys.Contains(c.Key))));
            var chartKeys = Keys(legacyCharts.Select(c => c.Key));
            Assert.Equal(Describe(legacyCharts), Describe(ChartInfo.All.Where(c => chartKeys.Contains(c.Key))));
            var kpiKeys = Keys(legacyKpis.Select(k => k.Key));
            Assert.Equal(Describe(legacyKpis), Describe(KpiInfo.All.Where(k => kpiKeys.Contains(k.Key))));

            foreach (var dashboard in DashboardInfo.All)
            {
                var categories = CategoryInfo.ForDashboard(dashboard);
                Assert.NotEmpty(categories);
                foreach (var category in categories)
                {
                    var kpis = KpiInfo.ForCategory(category);
                    if (!categoryKeys.Contains(category.Key))
                    {
                        Assert.NotEmpty(kpis);
                        continue;
                    }

                    Assert.Equal(kpis.Count, legacyKpis.Count(k => k.CategoryKey == category.Key)
                        + kpis.Count(k => k.CategoryKey == category.Key && !kpiKeys.Contains(k.Key))
                        + (category.IsRiskCategory ? kpis.Count(k => k.CategoryKey != category.Key) : 0));
                }
            }
        }
        finally
        {
            DefinitionCatalog.Reset();
        }
    }

    [Fact]
    public void Disabled_definitions_are_removed()
    {
        var embedded = DefinitionStore.LoadEmbedded(typeof(DefinitionStore).Assembly);
        var target = embedded.SelectMany(s => s.Kpis).First(k => !embedded.SelectMany(s => s.Categories).SelectMany(c => c.Charts).SelectMany(c => c.Series).Any(s => s.KpiId == k.Id));
        var disabled = new CompositeKpi { Id = target.Id, CategoryId = target.CategoryId, DataSource = target.DataSource, Enabled = false, Sources = [target.Id] };
        var set = DefinitionStore.Merge([.. embedded, new DefinitionSet { Kpis = [disabled] }]);

        try
        {
            DefinitionCatalog.Apply(new DefinitionRegistry(set));

            Assert.DoesNotContain(KpiInfo.All, k => k.Key == target.Id);
        }
        finally
        {
            DefinitionCatalog.Reset();
        }
    }

    private static HashSet<string> Keys(IEnumerable<string> keys) => keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static List<string> Describe(IEnumerable<CategoryInfo> items) =>
        items.Select(c => $"{c.Key}|{c.DisplayName}|{c.DashboardKey}|{c.SortOrder}|{c.KpiSortOrder}|{c.IsOverviewCategory}|{c.IsRiskCategory}").ToList();

    private static List<string> Describe(IEnumerable<ChartInfo> items) =>
        items.OrderBy(c => c.Key).Select(c => $"{c.Key}|{c.Title}|{c.CategoryKey}|{c.Type}|{c.SortOrder}|{c.SourceSplitKpiKey}|{c.SliceOffset}|{c.DisableTypeToggle}|"
            + string.Join(",", c.Series.Select(s => $"{s.KpiKey}/{s.Label}/{s.CssColor}"))).ToList();

    private static List<string> Describe(IEnumerable<KpiInfo> items) =>
        items.Select(k => $"{k.Key}|{k.DisplayName}|{k.Label}|{k.CategoryKey}|{k.DataSource}|{k.CssColor}|{k.SectionId}|{k.HasDrilldown}|{k.SortOrder}|{k.IsRiskKpi}|{k.IsSegmentable}|{k.Searches.Count}").ToList();
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DefinitionCatalogCollection
{
    public const string Name = "DefinitionCatalog";
}
