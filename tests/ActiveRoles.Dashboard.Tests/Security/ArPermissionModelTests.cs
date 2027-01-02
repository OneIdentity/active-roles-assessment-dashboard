using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services;

namespace ActiveRoles.Dashboard.Tests.Security;

/// <summary>
/// Pure-logic coverage of <see cref="AccessTemplateReadModel"/>, <see cref="ArPermissionModel"/> and
/// <see cref="PermissionScope"/>: class grants, Any/All wildcards, deny precedence, trustee overlap,
/// missing links/templates, licensing visibility and delegation detection.
/// </summary>
[Trait("Stage", "Security")]
public class ArPermissionModelTests
{
    private const string UserSid = "S-1-5-21-1-2-3-1001";
    private const string GroupSid = "S-1-5-21-1-2-3-2001";
    private const string OtherSid = "S-1-5-21-1-2-3-9999";

    private static AccessTemplateReadModel Template(IEnumerable<string>? allow = null, IEnumerable<string>? deny = null)
    {
        var t = new AccessTemplateReadModel { Name = "T" };
        foreach (var a in allow ?? []) t.AllowReadTargets.Add(a);
        foreach (var d in deny ?? []) t.DenyReadTargets.Add(d);
        return t;
    }

    private static AccessTemplateLinkModel Link(string guid, AccessTemplateReadModel? template, params string[] trustees)
    {
        var link = new AccessTemplateLinkModel { LinkGuid = guid, AccessTemplateName = "CN=T", Template = template };
        foreach (var s in trustees) link.TrusteeSids.Add(s);
        return link;
    }

    private static ArPermissionModel Model(LicensingVisibilityProbe? probe = null, params AccessTemplateLinkModel[] links)
        => new()
        {
            LinksByGuid = links.ToDictionary(l => l.LinkGuid, StringComparer.OrdinalIgnoreCase),
            LicensingProbe = probe
        };

    private static UserSidSet User(params string[] sids)
    {
        var u = new UserSidSet { Username = @"TEST\jdoe" };
        foreach (var s in sids) u.Sids.Add(s);
        return u;
    }

