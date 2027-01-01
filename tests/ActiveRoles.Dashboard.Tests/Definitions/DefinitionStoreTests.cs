using ActiveRoles.Dashboard.Models.Definitions;
using Xunit;

namespace ActiveRoles.Dashboard.Tests.Definitions;

public sealed class DefinitionStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ar-defs-" + Guid.NewGuid().ToString("N"));

    public DefinitionStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static IReadOnlyList<DefinitionSet> Embedded() => DefinitionStore.LoadEmbedded(typeof(DefinitionStore).Assembly);

    [Fact]
    public void Embedded_definitions_are_valid_and_complete()
    {
        var sets = Embedded();
        var store = new DefinitionStore(sets, null);

        Assert.Empty(DefinitionValidator.Validate(store.Registry.Set));
        var hidden = store.Registry.Set.Categories.Where(c => c.Kind == CategoryKind.Hidden).Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Embedded-only items (e.g. AD LDS) have no compiled-in counterpart, so check completeness rather than equal counts.
        Assert.Subset(
            store.Registry.Kpis.Values.Where(k => !hidden.Contains(k.CategoryId)).Select(k => k.Id).ToHashSet(StringComparer.OrdinalIgnoreCase),
            DefinitionCatalog.LegacyKpis.Select(k => k.Key).ToHashSet(StringComparer.OrdinalIgnoreCase));
        Assert.Subset(
            store.Registry.Categories.Values.Where(c => !hidden.Contains(c.Id)).Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase),
            DefinitionCatalog.LegacyCategories.Select(c => c.Key).ToHashSet(StringComparer.OrdinalIgnoreCase));
        Assert.False(store.OverridesApplied);
        Assert.False(store.HasPendingChanges);
    }

    [Fact]
    public void Valid_override_replaces_item_with_same_id()
    {
        var embedded = Embedded();
        var kpi = embedded.SelectMany(s => s.Kpis).First();
        File.WriteAllText(Path.Combine(_dir, "custom.definitions.json"),
            $$"""{ "kpis": [ { "kind": "Composite", "id": "{{kpi.Id}}", "categoryId": "{{kpi.CategoryId}}", "dataSource": "ActiveRoles", "enabled": false, "sources": ["{{kpi.Id}}"] } ] }""");

        var store = new DefinitionStore(embedded, _dir);

        Assert.True(store.OverridesApplied);
        Assert.Empty(store.OverrideErrors);
        Assert.IsType<CompositeKpi>(store.Registry.Kpis[kpi.Id]);
        Assert.False(store.Registry.Kpis[kpi.Id].Enabled);
        Assert.Equal(embedded.Sum(s => s.Kpis.Count), store.Registry.Kpis.Count);
    }

    [Fact]
    public void Invalid_override_falls_back_to_embedded()
    {
        File.WriteAllText(Path.Combine(_dir, "bad.definitions.json"),
            """{ "kpis": [ { "kind": "Composite", "id": "NewKpi", "categoryId": "NoSuchCategory", "dataSource": "ActiveRoles", "sources": ["Missing"] } ] }""");

        var store = new DefinitionStore(Embedded(), _dir);

        Assert.False(store.OverridesApplied);
        Assert.Contains(store.OverrideErrors, e => e.Contains("NoSuchCategory"));
        Assert.False(store.Registry.Kpis.ContainsKey("NewKpi"));
    }

    [Fact]
    public void Malformed_override_falls_back_to_embedded()
    {
        File.WriteAllText(Path.Combine(_dir, "broken.definitions.json"), "{ not json");

        var store = new DefinitionStore(Embedded(), _dir);

        Assert.False(store.OverridesApplied);
        Assert.Single(store.OverrideErrors);
    }

    [Fact]
    public void Override_with_unsupported_schema_version_is_ignored()
    {
        File.WriteAllText(Path.Combine(_dir, "future.definitions.json"), "{ \"schemaVersion\": 99 }");

        var store = new DefinitionStore(Embedded(), _dir);

        Assert.False(store.OverridesApplied);
        Assert.Contains(store.OverrideErrors, e => e.Contains("schemaVersion 99"));
    }

    [Fact]
    public void Override_changes_after_load_are_pending()
    {
        var store = new DefinitionStore(Embedded(), _dir);
        Assert.False(store.HasPendingChanges);

        File.WriteAllText(Path.Combine(_dir, "new.definitions.json"), "{}");

        Assert.True(store.HasPendingChanges);
    }

    [Fact]
    public void Pending_overrides_are_listed_and_validated_without_being_applied()
    {
        var store = new DefinitionStore(Embedded(), _dir);
        File.WriteAllText(Path.Combine(_dir, "bad.definitions.json"),
            """{ "kpis": [ { "kind": "Composite", "id": "NewKpi", "categoryId": "NoSuchCategory", "dataSource": "ActiveRoles", "sources": ["Missing"] } ] }""");

        Assert.True(store.HasPendingChanges);
        Assert.Equal(["bad.definitions.json"], store.CurrentOverrideFiles);
        Assert.Contains(store.ValidateCurrentOverrides(), e => e.Contains("NoSuchCategory"));
        Assert.False(store.Registry.Kpis.ContainsKey("NewKpi"));
        Assert.Empty(store.OverrideErrors);
    }

    [Fact]
    public void Valid_pending_overrides_report_no_errors()
    {
        var store = new DefinitionStore(Embedded(), _dir);
        File.WriteAllText(Path.Combine(_dir, "empty.definitions.json"), "{}");

        Assert.True(store.HasPendingChanges);
        Assert.Empty(store.ValidateCurrentOverrides());
    }

    [Fact]
    public void Invalid_embedded_definitions_throw()
    {
        var bad = new DefinitionSet { Kpis = [new CompositeKpi { Id = "X", CategoryId = "Missing" }] };

        Assert.Throws<InvalidOperationException>(() => new DefinitionStore([bad], null));
    }

    [Fact]
    public void Duplicate_ids_across_embedded_files_are_rejected()
    {
        var cat = new CategoryDefinition { Id = "C", DashboardId = "D" };

        Assert.Throws<InvalidOperationException>(() => new DefinitionStore(
            [new DefinitionSet { Categories = [cat] }, new DefinitionSet { Categories = [cat] }], null));
    }
}
