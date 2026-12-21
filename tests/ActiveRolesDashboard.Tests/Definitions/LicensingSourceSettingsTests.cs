using System.Text.Json.Nodes;
using ActiveRolesDashboard.Services;

namespace ActiveRolesDashboard.Tests.Definitions;

public class LicensingSourceSettingsTests
{
    private const string Id = "11111111-1111-1111-1111-111111111111";

    [Fact]
    public void Write_replaces_exclusions_without_changing_other_settings()
    {
        var root = JsonNode.Parse("""
            { "ApiBaseUrl": "https://example.test", "Licensing": { "DomainObjects": 50, "ExcludedSources": { "Azure.22222222-2222-2222-2222-222222222222": "Old" } } }
            """)!.AsObject();
        var selected = new LicensingSourceSelection(new Dictionary<string, string> { [$"domain.{{{Id}}}"] = "Test domain" }, []);

        LicensingSourceSettings.Write(root, selected);

        Assert.Equal("https://example.test", root["ApiBaseUrl"]!.GetValue<string>());
        var licensing = root["Licensing"]!.AsObject();
        Assert.Equal(50, licensing["DomainObjects"]!.GetValue<int>());
        var exclusions = licensing["ExcludedSources"]!.AsObject();
        Assert.Single(exclusions);
        Assert.Equal("Test domain", exclusions[$"Domain.{Id}"]!.GetValue<string>());
    }

    [Fact]
    public void Write_creates_section_and_can_clear_local_exclusions()
    {
        var root = new JsonObject();
        LicensingSourceSettings.Write(root, new(new Dictionary<string, string> { [$"Partition.{Id}"] = "Test" }, []));
        LicensingSourceSettings.Write(root, new(new Dictionary<string, string>(), []));
        Assert.Empty(root["Licensing"]!["ExcludedSources"]!.AsObject());
    }

    [Fact]
    public void Write_rejects_errors_and_invalid_keys_without_mutating_the_document()
    {
        foreach (var selection in new[]
        {
            new LicensingSourceSelection(new Dictionary<string, string>(), ["Invalid inventory"]),
            new LicensingSourceSelection(new Dictionary<string, string> { ["invalid"] = "Test" }, []),
            new LicensingSourceSelection(new Dictionary<string, string> { [$"Domain.{Id}"] = "One", [$"domain.{{{Id}}}"] = "Two" }, [])
        })
        {
            var root = new JsonObject { ["Existing"] = true };
            Assert.ThrowsAny<Exception>(() => LicensingSourceSettings.Write(root, selection));
            Assert.Equal("{\"Existing\":true}", root.ToJsonString());
        }
    }

    [Fact]
    public void Write_rejects_invalid_existing_licensing_section()
    {
        var root = new JsonObject { ["Licensing"] = "invalid" };
        Assert.Throws<InvalidDataException>(() => LicensingSourceSettings.Write(root, new(new Dictionary<string, string>(), [])));
        Assert.Equal("invalid", root["Licensing"]!.GetValue<string>());
    }
}
