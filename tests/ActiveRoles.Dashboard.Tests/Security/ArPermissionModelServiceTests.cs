using System.Security.Principal;
using System.Text.Json.Nodes;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.AdLds;
using ActiveRoles.Dashboard.Tests.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using WireMock.Matchers;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;

namespace ActiveRoles.Dashboard.Tests.Security;

/// <summary>
/// Drives <see cref="ArPermissionModelService"/> against the fake Active Roles REST API: AT Link
/// enumeration, trustee SID decoding, edsaATEList parsing, template caching, the licensing probe and
/// per-user SID resolution (tokenGroups, failing when membership is unknown).
/// </summary>
[Trait("Stage", "Security")]
public class ArPermissionModelServiceTests : IDisposable
{
    private const string LinkFilter = "edsaTrusteeSID=*";
    private const string LicensingFilter = "edsManagedObjectStatisticsData";
    private const string TemplateFilter = "objectClass=*";
    private const string TemplateDn = "CN=Help Desk,CN=Access Templates,CN=Configuration";
    private const string UserClassGuid = "bf967aba-0de6-11d0-a285-00aa003049e2";
    private const string GroupClassGuid = "bf967a9c-0de6-11d0-a285-00aa003049e2";
    private const string ObjectClassAttrGuid = "bf967a91-0de6-11d0-a285-00aa003049e2";

    private const string TrusteeSid = "S-1-5-21-100-200-300-1105";
    private const string OwnSid = "S-1-5-21-100-200-300-1001";
    private const string GroupSid = "S-1-5-21-100-200-300-2001";
    private const string UserGuid = "11111111-2222-3333-4444-555555555555";

    private readonly FakeActiveRolesServer _server = new FakeActiveRolesServer().WithHealthyDefaults();

    private ArPermissionModelService Create() => new(
        new TestHttpClientFactory(TimeSpan.FromSeconds(30)),
        new TestOptionsMonitor<ActiveRolesConfig>(new ActiveRolesConfig { ApiBaseUrl = _server.ApiBaseUrl }),
        NullLogger<ArPermissionModelService>.Instance);

    private static string Base64Sid(string sid)
    {
        var s = new SecurityIdentifier(sid);
        var bytes = new byte[s.BinaryLength];
        s.GetBinaryForm(bytes, 0);
        return Convert.ToBase64String(bytes);
    }

    private static JsonObject LinkItem(string name, string objectGuid, string trusteeSid, string templateDn = TemplateDn) => new()
    {
        ["name"] = name,
        ["objectGUID"] = objectGuid,
        ["edsaTrusteeSID"] = trusteeSid,
        ["edsvaAccessTemplateDN"] = templateDn,
    };

    private void WithTemplate(params string[] aces) =>
        _server.WithSearch(TemplateFilter,
            [new JsonObject { ["name"] = "Help Desk", ["edsaATEList"] = new JsonArray(aces.Select(a => (JsonNode)a!).ToArray()) }],
            priority: 60);

    private int RequestsWithParam(string name, string contains) => _server.Requests.Count(r =>
        r.RequestMessage.Query != null
        && r.RequestMessage.Query.TryGetValue(name, out var v)
        && v.Any(x => x.Contains(contains, StringComparison.OrdinalIgnoreCase)));

    // ------------------------------------------------------------------ BuildAsync

