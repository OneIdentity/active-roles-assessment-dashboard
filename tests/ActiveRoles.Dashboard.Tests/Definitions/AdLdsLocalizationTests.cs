using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.Json;
using System.Text.RegularExpressions;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Definitions;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.AdLds;
using Microsoft.Extensions.Logging.Abstractions;

namespace ActiveRoles.Dashboard.Tests.Definitions;

public class AdLdsLocalizationTests
{
    private static ResourceManager Resources() => new("ActiveRoles.Dashboard.Resources.AdLdsResources", typeof(AdLdsInventoryCollector).Assembly);

    private static Dictionary<string, string> Entries(ResourceSet set) => set.Cast<DictionaryEntry>()
        .ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value!);

    private static string[] Placeholders(string value) => Regex.Matches(value, @"\{\d+\}")
        .Select(match => match.Value).OrderBy(value => value).ToArray();

    [Theory]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("hu")]
    [InlineData("it")]
    public void Satellite_resources_contain_all_keys_and_matching_placeholders(string language)
    {
        var manager = Resources();
        var neutral = Entries(manager.GetResourceSet(CultureInfo.InvariantCulture, true, false)!);
        var set = manager.GetResourceSet(CultureInfo.GetCultureInfo(language), true, false);
        Assert.NotNull(set);
        var satellite = Entries(set);
        Assert.Equal(neutral.Keys.OrderBy(key => key), satellite.Keys.OrderBy(key => key));
        foreach (var (key, value) in neutral)
        {
            Assert.Equal(Placeholders(value), Placeholders(satellite[key]));
            _ = string.Format(CultureInfo.InvariantCulture, satellite[key], "arg0", "arg1", "arg2");
        }
    }

    [Fact]
    public void English_resources_fall_back_to_neutral()
    {
        Assert.Equal("TCP 123 reachable in 4 ms.", string.Format(Resources().GetString("TcpOk", CultureInfo.GetCultureInfo("en-US"))!, 123, 4));
    }

    [Fact]
    public async Task French_inventory_errors_preserve_context_and_canonical_columns()
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
        try
        {
            var collector = new AdLdsInventoryCollector(NullLogger.Instance);
            var discovery = await collector.DiscoverAsync((_, _, _, _) => throw new InvalidOperationException("technical detail"));
            Assert.Contains("Échec de la découverte", discovery.Error);
            Assert.Contains("InvalidOperationException", discovery.Error);
            Assert.Contains("technical detail", discovery.Error);

            const string partitionDn = "DC=example,DC=test";
            var partition = new AdLdsPartitionReference(partitionDn, "CN=Configuration", []);
            var failed = new AdLdsInventory([new(partition, DatasetResult.Failed("technical detail"), new DatasetResult([], null))], null);
            var metrics = AdLdsKpiProjection.Create(failed);
            Assert.Contains("indisponibles", metrics["AdLdsTotalUsers"].Result.Error);
            Assert.Contains(partitionDn, metrics["AdLdsTotalUsers"].Result.Error);
            Assert.Contains("technical detail", metrics["AdLdsTotalUsers"].Result.Error);

            var user = JsonSerializer.SerializeToElement(new { name = "Test", distinguishedName = $"CN=Test,{partitionDn}" });
            var valid = new AdLdsInventory([new(partition, new DatasetResult([user], null), new DatasetResult([], null))], null);
            Assert.Equal(new[] { "Partition", "Configuration partition", "Name", "Distinguished Name" }, AdLdsKpiProjection.Create(valid)["AdLdsTotalUsers"].Table.Columns);
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }
}
