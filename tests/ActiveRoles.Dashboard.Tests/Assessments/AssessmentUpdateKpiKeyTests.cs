using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Models.AssessmentUpdates;
using ActiveRoles.Dashboard.Models.Definitions;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Tests.Definitions;

namespace ActiveRoles.Dashboard.Tests.Assessments;

[Trait("Stage", "Assessments")]
[Collection(DefinitionCatalogCollection.Name)]
public sealed class AssessmentUpdateKpiKeyTests
{
    [Fact]
    public void Update_packs_can_use_hidden_kpis_such_as_the_ad_lds_exposure_kpis()
    {
        var registry = new DefinitionStore(DefinitionStore.LoadEmbedded(typeof(DefinitionStore).Assembly), null).Registry;
        try
        {
            DefinitionCatalog.Apply(registry);
            var known = AssessmentRuleSetBuilder.KnownKpiKeys();

            Assert.Contains("AdLdsExposurePasswordNotRequired", known);
            Assert.DoesNotContain(KpiInfo.All, k => k.Key == "AdLdsExposurePasswordNotRequired");

            var json = AssessmentUpdateHasher.Seal("""
                { "schemaVersion": 1, "id": "test.pack", "version": "1.0.0", "title": "Test", "operations": [
                  { "op": "add", "ruleId": "LDS-NEW", "rule": { "title": "x", "kpiKey": "AdLdsExposurePasswordNotRequired", "types": ["adLds"], "recommendation": "r" } } ] }
                """);
            var result = AssessmentUpdateValidator.Validate(json, AssessmentRuleLibrary.All, known, AssessmentRuleSetBuilder.AppVersion);

            Assert.True(result.IsValid, string.Join("; ", result.Errors));
        }
        finally
        {
            DefinitionCatalog.Reset();
        }
    }
}