    [Fact]
    public async Task Build_marks_empty_and_multipage_link_searches_complete()
    {
        var empty = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);
        Assert.True(empty.AccessTemplateLinkPagesComplete);
        Assert.True(empty.ObservedLinkIdentitiesAndTrusteesValid);
        Assert.False(ArPermissionModel.Empty.AccessTemplateLinkPagesComplete);
        Assert.False(ArPermissionModel.Empty.ObservedLinkIdentitiesAndTrusteesValid);

        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid), LinkItem("L2", "", TrusteeSid)], pageSize: 1);
        WithTemplate("[A;;LO;;]");
        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.True(model.AccessTemplateLinkPagesComplete);
        Assert.True(model.ObservedLinkIdentitiesAndTrusteesValid);
        Assert.Equal(2, model.LinksByGuid.Count);
    }

    [Fact]
    public async Task Build_preserves_reserved_characters_in_link_page_token()
    {
        const string token = "page+1/2=&value";
        var firstPage = new JsonObject { ["items"] = new JsonArray(), ["nextPage"] = token };
        _server.WithSearchRawBody(LinkFilter, firstPage.ToJsonString());
        _server.Server.Given(Request.Create().WithPath("/api/objects").UsingGet().WithParam("nextPage", token))
            .AtPriority(1).RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json")
                .WithBody("{\"items\":[]}"));

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.True(model.AccessTemplateLinkPagesComplete);
        Assert.Equal(1, RequestsWithParam("nextPage", token));
    }

    [Fact]
    public async Task Build_marks_failed_later_link_page_incomplete_even_when_earlier_links_exist()
    {
        var firstPage = new JsonObject { ["items"] = new JsonArray(LinkItem("L1", "", TrusteeSid)), ["nextPage"] = "failed-page" };
        _server.WithSearchRawBody(LinkFilter, firstPage.ToJsonString());
        _server.Server.Given(Request.Create().WithPath("/api/objects").UsingGet().WithParam("nextPage", "failed-page"))
            .AtPriority(1).RespondWith(Response.Create().WithStatusCode(500));
        WithTemplate("[A;;LO;;]");

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.False(model.AccessTemplateLinkPagesComplete);
        Assert.Contains("L1", model.LinksByGuid.Keys);
        Assert.Equal(4, RequestsWithParam("nextPage", "failed-page"));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"items\":null}")]
    [InlineData("{\"items\":[],\"nextPage\":42}")]
    [InlineData("{\"items\":[],\"nextPage\":\"\"}")]
    public async Task Build_marks_malformed_link_page_incomplete(string response)
    {
        _server.WithSearchRawBody(LinkFilter, response);

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.False(model.AccessTemplateLinkPagesComplete);
    }

    [Fact]
    public async Task Build_stops_and_marks_repeated_link_page_token_incomplete()
    {
        _server.WithSearchRawBody(LinkFilter, "{\"items\":[],\"nextPage\":\"loop\"}");
        _server.Server.Given(Request.Create().WithPath("/api/objects").UsingGet().WithParam("nextPage", "loop"))
            .AtPriority(1).RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json")
                .WithBody("{\"items\":[],\"nextPage\":\"loop\"}"));

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.False(model.AccessTemplateLinkPagesComplete);
        Assert.Equal(1, RequestsWithParam("nextPage", "loop"));
    }

    [Fact]
    public async Task Build_indexes_links_by_name_and_object_guid_with_decoded_sid()
    {
        _server.WithSearch(LinkFilter, [LinkItem("link-cn", "{AAAAAAAA-0000-0000-0000-000000000001}", Base64Sid(TrusteeSid))]);
        WithTemplate($"[A;;LO;;{UserClassGuid}]");

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        var byName = model.LinksByGuid["link-cn"];
        Assert.Same(byName, model.LinksByGuid["aaaaaaaa-0000-0000-0000-000000000001"]);
        Assert.Contains(TrusteeSid, byName.TrusteeSids);
        Assert.Equal(TemplateDn, byName.AccessTemplateName);
        Assert.True(model.ObservedLinkIdentitiesAndTrusteesValid);
        Assert.NotNull(byName.Template);
        Assert.True(byName.Template!.GrantsReadOn("user"));
        Assert.False(byName.Template.GrantsReadOn("group"));
    }

    [Theory]
    [InlineData("5cb41ed0-0e4c-11d0-a286-00aa003049e2", "contact")]
    [InlineData("bf967a8b-0de6-11d0-a285-00aa003049e2", "container")]
    [InlineData("bf967aa5-0de6-11d0-a285-00aa003049e2", "organizationalUnit")]
    [InlineData("89e31c12-8530-11d0-afda-00c04fd930c9", "foreignSecurityPrincipal")]
    [InlineData("63b0f323-d477-4ca4-aed8-fce0e626080c", "edsManagedUnit")]
    [InlineData("63b0f3db-d477-4ca4-aed8-fce0e626080c", "edsManagedObjectStatisticsData")]
    public async Task Build_recognizes_schema_class_targets(string classGuid, string objectClass)
    {
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", Base64Sid(TrusteeSid))]);
        WithTemplate($"[A;;LO;;{classGuid}]");

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.True(model.LinksByGuid["L1"].Template!.GrantsReadOn(objectClass));
        Assert.False(model.LinksByGuid["L1"].Template!.GrantsReadOn("user"));
    }

    [Fact]
    public async Task Build_does_not_treat_the_pwdLastSet_attribute_guid_as_contact()
    {
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", Base64Sid(TrusteeSid))]);
        WithTemplate("[A;;LO;;bf967a0a-0de6-11d0-a285-00aa003049e2]");

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.False(model.LinksByGuid["L1"].Template!.GrantsReadOn("contact"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("[\"S-1-5-21-100-200-300-1105\",42]")]
    [InlineData("\"S-1-not-a-sid\"")]
    [InlineData("\"AQ==\"")]
    public async Task Build_marks_invalid_observed_trustee_data(string trusteeJson)
    {
        var link = LinkItem("L1", "", TrusteeSid);
        link["edsaTrusteeSID"] = JsonNode.Parse(trusteeJson);
        _server.WithSearch(LinkFilter, [link]);
        WithTemplate("[A;;LO;;]");

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.True(model.AccessTemplateLinkPagesComplete);
        Assert.True(model.ObservedLinkTemplateResponsesComplete);
        Assert.False(model.ObservedLinkIdentitiesAndTrusteesValid);
    }

    [Fact]
    public async Task Build_accepts_zero_padded_well_known_trustee_sid()
    {
        // Lab payload: AR stores S-1-1-0 in a fixed 28-byte field with 16 trailing zero bytes.
        var link = LinkItem("Azure Health Check Allow for Search", "feebc979-4599-4d13-8ae4-139f5d06b19f",
            "AQEAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAAAAAA==");
        link["objectClass"] = "edsACE";
        _server.WithSearch(LinkFilter, [link]);
        WithTemplate("[A;;LO;;]");

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.True(model.ObservedLinkIdentitiesAndTrusteesValid);
        Assert.Equal(["S-1-1-0"], model.LinksByGuid["Azure Health Check Allow for Search"].TrusteeSids);
    }

    [Fact]
    public async Task Build_rejects_binary_trustee_sid_with_non_zero_trailing_bytes()
    {
        var bytes = Convert.FromBase64String("AQEAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAAAAAA==");
        bytes[^1] = 1;
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", Convert.ToBase64String(bytes))]);
        WithTemplate("[A;;LO;;]");

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.False(model.ObservedLinkIdentitiesAndTrusteesValid);
    }

    [Fact]
    public async Task Build_skips_at_links_container_returned_by_link_search()
    {
        // Lab payload: the CN=AT Links container matches (edsaTrusteeSID=*) with an all-zero trustee.
        var container = new JsonObject
        {
            ["objectClass"] = "edsCACEs",
            ["objectGUID"] = "c7573c61-e0ec-48b4-85ab-be65c584a636",
            ["edsaAccessTemplateGUID"] = "70811158-e477-4b33-be46-59fe7f3f51a7",
            ["edsaTrusteeSID"] = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==",
            ["name"] = "AT Links",
        };
        var link = LinkItem("L1", "", Base64Sid(TrusteeSid));
        link["objectClass"] = new JsonArray("top", "edsACE");
        _server.WithSearch(LinkFilter, [container, link]);
        WithTemplate("[A;;LO;;]");

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.True(model.ObservedLinkIdentitiesAndTrusteesValid);
        Assert.True(model.ObservedLinkTemplateResponsesComplete);
        Assert.DoesNotContain("AT Links", model.LinksByGuid.Keys);
        Assert.Contains("L1", model.LinksByGuid.Keys);
    }

    [Theory]
    [InlineData("42")]
    [InlineData("[]")]
    public async Task Build_validates_items_with_malformed_object_class_as_links(string objectClassJson)
    {
        var item = LinkItem("L1", "", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==");
        item["objectClass"] = JsonNode.Parse(objectClassJson);
        _server.WithSearch(LinkFilter, [item]);
        WithTemplate("[A;;LO;;]");

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.False(model.ObservedLinkIdentitiesAndTrusteesValid);
    }

    [Fact]
    public async Task Build_accepts_valid_trustee_sid_arrays()
    {
        var link = LinkItem("L1", "", TrusteeSid);
        link["edsaTrusteeSID"] = new JsonArray(TrusteeSid, Base64Sid(GroupSid));
        _server.WithSearch(LinkFilter, [link]);
        WithTemplate("[A;;LO;;]");

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.True(model.ObservedLinkIdentitiesAndTrusteesValid);
        Assert.Equal(new[] { TrusteeSid, GroupSid }.Order(), model.LinksByGuid["L1"].TrusteeSids.Order());
    }

    [Fact]
    public async Task Build_marks_duplicate_link_aliases_incomplete()
    {
        const string sharedGuid = "aaaaaaaa-0000-0000-0000-000000000001";
        _server.WithSearch(LinkFilter,
        [
            LinkItem("L1", sharedGuid, TrusteeSid),
            LinkItem(sharedGuid.ToUpperInvariant(), "", TrusteeSid)
        ]);
        WithTemplate("[A;;LO;;]");

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.True(model.AccessTemplateLinkPagesComplete);
        Assert.True(model.ObservedLinkTemplateResponsesComplete);
        Assert.False(model.ObservedLinkIdentitiesAndTrusteesValid);
    }

    [Theory]
    [InlineData("{\"items\":[42]}")]
    [InlineData("{\"items\":[{\"edsaTrusteeSID\":\"S-1-5-32-545\"}]}")]
    [InlineData("{\"items\":[{\"name\":[\"L1\",\"L2\"],\"edsaTrusteeSID\":\"S-1-5-32-545\"}]}")]
    [InlineData("{\"items\":[{\"name\":\"L1\",\"objectGUID\":\"invalid\",\"edsaTrusteeSID\":\"S-1-5-32-545\"}]}")]
    [InlineData("{\"items\":[{\"name\":\"L1\"}]}")]
    public async Task Build_marks_malformed_link_identities_incomplete(string response)
    {
        _server.WithSearchRawBody(LinkFilter, response);
        WithTemplate("[A;;LO;;]");

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.True(model.AccessTemplateLinkPagesComplete);
        Assert.False(model.ObservedLinkIdentitiesAndTrusteesValid);
    }

    [Fact]
    public async Task Build_accepts_string_sids_and_skips_links_without_identity()
    {
        _server.WithSearch(LinkFilter,
        [
            LinkItem("L1", "", TrusteeSid),
            new JsonObject { ["edsaTrusteeSID"] = TrusteeSid },
            LinkItem("L2", "", "not-a-sid!"),
        ]);
        WithTemplate("[A;;LO;;]");

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.Equal(2, model.LinksByGuid.Count);
        Assert.Contains(TrusteeSid, model.LinksByGuid["L1"].TrusteeSids);
        Assert.Empty(model.LinksByGuid["L2"].TrusteeSids);
        Assert.False(model.ObservedLinkTemplateResponsesComplete);
    }

    [Fact]
    public async Task Build_loads_each_template_once_when_shared_by_links()
    {
        _server.WithSearch(LinkFilter,
        [
            LinkItem("L1", "", TrusteeSid),
            LinkItem("L2", "", TrusteeSid),
            LinkItem("L3", "", TrusteeSid),
        ]);
        WithTemplate("[A;;LO;;]");

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.Same(model.LinksByGuid["L1"].Template, model.LinksByGuid["L3"].Template);
        Assert.True(model.ObservedLinkTemplateResponsesComplete);
        Assert.True(model.LinksByGuid["L1"].Template!.PermissionListResponseComplete);
        Assert.Equal(1, RequestsWithParam("base", "CN=Help Desk"));
    }

    [Fact]
    public async Task Build_applies_effective_nested_templates_to_shared_visibility()
    {
        const string nestedDn = "CN=Nested,CN=Access Templates,CN=Configuration";
        const string secondDn = "CN=Nested Two,CN=Access Templates,CN=Configuration";
        var xml = $"<templates><template><attribute name=\"name\"><value>Nested</value></attribute>" +
            $"<attribute name=\"edsaATEList\"><value>[A;;LO;;{UserClassGuid}][D;;LO;;{GroupClassGuid}]</value></attribute>" +
            $"<attribute name=\"distinguishedName\"><value>{nestedDn}</value></attribute></template>" +
            $"<template><attribute name=\"edsaATEList\"><value>[A;;RP;;{GroupClassGuid}]</value></attribute>" +
            $"<attribute name=\"distinguishedName\"><value>{secondDn}</value></attribute></template>" +
            $"<template><attribute name=\"name\"><value>Help Desk</value></attribute>" +
            $"<attribute name=\"distinguishedName\"><value>{TemplateDn}</value></attribute></template></templates>";
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);
        _server.WithSearch(TemplateFilter, [new JsonObject { ["name"] = "Help Desk", ["edsvaEffectiveATEListXML"] = xml }], priority: 60);

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        var template = model.LinksByGuid["L1"].Template!;
        Assert.False(template.PermissionListResponseComplete);
        Assert.NotNull(template.EffectiveTemplates);
        Assert.Equal(3, template.EffectiveTemplates.Count);
        Assert.Equal(nestedDn, template.EffectiveTemplates[0].DistinguishedName);
        Assert.Equal($"[A;;LO;;{UserClassGuid}][D;;LO;;{GroupClassGuid}]", Assert.Single(template.EffectiveTemplates[0].PermissionValues));
        Assert.Equal(secondDn, template.EffectiveTemplates[1].DistinguishedName);
        Assert.Equal($"[A;;RP;;{GroupClassGuid}]", Assert.Single(template.EffectiveTemplates[1].PermissionValues));
        Assert.Equal(TemplateDn, template.EffectiveTemplates[2].DistinguishedName);
        Assert.Empty(template.EffectiveTemplates[2].PermissionValues);
        Assert.True(template.GrantsReadOn("user"));
        Assert.True(template.DeniesReadOn("group"));
        Assert.False(template.GrantsReadOn("group"));
        var viewer = new UserSidSet { Username = "viewer" };
        viewer.Sids.Add(TrusteeSid);
        Assert.True(PermissionScope.IsVisibleTo(["L1"], "user", viewer, model));
        Assert.False(PermissionScope.IsVisibleTo(["L1"], "group", viewer, model));
        Assert.Contains(_server.Requests, r => r.RequestMessage.Query != null
            && r.RequestMessage.Query.TryGetValue("attributes", out var attributes)
            && attributes.Contains("edsvaEffectiveATEListXML"));
    }

    [Fact]
    public async Task Nested_deny_overrides_an_allow_from_another_effective_link()
    {
        var xml = $"<templates><template><attribute name=\"distinguishedName\"><value>{TemplateDn}</value></attribute></template>" +
            $"<template><attribute name=\"distinguishedName\"><value>CN=Nested,CN=Access Templates,CN=Configuration</value></attribute>" +
            $"<attribute name=\"edsaATEList\"><value>[D;;LO;;{UserClassGuid}]</value></attribute></template></templates>";
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);
        _server.WithSearch(TemplateFilter, [new JsonObject { ["name"] = "Help Desk", ["edsvaEffectiveATEListXML"] = xml }], priority: 60);
        var built = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);
        var allowTemplate = new AccessTemplateReadModel { Name = "Allow" };
        allowTemplate.AllowReadTargets.Add("user");
        var allowLink = new AccessTemplateLinkModel { LinkGuid = "L2", AccessTemplateName = "Allow", Template = allowTemplate };
        allowLink.TrusteeSids.Add(TrusteeSid);
        var model = new ArPermissionModel
        {
            LinksByGuid = new Dictionary<string, AccessTemplateLinkModel>(StringComparer.OrdinalIgnoreCase)
            {
                ["L1"] = built.LinksByGuid["L1"],
                ["L2"] = allowLink
            }
        };
        var viewer = new UserSidSet { Username = "viewer" };
        viewer.Sids.Add(TrusteeSid);

        Assert.True(PermissionScope.IsVisibleTo(["L2"], "user", viewer, model));
        Assert.False(PermissionScope.IsVisibleTo(["L2", "L1"], "user", viewer, model));
    }

    [Theory]
    [InlineData("19195a5a-6da0-11d0-afd3-00c04fd930c9", "RP")]
    [InlineData("19195a5b-6da0-11d0-afd3-00c04fd930c9", "RP")]
    public async Task Domain_read_without_list_object_does_not_make_roots_visible(string classGuid, string right)
    {
        var xml = $"<templates><template><attribute name=\"distinguishedName\"><value>{TemplateDn}</value></attribute>" +
            $"<attribute name=\"edsaATEList\"><value>[A;;{right};;{classGuid}]</value></attribute></template></templates>";
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);
        _server.WithSearch(TemplateFilter, [new JsonObject { ["name"] = "Read partition", ["edsvaEffectiveATEListXML"] = xml }], priority: 60);
        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);
        var viewer = new UserSidSet { Username = "viewer" };
        viewer.Sids.Add(TrusteeSid);

        Assert.False(PermissionScope.IsVisibleTo(["L1"], "domainDNS", viewer, model));
        Assert.False(PermissionScope.IsVisibleTo(["L1"], "domain", viewer, model));
    }

    [Theory]
    [InlineData("19195a5a-6da0-11d0-afd3-00c04fd930c9", "LO")]
    [InlineData("19195a5b-6da0-11d0-afd3-00c04fd930c9", "LO")]
    public async Task Domain_list_permissions_apply_to_domain_dns_roots(string classGuid, string right)
    {
        var xml = $"<templates><template><attribute name=\"distinguishedName\"><value>{TemplateDn}</value></attribute>" +
            $"<attribute name=\"edsaATEList\"><value>[A;;{right};;{classGuid}]</value></attribute></template></templates>";
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);
        _server.WithSearch(TemplateFilter, [new JsonObject { ["name"] = "View partition", ["edsvaEffectiveATEListXML"] = xml }], priority: 60);
        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);
        var viewer = new UserSidSet { Username = "viewer" };
        viewer.Sids.Add(TrusteeSid);
        var other = new UserSidSet { Username = "other" };
        other.Sids.Add(GroupSid);

        Assert.True(PermissionScope.IsVisibleTo(["L1"], "domainDNS", viewer, model));
        Assert.False(PermissionScope.IsVisibleTo(["L1"], "user", viewer, model));
        Assert.False(PermissionScope.IsVisibleTo(["L1"], "group", viewer, model));
        Assert.False(PermissionScope.IsVisibleTo(["L1"], "domainDNS", other, model));
        Assert.Equal(classGuid.StartsWith("19195a5a", StringComparison.Ordinal),
            PermissionScope.IsVisibleTo(["L1"], "domain", viewer, model));
    }

    [Fact]
    public async Task Domain_deny_overrides_domain_dns_allow()
    {
        var xml = $"<templates><template><attribute name=\"distinguishedName\"><value>{TemplateDn}</value></attribute>" +
            "<attribute name=\"edsaATEList\"><value>[A;;LO;;19195a5b-6da0-11d0-afd3-00c04fd930c9]" +
            "[D;;LO;;19195a5a-6da0-11d0-afd3-00c04fd930c9]</value></attribute></template></templates>";
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);
        _server.WithSearch(TemplateFilter, [new JsonObject { ["name"] = "Deny partition", ["edsvaEffectiveATEListXML"] = xml }], priority: 60);
        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);
        var viewer = new UserSidSet { Username = "viewer" };
        viewer.Sids.Add(TrusteeSid);

        Assert.False(PermissionScope.IsVisibleTo(["L1"], "domainDNS", viewer, model));
        Assert.True(model.LinksByGuid["L1"].Template!.DeniesReadOn("domainDNS"));
        Assert.False(model.LinksByGuid["L1"].Template!.DeniesReadOn("user"));
    }

    [Fact]
    public async Task Missing_effective_permissions_cannot_be_bypassed_by_another_link()
    {
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);
        WithTemplate("[A;;LO;;]");
        var built = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);
        var allowTemplate = new AccessTemplateReadModel { Name = "Allow" };
        allowTemplate.AllowReadTargets.Add("user");
        var allowLink = new AccessTemplateLinkModel { LinkGuid = "L2", AccessTemplateName = "Allow", Template = allowTemplate };
        allowLink.TrusteeSids.Add(TrusteeSid);
        var model = new ArPermissionModel
        {
            LinksByGuid = new Dictionary<string, AccessTemplateLinkModel>(StringComparer.OrdinalIgnoreCase)
            {
                ["L1"] = built.LinksByGuid["L1"],
                ["L2"] = allowLink
            }
        };
        var viewer = new UserSidSet { Username = "viewer" };
        viewer.Sids.Add(TrusteeSid);
        var unrelatedViewer = new UserSidSet { Username = "other" };
        unrelatedViewer.Sids.Add(GroupSid);

        Assert.True(PermissionScope.IsVisibleTo(["L2"], "user", viewer, model));
        Assert.Throws<InvalidOperationException>(() => PermissionScope.IsVisibleTo(["L1", "L2"], "user", viewer, model));
        Assert.Throws<InvalidOperationException>(() => PermissionScope.IsVisibleTo(["L2", "L1"], "user", viewer, model));
        Assert.False(PermissionScope.IsVisibleTo(["L1"], "user", unrelatedViewer, model));
    }

    [Theory]
    [InlineData("<templates/>")]
    [InlineData("<templates><template/></templates>")]
    [InlineData("<templates><unexpected/></templates>")]
    [InlineData("<!DOCTYPE templates [<!ENTITY x SYSTEM 'file:///C:/test'>]><templates>&x;</templates>")]
    [InlineData("<templates>")]
    public async Task Build_does_not_accept_invalid_effective_xml_as_nested_evidence(string xml)
    {
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);
        _server.WithSearch(TemplateFilter,
            [new JsonObject { ["name"] = "Help Desk", ["edsaATEList"] = "[A;;LO;;]", ["edsvaEffectiveATEListXML"] = xml }], priority: 60);

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        var template = model.LinksByGuid["L1"].Template!;
        Assert.Null(template.EffectiveTemplates);
        Assert.True(template.PermissionListResponseComplete);
        Assert.True(template.GrantsReadOn("user"));
        Assert.True(template.EffectivePermissionsUnavailable);
        var viewer = new UserSidSet { Username = "viewer" };
        viewer.Sids.Add(TrusteeSid);
        Assert.Throws<InvalidOperationException>(() => PermissionScope.IsVisibleTo(["L1"], "user", viewer, model));
    }

    [Fact]
    public async Task Build_retries_direct_permissions_when_extended_template_query_fails()
    {
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);
        WithTemplate("[A;;LO;;]");
        _server.Server.Given(Request.Create().WithUrl(new WildcardMatcher("*edsvaEffectiveATEListXML*"))
                .UsingGet())
            .AtPriority(1).RespondWith(Response.Create().WithStatusCode(400));

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        var template = model.LinksByGuid["L1"].Template!;
        Assert.Null(template.EffectiveTemplates);
        Assert.True(template.PermissionListResponseComplete);
        Assert.True(template.GrantsReadOn("user"));
        Assert.True(template.EffectivePermissionsUnavailable);
        var viewer = new UserSidSet { Username = "viewer" };
        viewer.Sids.Add(TrusteeSid);
        Assert.Throws<InvalidOperationException>(() => PermissionScope.IsVisibleTo(["L1"], "user", viewer, model));
        Assert.Equal(4, RequestsWithParam("attributes", "edsvaEffectiveATEListXML"));
    }

    [Theory]
    [InlineData("{\"items\":[{\"name\":\"Help Desk\",\"edsaATEList\":\"[A;;LO;;]\"}]}", true)]
    [InlineData("{\"items\":[{\"name\":\"Help Desk\",\"edsaATEList\":[]}]}", true)]
    [InlineData("{\"items\":[{\"name\":\"Help Desk\"}]}", false)]
    [InlineData("{\"items\":[{\"name\":\"Help Desk\",\"edsaATEList\":null}]}", false)]
    [InlineData("{\"items\":[{\"name\":\"Help Desk\",\"edsaATEList\":[\"[A;;LO;;]\",42]}]}", false)]
    [InlineData("{\"items\":[{\"name\":\"Help Desk\",\"edsaATEList\":\"\"}]}", false)]
    [InlineData("{\"items\":[{\"edsaATEList\":[]},{\"edsaATEList\":[]}]}", false)]
    public async Task Build_tracks_template_permission_list_response_shape(string response, bool expected)
    {
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);
        _server.WithSearchRawBody(TemplateFilter, response);

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.True(model.AccessTemplateLinkPagesComplete);
        Assert.Equal(expected, model.ObservedLinkTemplateResponsesComplete);
        Assert.Equal(expected, model.LinksByGuid["L1"].Template!.PermissionListResponseComplete);
    }

    [Fact]
    public async Task Build_marks_template_incomplete_when_later_page_fails()
    {
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);
        _server.WithSearchRawBody(TemplateFilter, "{\"items\":[{\"name\":\"Help Desk\",\"edsaATEList\":[\"[A;;LO;;]\"]}],\"nextPage\":\"template-failed\"}");
        _server.Server.Given(Request.Create().WithPath("/api/objects").UsingGet().WithParam("nextPage", "template-failed"))
            .AtPriority(1).RespondWith(Response.Create().WithStatusCode(500));

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.True(model.AccessTemplateLinkPagesComplete);
        Assert.False(model.ObservedLinkTemplateResponsesComplete);
        Assert.False(model.LinksByGuid["L1"].Template!.PermissionListResponseComplete);
        Assert.True(model.LinksByGuid["L1"].Template!.GrantsReadOn("user"));
    }

    [Fact]
    public async Task Build_marks_missing_template_reference_incomplete()
    {
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid, "")]);

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.False(model.ObservedLinkTemplateResponsesComplete);
        Assert.Null(model.LinksByGuid["L1"].Template);
    }

    [Theory]
    [InlineData("[A;;CCDCLCSWRPWPDTLOCRCOSDRCWDWO;;]", "computer", true)]   // Full Control, all classes
    [InlineData("[A;;LO;;" + GroupClassGuid + "]", "group", true)]          // List Object on group
    [InlineData("[A;;RPLORC;;" + UserClassGuid + "]", "user", true)]        // List Object with read rights
    [InlineData("[A;;RP;;" + UserClassGuid + "]", "user", false)]           // Read all properties alone
    [InlineData("[A;;RP;" + ObjectClassAttrGuid + ";" + UserClassGuid + "]", "user", false)] // Read objectClass alone
    [InlineData("[A;;RP;bf967953-0de6-11d0-a285-00aa003049e2;" + UserClassGuid + "]", "user", false)] // Read other attribute
    [InlineData("[A;;WP;;" + UserClassGuid + "]", "user", false)]           // Write only
    [InlineData("[A;;CCDC;;]", "user", false)]                              // Create/delete children
    [InlineData("[X;;LO;;]", "user", false)]                                // Unknown ACE type
    public async Task Build_parses_ate_list_visibility_grants(string ace, string objectClass, bool expected)
    {
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);
        WithTemplate(ace);

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.Equal(expected, model.LinksByGuid["L1"].Template!.GrantsReadOn(objectClass));
    }

    [Theory]
    [InlineData("[D;;RP;;" + UserClassGuid + "]")]
    [InlineData("[D;;RP;" + ObjectClassAttrGuid + ";" + UserClassGuid + "]")]
    public async Task Read_property_deny_does_not_remove_list_object_visibility(string denyAce)
    {
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);
        WithTemplate($"[A;;LO;;{UserClassGuid}]{denyAce}");

        var template = (await Create().BuildAsync(FakeActiveRolesServer.ValidToken)).LinksByGuid["L1"].Template!;

        Assert.False(template.DeniesReadOn("user"));
        Assert.True(template.GrantsReadOn("user"));
    }

    [Fact]
    public async Task Build_records_deny_aces_and_multiple_tokens_per_value()
    {
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);
        WithTemplate($"[A;;LO;;][D;;LO;;{UserClassGuid}]");

        var template = (await Create().BuildAsync(FakeActiveRolesServer.ValidToken)).LinksByGuid["L1"].Template!;

        Assert.True(template.DeniesReadOn("user"));
        Assert.False(template.GrantsReadOn("user"));
        Assert.True(template.GrantsReadOn("group"));
    }

    [Theory]
    [InlineData("[A;;LO;;11111111-2222-3333-4444-555555555555]")]
    [InlineData("[A;;LO;;not-a-guid]")]
    [InlineData("[A;;LO;]")]
    public async Task Unknown_or_missing_class_allow_does_not_grant_other_classes(string ace)
    {
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);
        WithTemplate(ace);

        var template = (await Create().BuildAsync(FakeActiveRolesServer.ValidToken)).LinksByGuid["L1"].Template!;

        Assert.False(template.GrantsReadOn("user"));
        Assert.False(template.GrantsReadOn("group"));
        Assert.Empty(template.AllowReadTargets);
    }

    [Theory]
    [InlineData("[D;;LO;;11111111-2222-3333-4444-555555555555]", true)]
    [InlineData("[D;;LO;;not-a-guid]", false)]
    [InlineData("[D;;LO;]", false)]
    public async Task Unknown_or_missing_class_deny_prevents_grants_from_other_trusteed_links(string ace, bool supported)
    {
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);
        var xml = $"<templates><template><attribute name=\"distinguishedName\"><value>{TemplateDn}</value></attribute>" +
            $"<attribute name=\"edsaATEList\"><value>{ace}</value></attribute></template></templates>";
        _server.WithSearch(TemplateFilter, [new JsonObject { ["name"] = "Help Desk", ["edsvaEffectiveATEListXML"] = xml }], priority: 60);
        var deny = (await Create().BuildAsync(FakeActiveRolesServer.ValidToken)).LinksByGuid["L1"];
        var allowTemplate = new AccessTemplateReadModel { Name = "allow" };
        allowTemplate.AllowReadTargets.Add("Any");
        var allow = new AccessTemplateLinkModel { LinkGuid = "L2", AccessTemplateName = "allow", Template = allowTemplate };
        allow.TrusteeSids.Add(TrusteeSid);
        var model = new ArPermissionModel { LinksByGuid = new Dictionary<string, AccessTemplateLinkModel> { ["L1"] = deny, ["L2"] = allow } };
        var viewer = new UserSidSet { Username = "test" };
        viewer.Sids.Add(TrusteeSid);

        Assert.True(deny.Template!.DeniesReadOn("user"));
        Assert.True(PermissionScope.IsVisibleTo(["L2"], "user", viewer, model));
        Assert.Equal(!supported, deny.Template.EffectivePermissionsUnavailable);
        if (supported)
        {
            Assert.False(PermissionScope.IsVisibleTo(["L1", "L2"], "user", viewer, model));
            Assert.False(PermissionScope.IsVisibleTo(["L1", "L2"], "group", viewer, model));
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => PermissionScope.IsVisibleTo(["L1", "L2"], "user", viewer, model));
            Assert.Throws<InvalidOperationException>(() => PermissionScope.IsVisibleTo(["L1", "L2"], "group", viewer, model));
        }
    }

    [Theory]
    [InlineData("[D;;LOWP;;" + UserClassGuid + "]")]
    [InlineData("[D;;LOCC;;" + UserClassGuid + "]")]
    [InlineData("[D;;RPLORC;;" + UserClassGuid + "]")]
    public async Task Mixed_rights_list_deny_is_not_lost(string denyAce)
    {
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);
        var xml = $"<templates><template><attribute name=\"distinguishedName\"><value>{TemplateDn}</value></attribute>" +
            $"<attribute name=\"edsaATEList\"><value>[A;;LO;;{UserClassGuid}]{denyAce}</value></attribute></template></templates>";
        _server.WithSearch(TemplateFilter, [new JsonObject { ["name"] = "Help Desk", ["edsvaEffectiveATEListXML"] = xml }], priority: 60);
        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);
        var viewer = new UserSidSet { Username = "test" };
        viewer.Sids.Add(TrusteeSid);

        Assert.False(model.LinksByGuid["L1"].Template!.EffectivePermissionsUnavailable);
        Assert.False(PermissionScope.IsVisibleTo(["L1"], "user", viewer, model));
    }

    [Theory]
    [InlineData("[D;CI;LO;;" + UserClassGuid + "]")]
    [InlineData("[X;;LO;;" + UserClassGuid + "]")]
    [InlineData("[D;;LO;;" + UserClassGuid + "]garbage")]
    [InlineData("[D;;LO;;" + UserClassGuid + ")")]
    [InlineData("[D;;LOZZ;;" + UserClassGuid + "]")]
    [InlineData("[D;;LO;" + ObjectClassAttrGuid + ";" + UserClassGuid + "]")]
    [InlineData("[A;;RP;;]garbage")]
    [InlineData("[A;;RP;;")]
    [InlineData("[A;;RPP;;]")]
    [InlineData("[A;;RP;invalid;]")]
    [InlineData("[A;;RP;;;" + UserClassGuid + "]")]
    [InlineData("[A;;RP;;" + UserClassGuid + "[A;;LO;;]")]
    public async Task Unsupported_effective_permission_prevents_a_matching_trustee_projection(string badAce)
    {
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);
        var xml = $"<templates><template><attribute name=\"distinguishedName\"><value>{TemplateDn}</value></attribute>" +
            $"<attribute name=\"edsaATEList\"><value>[A;;LO;;{UserClassGuid}]{badAce}</value></attribute></template></templates>";
        _server.WithSearch(TemplateFilter, [new JsonObject { ["name"] = "Help Desk", ["edsvaEffectiveATEListXML"] = xml }], priority: 60);
        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);
        var viewer = new UserSidSet { Username = "test" };
        viewer.Sids.Add(TrusteeSid);
        var other = new UserSidSet { Username = "other" };
        other.Sids.Add(GroupSid);

        Assert.True(model.LinksByGuid["L1"].Template!.EffectivePermissionsUnavailable);
        Assert.NotNull(model.LinksByGuid["L1"].Template!.EffectiveTemplates);
        Assert.Throws<InvalidOperationException>(() => PermissionScope.IsVisibleTo(["L1"], "user", viewer, model));
        Assert.False(PermissionScope.IsVisibleTo(["L1"], "user", other, model));
    }

    [Fact]
    public async Task Build_leaves_template_null_when_template_object_is_missing()
    {
        _server.WithSearch(LinkFilter, [LinkItem("L1", "", TrusteeSid)]);

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.Null(model.LinksByGuid["L1"].Template);
        Assert.False(model.ObservedLinkTemplateResponsesComplete);
    }

    [Fact]
    public async Task Build_returns_empty_model_when_link_search_fails()
    {
        _server.WithSearchError(LinkFilter, 500);

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.Empty(model.LinksByGuid);
        Assert.False(model.AccessTemplateLinkPagesComplete);
    }

    [Fact]
    public async Task Build_captures_licensing_probe()
    {
        _server.WithSearch(LicensingFilter,
        [
            new JsonObject
            {
                ["name"] = "Stats",
                ["objectClass"] = new JsonArray("top", "edsManagedObjectStatisticsData"),
                [SegmentAttributes.EffectiveLinksAttribute] = new JsonArray("CN=L9,CN=AT Links,CN=Configuration"),
            }
        ], priority: 10);

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.NotNull(model.LicensingProbe);
        Assert.Equal(["L9"], model.LicensingProbe!.EffectiveLinkGuids);
        Assert.Equal("edsmanagedobjectstatisticsdata", model.LicensingProbe.ObjectClass);
    }

    [Fact]
    public async Task Managed_object_statistics_template_grants_licensing_visibility()
    {
        var xml = $"<templates><template><attribute name=\"distinguishedName\"><value>{TemplateDn}</value></attribute>" +
            "<attribute name=\"edsaATEList\"><value>[A;;LO;;63b0f3db-d477-4ca4-aed8-fce0e626080c]</value></attribute></template></templates>";
        _server.WithSearch(LinkFilter, [LinkItem("L9", "", TrusteeSid)]);
        _server.WithSearch(TemplateFilter, [new JsonObject { ["name"] = "View statistics", ["edsvaEffectiveATEListXML"] = xml }], priority: 60);
        _server.WithSearch(LicensingFilter,
        [
            new JsonObject
            {
                ["name"] = "Stats",
                ["objectClass"] = new JsonArray("top", "edsManagedObjectStatisticsData"),
                [SegmentAttributes.EffectiveLinksAttribute] = new JsonArray("CN=L9,CN=AT Links,CN=Configuration"),
            }
        ], priority: 10);

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        var viewer = new UserSidSet { Username = "viewer" };
        viewer.Sids.Add(TrusteeSid);
        var other = new UserSidSet { Username = "other" };
        other.Sids.Add(GroupSid);
        Assert.True(model.GrantsLicensingVisibility(viewer));
        Assert.False(model.GrantsLicensingVisibility(other));
    }

    [Fact]
    public async Task Build_has_no_licensing_probe_when_statistics_object_absent()
    {
        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.Null(model.LicensingProbe);
    }

    [Fact]
    public async Task Build_fails_closed_on_malformed_licensing_response()
    {
        _server.WithSearchRawBody(LicensingFilter, "{not json", priority: 10);

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.Null(model.LicensingProbe);
    }

    // ------------------------------------------------------------------ Owner references

    private const string ViewerDn = "CN=jdoe,OU=Staff,DC=test,DC=local";
    private const string GroupDn = "CN=Help Desk,OU=Groups,DC=test,DC=local";
    private const string OwnedDn = "CN=Sales,OU=Groups,DC=test,DC=local";

    [Fact]
    public async Task Build_collects_owner_references_for_placeholders_on_visibility_links()
    {
        _server.WithSearch(LinkFilter, [LinkItem("P", "", Base64Sid(WellKnownTrustees.PrimaryOwner)), LinkItem("U", "", TrusteeSid)]);
        WithTemplate($"[A;;LO;;{GroupClassGuid}]");
        _server.WithSearch("managedBy=*", [new JsonObject { ["distinguishedName"] = OwnedDn, ["managedBy"] = ViewerDn }], priority: 10);

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.Equal([ViewerDn], model.OwnerReferences!.ReferencesOf(WellKnownTrustees.PrimaryOwner, OwnedDn));
        Assert.Empty(model.OwnerReferences.ReferencesOf(WellKnownTrustees.PrimaryOwner, GroupDn)!);
        Assert.Null(model.OwnerReferences.ReferencesOf(WellKnownTrustees.Manager, OwnedDn));
        Assert.Equal(1, RequestsWithParam("base", AdLdsPartitionDiscovery.BaseDn));
        Assert.Equal(2, RequestsWithParam("filter", "managedBy=*"));
        Assert.Equal(0, RequestsWithParam("filter", "manager=*"));
        Assert.Equal(0, RequestsWithParam("filter", "edsvaSecondaryOwners=*"));
    }

    [Fact]
    public async Task Build_skips_owner_references_for_placeholders_without_visibility_rights()
    {
        _server.WithSearch(LinkFilter, [LinkItem("P", "", Base64Sid(WellKnownTrustees.PrimaryOwner))]);
        var xml = $"<templates><template><attribute name=\"distinguishedName\"><value>{TemplateDn}</value></attribute>" +
            $"<attribute name=\"edsaATEList\"><value>[A;;RP;;{GroupClassGuid}]</value></attribute></template></templates>";
        _server.WithSearch(TemplateFilter, [new JsonObject { ["name"] = "Help Desk", ["edsvaEffectiveATEListXML"] = xml }], priority: 60);

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.False(model.LinksByGuid["P"].Template!.EffectivePermissionsUnavailable);
        Assert.Empty(model.OwnerReferences!.ReferencesByPlaceholder);
        Assert.Equal(0, RequestsWithParam("filter", "managedBy=*"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{\"items\":[{\"distinguishedName\":\"CN=Sales,OU=Groups,DC=test,DC=local\",\"edsvaSecondaryOwners\":42}]}")]
    [InlineData("{\"items\":[{\"edsvaSecondaryOwners\":\"CN=jdoe,OU=Staff,DC=test,DC=local\"}]}")]
    public async Task Build_leaves_placeholder_undeterminable_when_owner_search_is_incomplete(string? response)
    {
        _server.WithSearch(LinkFilter, [LinkItem("P", "", Base64Sid(WellKnownTrustees.SecondaryOwners))]);
        WithTemplate($"[D;;LO;;{GroupClassGuid}]");
        if (response is null)
            _server.WithSearchError("edsvaSecondaryOwners=*", 500);
        else
            _server.WithSearchRawBody("edsvaSecondaryOwners=*", response, priority: 10);

        var model = await Create().BuildAsync(FakeActiveRolesServer.ValidToken);

        Assert.Null(model.OwnerReferences!.ReferencesOf(WellKnownTrustees.SecondaryOwners, OwnedDn));
    }

    // ------------------------------------------------------------------ ResolveUserSidSetAsync

    private void WithUserSearch(string filterContains = "samAccountName=jdoe", string objectSid = OwnSid, string? distinguishedName = null)
    {
        var user = new JsonObject
        {
            ["objectGUID"] = UserGuid,
            ["objectSid"] = Base64Sid(objectSid),
            ["objectClass"] = new JsonArray("top", "person", "organizationalPerson", "user"),
            ["sAMAccountName"] = "jdoe",
            ["userPrincipalName"] = "jdoe@test.local",
            [SegmentAttributes.DomainAttribute] = "TEST",
        };
        if (distinguishedName is not null)
            user["distinguishedName"] = distinguishedName;
        _server.WithSearch(filterContains, [user]);
    }

    [Fact]
    public async Task Resolve_records_viewer_and_token_group_dns_within_the_viewers_domain()
    {
        WithUserSearch(distinguishedName: ViewerDn);
        _server.WithObject(UserGuid, new JsonObject
        {
            ["objectSid"] = Base64Sid(OwnSid),
            ["tokenGroups"] = new JsonArray(Base64Sid(GroupSid), "S-1-5-32-545"),
        });
        _server.WithSearch("objectSid=",
        [
            new JsonObject { ["distinguishedName"] = GroupDn, ["objectSid"] = Base64Sid(GroupSid) },
            new JsonObject { ["distinguishedName"] = "CN=Users,CN=Builtin,DC=test,DC=local", ["objectSid"] = "S-1-5-32-545" },
            new JsonObject { ["distinguishedName"] = "CN=Users,CN=Builtin,DC=child,DC=test,DC=local", ["objectSid"] = "S-1-5-32-545" },
            new JsonObject { ["distinguishedName"] = "CN=Unrelated,DC=test,DC=local", ["objectSid"] = TrusteeSid },
        ], priority: 10);

        var set = await Create().ResolveUserSidSetAsync(FakeActiveRolesServer.ValidToken, "jdoe");

        Assert.Equal(ViewerDn, set.DistinguishedName);
        Assert.Equal(new[] { ViewerDn, GroupDn, "CN=Users,CN=Builtin,DC=test,DC=local" }.Order(), set.PrincipalDns.Order());
        Assert.True(set.PrincipalDnsComplete);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Resolve_marks_principal_dns_incomplete_without_failing(bool withViewerDn, bool groupSearchFails)
    {
        WithUserSearch(distinguishedName: withViewerDn ? ViewerDn : null);
        _server.WithObject(UserGuid, new JsonObject
        {
            ["objectSid"] = Base64Sid(OwnSid),
            ["tokenGroups"] = new JsonArray(Base64Sid(GroupSid)),
        });
        if (groupSearchFails)
            _server.WithSearchError("objectSid=", 500);

        var set = await Create().ResolveUserSidSetAsync(FakeActiveRolesServer.ValidToken, "jdoe");

        Assert.Equal(new[] { OwnSid, GroupSid }.Order(), set.Sids.Order());
        Assert.False(set.PrincipalDnsComplete);
        Assert.Equal(withViewerDn ? [ViewerDn] : Array.Empty<string>(), set.PrincipalDns.ToArray());
    }

    private Task AssertResolutionFails(string username) => Assert.ThrowsAsync<InvalidDataException>(
        () => Create().ResolveUserSidSetAsync(FakeActiveRolesServer.ValidToken, username));

    private void AssertAccountObjectNotRead() =>
        Assert.DoesNotContain(_server.Requests, r => r.RequestMessage.Path == $"/api/objects/{UserGuid}");

    [Theory]
    [InlineData(@"TEST\jdoe")]
    [InlineData("jdoe@test.local")]
    [InlineData("jdoe")]
    public async Task Resolve_returns_own_sid_and_token_groups(string username)
    {
        WithUserSearch(username.Contains('@') ? "userPrincipalName=jdoe@test.local" : "samAccountName=jdoe");
        _server.WithObject(UserGuid, new JsonObject
        {
            ["objectSid"] = Base64Sid(OwnSid),
            ["tokenGroups"] = new JsonArray(Base64Sid(GroupSid), "S-1-5-32-545"),
        });

        var set = await Create().ResolveUserSidSetAsync(FakeActiveRolesServer.ValidToken, username);

        Assert.Equal(username, set.Username);
        Assert.Equal(new[] { OwnSid, GroupSid, "S-1-5-32-545" }.Order(), set.Sids.Order());
        Assert.True(set.UniqueUserSearchResult);
        Assert.True(set.TokenGroupsResponseWellFormed);
        Assert.Contains(_server.Requests, r => r.RequestMessage.Path == $"/api/objects/{UserGuid}"
            && r.RequestMessage.Query!["includeAttributes"].Contains("all"));
        Assert.DoesNotContain(_server.Requests, r => r.RequestMessage.Query != null
            && r.RequestMessage.Query.TryGetValue("attributes", out var a) && a.Contains("tokenGroups"));
    }

    [Theory]
    [InlineData("{\"objectGUID\":\"aaaaaaaa-2222-3333-4444-555555555555\",\"tokenGroups\":[\"S-1-5-32-545\"]}")]
    [InlineData("{\"objectSid\":\"S-1-5-32-545\",\"tokenGroups\":[\"S-1-5-32-545\"]}")]
    [InlineData("{\"objectSid\":\"S-1-invalid\",\"tokenGroups\":[\"S-1-5-32-545\"]}")]
    [InlineData("{\"objectGUID\":\"invalid\",\"tokenGroups\":[]}")]
    [InlineData("{\"items\":[{\"tokenGroups\":[]},{\"tokenGroups\":[\"S-1-5-32-545\"]}]}")]
    [InlineData("{\"items\":[]}")]
    [InlineData("{\"items\":{}}")]
    public async Task Resolve_rejects_mismatched_or_ambiguous_membership_object(string response)
    {
        WithUserSearch();
        _server.WithObject(UserGuid, JsonNode.Parse(response)!);

        await Assert.ThrowsAsync<InvalidDataException>(() => Create().ResolveUserSidSetAsync(FakeActiveRolesServer.ValidToken, "jdoe"));
    }

    [Fact]
    public async Task Resolve_accepts_matching_search_and_membership_identity_in_wrapped_response()
    {
        WithUserSearch();
        _server.WithObject(UserGuid, new JsonObject { ["items"] = new JsonArray(new JsonObject
        {
            ["objectGUID"] = UserGuid.ToUpperInvariant(), ["objectSid"] = OwnSid,
            ["tokenGroups"] = new JsonArray(GroupSid)
        }) });

        var result = await Create().ResolveUserSidSetAsync(FakeActiveRolesServer.ValidToken, "jdoe");

        Assert.Equal(new[] { OwnSid, GroupSid }.Order(), result.Sids.Order());
        Assert.True(result.TokenGroupsResponseWellFormed);
    }

    [Fact]
    public async Task Resolve_escapes_ldap_special_characters()
    {
        await AssertResolutionFails(@"TEST\j*(doe)");

        Assert.True(RequestsWithParam("filter", @"samAccountName=j\2a\28doe\29") > 0);
    }

    [Theory]
    [InlineData("OTHER", "jdoe", @"TEST\jdoe")]
    [InlineData("", "jdoe", @"TEST\jdoe")]
    [InlineData("TEST", "someone", @"TEST\jdoe")]
    public async Task Resolve_rejects_unique_but_mismatched_domain_or_account(string returnedDomain, string returnedSam, string username)
    {
        _server.WithSearch("samAccountName=jdoe", [new JsonObject
        {
            ["objectGUID"] = UserGuid, ["objectSid"] = OwnSid, ["objectClass"] = "user",
            ["sAMAccountName"] = returnedSam, [SegmentAttributes.DomainAttribute] = returnedDomain
        }]);
        _server.WithObject(UserGuid, new JsonObject { ["tokenGroups"] = new JsonArray(GroupSid) });

        await AssertResolutionFails(username);
        AssertAccountObjectNotRead();
    }

    [Theory]
    [InlineData(@"TEST\jdoe", true)]
    [InlineData("jdoe", false)]
    public async Task Resolve_uses_domain_to_disambiguate_complete_paged_search(string username, bool resolved)
    {
        _server.WithSearch("samAccountName=jdoe", [
            new JsonObject { ["objectGUID"] = "aaaaaaaa-2222-3333-4444-555555555555", ["objectSid"] = GroupSid, ["objectClass"] = "user", ["sAMAccountName"] = "jdoe", [SegmentAttributes.DomainAttribute] = "OTHER" },
            new JsonObject { ["objectGUID"] = UserGuid, ["objectSid"] = OwnSid, ["objectClass"] = "user", ["sAMAccountName"] = "jdoe", [SegmentAttributes.DomainAttribute] = "TEST" }
        ], pageSize: 1);
        _server.WithObject(UserGuid, new JsonObject { ["tokenGroups"] = new JsonArray() });

        if (!resolved)
        {
            await AssertResolutionFails(username);
            return;
        }

        var result = await Create().ResolveUserSidSetAsync(FakeActiveRolesServer.ValidToken, username);

        Assert.True(result.UniqueUserSearchResult);
        Assert.Equal([OwnSid], result.Sids);
    }

    [Fact]
    public async Task Resolve_rejects_duplicate_with_missing_domain_evidence()
    {
        _server.WithSearch("samAccountName=jdoe", [
            new JsonObject { ["objectGUID"] = UserGuid, ["objectSid"] = OwnSid, ["objectClass"] = "user", ["sAMAccountName"] = "jdoe", [SegmentAttributes.DomainAttribute] = "TEST" },
            new JsonObject { ["objectGUID"] = "aaaaaaaa-2222-3333-4444-555555555555", ["objectClass"] = "user", ["sAMAccountName"] = "jdoe" }
        ]);

        await AssertResolutionFails(@"TEST\jdoe");
        AssertAccountObjectNotRead();
    }

    [Theory]
    [InlineData(@"TEST\jdoe", "samAccountName=jdoe")]
    [InlineData("jdoe@example.org", "userPrincipalName=jdoe@example.org")]
    public async Task Resolve_rejects_duplicate_qualified_identity(string username, string filter)
    {
        _server.WithSearch(filter, [
            new JsonObject { ["objectGUID"] = UserGuid, ["objectSid"] = OwnSid, ["objectClass"] = "user", ["sAMAccountName"] = "jdoe", ["userPrincipalName"] = "jdoe@example.org", [SegmentAttributes.DomainAttribute] = "TEST" },
            new JsonObject { ["objectGUID"] = "aaaaaaaa-2222-3333-4444-555555555555", ["objectSid"] = GroupSid, ["objectClass"] = "user", ["sAMAccountName"] = "jdoe", ["userPrincipalName"] = "jdoe@example.org", [SegmentAttributes.DomainAttribute] = "TEST" }
        ], pageSize: 1);

        await AssertResolutionFails(username);
        AssertAccountObjectNotRead();
    }

    [Fact]
    public async Task Resolve_uses_exact_qualified_match_from_anr_fallback()
    {
        _server.WithSearch("anr=jdoe", [
            new JsonObject { ["objectGUID"] = UserGuid, ["objectSid"] = OwnSid, ["objectClass"] = "user", ["sAMAccountName"] = "JDOE", [SegmentAttributes.DomainAttribute] = "TEST" }
        ]);
        _server.WithObject(UserGuid, new JsonObject { ["tokenGroups"] = new JsonArray() });

        var result = await Create().ResolveUserSidSetAsync(FakeActiveRolesServer.ValidToken, @"TEST\jdoe");

        Assert.True(result.UniqueUserSearchResult);
        Assert.Contains(OwnSid, result.Sids);
    }

    [Fact]
    public async Task Resolve_searches_full_upn_even_when_it_differs_from_sam_account_name()
    {
        _server.WithSearch("userPrincipalName=firstname.lastname@example.org", [new JsonObject
        {
            ["objectGUID"] = UserGuid, ["objectSid"] = OwnSid, ["objectClass"] = "user",
            ["sAMAccountName"] = "jdoe", ["userPrincipalName"] = "FirstName.LastName@example.org"
        }]);
        _server.WithObject(UserGuid, new JsonObject { ["tokenGroups"] = new JsonArray(GroupSid) });

        var result = await Create().ResolveUserSidSetAsync(FakeActiveRolesServer.ValidToken, "firstname.lastname@example.org");

        Assert.True(result.UniqueUserSearchResult);
        Assert.Contains(OwnSid, result.Sids);
        Assert.Contains(GroupSid, result.Sids);
        Assert.Equal(0, RequestsWithParam("filter", "samAccountName="));
    }

    [Fact]
    public async Task Resolve_rejects_upn_search_result_with_different_upn()
    {
        _server.WithSearch("userPrincipalName=jdoe@test.local", [new JsonObject
        {
            ["objectGUID"] = UserGuid, ["objectSid"] = OwnSid, ["objectClass"] = "user",
            ["userPrincipalName"] = "jdoe@other.local"
        }]);
        await AssertResolutionFails("jdoe@test.local");
        AssertAccountObjectNotRead();
    }

    [Theory]
    [InlineData(@"\jdoe")]
    [InlineData(@"TEST\")]
    [InlineData(@"TEST\other\jdoe")]
    [InlineData("jdoe@@test.local")]
    [InlineData(@"TEST\jdoe@test.local")]
    public async Task Resolve_rejects_malformed_qualified_names_without_search(string username)
    {
        await AssertResolutionFails(username);
        Assert.Empty(_server.Requests);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"S-1-5-32-545\"")]
    public async Task Resolve_accepts_token_group_response_shapes(string json)
    {
        WithUserSearch();
        _server.WithObject(UserGuid, new JsonObject { ["tokenGroups"] = JsonNode.Parse(json) });

        var set = await Create().ResolveUserSidSetAsync(FakeActiveRolesServer.ValidToken, "jdoe");

        Assert.True(set.UniqueUserSearchResult);
        Assert.True(set.TokenGroupsResponseWellFormed);
        Assert.Contains(OwnSid, set.Sids);
    }

    [Theory]
    [InlineData("[\"S-1-5-32-545\",42]")]
    [InlineData("[\"S-1-5-32-545\",\"S-1-invalid\"]")]
    [InlineData("{}")]
    [InlineData("\"not-a-sid\"")]
    [InlineData("null")]
    public async Task Resolve_rejects_malformed_token_groups_without_using_partial_membership(string json)
    {
        WithUserSearch();
        _server.WithObject(UserGuid, new JsonObject
        {
            ["tokenGroups"] = JsonNode.Parse(json),
            ["memberOf"] = new JsonArray("CN=Helpdesk,DC=test,DC=local")
        });

        await Assert.ThrowsAsync<InvalidDataException>(() => Create().ResolveUserSidSetAsync(FakeActiveRolesServer.ValidToken, "jdoe"));
        Assert.Equal(0, RequestsWithParam("filter", "(objectClass=group)"));
    }

    [Fact]
    public async Task Resolve_does_not_replace_empty_token_groups_with_direct_member_of()
    {
        WithUserSearch();
        _server.WithObject(UserGuid, new JsonObject
        {
            ["tokenGroups"] = new JsonArray(),
            ["memberOf"] = new JsonArray("CN=Helpdesk,DC=test,DC=local")
        });
        _server.WithSearch("objectClass=group", [new JsonObject { ["objectSid"] = GroupSid }], priority: 45);

        var set = await Create().ResolveUserSidSetAsync(FakeActiveRolesServer.ValidToken, "jdoe");

        Assert.True(set.TokenGroupsResponseWellFormed);
        Assert.Equal([OwnSid], set.Sids);
        Assert.Equal(0, RequestsWithParam("filter", "(objectClass=group)"));
    }

    [Fact]
    public async Task Resolve_rejects_duplicate_account_names_without_selecting_either_user()
    {
        _server.WithSearch("samAccountName=jdoe",
        [
            new JsonObject { ["objectGUID"] = UserGuid, ["objectSid"] = OwnSid, ["objectClass"] = "user" },
            new JsonObject { ["objectGUID"] = "aaaaaaaa-2222-3333-4444-555555555555", ["objectSid"] = GroupSid, ["objectClass"] = "user" }
        ]);
        _server.WithObject(UserGuid, new JsonObject { ["tokenGroups"] = new JsonArray() });

        await AssertResolutionFails(@"TEST\jdoe");
        AssertAccountObjectNotRead();
    }

    [Fact]
    public async Task Resolve_marks_partial_account_search_incomplete_even_with_one_user()
    {
        _server.WithSearchRawBody("samAccountName=jdoe", $"{{\"items\":[{{\"objectGUID\":\"{UserGuid}\",\"objectSid\":\"{OwnSid}\",\"objectClass\":\"user\"}}],\"nextPage\":\"failed-user-page\"}}");
        _server.Server.Given(Request.Create().WithPath("/api/objects").UsingGet().WithParam("nextPage", "failed-user-page"))
            .AtPriority(1).RespondWith(Response.Create().WithStatusCode(500));
        _server.WithObject(UserGuid, new JsonObject { ["tokenGroups"] = new JsonArray() });

        await AssertResolutionFails("jdoe");
        AssertAccountObjectNotRead();
    }

    [Fact]
    public async Task Resolve_marks_non_object_search_result_incomplete()
    {
        _server.WithSearchRawBody("samAccountName=jdoe", $"{{\"items\":[42,{{\"objectGUID\":\"{UserGuid}\",\"objectSid\":\"{OwnSid}\",\"objectClass\":\"user\"}}]}}");
        _server.WithObject(UserGuid, new JsonObject { ["tokenGroups"] = new JsonArray() });

        await AssertResolutionFails("jdoe");
        AssertAccountObjectNotRead();
    }

    [Fact]
    public async Task Resolve_fails_without_falling_back_to_member_of_when_token_groups_unavailable()
    {
        const string groupDn = "CN=Helpdesk,OU=Groups,DC=test,DC=local";
        WithUserSearch();
        _server.WithObject(UserGuid, new JsonObject { ["memberOf"] = new JsonArray(groupDn) });
        _server.WithSearch("objectClass=group", [new JsonObject { ["objectSid"] = Base64Sid(GroupSid) }], priority: 45);

        await AssertResolutionFails(@"TEST\jdoe");

        Assert.Equal(0, RequestsWithParam("filter", "(objectClass=group)"));
    }

    [Fact]
    public async Task Resolve_ignores_non_user_matches()
    {
        _server.WithSearch("samAccountName=jdoe",
        [
            new JsonObject { ["objectGUID"] = UserGuid, ["objectSid"] = OwnSid, ["objectClass"] = new JsonArray("top", "group") }
        ]);

        await AssertResolutionFails("jdoe");
    }

    [Fact]
    public async Task Resolve_fails_for_unknown_user()
    {
        await AssertResolutionFails(@"TEST\ghost");

        // Tries both attribute casings, the class-agnostic fallback and ANR before giving up.
        Assert.Equal(4, _server.Requests.Count(r => r.RequestMessage.Path == "/api/objects"));
    }

    [Fact]
    public async Task Resolve_fails_when_object_get_fails()
    {
        WithUserSearch();
        _server.Server
            .Given(WireMock.RequestBuilders.Request.Create().WithPath($"/api/objects/{UserGuid}").UsingGet())
            .RespondWith(WireMock.ResponseBuilders.Response.Create().WithStatusCode(500));

        await AssertResolutionFails("jdoe");
    }

    public void Dispose() => _server.Dispose();
}
