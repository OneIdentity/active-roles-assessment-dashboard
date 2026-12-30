using ActiveRolesDashboard.Services;

namespace ActiveRolesDashboard.Tests.Security;

public class AccessTemplatePropertyEvidenceTests
{
    private const string UserClass = "bf967aba-0de6-11d0-a285-00aa003049e2";
    private const string GroupClass = "bf967a9c-0de6-11d0-a285-00aa003049e2";
    private const string DomainClass = "19195a5a-6da0-11d0-afd3-00c04fd930c9";
    private const string Trustee = "S-1-5-21-1-2-3-1001";
    private const string Other = "S-1-5-21-1-2-3-1002";
    private const string Attribute = "bf967953-0de6-11d0-a285-00aa003049e2";

    private static AccessTemplateLinkModel Link(string name, string trustee, params string[] values)
    {
        var template = new AccessTemplateReadModel
        {
            Name = name,
            EffectiveTemplates = [new EffectiveTemplateEntry("CN=Parent", values)]
        };
        var link = new AccessTemplateLinkModel { LinkGuid = name, AccessTemplateName = name, Template = template };
        link.TrusteeSids.Add(trustee);
        return link;
    }

    private static ArPermissionModel Model(params AccessTemplateLinkModel[] links) => new()
    {
        LinksByGuid = links.ToDictionary(link => link.LinkGuid, StringComparer.OrdinalIgnoreCase)
    };

    private static UserSidSet Viewer()
    {
        var viewer = new UserSidSet { Username = "TEST\\viewer" };
        viewer.Sids.Add(Trustee);
        return viewer;
    }

    [Theory]
    [InlineData("[A;;LO;;bf967aba-0de6-11d0-a285-00aa003049e2]", false)]
    [InlineData("[A;;RP;;bf967aba-0de6-11d0-a285-00aa003049e2]", true)]
    [InlineData("[A;;RPLORC;;bf967aba-0de6-11d0-a285-00aa003049e2]", true)]
    [InlineData("[A;;RP;bf967953-0de6-11d0-a285-00aa003049e2;bf967aba-0de6-11d0-a285-00aa003049e2]", false)]
    [InlineData("[A;;RP;;bf967a9c-0de6-11d0-a285-00aa003049e2]", false)]
    [InlineData("[A;;RP;;]", true)]
    [InlineData("[A;;CCDCLCSWRPWPDTLOCRCOSDRCWDWO;;]", true)]
    public void Read_all_evidence_is_distinct_from_list_and_single_property(string ace, bool expected)
    {
        var model = Model(Link("L1", Trustee, ace));
        Assert.Equal(expected, AccessTemplatePropertyEvidence.HasObservedReadAllGrant(["L1"], "user", Viewer(), model));
    }

    [Theory]
    [InlineData("[A;;RP;;bf967aba-0de6-11d0-a285-00aa003049e2]", false)]
    [InlineData("[A;;LO;;bf967aba-0de6-11d0-a285-00aa003049e2]", true)]
    [InlineData("[A;;RPLORC;;bf967aba-0de6-11d0-a285-00aa003049e2]", true)]
    [InlineData("[A;;LO;;bf967a9c-0de6-11d0-a285-00aa003049e2]", false)]
    [InlineData("[A;;LO;;]", true)]
    public void List_object_evidence_requires_the_list_right_on_the_matching_class(string ace, bool expected)
    {
        Assert.Equal(expected, AccessTemplatePropertyEvidence.HasObservedListObjectGrant(["L1"], "user", Viewer(), Model(Link("L1", Trustee, ace))));
    }

    [Fact]
    public void List_deny_overrides_list_allow_but_property_deny_does_not()
    {
        var model = Model(
            Link("allow", Trustee, $"[A;;LO;;{UserClass}]"),
            Link("property-deny", Trustee, $"[D;;RP;;{UserClass}]"),
            Link("list-deny", Trustee, $"[D;;LO;;{UserClass}]"),
            Link("other-deny", Other, $"[D;;LO;;{UserClass}]"));
        Assert.True(AccessTemplatePropertyEvidence.HasObservedListObjectGrant(["allow", "property-deny", "other-deny"], "user", Viewer(), model));
        Assert.False(AccessTemplatePropertyEvidence.HasObservedListObjectGrant(["allow", "list-deny"], "user", Viewer(), model));
        Assert.False(AccessTemplatePropertyEvidence.HasObservedListObjectGrant(["list-deny", "allow"], "user", Viewer(), model));
    }

