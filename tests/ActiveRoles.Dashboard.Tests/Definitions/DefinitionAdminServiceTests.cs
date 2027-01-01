using System.Text.Json.Nodes;
using ActiveRoles.Dashboard.Models.Definitions;
using ActiveRoles.Dashboard.Pages;
using ActiveRoles.Dashboard.Services.Definitions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace ActiveRoles.Dashboard.Tests.Definitions;

public sealed class DefinitionAdminServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ar-defadmin-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private DefinitionAdminService Create() =>
        new(new DefinitionStore(DefinitionStore.LoadEmbedded(typeof(DefinitionStore).Assembly), _dir));

    private static string CustomCategory(string id = "Custom_Cat") =>
        $$"""{ "id": "{{id}}", "dashboardId": "{{Models.DashboardInfo.ActiveDirectory.Key}}", "fallbackText": "Custom" }""";

    private static string CompositeKpi(string id, string categoryId, string source) =>
        $$"""{ "kind": "Composite", "id": "{{id}}", "categoryId": "{{categoryId}}", "dataSource": "ActiveRoles", "sources": ["{{source}}"] }""";

    [Fact]
    public void Save_creates_custom_file_with_category_and_kpi()
    {
        var admin = Create();
        var existingKpi = admin.KpiIds()[0];

        Assert.Empty(admin.Save(DefinitionKind.Category, CustomCategory(), null));
        Assert.Empty(admin.Save(DefinitionKind.Kpi, CompositeKpi("Custom_Kpi", "Custom_Cat", existingKpi), null));

        var set = DefinitionStore.ReadFile(Path.Combine(_dir, DefinitionAdminService.CustomFileName));
        Assert.Single(set.Categories);
        Assert.IsType<CompositeKpi>(Assert.Single(set.Kpis));

        var entries = admin.List();
        Assert.Contains(entries, e => e.Id == "Custom_Kpi" && e.Origin == DefinitionOrigin.Custom && e.Editable);
        Assert.Contains(entries, e => e.Id == "Custom_Cat" && e.Kind == DefinitionKind.Category);
    }

    [Fact]
    public void Save_rejects_invalid_reference_without_writing()
    {
        var admin = Create();

        var errors = admin.Save(DefinitionKind.Kpi, CompositeKpi("Custom_Kpi", "NoSuchCategory", "Missing"), null);

        Assert.NotEmpty(errors);
        Assert.False(File.Exists(Path.Combine(_dir, DefinitionAdminService.CustomFileName)));
    }

    [Fact]
    public void Remove_rejects_category_still_in_use()
    {
        var admin = Create();
        admin.Save(DefinitionKind.Category, CustomCategory(), null);
        admin.Save(DefinitionKind.Kpi, CompositeKpi("Custom_Kpi", "Custom_Cat", admin.KpiIds()[0]), null);

        Assert.NotEmpty(admin.Remove(DefinitionKind.Category, "Custom_Cat"));
        Assert.Empty(admin.Remove(DefinitionKind.Kpi, "Custom_Kpi"));
        Assert.Empty(admin.Remove(DefinitionKind.Category, "Custom_Cat"));
        Assert.DoesNotContain(admin.List(), e => e.Origin != DefinitionOrigin.System);
    }

    [Fact]
    public void Dependents_lists_every_referencing_kpi()
    {
        var admin = Create();
        admin.Save(DefinitionKind.Category, CustomCategory(), null);
        admin.Save(DefinitionKind.Kpi, CompositeKpi("Custom_A", "Custom_Cat", admin.KpiIds()[0]), null);
        admin.Save(DefinitionKind.Kpi, CompositeKpi("Custom_B", "Custom_Cat", "Custom_A"), null);

        Assert.Equal(["KPI 'Custom_A'", "KPI 'Custom_B'"], admin.Dependents(DefinitionKind.Category, "Custom_Cat").Order());
        Assert.Equal(["KPI 'Custom_B'"], admin.Dependents(DefinitionKind.Kpi, "Custom_A"));
        Assert.Empty(admin.Dependents(DefinitionKind.Kpi, "Custom_B"));

        var error = Assert.Single(admin.Remove(DefinitionKind.Category, "Custom_Cat"));
        Assert.Contains("Custom_A", error);
        Assert.Contains("Custom_B", error);
        Assert.DoesNotContain("unknown", error);
    }

    [Fact]
    public void Cloned_system_kpi_with_same_id_is_an_override()
    {
        var admin = Create();
        var id = admin.List().First(e => e.Kind == DefinitionKind.Kpi).Id;
        var json = admin.GetJson(DefinitionKind.Kpi, id, system: true)!;

        Assert.Empty(admin.Save(DefinitionKind.Kpi, json, null));

        Assert.Contains(admin.List(), e => e.Id == id && e.Origin == DefinitionOrigin.Override);
        Assert.NotNull(admin.GetJson(DefinitionKind.Kpi, id, system: false));
    }

    [Fact]
    public void Rename_replaces_item_and_duplicate_add_is_rejected()
    {
        var admin = Create();
        admin.Save(DefinitionKind.Category, CustomCategory("Cat_A"), null);

        Assert.NotEmpty(admin.Save(DefinitionKind.Category, CustomCategory("Cat_A"), null));
        Assert.Empty(admin.Save(DefinitionKind.Category, CustomCategory("Cat_B"), "Cat_A"));

        var custom = admin.List().Where(e => e.Origin != DefinitionOrigin.System).Select(e => e.Id).ToList();
        Assert.Equal(["Cat_B"], custom);
    }

    private static string Selection(DefinitionKind kind, string id, string file = DefinitionAdminService.CustomFileName) =>
        $"{kind}:{id}:{file}";

    [Fact]
    public void RemoveMany_removes_a_cycle_and_its_category_together()
    {
        var admin = Create();
        Assert.Empty(admin.Save(DefinitionKind.Category, CustomCategory(), null));
        Assert.Empty(admin.Save(DefinitionKind.Kpi, CompositeKpi("Custom_A", "Custom_Cat", admin.KpiIds()[0]), null));
        Assert.Empty(admin.Save(DefinitionKind.Kpi, CompositeKpi("Custom_B", "Custom_Cat", "Custom_A"), null));
        Assert.Empty(admin.Save(DefinitionKind.Kpi, CompositeKpi("Custom_A", "Custom_Cat", "Custom_B"), "Custom_A"));

        Assert.Empty(admin.RemoveMany([
            Selection(DefinitionKind.Category, "custom_cat"),
            Selection(DefinitionKind.Kpi, "Custom_A"),
            Selection(DefinitionKind.Kpi, "Custom_B")]));

        var set = DefinitionStore.ReadFile(Path.Combine(_dir, DefinitionAdminService.CustomFileName));
        Assert.Empty(set.Categories);
        Assert.Empty(set.Kpis);
    }

    [Fact]
    public void RemoveMany_rejects_remaining_dependencies_without_changing_file()
    {
        var admin = Create();
        Assert.Empty(admin.Save(DefinitionKind.Category, CustomCategory(), null));
        Assert.Empty(admin.Save(DefinitionKind.Kpi, CompositeKpi("Custom_A", "Custom_Cat", admin.KpiIds()[0]), null));
        Assert.Empty(admin.Save(DefinitionKind.Kpi, CompositeKpi("Custom_B", "Custom_Cat", "Custom_A"), null));
        var path = Path.Combine(_dir, DefinitionAdminService.CustomFileName);
        var before = File.ReadAllText(path);

        var errors = admin.RemoveMany([Selection(DefinitionKind.Kpi, "Custom_A")]);

        Assert.Contains(errors, e => e.Contains("Custom_B") && e.Contains("Custom_A"));
        Assert.Equal(before, File.ReadAllText(path));
    }

    [Fact]
    public void RemoveMany_rejects_external_dependents_and_unreadable_override_files()
    {
        var admin = Create();
        Assert.Empty(admin.Save(DefinitionKind.Category, CustomCategory(), null));
        var customPath = Path.Combine(_dir, DefinitionAdminService.CustomFileName);
        var before = File.ReadAllText(customPath);
        var externalPath = Path.Combine(_dir, "other.definitions.json");
        File.WriteAllText(externalPath, $$"""{ "kpis": [ {{CompositeKpi("External_Kpi", "Custom_Cat", admin.KpiIds()[0])}} ] }""");

        var errors = admin.RemoveMany([Selection(DefinitionKind.Category, "Custom_Cat")]);
        Assert.Contains(errors, e => e.Contains("External_Kpi") && e.Contains("Custom_Cat"));
        Assert.Equal(before, File.ReadAllText(customPath));
        File.WriteAllText(externalPath, "{");
        Assert.NotEmpty(admin.RemoveMany([Selection(DefinitionKind.Category, "Custom_Cat")]));
        Assert.Equal(before, File.ReadAllText(customPath));
    }

    [Fact]
    public void RemoveMany_checks_charts_and_datasets_in_remaining_definitions()
    {
        var admin = Create();
        Assert.Empty(admin.Save(DefinitionKind.Dataset, """{ "id": "Custom_Data", "dataSource": "ActiveRoles" }""", null));
        var category = $$"""{ "id": "Custom_Cat", "dashboardId": "{{Models.DashboardInfo.ActiveDirectory.Key}}", "charts": [{ "id": "Chart", "series": [{ "datasetId": "Custom_Data", "groupBy": "name" }] }] }""";
        Assert.Empty(admin.Save(DefinitionKind.Category, category, null));
        var path = Path.Combine(_dir, DefinitionAdminService.CustomFileName);
        var before = File.ReadAllText(path);

        var errors = admin.RemoveMany([Selection(DefinitionKind.Dataset, "Custom_Data")]);
        Assert.Contains(errors, e => e.Contains("Chart") && e.Contains("Custom_Data"));
        Assert.Equal(before, File.ReadAllText(path));
        Assert.Empty(admin.RemoveMany([Selection(DefinitionKind.Dataset, "Custom_Data"), Selection(DefinitionKind.Category, "Custom_Cat")]));
    }

    [Fact]
    public void RemoveMany_restores_a_builtin_override_and_preserves_dependents()
    {
        var admin = Create();
        var id = admin.List().First(e => e.Kind == DefinitionKind.Kpi).Id;
        Assert.Empty(admin.Save(DefinitionKind.Kpi, admin.GetJson(DefinitionKind.Kpi, id, true)!, null));
        Assert.Empty(admin.Save(DefinitionKind.Category, CustomCategory(), null));
        Assert.Empty(admin.Save(DefinitionKind.Kpi, CompositeKpi("Custom_Kpi", "Custom_Cat", id), null));

        Assert.Empty(admin.RemoveMany([Selection(DefinitionKind.Kpi, id)]));

        Assert.Null(admin.GetJson(DefinitionKind.Kpi, id, false));
        Assert.NotNull(admin.GetJson(DefinitionKind.Kpi, id, true));
        Assert.NotNull(admin.GetJson(DefinitionKind.Kpi, "Custom_Kpi", false));
    }

    [Fact]
    public void RemoveMany_rejects_invalid_missing_duplicate_and_noneditable_selections_atomically()
    {
        var admin = Create();
        Assert.Empty(admin.Save(DefinitionKind.Category, CustomCategory(), null));
        var path = Path.Combine(_dir, DefinitionAdminService.CustomFileName);
        var before = File.ReadAllText(path);
        var valid = Selection(DefinitionKind.Category, "Custom_Cat");
        var system = admin.List().First(e => e.Origin == DefinitionOrigin.System && e.Kind == DefinitionKind.Category);
        string?[][] invalid = [
            [], [null], [""], ["Category:Custom_Cat"], ["999:Custom_Cat:custom.definitions.json"],
            [valid, Selection(DefinitionKind.Category, "Missing")],
            [valid, valid.ToLowerInvariant()],
            [valid, Selection(system.Kind, system.Id, "")],
            [valid, Selection(system.Kind, system.Id)],
            [valid, Selection(DefinitionKind.Category, "Custom_Cat", "other.definitions.json")]
        ];
        Assert.NotEmpty(admin.RemoveMany(null));
        foreach (var selection in invalid)
        {
            Assert.NotEmpty(admin.RemoveMany(selection!));
            Assert.Equal(before, File.ReadAllText(path));
        }
    }

    [Fact]
    public async Task RemoveDefinitions_handler_forbids_non_admins_before_deleting()
    {
        var admin = Create();
        Assert.Empty(admin.Save(DefinitionKind.Category, CustomCategory(), null));
        var options = Substitute.For<IOptionsMonitor<Models.ActiveRolesConfig>>();
        options.CurrentValue.Returns(new Models.ActiveRolesConfig());
        var roles = new Services.RoleService(null!, options, null!, null!, NullLogger<Services.RoleService>.Instance);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var summaryCache = new Services.PerUserSummaryCache(cache);
        var facts = new Services.DirectoryFactsResolver(roles, summaryCache, NullLogger<Services.DirectoryFactsResolver>.Instance);
        var http = new DefaultHttpContext { Session = Substitute.For<ISession>() };
        var page = new SettingsModel(options, null!, null!, null!, summaryCache, null!, roles, facts,
            null!, null!, admin, null!, null!, null!,
            new ActiveRoles.Dashboard.Tests.Infrastructure.TestOptionsMonitor<ActiveRoles.Dashboard.Models.NotificationsConfig>(new()),
            new ActiveRoles.Dashboard.Tests.Infrastructure.TestOptionsMonitor<ActiveRoles.Dashboard.Models.CertificateMonitoringConfig>(new()),
            null!)
        {
            PageContext = new PageContext { HttpContext = http }
        };

        var result = await page.OnPostRemoveDefinitionsAsync([Selection(DefinitionKind.Category, "Custom_Cat")]);

        Assert.IsType<ForbidResult>(result);
        Assert.NotNull(admin.GetJson(DefinitionKind.Category, "Custom_Cat", false));
    }

    [Fact]
    public void Fields_are_applied_to_json_and_preserve_other_properties()
    {
        var doc = JsonNode.Parse("""{ "kind": "Search", "id": "K", "charts": [ { "id": "c" } ], "retrieval": { "base": "x" } }""")!.AsObject();
        var fields = DefinitionFields.From(doc);
        fields.Id = "K2";
        fields.DatasetId = "Users";
        fields.EvaluationFilter = "enabled == true";
        fields.Attributes = "name, mail";

        fields.ApplyTo(doc, DefinitionKind.Kpi);

        Assert.Equal("K2", (string?)doc["id"]);
        Assert.Equal("Users", (string?)doc["datasetId"]);
        Assert.Null(doc["retrieval"]);
        Assert.Equal("enabled == true", (string?)doc["evaluation"]!["filter"]);
        Assert.Equal(2, doc["attributes"]!.AsArray().Count);
        Assert.NotNull(doc["charts"]);
    }
}
