using System.Text.Json;
using ActiveRoles.Dashboard.Models.Definitions;
using ActiveRoles.Dashboard.Services.Definitions;
using Xunit;

namespace ActiveRoles.Dashboard.Tests.Definitions;

public class MembershipRuleValidatorTests
{
    private const string G = "0b2d8a1e-5f3c-4b8e-9a6d-1c2e3f4a5b6c";

    [Theory]
    [InlineData("[0x1;" + G + ";(&(objectClass=user)(department=Sales))]")]
    [InlineData("[0X2;" + G + ";(sAMAccountType:1.2.840.113556.1.4.804:=3)]")]
    [InlineData("[0x1;" + G + ";(cn=a\\2ab*)][0x3;" + G + ";]")]
    [InlineData("[0x5;" + G + ";] [0x6;" + G + ";]")]
    [InlineData("[0x1;" + G + ";(|(cn=*)(!(description=x)))]")]
    public void Valid_rules_have_no_problems(string value)
    {
        var r = MembershipRuleValidator.Parse([value], allowIdu: false);
        Assert.Empty(r.Problems);
        Assert.NotEmpty(r.Rules);
    }

    [Theory]
    [InlineData("[IDU]", "only valid for Managed Units")]
    [InlineData("[0x7;" + G + ";]", "unknown rule type")]
    [InlineData("[0x1;" + G + "]", "expected 3 parts")]
    [InlineData("[0x1;not-a-guid;(cn=x)]", "not a valid object GUID")]
    [InlineData("[0x1;" + G + ";]", "no LDAP filter")]
    [InlineData("[0x3;" + G + ";(cn=x)]", "third part must be empty")]
    [InlineData("[0x1;" + G + ";(&(cn=x)]", "invalid LDAP filter")]
    [InlineData("[0x1;" + G + ";(cn=x\\zz)]", "invalid LDAP filter")]
    [InlineData("[0x1;" + G + ";cn=x]", "invalid LDAP filter")]
    [InlineData("[0x1;" + G + ";(&)]", "invalid LDAP filter")]
    [InlineData("[0x3;" + G + ";", "missing a closing bracket")]
    [InlineData("junk[0x3;" + G + ";]", "Unexpected text")]
    public void Invalid_rules_report_reason(string value, string reason)
    {
        var r = MembershipRuleValidator.Parse([value], allowIdu: false);
        Assert.Contains(r.Problems, p => p.Contains(reason, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Idu_allowed_for_managed_units()
    {
        var r = MembershipRuleValidator.Parse(["[IDU]"], allowIdu: true);
        Assert.Empty(r.Problems);
        Assert.Equal("IDU", Assert.Single(r.Rules).Type);
    }

    private sealed class ClassLookup(Dictionary<string, string[]> objects) : IDirectoryLookup
    {
        public Task<bool> GuidExistsAsync(string guid) => Task.FromResult(objects.ContainsKey(guid));
        public Task<IReadOnlyList<string>?> GetObjectClassesAsync(string guid) =>
            Task.FromResult<IReadOnlyList<string>?>(objects.TryGetValue(guid, out var c) ? c : null);
        public Task<string> ResolveSidAsync(string sid) => Task.FromResult("");
        public Task<bool> IsUserSidAsync(string sid) => Task.FromResult(false);
        public Task<bool> IsRootScopeAsync(string guid) => Task.FromResult(false);
        public Task<string> ResolveGuidNameAsync(string guid) => Task.FromResult("");
        public Task<int> CountDescendantsAsync(string dn) => Task.FromResult(0);
        public Task<IReadOnlyList<string>?> MailboxGranteesAsync(string objectGuid, string? ownerSid, string right) =>
            Task.FromResult<IReadOnlyList<string>?>(null);
    }

    [Fact]
    public async Task Enrichment_flags_missing_and_non_group_targets_and_skips_groups_without_rules()
    {
        var user = Guid.NewGuid().ToString();
        var group = Guid.NewGuid().ToString();
        var missing = Guid.NewGuid().ToString();
        var lookup = new ClassLookup(new() { [user] = ["top", "user"], [group] = ["top", "group"] });
        var ds = new DatasetDefinition
        {
            Id = "d",
            Enrichments = [new EnrichmentDefinition { Name = EnrichmentNames.MembershipRules, Args = new Dictionary<string, string> { ["attribute"] = "rules" } }]
        };
        var items = new[]
        {
            new { rules = $"[0x5;{group};][0x3;{user};]" },
            new { rules = $"[0x5;{user};]" },
            new { rules = $"[0x1;{missing};(cn=*)]" },
            new { rules = "" }
        }.Select(i => JsonSerializer.SerializeToElement(i)).ToList();

        var result = await DatasetEnricher.EnrichAsync(ds, items, lookup);

        Assert.Equal(0, result[0].GetProperty("ruleProblems").GetArrayLength());
        Assert.Contains("is not a group", result[1].GetProperty("ruleProblemSummary").GetString());
        Assert.Contains("does not exist", result[2].GetProperty("ruleProblemSummary").GetString());
        Assert.False(result[3].TryGetProperty("ruleProblems", out _));
    }
}