    private static JsonElement Item(string objectClass, params string[] linkGuids)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["objectClass"] = new[] { "top", objectClass },
            [SegmentAttributes.EffectiveLinksAttribute] = linkGuids.Select(g => $"CN={g},CN=AT Links,CN=Configuration").ToArray()
        });
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    private sealed class Scoped : IPermissionScoped
    {
        public IReadOnlyCollection<string> EffectiveLinkGuids { get; set; } = Array.Empty<string>();
        public string ObjectClass { get; set; } = string.Empty;
    }

    // ------------------------------------------------------------------ AccessTemplateReadModel

    [Theory]
    [InlineData("user", true)]
    [InlineData("USER", true)]
    [InlineData("group", false)]
    [InlineData("", false)]
    public void Template_grants_only_listed_class(string target, bool expected)
        => Assert.Equal(expected, Template(allow: ["user"]).GrantsReadOn(target));

    [Theory]
    [InlineData("Any")]
    [InlineData("All")]
    public void Template_wildcard_grants_every_class(string wildcard)
    {
        var t = Template(allow: [wildcard]);
        Assert.True(t.GrantsReadOn("user"));
        Assert.True(t.GrantsReadOn("computer"));
    }

    [Fact]
    public void Template_deny_overrides_allow_for_same_class()
    {
        var t = Template(allow: ["Any"], deny: ["user"]);
        Assert.True(t.DeniesReadOn("user"));
        Assert.False(t.GrantsReadOn("user"));
        Assert.True(t.GrantsReadOn("group"));
    }

    [Fact]
    public void Template_wildcard_deny_blocks_every_class()
    {
        var t = Template(allow: ["user"], deny: ["Any"]);
        Assert.False(t.GrantsReadOn("user"));
        Assert.True(t.DeniesReadOn("group"));
        Assert.False(t.DeniesReadOn(""));
    }

    // ------------------------------------------------------------------ PermissionScope

    [Fact]
    public void Visible_when_link_trustee_and_class_match()
    {
        var model = Model(null, Link("L1", Template(allow: ["user"]), UserSid));
        Assert.True(PermissionScope.IsVisibleTo(["L1"], "user", User(UserSid), model));
    }

    [Fact]
    public void Visible_via_nested_group_sid()
    {
        var model = Model(null, Link("L1", Template(allow: ["user"]), GroupSid));
        Assert.True(PermissionScope.IsVisibleTo(["L1"], "user", User(UserSid, GroupSid), model));
    }

    [Fact]
    public void Hidden_when_user_is_not_a_trustee()
    {
        var model = Model(null, Link("L1", Template(allow: ["user"]), OtherSid));
        Assert.False(PermissionScope.IsVisibleTo(["L1"], "user", User(UserSid), model));
    }

    [Fact]
    public void Hidden_when_template_does_not_cover_class()
    {
        var model = Model(null, Link("L1", Template(allow: ["group"]), UserSid));
        Assert.False(PermissionScope.IsVisibleTo(["L1"], "user", User(UserSid), model));
    }

    [Fact]
    public void Unknown_links_and_missing_matching_templates_fail_explicitly()
    {
        var model = Model(null, Link("L1", null, UserSid));
        Assert.Throws<InvalidOperationException>(() => PermissionScope.IsVisibleTo(["L1"], "user", User(UserSid), model));
        Assert.Throws<InvalidOperationException>(() => PermissionScope.IsVisibleTo(["missing"], "user", User(UserSid), model));
        Assert.False(PermissionScope.IsVisibleTo(["L1"], "user", User(OtherSid), model));
        Assert.False(PermissionScope.IsVisibleTo([], "user", User(UserSid), model));
    }

    [Fact]
    public void Unknown_link_cannot_be_bypassed_by_a_valid_grant()
    {
        var model = Model(null, Link("allow", Template(allow: ["user"]), UserSid));
        var viewer = User(UserSid);
        Assert.Throws<InvalidOperationException>(() => PermissionScope.IsVisibleTo(["allow", "missing"], "user", viewer, model));
        Assert.Throws<InvalidOperationException>(() => PermissionScope.IsVisibleTo(["missing", "allow"], "user", viewer, model));
    }

    [Fact]
    public void Deny_on_any_trusteed_link_wins_over_allow_on_another()
    {
        var model = Model(null,
            Link("A", Template(allow: ["user"]), UserSid),
            Link("D", Template(deny: ["user"]), GroupSid));
        Assert.False(PermissionScope.IsVisibleTo(["A", "D"], "user", User(UserSid, GroupSid), model));
    }

    [Fact]
    public void Deny_on_link_user_is_not_trusteed_on_is_ignored()
    {
        var model = Model(null,
            Link("A", Template(allow: ["user"]), UserSid),
            Link("D", Template(deny: ["user"]), OtherSid));
        Assert.True(PermissionScope.IsVisibleTo(["A", "D"], "user", User(UserSid), model));
    }

    [Fact]
    public void Null_arguments_fail_closed()
    {
        var model = Model(null, Link("L1", Template(allow: ["Any"]), UserSid));
        Assert.False(PermissionScope.IsVisibleTo(["L1"], "user", null!, model));
        Assert.False(PermissionScope.IsVisibleTo(["L1"], "user", User(UserSid), null!));
        Assert.False(PermissionScope.IsVisibleTo((IEnumerable<string>)null!, "user", User(UserSid), model));
        Assert.False(PermissionScope.IsVisibleTo((IPermissionScoped)null!, User(UserSid), model));
    }

    [Fact]
    public void Raw_items_resolve_links_from_dn_and_last_object_class()
    {
        var model = Model(null, Link("L1", Template(allow: ["group"]), UserSid));
        var user = User(UserSid);

        Assert.True(model.IsVisible(Item("group", "L1"), user));
        Assert.False(model.IsVisible(Item("user", "L1"), user));
    }

    [Theory]
    [InlineData("user")]
    [InlineData("group")]
    public void Scalar_named_effective_link_respects_trustee_and_class(string objectClass)
    {
        const string linkName = "Example AD LDS Security Settings";
        var item = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["objectClass"] = objectClass,
            [SegmentAttributes.EffectiveLinksAttribute] = $"CN={linkName},CN=AT Links,CN=Configuration"
        });
        var model = Model(null, Link(linkName, Template(allow: [objectClass]), GroupSid));

        Assert.True(model.IsVisible(item, User(UserSid, GroupSid)));
        Assert.False(model.IsVisible(item, User(UserSid)));
        Assert.False(Model(null, Link(linkName, Template(allow: ["computer"]), GroupSid)).IsVisible(item, User(GroupSid)));
    }

    [Fact]
    public void VisibleItems_filters_raw_and_typed_sequences()
    {
        var model = Model(null, Link("L1", Template(allow: ["user"]), UserSid));
        var user = User(UserSid);

        var raw = PermissionScope.VisibleItems([Item("user", "L1"), Item("user"), Item("group", "L1")], user, model);
        Assert.Single(raw);
        Assert.Throws<InvalidOperationException>(() => PermissionScope.VisibleItems([Item("user", "L1"), Item("user", "L2")], user, model));

        var typed = PermissionScope.VisibleItems(
            new[]
            {
                new Scoped { EffectiveLinkGuids = ["L1"], ObjectClass = "user" },
                new Scoped { EffectiveLinkGuids = ["L1"], ObjectClass = "computer" },
            }, user, model);
        Assert.Single(typed);
        Assert.True(model.IsVisible(typed[0], user));

        Assert.Empty(PermissionScope.VisibleItems((IEnumerable<JsonElement>)null!, user, model));
        Assert.Empty(PermissionScope.VisibleItems((IEnumerable<Scoped>)null!, user, model));
    }

    // ------------------------------------------------------------------ Well-known trustees

    private const string ViewerDn = "CN=jdoe,OU=Staff,DC=test,DC=local";
    private const string GroupDn = "CN=Help Desk,OU=Groups,DC=test,DC=local";
    private const string ObjectDn = "CN=Target,OU=Groups,DC=test,DC=local";
    private const string OtherDn = "CN=Other,OU=Staff,DC=test,DC=local";

    private static UserSidSet Viewer(bool principalDnsComplete = true)
    {
        var viewer = User(UserSid, GroupSid);
        viewer.DistinguishedName = ViewerDn;
        viewer.PrincipalDns.Add(ViewerDn);
        viewer.PrincipalDns.Add(GroupDn);
        viewer.PrincipalDnsComplete = principalDnsComplete;
        return viewer;
    }

    private static OwnerReferenceIndex Owners(string placeholder, string objectDn, params string[] references) => new()
    {
        ReferencesByPlaceholder = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>(StringComparer.OrdinalIgnoreCase)
        {
            [placeholder] = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase) { [objectDn] = references }
        }
    };

    private static ArPermissionModel WithOwners(OwnerReferenceIndex? owners, params AccessTemplateLinkModel[] links) => new()
    {
        LinksByGuid = links.ToDictionary(l => l.LinkGuid, StringComparer.OrdinalIgnoreCase),
        OwnerReferences = owners
    };

    [Theory]
    [InlineData(WellKnownTrustees.Everyone)]
    [InlineData(WellKnownTrustees.AuthenticatedUsers)]
    public void Everyone_and_authenticated_users_apply_to_every_viewer(string sid)
    {
        var allow = Link("A", Template(allow: ["user"]), UserSid);

        Assert.True(PermissionScope.IsVisibleTo(["W"], "user", User(UserSid), Model(null, Link("W", Template(allow: ["user"]), sid))));
        Assert.False(PermissionScope.IsVisibleTo(["A", "W"], "user", User(UserSid), Model(null, allow, Link("W", Template(deny: ["user"]), sid))));
    }

    [Fact]
    public void Self_applies_only_to_the_viewers_own_object()
    {
        var model = Model(null, Link("S", Template(allow: ["user"]), WellKnownTrustees.Self));

        Assert.True(PermissionScope.IsVisibleTo(["S"], "user", Viewer(), model, ViewerDn.ToUpperInvariant()));
        Assert.False(PermissionScope.IsVisibleTo(["S"], "user", Viewer(), model, OtherDn));
        Assert.False(PermissionScope.IsVisibleTo(["S"], "user", Viewer(), model));
    }

    [Fact]
    public void Self_deny_hides_the_object_when_either_dn_is_unknown()
    {
        var model = Model(null,
            Link("A", Template(allow: ["user"]), UserSid),
            Link("S", Template(deny: ["user"]), WellKnownTrustees.Self));

        Assert.True(PermissionScope.IsVisibleTo(["A", "S"], "user", Viewer(), model, OtherDn));
        Assert.False(PermissionScope.IsVisibleTo(["A", "S"], "user", Viewer(), model, ViewerDn));
        Assert.False(PermissionScope.IsVisibleTo(["A", "S"], "user", Viewer(), model));
        Assert.False(PermissionScope.IsVisibleTo(["A", "S"], "user", User(UserSid), model, OtherDn));
    }

    [Theory]
    [InlineData(WellKnownTrustees.PrimaryOwner)]
    [InlineData(WellKnownTrustees.SecondaryOwners)]
    [InlineData(WellKnownTrustees.Manager)]
    public void Owner_placeholder_matches_the_viewer_their_groups_or_a_foreign_principal(string placeholder)
    {
        var link = Link("P", Template(allow: ["group"]), placeholder);
        bool Visible(params string[] references) => PermissionScope.IsVisibleTo(
            ["P"], "group", Viewer(), WithOwners(Owners(placeholder, ObjectDn, references), link), ObjectDn);

        Assert.True(Visible(ViewerDn));
        Assert.True(Visible(OtherDn, GroupDn.ToUpperInvariant()));
        Assert.True(Visible($"CN={GroupSid},CN=ForeignSecurityPrincipals,DC=other,DC=local"));
        Assert.False(Visible(OtherDn));
        Assert.False(Visible());
    }

    [Fact]
    public void Owner_placeholder_does_not_carry_over_to_other_objects_or_placeholders()
    {
        var owners = Owners(WellKnownTrustees.PrimaryOwner, ObjectDn, ViewerDn);
        var primary = WithOwners(owners, Link("P", Template(allow: ["group"]), WellKnownTrustees.PrimaryOwner));
        var manager = WithOwners(owners, Link("M", Template(allow: ["group"]), WellKnownTrustees.Manager));

        Assert.True(PermissionScope.IsVisibleTo(["P"], "group", Viewer(), primary, ObjectDn));
        Assert.False(PermissionScope.IsVisibleTo(["P"], "group", Viewer(), primary, OtherDn));
        Assert.False(PermissionScope.IsVisibleTo(["M"], "group", Viewer(), manager, ObjectDn));
    }

    [Fact]
    public void Undeterminable_owner_placeholder_hides_on_deny_and_never_grants()
    {
        var allow = Link("A", Template(allow: ["group"]), UserSid);
        var deny = Link("D", Template(deny: ["group"]), WellKnownTrustees.PrimaryOwner);
        const string configDn = "CN=Stats,CN=Configuration";
        bool Visible(OwnerReferenceIndex? owners, UserSidSet viewer, string? dn, params AccessTemplateLinkModel[] links)
            => PermissionScope.IsVisibleTo(links.Select(l => l.LinkGuid), "group", viewer, WithOwners(owners, links), dn);

        Assert.True(Visible(Owners(WellKnownTrustees.PrimaryOwner, ObjectDn, OtherDn), Viewer(), ObjectDn, allow, deny));
        Assert.False(Visible(Owners(WellKnownTrustees.PrimaryOwner, ObjectDn, OtherDn), Viewer(principalDnsComplete: false), ObjectDn, allow, deny));
        Assert.True(Visible(Owners(WellKnownTrustees.PrimaryOwner, ObjectDn), Viewer(principalDnsComplete: false), ObjectDn, allow, deny));
        Assert.False(Visible(null, Viewer(), ObjectDn, allow, deny));
        Assert.False(Visible(Owners(WellKnownTrustees.PrimaryOwner, ObjectDn, OtherDn), Viewer(), null, allow, deny));
        Assert.False(Visible(Owners(WellKnownTrustees.PrimaryOwner, configDn, OtherDn), Viewer(), configDn, allow, deny));
        Assert.False(Visible(Owners(WellKnownTrustees.PrimaryOwner, ObjectDn, OtherDn), Viewer(principalDnsComplete: false), ObjectDn,
            Link("P", Template(allow: ["group"]), WellKnownTrustees.PrimaryOwner)));
    }

    [Theory]
    [InlineData("S-1-5-4")]
    [InlineData("S-1-5-15")]
    [InlineData("S-1-3-0")]
    [InlineData("S-1-107144191112803-1-9")]
    public void Context_dependent_trustee_hides_on_possible_deny_and_never_grants(string sid)
    {
        var allow = Link("A", Template(allow: ["user"]), UserSid);
        bool Visible(params AccessTemplateLinkModel[] links)
            => PermissionScope.IsVisibleTo(links.Select(l => l.LinkGuid), "user", Viewer(), Model(null, links), ObjectDn);

        Assert.False(Visible(allow, Link("D", Template(deny: ["user"]), sid)));
        Assert.False(Visible(allow, Link("D", null, sid)));
        Assert.True(Visible(allow, Link("D", Template(deny: ["group"]), sid)));
        Assert.False(Visible(Link("D", Template(allow: ["user"]), sid)));
    }

    [Theory]
    [InlineData("S-1-5-18")]
    [InlineData("S-1-5-32-544")]
    [InlineData("S-1-5-7")]
    public void Directory_resolved_trustee_outside_the_token_does_not_apply(string sid)
    {
        var model = Model(null, Link("A", Template(allow: ["user"]), UserSid), Link("D", Template(deny: ["user"]), sid));

        Assert.True(PermissionScope.IsVisibleTo(["A", "D"], "user", Viewer(), model, ObjectDn));
    }

    [Fact]
    public void Raw_and_typed_items_supply_their_dn()
    {
        var model = Model(null, Link("S", Template(allow: ["user"]), WellKnownTrustees.Self));
        var raw = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["objectClass"] = "user",
            ["distinguishedName"] = ViewerDn,
            [SegmentAttributes.EffectiveLinksAttribute] = "CN=S,CN=AT Links,CN=Configuration"
        });

        Assert.True(model.IsVisible(raw, Viewer()));
        Assert.True(model.IsVisible(new ADUserAccountDetailInfo { Dn = ViewerDn, EffectiveLinkGuids = ["S"], ObjectClass = "user" }, Viewer()));
        Assert.False(model.IsVisible(new ADUserAccountDetailInfo { Dn = OtherDn, EffectiveLinkGuids = ["S"], ObjectClass = "user" }, Viewer()));
    }

    // ------------------------------------------------------------------ ArPermissionModel

    [Fact]
    public void Licensing_visibility_requires_probe_and_grant()
    {
        var link = Link("L1", Template(allow: ["edsmanagedobjectstatisticsdata"]), UserSid);
        var probe = new LicensingVisibilityProbe { EffectiveLinkGuids = ["L1"], ObjectClass = "edsmanagedobjectstatisticsdata" };

        Assert.True(Model(probe, link).GrantsLicensingVisibility(User(UserSid)));
        Assert.False(Model(probe, link).GrantsLicensingVisibility(User(OtherSid)));
        Assert.False(Model(null, link).GrantsLicensingVisibility(User(UserSid)));
    }

    [Fact]
    public void HasAnyDelegation_requires_trusteed_link_with_template()
    {
        Assert.True(Model(null, Link("L1", Template(), GroupSid)).HasAnyDelegation(User(UserSid, GroupSid)));
        Assert.False(Model(null, Link("L1", null, UserSid)).HasAnyDelegation(User(UserSid)));
        Assert.False(Model(null, Link("L1", Template(), OtherSid)).HasAnyDelegation(User(UserSid)));
        Assert.False(Model(null, Link("L1", Template(), UserSid)).HasAnyDelegation(User()));
        Assert.False(Model(null, Link("L1", Template(), UserSid)).HasAnyDelegation(null!));
    }

    [Fact]
    public void Empty_model_grants_nothing()
    {
        var empty = ArPermissionModel.Empty;
        Assert.Empty(empty.LinksByGuid);
        Assert.False(empty.HasAnyDelegation(User(UserSid)));
        Assert.False(empty.GrantsLicensingVisibility(User(UserSid)));
        Assert.Throws<InvalidOperationException>(() => empty.IsVisible(Item("user", "L1"), User(UserSid)));
    }
}
