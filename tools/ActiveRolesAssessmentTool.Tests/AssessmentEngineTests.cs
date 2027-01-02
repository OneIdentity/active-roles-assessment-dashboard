using System.Text.Json;
using ActiveRoles.Dashboard.AssessmentTool.Engine;
using ActiveRoles.Dashboard.Assessments;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Definitions;
using ActiveRoles.Dashboard.Models;

namespace ActiveRoles.Dashboard.AssessmentTool.Tests;

public class AssessmentEngineTests
{
    private static JsonElement Item(Dictionary<string, object?> values) => JsonSerializer.SerializeToElement(values);

    private static readonly long OldFileTime = DateTime.UtcNow.AddYears(-3).ToFileTimeUtc();
    private static readonly long RecentFileTime = DateTime.UtcNow.AddDays(-5).ToFileTimeUtc();

    [Fact]
    public void ActiveDirectory_ReturnsFixedFindings_AndClearsData()
    {
        var engine = new AssessmentEngine();
        var summary = new DashboardSummary();
        summary.ADUserAccounts.Items =
        [
            Item(new() { ["name"] = "old", ["distinguishedName"] = "CN=old,DC=x", ["userAccountControl"] = 512, ["pwdLastSet"] = OldFileTime }),
            Item(new() { ["name"] = "new", ["distinguishedName"] = "CN=new,DC=x", ["userAccountControl"] = 512, ["pwdLastSet"] = RecentFileTime })
        ];
        summary.CollectedDatasets["DomainAdmins"] = new DatasetResult(
        [
            Item(new() { ["name"] = "a1", ["distinguishedName"] = "CN=a1,DC=x" }),
            Item(new() { ["name"] = "a2", ["distinguishedName"] = "CN=a2,DC=x" })
        ], null);

        var result = engine.Assess(AssessmentArea.ActiveDirectory, summary);

        Assert.Null(result.Error);
        Assert.Contains(result.Grade, new[] { "A", "B", "C", "D", "F" });
        Assert.Equal(["PRIV-DomainAdmins", "HYG-StalePasswords"], result.Findings.Select(f => f.RuleId));
        Assert.All(result.Findings, f => Assert.NotEqual(AssessmentStatus.NotApplicable, f.Status));

        Assert.Empty(summary.ADUserAccounts.Items);
        Assert.Empty(summary.CollectedDatasets);
        Assert.Empty(summary.KpiResults);
    }

    [Fact]
    public void Entra_DetectsGuestContainingAndOwnerlessGroups()
    {
        var engine = new AssessmentEngine();
        var summary = new DashboardSummary();
        EntraObjectInfo Obj(string id, EntraObjectType type, Dictionary<string, object?>? extra = null)
        {
            var raw = new Dictionary<string, object?>(extra ?? []) { ["name"] = id, ["distinguishedName"] = id, ["entraObjectType"] = type.ToString(), ["entraTenant"] = "t" };
            return new EntraObjectInfo { Name = id, Dn = id, Tenant = "t", ObjectType = type, Raw = Item(raw) };
        }
        summary.EntraTotals = new EntraTotalsSummary
        {
            MembershipLoaded = true,
            Tenants = ["t"],
            Items =
            [
                Obj("guest", EntraObjectType.GuestUser),
                .. Enumerable.Range(1, 6).Select(i => Obj($"g{i}", EntraObjectType.SecurityGroup, new() { ["member"] = new[] { "guest" } }))
            ]
        };

        var result = engine.Assess(AssessmentArea.EntraId, summary);

        var byId = result.Findings.ToDictionary(f => f.RuleId);
        Assert.NotEqual(AssessmentStatus.Pass, byId["ENT-GuestContainingGroups"].Status);
        Assert.NotEqual(AssessmentStatus.NotApplicable, byId["ENT-GuestContainingGroups"].Status);
        Assert.NotEqual(AssessmentStatus.Pass, byId["ENT-NoGroupOwner"].Status);
        Assert.Empty(summary.EntraTotals.Items);
    }

    [Fact]
    public void Exchange_UncollectedDatasets_AreNotAssessed()
    {
        var engine = new AssessmentEngine();
        var result = engine.Assess(AssessmentArea.Exchange, new DashboardSummary());

        Assert.All(result.Findings, f => Assert.Equal(AssessmentStatus.NotApplicable, f.Status));
    }

    [Fact]
    public void Exchange_ReportsSelectedDatasetsOnly()
    {
        var engine = new AssessmentEngine();
        Assert.Contains("ExchangeOrphanedMailboxesKpi", engine.DatasetIdsFor(AssessmentArea.Exchange));
        Assert.Contains("ExchangeGroupsNoOwnerKpi", engine.DatasetIdsFor(AssessmentArea.Exchange));
        Assert.Contains("DomainAdmins", engine.DatasetIdsFor(AssessmentArea.ActiveDirectory));
    }
}

public class LdapSourceTests
{
    [Fact]
    public void ToJson_ShapesValuesLikeRestItems()
    {
        var item = LdapSource.ToJson(new Dictionary<string, string[]>
        {
            ["userAccountControl"] = ["514"],
            ["name"] = ["bob"],
            ["member"] = ["CN=a"],
            ["proxyAddresses"] = ["x", "y"]
        }, "CONTOSO");

        Assert.Equal(JsonValueKind.Number, item.GetProperty("userAccountControl").ValueKind);
        Assert.Equal("bob", item.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Array, item.GetProperty("member").ValueKind);
        Assert.Equal(2, item.GetProperty("proxyAddresses").GetArrayLength());
        Assert.Equal("CONTOSO", item.GetProperty("edsaDomainNetbiosName").GetString());
    }

    [Fact]
    public void ComputeIndirectMembers_FollowsNestingAndToleratesCycles()
    {
        JsonElement G(string dn, params string[] members) =>
            JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["distinguishedName"] = dn, ["member"] = members });

        var result = LdapSource.ComputeIndirectMembers([G("A", "B", "u1"), G("B", "C", "u2"), G("C", "A", "u3")]);

        Assert.Equal(["C", "u2", "u3"], result["A"].Order());
    }
}
