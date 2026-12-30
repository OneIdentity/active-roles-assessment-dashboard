using System.Text.Json;
using ActiveRolesDashboard.Models.Definitions;
using ActiveRolesDashboard.Services;

namespace ActiveRolesDashboard.Tests.Definitions;

public class AdLdsPartitionVisibilityTests
{
    private const string Config = "CN=Configuration,CN=instance";
    private const string First = "DC=first,DC=example";
    private const string Second = "DC=second,DC=example";
    private const string ViewerSid = "S-1-5-21-1-2-3-1001";
    private const string GroupSid = "S-1-5-21-1-2-3-2001";
    private const string OtherSid = "S-1-5-21-1-2-3-3001";
    private const string DefaultLink = "Default Security Settings for AD LDS (ADAM)";
    private const string DelegationLink = "44a219bd-d124-4808-b54e-646d3b0f5489";

    private static string LinkDn(string id) => $"CN={id},CN=AT Links,CN=Configuration";

    private static AdLdsPartitionInventory Partition(string dn, object? links, string objectClass = "domainDNS", string? rootDn = null)
    {
        var root = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["name"] = "Partition",
            ["distinguishedName"] = rootDn ?? dn,
            ["objectClass"] = objectClass,
            ["edsvaATLinksEffective"] = links
        });
        var dataset = new DatasetResult([], null);
        return new AdLdsPartitionInventory(new AdLdsPartitionReference(dn, Config, []), dataset, dataset, new DatasetResult([root], null), dataset);
    }

    private static AccessTemplateLinkModel Link(string id, string sid, string? allow = null, string? deny = null, string right = "LO")
    {
        static string ClassGuid(string target) => target switch
        {
            "domain" => "19195a5a-6da0-11d0-afd3-00c04fd930c9",
            "domainDNS" => "19195a5b-6da0-11d0-afd3-00c04fd930c9",
            _ => throw new ArgumentOutOfRangeException(nameof(target))
        };
        var values = new List<string>();
        if (allow is not null) values.Add($"[A;;{right};;{ClassGuid(allow)}]");
        if (deny is not null) values.Add($"[D;;{right};;{ClassGuid(deny)}]");
        var template = new AccessTemplateReadModel { Name = id, EffectiveTemplates = [new EffectiveTemplateEntry("CN=Template", values)] };
        var link = new AccessTemplateLinkModel { LinkGuid = id, AccessTemplateName = id, Template = template };
        link.TrusteeSids.Add(sid);
        return link;
    }

    private static ArPermissionModel Model(params AccessTemplateLinkModel[] links) => new()
    {
        LinksByGuid = links.ToDictionary(link => link.LinkGuid, StringComparer.OrdinalIgnoreCase),
        AccessTemplateLinkPagesComplete = true,
        ObservedLinkIdentitiesAndTrusteesValid = true
    };

    private static UserSidSet Viewer(params string[] sids)
    {
        var viewer = new UserSidSet { Username = "TEST\\viewer" };
        viewer.Sids.UnionWith(sids);
        return viewer;
    }

    [Fact]
    public void Partition_visibility_uses_root_links_and_domain_permission_not_cross_reference()
    {
        var visible = Partition(First, new[] { LinkDn(DefaultLink), LinkDn(DelegationLink) });
        var hidden = Partition(Second, new[] { LinkDn(DefaultLink) });
        var inventory = new AdLdsInventory([visible, hidden], null);
        var model = Model(Link(DefaultLink, OtherSid, allow: "domainDNS"), Link(DelegationLink, GroupSid, allow: "domain"));

        var result = AdLdsPartitionVisibility.Evaluate(inventory, Viewer(ViewerSid, GroupSid), model);

        Assert.Equal(new AdLdsPartitionKey(Config, First), Assert.Single(result));
        Assert.Null(visible.Partition.SourceCrossReference);
        Assert.Equal(2, inventory.Partitions.Count);
        Assert.Empty(AdLdsPartitionVisibility.Evaluate(inventory, Viewer(ViewerSid), model));
    }

    [Fact]
    public void Read_properties_without_list_object_does_not_make_partition_a_candidate()
    {
        var inventory = new AdLdsInventory([Partition(First, LinkDn("read"))], null);
        var model = Model(Link("read", ViewerSid, allow: "domain", right: "RP"));

        Assert.Empty(AdLdsPartitionVisibility.Evaluate(inventory, Viewer(ViewerSid), model));
    }

    [Fact]
    public void Deny_overrides_allow_and_an_empty_link_array_is_valid()
    {
        var inventory = new AdLdsInventory([Partition(First, new[] { LinkDn("allow"), LinkDn("deny") }), Partition(Second, Array.Empty<string>())], null);
        var model = Model(Link("allow", ViewerSid, allow: "domainDNS"), Link("deny", GroupSid, deny: "domain"));

        Assert.Empty(AdLdsPartitionVisibility.Evaluate(inventory, Viewer(ViewerSid, GroupSid), model));
        Assert.Equal(new AdLdsPartitionKey(Config, First), Assert.Single(AdLdsPartitionVisibility.Evaluate(inventory, Viewer(ViewerSid), model)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(42)]
    [InlineData("CN=missing,CN=Other,CN=Configuration")]
    public void Invalid_root_link_evidence_is_an_error_not_an_empty_result(object? links)
    {
        var inventory = new AdLdsInventory([Partition(First, links)], null);
        Assert.Throws<InvalidOperationException>(() => AdLdsPartitionVisibility.Evaluate(inventory, Viewer(ViewerSid), Model()));
    }

    [Fact]
    public void Unknown_links_and_missing_matching_templates_are_not_ignored()
    {
        var inventory = new AdLdsInventory([Partition(First, new[] { LinkDn("allow"), LinkDn("unknown") })], null);
        var allow = Link("allow", ViewerSid, allow: "domainDNS");
        Assert.Throws<InvalidOperationException>(() => AdLdsPartitionVisibility.Evaluate(inventory, Viewer(ViewerSid), Model(allow)));
        var missing = Link("unknown", ViewerSid);
        missing.Template = null;
        Assert.Throws<InvalidOperationException>(() => AdLdsPartitionVisibility.Evaluate(inventory, Viewer(ViewerSid), Model(allow, missing)));
    }

    [Fact]
    public void Matching_link_with_unavailable_effective_permissions_fails()
    {
        var inventory = new AdLdsInventory([Partition(First, LinkDn("incomplete"))], null);
        var link = Link("incomplete", ViewerSid, allow: "domainDNS");
        link.Template = new AccessTemplateReadModel { Name = "incomplete", EffectivePermissionsUnavailable = true };

        Assert.Throws<InvalidOperationException>(() => AdLdsPartitionVisibility.Evaluate(inventory, Viewer(ViewerSid), Model(link)));
    }

    [Fact]
    public void Failed_missing_or_mismatched_roots_do_not_become_empty_visibility()
    {
        var partition = Partition(First, Array.Empty<string>());
        foreach (var bad in new[]
        {
            partition with { Root = null },
            partition with { Root = DatasetResult.Failed("failed") },
            Partition(First, Array.Empty<string>(), rootDn: Second),
            Partition(First, Array.Empty<string>(), objectClass: "user")
        })
            Assert.Throws<InvalidOperationException>(() => AdLdsPartitionVisibility.Evaluate(new AdLdsInventory([bad], null), Viewer(ViewerSid), Model()));
    }

    [Fact]
    public void Discovery_failures_incomplete_models_and_duplicate_partitions_are_errors()
    {
        var partition = Partition(First, Array.Empty<string>());
        var viewer = Viewer(ViewerSid);
        Assert.Throws<InvalidOperationException>(() => AdLdsPartitionVisibility.Evaluate(new AdLdsInventory([], "failed"), viewer, Model()));
        Assert.Throws<InvalidOperationException>(() => AdLdsPartitionVisibility.Evaluate(new AdLdsInventory([partition], null), viewer, ArPermissionModel.Empty));
        Assert.Throws<InvalidOperationException>(() => AdLdsPartitionVisibility.Evaluate(new AdLdsInventory([partition, partition], null), viewer, Model()));
    }
}
