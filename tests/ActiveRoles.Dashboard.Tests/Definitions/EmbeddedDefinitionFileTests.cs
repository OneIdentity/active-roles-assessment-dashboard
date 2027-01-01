using System.Reflection;
using ActiveRoles.Dashboard.Models.Definitions;
using Xunit;

namespace ActiveRoles.Dashboard.Tests.Definitions;

[Collection(DefinitionCatalogCollection.Name)]
public class EmbeddedDefinitionFileTests
{
    private const string ResourcePrefix = "ActiveRoles.Dashboard.Definitions.";
    private const string ResourceSuffix = ".definitions.json";

    private static readonly Assembly AppAssembly = typeof(DefinitionSet).Assembly;

    [Fact]
    public void Embedded_files_contain_every_kpi_category_and_chart()
    {
        var sets = LoadEmbedded().Values.ToList();
        var hidden = sets.SelectMany(s => s.Categories).Where(c => c.Kind == CategoryKind.Hidden).Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var kpis = sets.SelectMany(s => s.Kpis).ToList();
        var categories = sets.SelectMany(s => s.Categories).Where(c => !hidden.Contains(c.Id)).ToList();

        // The embedded files are the source of truth: they contain every compiled-in item and may add
        // definition-only items (such as the Licensing detail categories).
        var visibleKpiIds = kpis.Where(k => !hidden.Contains(k.CategoryId)).Select(k => k.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var categoryIds = categories.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var chartIds = categories.SelectMany(c => c.Charts).Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Empty(DefinitionCatalog.LegacyKpis.Select(k => k.Key).Where(k => !visibleKpiIds.Contains(k)));
        Assert.Empty(DefinitionCatalog.LegacyCategories.Select(c => c.Key).Where(k => !categoryIds.Contains(k)));
        Assert.Empty(DefinitionCatalog.LegacyCharts.Select(c => c.Key).Where(k => !chartIds.Contains(k)));
        Assert.Equal(kpis.Count, kpis.Select(k => k.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var datasetIds = sets.SelectMany(s => s.Datasets).Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.All(kpis.OfType<SearchKpi>(), k => Assert.Contains(k.DatasetId, datasetIds));
        Assert.All(kpis.OfType<ObjectKpi>(), k => Assert.Contains(k.DatasetId, datasetIds));
    }

    [Fact]
    public void Every_static_kpi_is_listed_and_records_its_data_source()
    {
        var declared = typeof(Core.KpiInfo)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(Core.KpiInfo))
            .Select(f => ((Core.KpiInfo)f.GetValue(null)!).Key)
            .ToList();

        Assert.Equal(declared.Order(), DefinitionCatalog.LegacyKpis.Select(k => k.Key).Order());

        // DataSource is recorded on every initializer: the file text must name it once per KPI.
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "ActiveRoles.Dashboard.Core", "Catalog", "KpiInfo.cs"));
        var missing = declared.Where(key => !System.Text.RegularExpressions.Regex.IsMatch(
            source, $@"Key = ""{key}"",[^\r\n]*DataSource = DataSource\.\w+")).ToList();
        Assert.Empty(missing);
    }

    private static Dictionary<string, DefinitionSet> LoadEmbedded()
    {
        var result = new Dictionary<string, DefinitionSet>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in AppAssembly.GetManifestResourceNames()
                     .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal) && n.EndsWith(ResourceSuffix, StringComparison.Ordinal)))
        {
            using var stream = AppAssembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            result[name[ResourcePrefix.Length..^ResourceSuffix.Length]] = DefinitionJson.Deserialize(reader.ReadToEnd());
        }

        return result;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ActiveRoles.Dashboard.csproj")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
