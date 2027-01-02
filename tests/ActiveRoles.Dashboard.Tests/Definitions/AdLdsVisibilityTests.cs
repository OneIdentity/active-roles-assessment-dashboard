using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Definitions;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.AdLds;

namespace ActiveRoles.Dashboard.Tests.Definitions;

public class AdLdsVisibilityTests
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

    private static string[] Links(params string[] ids) => ids.Select(LinkDn).ToArray();

    private static JsonElement Item(string name, string dn, string objectClass, object? links) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["name"] = name,
            ["distinguishedName"] = dn,
            ["objectClass"] = new[] { "top", objectClass },
            ["edsvaATLinksEffective"] = links
        });

    private static AdLdsPartitionInventory Partition(
        string dn,
        object? rootLinks,
        JsonElement[]? users = null,
        JsonElement[]? groups = null,
        JsonElement[]? passwordUsers = null,
        string objectClass = "domainDNS",
        string? rootDn = null) =>
        new(
            new AdLdsPartitionReference(dn, Config, []),
            new DatasetResult(users ?? [], null),
            new DatasetResult(groups ?? [], null),
            new DatasetResult([Item("Partition", rootDn ?? dn, objectClass, rootLinks)], null),
            passwordUsers is null ? null : new DatasetResult(passwordUsers, null));

    private static AccessTemplateLinkModel Link(string id, string sid, string[]? allow = null, string[]? deny = null)
    {
        var template = new AccessTemplateReadModel { Name = id, EffectiveTemplates = [] };
        template.AllowReadTargets.UnionWith(allow ?? []);
        template.DenyReadTargets.UnionWith(deny ?? []);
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

    private static string?[] Names(DatasetResult dataset) =>
        dataset.Items.Select(item => item.GetProperty("name").GetString()).ToArray();

    [Fact]
    public void Partition_visibility_uses_root_links_and_domain_target_not_cross_reference()
    {
        var visible = Partition(First, Links(DefaultLink, DelegationLink));
        var hidden = Partition(Second, Links(DefaultLink));
        var inventory = new AdLdsInventory([visible, hidden], null);
        var model = Model(Link(DefaultLink, OtherSid, allow: ["domainDNS"]), Link(DelegationLink, GroupSid, allow: ["domain"]));

        var result = AdLdsVisibility.Filter(inventory, Viewer(ViewerSid, GroupSid), model);

        Assert.Null(result.DiscoveryError);
        Assert.Equal(First, Assert.Single(result.Partitions).Partition.NamingContext);
        Assert.Null(visible.Partition.SourceCrossReference);
        Assert.Empty(AdLdsVisibility.Filter(inventory, Viewer(ViewerSid), model).Partitions);
    }

    [Fact]
    public void Objects_in_a_visible_partition_are_filtered_individually_and_input_is_unchanged()
    {
        JsonElement User(string name, object? links) => Item(name, $"CN={name},{First}", "user", links);
        var users = new[]
        {
            User("Direct", Links("users")),
            User("Denied", Links("users", "deny")),
            User("Other", Links("other")),
            User("Missing", null),
            User("Unlinked", Array.Empty<string>())
        };
        var groups = new[]
        {
            Item("Team", $"CN=Team,{First}", "group", Links("groups")),
            Item("Hidden", $"CN=Hidden,{First}", "group", Links("users"))
        };
        var partition = Partition(First, Links("root"), users, groups, passwordUsers: users[..2]);
        var inventory = new AdLdsInventory([partition], null);
        var model = Model(
            Link("root", GroupSid, allow: ["domain"]),
            Link("users", ViewerSid, allow: ["user"]),
            Link("groups", GroupSid, allow: ["group"]),
            Link("deny", GroupSid, deny: ["user"]),
            Link("other", OtherSid, allow: ["Any"]));

        var result = Assert.Single(AdLdsVisibility.Filter(inventory, Viewer(ViewerSid, GroupSid), model).Partitions);

        Assert.Equal(["Direct"], Names(result.Users));
        Assert.Equal(["Direct"], Names(result.PasswordUsers!));
        Assert.Equal(["Team"], Names(result.Groups));
        Assert.Same(partition.Root, result.Root);
        Assert.Equal(5, partition.Users.Items.Count);
        Assert.Equal(2, partition.Groups.Items.Count);
        Assert.Equal(2, partition.PasswordUsers!.Items.Count);
    }

    [Fact]
    public void Hidden_partitions_drop_their_objects_even_when_objects_are_delegated()
    {
        var users = new[] { Item("Delegated", $"CN=Delegated,{First}", "user", Links("users")) };
        var inventory = new AdLdsInventory([Partition(First, Links("root"), users)], null);
        var model = Model(Link("root", OtherSid, allow: ["domain"]), Link("users", ViewerSid, allow: ["user"]));

        Assert.Empty(AdLdsVisibility.Filter(inventory, Viewer(ViewerSid), model).Partitions);
    }

    [Fact]
    public void Deny_overrides_allow_and_absent_links_are_not_visible()
    {
        var inventory = new AdLdsInventory(
        [
            Partition(First, Links("allow", "deny")),
            Partition(Second, Array.Empty<string>())
        ], null);
        var model = Model(Link("allow", ViewerSid, allow: ["domainDNS"]), Link("deny", GroupSid, deny: ["domain"]));

        Assert.Empty(AdLdsVisibility.Filter(inventory, Viewer(ViewerSid, GroupSid), model).Partitions);
        Assert.Equal(First, Assert.Single(AdLdsVisibility.Filter(inventory, Viewer(ViewerSid), model).Partitions).Partition.NamingContext);
        Assert.Empty(AdLdsVisibility.Filter(new AdLdsInventory([Partition(First, null)], null), Viewer(ViewerSid), model).Partitions);
    }

    [Theory]
    [InlineData(42)]
    [InlineData("")]
    [InlineData("CN=missing,CN=Other,CN=Configuration")]
    public void Invalid_link_evidence_on_roots_or_objects_is_an_error(object links)
    {
        var model = Model(Link("root", ViewerSid, allow: ["Any"]));
        var badRoot = new AdLdsInventory([Partition(First, links)], null);
        var badUser = new AdLdsInventory([Partition(First, Links("root"), [Item("User", $"CN=User,{First}", "user", links)])], null);

        Assert.Throws<InvalidOperationException>(() => AdLdsVisibility.Filter(badRoot, Viewer(ViewerSid), model));
        Assert.Throws<InvalidOperationException>(() => AdLdsVisibility.Filter(badUser, Viewer(ViewerSid), model));
    }

    [Fact]
    public void Non_object_dataset_items_are_an_error()
    {
        var inventory = new AdLdsInventory([Partition(First, Links("root"), [JsonSerializer.SerializeToElement("user")])], null);

        Assert.Throws<InvalidOperationException>(() =>
            AdLdsVisibility.Filter(inventory, Viewer(ViewerSid), Model(Link("root", ViewerSid, allow: ["Any"]))));
    }

    [Fact]
    public void Unknown_links_and_missing_matching_templates_are_not_ignored()
    {
        var inventory = new AdLdsInventory([Partition(First, Links("allow", "unknown"))], null);
        var allow = Link("allow", ViewerSid, allow: ["domainDNS"]);
        Assert.Throws<InvalidOperationException>(() => AdLdsVisibility.Filter(inventory, Viewer(ViewerSid), Model(allow)));
        var missing = Link("unknown", ViewerSid);
        missing.Template = null;
        Assert.Throws<InvalidOperationException>(() => AdLdsVisibility.Filter(inventory, Viewer(ViewerSid), Model(allow, missing)));
    }

    [Fact]
    public void Matching_link_with_unavailable_effective_permissions_fails()
    {
        var inventory = new AdLdsInventory([Partition(First, Links("incomplete"))], null);
        var link = Link("incomplete", ViewerSid);
        link.Template = new AccessTemplateReadModel { Name = "incomplete", EffectivePermissionsUnavailable = true };

        Assert.Throws<InvalidOperationException>(() => AdLdsVisibility.Filter(inventory, Viewer(ViewerSid), Model(link)));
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
            Assert.Throws<InvalidOperationException>(() => AdLdsVisibility.Filter(new AdLdsInventory([bad], null), Viewer(ViewerSid), Model()));
    }

    [Fact]
    public void Failed_datasets_keep_their_error_without_items()
    {
        var partition = Partition(First, Links("root")) with { Groups = new DatasetResult([Item("Leak", $"CN=Leak,{First}", "group", Links("root"))], "failed") };
        var inventory = new AdLdsInventory([partition], null);

        var result = Assert.Single(AdLdsVisibility.Filter(inventory, Viewer(ViewerSid), Model(Link("root", ViewerSid, allow: ["Any"]))).Partitions);

        Assert.Equal("failed", result.Groups.Error);
        Assert.Empty(result.Groups.Items);
    }

    [Fact]
    public void Discovery_failures_are_returned_without_data_and_incomplete_models_or_duplicates_are_errors()
    {
        var partition = Partition(First, Array.Empty<string>());
        var viewer = Viewer(ViewerSid);

        var failed = AdLdsVisibility.Filter(new AdLdsInventory([partition], "failed"), viewer, Model());
        Assert.Equal("failed", failed.DiscoveryError);
        Assert.Empty(failed.Partitions);
        Assert.Throws<InvalidOperationException>(() => AdLdsVisibility.Filter(new AdLdsInventory([partition], null), viewer, ArPermissionModel.Empty));
        Assert.Throws<InvalidOperationException>(() => AdLdsVisibility.Filter(new AdLdsInventory([partition, partition], null), viewer, Model()));
    }
}