    [Fact]
    public void Unsupported_scoped_list_object_evidence_fails_explicitly()
    {
        var model = Model(Link("L1", Trustee, $"[A;;LO;{Attribute};{UserClass}]"));
        Assert.Throws<InvalidDataException>(() => AccessTemplatePropertyEvidence.HasObservedListObjectGrant(["L1"], "user", Viewer(), model));
    }

    [Fact]
    public void Any_property_deny_from_a_matching_link_blocks_the_read_all_observation()
    {
        var model = Model(
            Link("allow", Trustee, $"[A;;RP;;{UserClass}]"),
            Link("deny", Trustee, $"[D;;RP;{Attribute};{UserClass}]"),
            Link("other", Other, $"[D;;RP;;{UserClass}]"));
        Assert.True(AccessTemplatePropertyEvidence.HasObservedReadAllGrant(["allow", "other"], "user", Viewer(), model));
        Assert.False(AccessTemplatePropertyEvidence.HasObservedReadAllGrant(["allow", "deny"], "user", Viewer(), model));
        Assert.False(AccessTemplatePropertyEvidence.HasObservedReadAllGrant(["deny", "allow"], "user", Viewer(), model));
    }

    [Fact]
    public void Nested_templates_and_domain_subclass_use_shared_target_rules()
    {
        var link = Link("L1", Trustee);
        link.Template = new AccessTemplateReadModel
        {
            Name = "parent",
            EffectiveTemplates =
            [
                new EffectiveTemplateEntry("CN=Parent", []),
                new EffectiveTemplateEntry("CN=Nested", [$"[A;;RP;;{DomainClass}]"])
            ]
        };
        Assert.True(AccessTemplatePropertyEvidence.HasObservedReadAllGrant(["L1"], "domainDNS", Viewer(), Model(link)));
        Assert.False(AccessTemplatePropertyEvidence.HasObservedReadAllGrant(["L1"], "user", Viewer(), Model(link)));
    }

    [Fact]
    public void Unknown_class_deny_is_conservative_but_other_class_deny_is_not_global()
    {
        var model = Model(Link("L1", Trustee, $"[A;;RP;;{UserClass}][D;;RP;;{GroupClass}]"));
        Assert.True(AccessTemplatePropertyEvidence.HasObservedReadAllGrant(["L1"], "user", Viewer(), model));
        var unknown = Model(Link("L1", Trustee, $"[A;;RP;;{UserClass}][D;;RP;;aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa]"));
        Assert.False(AccessTemplatePropertyEvidence.HasObservedReadAllGrant(["L1"], "user", Viewer(), unknown));
    }

    [Theory]
    [InlineData("[A;;RP;;]garbage")]
    [InlineData("[A;;RP;;")]
    [InlineData("[A;CI;RP;;]")]
    [InlineData("[A;;RPP;;]")]
    [InlineData("[A;;RP;invalid;]")]
    [InlineData("[A;;RP;;;bf967aba-0de6-11d0-a285-00aa003049e2]")]
    [InlineData("[X;;RP;;]")]
    public void Unsupported_or_malformed_permission_evidence_is_not_treated_as_complete(string ace)
    {
        var model = Model(Link("L1", Trustee, ace));
        Assert.Throws<InvalidDataException>(() => AccessTemplatePropertyEvidence.HasObservedReadAllGrant(["L1"], "user", Viewer(), model));
    }

    [Fact]
    public void Missing_link_or_matching_effective_template_fails_explicitly()
    {
        var link = Link("L1", Trustee, $"[A;;RP;;{UserClass}]");
        var model = Model(link);
        Assert.Throws<InvalidOperationException>(() => AccessTemplatePropertyEvidence.HasObservedReadAllGrant(["L1", "missing"], "user", Viewer(), model));
        link.Template = new AccessTemplateReadModel { Name = "missing" };
        Assert.Throws<InvalidOperationException>(() => AccessTemplatePropertyEvidence.HasObservedReadAllGrant(["L1"], "user", Viewer(), model));
        Assert.False(AccessTemplatePropertyEvidence.HasObservedReadAllGrant([], "user", Viewer(), model));
    }
}
