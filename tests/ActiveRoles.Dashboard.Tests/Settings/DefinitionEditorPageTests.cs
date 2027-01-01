using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ActiveRoles.Dashboard.Pages;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Services.Definitions;
using ActiveRoles.Dashboard.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace ActiveRoles.Dashboard.Tests.Settings;

public sealed class DefinitionEditorPageTests
{
    [Fact]
    public async Task Admin_can_load_embedded_editor_and_save_without_consuming_settings_message()
    {
        const string userDn = "CN=Admin,DC=test,DC=local";
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        server.WithSearch("samAccountName=admin", [new JsonObject { ["objectClass"] = "user", ["sAMAccountName"] = "admin", ["edsaDomainNetbiosName"] = "TEST", ["distinguishedName"] = userDn }], priority: 20);
        server.WithSearch("name=AR Admins)", [new JsonObject { ["edsaMember"] = new JsonArray(userDn) }], priority: 20);
        var settings = AppSettingsBuilder.Default(server).Set("ActiveRoles:RoleGroups:ActiveRolesAdmins", "AR Admins").Build();
        using var app = new DashboardAppFactory(settings, server) { ConfigureFakeServiceAccount = true };
        using var client = app.CreateNonRedirectingClient();
        var login = new HttpRequestMessage(HttpMethod.Post, "/Login")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Username"] = FakeActiveRolesServer.ValidUser,
                ["Password"] = FakeActiveRolesServer.ValidPassword
            })
        };
        login.Headers.Accept.ParseAdd("application/json");
        var loginResponse = await client.SendAsync(login);
        Assert.Contains("/app/", await loginResponse.Content.ReadAsStringAsync());

        var response = await client.GetAsync("/DefinitionEdit?kind=Category&embedded=true");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        if (response.Headers.TryGetValues("X-Frame-Options", out var options))
            Assert.All(options, option => Assert.Equal("SAMEORIGIN", option, ignoreCase: true));
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("def-edit-embedded", html);
        Assert.Contains("name=\"Embedded\"", html);
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(token.Success);
        var dataset = await client.GetStringAsync("/DefinitionEdit?kind=Dataset&embedded=true");
        Assert.Contains("name=\"Fields.RetrievalFilter\"", dataset);
        var composite = await client.GetStringAsync("/DefinitionEdit?kind=Kpi&KpiKind=Composite&embedded=true");
        Assert.Contains("name=\"Fields.Sources\"", composite);
        Assert.Contains("name=\"embedded\" value=\"true\"", composite);
        var derived = await client.GetStringAsync("/DefinitionEdit?kind=Kpi&KpiKind=Derived&embedded=true");
        Assert.Contains("name=\"Fields.SourceDatasetId\"", derived);

        var invalid = await client.PostAsync("/DefinitionEdit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token.Groups[1].Value,
            ["Kind"] = "Category",
            ["Embedded"] = "true",
            ["Json"] = "{invalid",
            ["Fields.Id"] = "InvalidCategory"
        }));
        var invalidHtml = await invalid.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
        Assert.Contains("def-edit-embedded", invalidHtml);
        Assert.Contains("InvalidCategory", invalidHtml);
        Assert.DoesNotContain("definition-editor-saved", invalidHtml);

        var save = await client.PostAsync("/DefinitionEdit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token.Groups[1].Value,
            ["Kind"] = "Category",
            ["Embedded"] = "true",
            ["Json"] = "{\"id\":\"NewCategory\",\"dashboardId\":\"ActiveDirectory\",\"fallbackText\":\"Example\"}",
            ["Fields.Id"] = "NewCategory",
            ["Fields.DashboardId"] = "ActiveDirectory",
            ["Fields.FallbackText"] = "Example",
            ["Fields.Enabled"] = "true"
        }));
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        Assert.Contains("definition-editor-saved", await save.Content.ReadAsStringAsync());
        var settingsHtml = WebUtility.HtmlDecode(await client.GetStringAsync("/Settings"));
        Assert.Contains("NewCategory", settingsHtml);
        Assert.Contains("defToolbar", settingsHtml);
        Assert.Contains("defEditor", settingsHtml);
        Assert.Contains("data-add-kind=\"Kpi\" title=\"Add KPI\" aria-label=\"Add KPI\"", settingsHtml);
        Assert.Contains("data-add-kind=\"Category\" title=\"Add category\" aria-label=\"Add category\"", settingsHtml);
        Assert.Contains("data-add-kind=\"Dataset\" title=\"Add dataset\" aria-label=\"Add dataset\"", settingsHtml);
        Assert.Contains("id=\"defEdit\" title=\"Edit\" aria-label=\"Edit\"", settingsHtml);
        Assert.Contains("id=\"defDelete\" title=\"Remove\" aria-label=\"Remove\"", settingsHtml);
        Assert.Contains("id=\"defClone\" title=\"Clone\" aria-label=\"Clone\" disabled", settingsHtml);
        Assert.Contains("type=\"checkbox\" class=\"def-system-select\"", settingsHtml);
        Assert.Contains("data-id=\"NewCategory\" data-file=\"custom.definitions.json\"", settingsHtml);
        Assert.Contains("Custom definition 'NewCategory' saved.", settingsHtml);
        var edit = await client.GetStringAsync("/DefinitionEdit?kind=Category&id=NewCategory&embedded=true");
        Assert.Contains("value=\"NewCategory\"", edit);
        Assert.Contains("value=\"Example\"", edit);
        var admin = app.Services.GetRequiredService<DefinitionAdminService>();
        Assert.NotNull(admin.GetJson(DefinitionKind.Category, "NewCategory", system: false));
        var systemCategory = admin.List().First(entry => entry.Origin == DefinitionOrigin.System && entry.Kind == DefinitionKind.Category);
        var cloneUrl = $"/DefinitionEdit?kind=Category&id={Uri.EscapeDataString(systemCategory.Id)}&clone=true&embedded=true";
        var clone = WebUtility.HtmlDecode(await client.GetStringAsync(cloneUrl));
        Assert.Contains("def-edit-embedded", clone);
        Assert.Contains($"value=\"{systemCategory.Id}\"", clone);
        Assert.Matches("(?i)<input(?=[^>]*name=\"Clone\")(?=[^>]*value=\"true\")[^>]*>", clone);
        var systemJson = admin.GetJson(DefinitionKind.Category, systemCategory.Id, system: true)!;
        var systemFields = DefinitionFields.From(JsonNode.Parse(systemJson)!.AsObject());
        var cloneSave = await client.PostAsync("/DefinitionEdit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token.Groups[1].Value,
            ["Kind"] = "Category",
            ["Id"] = systemCategory.Id,
            ["Clone"] = "true",
            ["Embedded"] = "true",
            ["Json"] = systemJson,
            ["Fields.Id"] = "ClonedCategory",
            ["Fields.DashboardId"] = systemFields.DashboardId ?? "",
            ["Fields.FallbackText"] = systemFields.FallbackText ?? "",
            ["Fields.CategoryKind"] = systemFields.CategoryKind ?? "",
            ["Fields.KpiSortOrder"] = systemFields.KpiSortOrder ?? "",
            ["Fields.SortOrder"] = systemFields.SortOrder.ToString(),
            ["Fields.Enabled"] = systemFields.Enabled.ToString()
        }));
        Assert.Equal(HttpStatusCode.OK, cloneSave.StatusCode);
        Assert.Contains("definition-editor-saved", await cloneSave.Content.ReadAsStringAsync());
        Assert.NotNull(admin.GetJson(DefinitionKind.Category, "ClonedCategory", system: false));
        Assert.Equal(systemJson, admin.GetJson(DefinitionKind.Category, systemCategory.Id, system: true));
        Assert.Empty(admin.Save(DefinitionKind.Category, "{\"id\":\"AnotherCategory\",\"dashboardId\":\"ActiveDirectory\"}", null));
        var removal = await client.PostAsync("/Settings?handler=RemoveDefinitions", new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("__RequestVerificationToken", token.Groups[1].Value),
            new KeyValuePair<string, string>("selectedDefinitions", "Category:NewCategory:custom.definitions.json"),
            new KeyValuePair<string, string>("selectedDefinitions", "Category:AnotherCategory:custom.definitions.json")
        }));
        Assert.Equal(HttpStatusCode.OK, removal.StatusCode);
        Assert.Null(admin.GetJson(DefinitionKind.Category, "NewCategory", system: false));
        Assert.Null(admin.GetJson(DefinitionKind.Category, "AnotherCategory", system: false));
    }
}
