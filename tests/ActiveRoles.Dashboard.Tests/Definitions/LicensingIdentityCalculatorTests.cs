using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.Licensing;

namespace ActiveRoles.Dashboard.Tests.Definitions;

public class LicensingIdentityCalculatorTests
{
    internal const string DomainId = "11111111-1111-1111-1111-111111111111";
    internal const string TenantId = "22222222-2222-2222-2222-222222222222";
    private const string PartitionId = "33333333-3333-3333-3333-333333333333";
    private const string DomainDn = "DC=test,DC=local";
    private const string TenantDn = "CN=test.onmicrosoft.com,CN=Azure,CN=Configuration";
    private const string TenantStatisticsDn = "CN=test.onmicrosoft.com,CN=Azure Tenants,CN=Azure Configuration,CN=Azure,CN=Configuration";
    private const string UserId = "44444444-4444-4444-4444-444444444444";
    private static string Anchor => Convert.ToBase64String(Guid.Parse(UserId).ToByteArray());

    private static JsonElement Ad(string id = UserId, object? consistency = null, int flags = 512, string? link = null, string domainDn = DomainDn) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["objectGUID"] = id, ["distinguishedName"] = $"CN={id},{domainDn}",
            ["userAccountControl"] = flags, ["ms-DS-ConsistencyGuid"] = consistency,
            ["edsvaAPOLinksEffective"] = link is null ? Array.Empty<string>() : new[] { link },
            ["userPrincipalName"] = "ad@example.invalid"
        });

    private static EntraObjectInfo Cloud(string? anchor, bool synced = true, bool enabled = true, string? link = null) => new()
    {
        ObjectType = EntraObjectType.User, Tenant = "test.onmicrosoft.com", Dn = $"CN={UserId},CN=Azure Users,{TenantDn}",
        Raw = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["edsvaAzureObjectId"] = UserId, ["edsvaAzureOnPremImmutabaleId"] = anchor,
            ["edsvaOnPremisesSyncEnabled"] = synced, ["edsaAzureUserAccountEnabled"] = enabled,
            ["edsvaAPOLinksEffective"] = link is null ? Array.Empty<string>() : new[] { link },
            ["edsaAzureUserPrincipalName"] = "different@example.invalid", ["edsaAzureIsHybridObject"] = false
        })
    };

    internal static DashboardSummary Pair() => new()
    {
        LicensingScopeError = null,
        ADUserAccounts = new() { TotalCount = 1, Items = [Ad()] },
        EntraTotals = new()
        {
            TotalCount = 1, Items = [Cloud(Anchor)], Tenants = ["test.onmicrosoft.com"],
            ByObjectType = [new() { ObjectType = EntraObjectType.User, TotalCount = 1 }]
        },
        ManagedObjects = new() { DataPoints = [new()
        {
            RunTime = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc),
            Items =
            [
                new() { Category = "Domain", SourceGuid = DomainId, DistinguishedName = DomainDn, DisplayName = "Domain", Count = 1, CountsValid = true, CollectionFailure = "false" },
                new() { Category = "Azure", SourceGuid = TenantId, DistinguishedName = TenantStatisticsDn, DisplayName = "test.onmicrosoft.com", Count = 1, HybridCount = 1, CountsValid = true, CollectionFailure = "false" },
                new() { Category = "Partition", SourceGuid = PartitionId, Count = 7, CountsValid = true, CollectionFailure = "false" }
            ]
        }] }
    };

    [Theory]
    [InlineData(false, false, 1, 0, 1)]
    [InlineData(true, false, 0, 1, 0)]
    [InlineData(false, true, 1, 0, 0)]
    [InlineData(true, true, 0, 0, 0)]
    public void Source_exclusions_preserve_the_eligible_production_counterpart(bool adTest, bool entraTest, long domain, long entra, long overlap)
    {
        var summary = Pair();
        var before = JsonSerializer.Serialize(summary);
        var config = new LicensingConfig();
        if (adTest) config.ExcludedSources[$"Domain.{DomainId}"] = "Test";
        if (entraTest) config.ExcludedSources[$"Azure.{TenantId}"] = "Test";

        var result = LicensingIdentityCalculator.Calculate(summary, config);

        Assert.True(result.Available, string.Join("; ", result.Issues));
        Assert.Equal(domain, result.Domain);
        Assert.Equal(entra, result.Entra);
        Assert.Equal(overlap, result.Correlated);
        Assert.Equal(domain + entra + 7, result.Total);
        Assert.Equal(new LicensingIdentityClassification(domain - overlap, overlap, 0, entra, 0, 7), result.Classification);
        Assert.Equal(before, JsonSerializer.Serialize(summary));
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 0)]
    [InlineData(true, true, 1)]
    public void Excluded_verified_pairs_count_once_only_when_neither_side_is_eligible(bool adTest, bool entraTest, long excludedAdTest)
    {
        var summary = Pair();
        var config = new LicensingConfig();
        if (adTest) config.ExcludedSources[$"Domain.{DomainId}"] = "Test";
        if (entraTest) config.ExcludedSources[$"Azure.{TenantId}"] = "Test";
        var result = LicensingIdentityCalculator.Calculate(summary, config);
        Assert.Equal(new LicensingExcludedIdentities(excludedAdTest, 0, 0, 0, 0, 0), result.ExcludedIdentities);
    }

    [Fact]
    public void Exclusion_reasons_prioritize_test_then_management_then_disabled()
    {
        var summary = Pair();
        summary.ExcludeFromManagementLinkDns = ["CN=Exclude"];
        summary.ADUserAccounts.Items = [Ad(flags: 514, link: "CN=Exclude")];
        summary.EntraTotals.Items = [Cloud(Anchor, enabled: false, link: "CN=Exclude")];
        var result = LicensingIdentityCalculator.Calculate(summary, new());
        Assert.Equal(new LicensingExcludedIdentities(0, 1, 0, 0, 0, 0), result.ExcludedIdentities);
        var config = new LicensingConfig();
        config.ExcludedSources[$"Domain.{DomainId}"] = "Test";
        result = LicensingIdentityCalculator.Calculate(summary, config);
        Assert.Equal(new LicensingExcludedIdentities(1, 0, 0, 0, 0, 0), result.ExcludedIdentities);
    }

    [Fact]
    public void Unknown_eligible_counterpart_does_not_count_as_excluded()
    {
        var summary = Pair();
        summary.ADUserAccounts.Items = [Ad(flags: 514)];
        summary.EntraTotals.Items[0].Raw = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["edsvaAzureObjectId"] = UserId, ["edsvaAzureOnPremImmutabaleId"] = Anchor,
            ["edsvaOnPremisesSyncEnabled"] = true
        });
        var result = LicensingIdentityCalculator.Calculate(summary, new());
        Assert.False(result.Available);
        Assert.Equal(new LicensingExcludedIdentities(0, 0, 0, 0, 0, 0), result.ExcludedIdentities);
        var review = LicensingIdentityCalculator.CalculateReview(summary, new());
        Assert.Equal(["Enabled state is unknown"], Assert.Single(review.Users!).Reasons);
    }

    [Fact]
    public void Unmatched_ineligible_members_are_shown_provisionally_and_structural_failures_withhold_breakdown()
    {
        var summary = Pair();
        summary.ADUserAccounts.Items = [Ad(flags: 514)];
        summary.EntraTotals.Items = [Cloud(null, synced: true, enabled: false)];
        var result = LicensingIdentityCalculator.Calculate(summary, new());
        Assert.Equal(new LicensingExcludedIdentities(0, 0, 1, 0, 0, 1), result.ExcludedIdentities);
        summary.ADUserAccounts.Error = "Collection failed";
        result = LicensingIdentityCalculator.Calculate(summary, new());
        Assert.Null(result.ExcludedIdentities);
    }

    [Theory]
    [InlineData(true, true, true, 1, 0, 0)]
    [InlineData(false, true, true, 0, 1, 0)]
    [InlineData(false, false, true, 0, 0, 1)]
    public void Unmatched_ineligible_entra_members_use_one_exclusion_reason(bool test, bool management, bool disabled,
        long testCount, long managementCount, long disabledCount)
    {
        var summary = Pair();
        summary.ExcludeFromManagementLinkDns = ["CN=Exclude"];
        summary.EntraTotals.Items = [Cloud(null, synced: false, enabled: !disabled, link: management ? "CN=Exclude" : null)];
        var config = new LicensingConfig();
        if (test) config.ExcludedSources[$"Azure.{TenantId}"] = "Test";
        var result = LicensingIdentityCalculator.Calculate(summary, config);
        Assert.Equal(new LicensingExcludedIdentities(0, 0, 0, testCount, managementCount, disabledCount), result.ExcludedIdentities);
    }

    [Fact]
    public void Tenant_configuration_dn_and_user_container_dn_map_via_discovered_tenant()
    {
        var summary = Pair();
        summary.EntraTotals.Items[0].Tenant = "TEST.ONMICROSOFT.COM";
        var result = LicensingIdentityCalculator.Calculate(summary, new());
        Assert.True(result.Available, string.Join("; ", result.Issues));
        Assert.Equal(0, result.Diagnostics!.EntraUsersWithoutSource);
        Assert.Equal(0, result.Diagnostics.NonzeroSourcesWithoutMappedUsers);
        Assert.Equal(1, result.Correlated);
    }

    [Fact]
    public void Tenant_names_map_to_the_correct_guid_for_source_exclusions()
    {
        var summary = Pair();
        const string secondId = "66666666-6666-6666-6666-666666666666";
        var second = Cloud(null, synced: false);
        second.Tenant = "other.onmicrosoft.com";
        second.Dn = "CN=account,CN=Azure Users,CN=other.onmicrosoft.com,CN=Azure,CN=Configuration";
        second.Raw = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["edsvaAzureObjectId"] = "77777777-7777-7777-7777-777777777777",
            ["edsvaOnPremisesSyncEnabled"] = false,
            ["edsaAzureUserAccountEnabled"] = true
        });
        summary.EntraTotals.Items.Add(second);
        summary.EntraTotals.ByObjectType[0].TotalCount++;
        summary.EntraTotals.Tenants.Add(second.Tenant);
        summary.ManagedObjects.DataPoints[0].Items.Add(new()
        {
            Category = "Azure", SourceGuid = secondId, DisplayName = second.Tenant,
            DistinguishedName = "CN=other.onmicrosoft.com,CN=Azure Tenants,CN=Azure Configuration,CN=Azure,CN=Configuration",
            Count = 1, CloudOnlyCount = 1, CountsValid = true, CollectionFailure = "false"
        });
        var config = new LicensingConfig();
        config.ExcludedSources[$"Azure.{secondId}"] = "Test tenant";
        var result = LicensingIdentityCalculator.Calculate(summary, config);
        Assert.True(result.Available, string.Join("; ", result.Issues));
        Assert.Equal(8, result.Total);
        Assert.Equal(1, result.Correlated);
        Assert.Equal(0, result.Entra);
    }

    [Theory]
    [InlineData("missing-discovery")]
    [InlineData("duplicate-discovery")]
    [InlineData("missing-user-tenant")]
    [InlineData("different-name")]
    [InlineData("different-configuration-name")]
    [InlineData("duplicate-statistics-name")]
    public void Ambiguous_or_unverified_tenant_mapping_withholds_licensing_count(string problem)
    {
        var summary = Pair();
        var tenant = summary.ManagedObjects.DataPoints[0].Items[1];
        switch (problem)
        {
            case "missing-discovery": summary.EntraTotals.Tenants.Clear(); break;
            case "duplicate-discovery": summary.EntraTotals.Tenants.Add("TEST.ONMICROSOFT.COM"); break;
            case "missing-user-tenant": summary.EntraTotals.Items[0].Tenant = ""; break;
            case "different-name": tenant.DisplayName = "other.onmicrosoft.com"; break;
            case "different-configuration-name": tenant.DistinguishedName = "CN=other.onmicrosoft.com,CN=Azure Tenants,CN=Azure Configuration,CN=Azure,CN=Configuration"; break;
            case "duplicate-statistics-name": summary.ManagedObjects.DataPoints[0].Items.Add(new()
            {
                Category = "Azure", SourceGuid = "66666666-6666-6666-6666-666666666666",
                DisplayName = tenant.DisplayName, DistinguishedName = tenant.DistinguishedName,
                CountsValid = true, CollectionFailure = "false"
            }); break;
        }
        var result = LicensingIdentityCalculator.Calculate(summary, new());
        Assert.False(result.Available);
        Assert.Null(result.Total);
        Assert.Equal(1, result.Diagnostics!.EntraUsersWithoutSource);
    }

    [Theory]
    [InlineData(true, false, 0, 1)]
    [InlineData(false, true, 1, 0)]
    [InlineData(true, true, 0, 0)]
    public void Disabled_sides_do_not_remove_an_eligible_counterpart(bool adDisabled, bool cloudDisabled, long domain, long entra)
    {
        var summary = Pair();
        summary.ADUserAccounts.Items = [Ad(flags: adDisabled ? 514 : 512)];
        summary.EntraTotals.Items = [Cloud(Anchor, enabled: !cloudDisabled)];
        var result = LicensingIdentityCalculator.Calculate(summary, new());
        Assert.True(result.Available);
        Assert.Equal(domain, result.Domain);
        Assert.Equal(entra, result.Entra);
        Assert.Equal(domain + entra + 7, result.Total);
        Assert.Equal(new LicensingIdentityClassification(domain, 0, 0, entra, 0, 7), result.Classification);
    }

    [Fact]
    public void Management_exclusions_preserve_cloud_counterpart_and_partition_selection_applies()
    {
        var summary = Pair();
        summary.ExcludeFromManagementLinkDns = ["CN=Exclude"];
        summary.ADUserAccounts.Items = [Ad(link: "cn=exclude")];
        var config = new LicensingConfig();
        config.ExcludedSources[$"Partition.{PartitionId}"] = "Test";
        var result = LicensingIdentityCalculator.Calculate(summary, config);
        Assert.True(result.Available);
        Assert.Equal(1, result.Total);
        Assert.Equal(0, result.Domain);
        Assert.Equal(1, result.Entra);
        Assert.Equal(0, result.Partition);
    }

    [Fact]
    public void Cloud_only_users_count_without_an_anchor_and_guests_are_not_counted()
    {
        var summary = Pair();
        summary.EntraTotals.Items = [Cloud(null, synced: false), new() { ObjectType = EntraObjectType.GuestUser }];
        var result = LicensingIdentityCalculator.Calculate(summary, new());
        Assert.True(result.Available);
        Assert.Equal(9, result.Total);
        Assert.Equal(9, result.ConfirmedMinimum);
        Assert.Equal(9, result.ConservativeEstimate);
        Assert.Equal(0, result.AmbiguousUsers);
        Assert.Equal(0, result.Correlated);
    }

    [Fact]
    public void Member_with_absent_sync_attributes_reports_aggregate_diagnostics_without_assuming_cloud_only()
    {
        var summary = Pair();
        var member = Cloud(null);
        member.Raw = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["edsvaAzureObjectId"] = UserId,
            ["edsaAzureUserAccountEnabled"] = true,
            ["edsaAzureUserPrincipalName"] = "external#EXT#@example.invalid"
        });
        summary.EntraTotals.Items = [member];

        var result = LicensingIdentityCalculator.Calculate(summary, new());

        Assert.False(result.Available);
        Assert.Null(result.Total);
        Assert.Equal(8, result.ConfirmedMinimum);
        Assert.Equal(9, result.ConservativeEstimate);
        Assert.Equal(1, result.AmbiguousUsers);
        Assert.NotNull(result.Diagnostics);
        Assert.Equal(1, result.Diagnostics.AdUsers);
        Assert.Equal(1, result.Diagnostics.EntraUsers);
        Assert.Equal(1, result.Diagnostics.EntraSyncMissing);
        Assert.Equal(1, result.Diagnostics.EntraSyncMissingWithoutAnchor);
        Assert.Equal(0, result.Diagnostics.EntraSyncedWithoutAnchor);
        Assert.Equal(0, result.Diagnostics.EntraInvalidAnchor);
        Assert.DoesNotContain("external", JsonSerializer.Serialize(result.Diagnostics));
        var review = LicensingIdentityCalculator.CalculateReview(summary, new());
        Assert.Equal(result.AmbiguousUsers, review.Users!.Count);
        var row = Assert.Single(review.Users);
        Assert.Equal("external#EXT#@example.invalid", row.UserPrincipalName);
        Assert.Equal("test.onmicrosoft.com", row.Tenant);
        Assert.Equal(member.Dn, row.DistinguishedName);
        Assert.Contains("Synchronization state is missing", row.Reasons);
        Assert.Contains("Immutable ID is missing", row.Reasons);
        var diagnosticUser = Assert.Single(review.DiagnosticDetails!["LicensingDiagSyncAnchorMissing"]);
        Assert.Equal("test.onmicrosoft.com", diagnosticUser.Source);
        Assert.Equal(member.Dn, diagnosticUser.DistinguishedName);
        var tenant = Assert.Single(result.Diagnostics.Tenants);
        Assert.Equal("test.onmicrosoft.com", tenant.Name);
        Assert.Equal(1, tenant.MissingSyncAndAnchor);
    }

    [Fact]
    public void Mixed_inventory_counts_each_ambiguous_user_once_and_respects_test_sources()
    {
        var summary = Pair();
        EntraObjectInfo Additional(bool? synced, string? anchor, bool enabled)
        {
            var item = Cloud(anchor, enabled: enabled);
            item.Raw = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
            {
                ["edsvaAzureObjectId"] = Guid.NewGuid().ToString(),
                ["edsaAzureUserAccountEnabled"] = enabled,
                ["edsvaOnPremisesSyncEnabled"] = synced,
                ["edsvaAzureOnPremImmutabaleId"] = anchor
            });
            return item;
        }
        summary.EntraTotals.Items.AddRange([
            Additional(false, null, true),
            Additional(null, null, true),
            Additional(true, null, true),
            Additional(true, Convert.ToBase64String(Guid.NewGuid().ToByteArray()), true),
            Additional(true, null, false)
        ]);
        summary.EntraTotals.ByObjectType[0].TotalCount = summary.EntraTotals.Items.Count;

        var result = LicensingIdentityCalculator.Calculate(summary, new());

        Assert.False(result.Available);
        Assert.Null(result.Total);
        Assert.Equal(9, result.ConfirmedMinimum);
        Assert.Equal(12, result.ConservativeEstimate);
        Assert.Equal(3, result.AmbiguousUsers);
        Assert.Equal(1, result.Correlated);
        Assert.Equal(new LicensingIdentityClassification(0, 1, 2, 1, 1, 7), result.Classification);
        var review = LicensingIdentityCalculator.CalculateReview(summary, new());
        Assert.Equal(result.AmbiguousUsers, review.Users!.Count);
        Assert.Equal(2, review.Users.Count(row => row.Reasons.Contains("Immutable ID is missing")));
        Assert.Single(review.Users, row => row.Reasons.Contains("No collected AD anchor match"));

        var config = new LicensingConfig();
        config.ExcludedSources[$"Azure.{TenantId}"] = "Test tenant";
        var excluded = LicensingIdentityCalculator.Calculate(summary, config);
        var excludedReview = LicensingIdentityCalculator.CalculateReview(summary, config);
        Assert.NotNull(excludedReview.Users);
        Assert.Empty(excludedReview.Users);
        Assert.True(excluded.Available, string.Join("; ", excluded.Issues));
        Assert.Equal(8, excluded.Total);
        Assert.Equal(8, excluded.ConfirmedMinimum);
        Assert.Equal(8, excluded.ConservativeEstimate);
        Assert.Equal(0, excluded.AmbiguousUsers);
        Assert.Equal(new LicensingIdentityClassification(1, 0, 0, 0, 0, 7), excluded.Classification);
    }

    [Fact]
    public void Unknown_enabled_state_does_not_make_an_explicit_cloud_only_anchor_missing_a_review_reason()
    {
        var summary = Pair();
        summary.EntraTotals.Items[0].Raw = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["edsvaAzureObjectId"] = UserId, ["edsvaOnPremisesSyncEnabled"] = false
        });
        var review = LicensingIdentityCalculator.CalculateReview(summary, new());
        Assert.Equal(["Enabled state is unknown"], Assert.Single(review.Users!).Reasons);
    }

    [Fact]
    public void Uncertainty_details_are_unavailable_when_collection_fails()
    {
        var summary = Pair();
        summary.ADUserAccounts.Error = "Collection failed";
        var review = LicensingIdentityCalculator.CalculateReview(summary, new());
        Assert.Null(review.Count.AmbiguousUsers);
        Assert.Null(review.Users);
        Assert.NotEmpty(review.Count.Issues);
    }

    [Fact]
    public void Structural_error_withholds_uncertainty_details_even_when_a_user_was_collected()
    {
        var summary = Pair();
        summary.EntraTotals.Items[0].Raw = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["edsvaAzureObjectId"] = UserId, ["edsaAzureUserAccountEnabled"] = true
        });
        var duplicate = Cloud(Anchor);
        summary.EntraTotals.Items.Add(duplicate);
        summary.EntraTotals.ByObjectType[0].TotalCount++;

        var review = LicensingIdentityCalculator.CalculateReview(summary, new());

        Assert.Null(review.Count.AmbiguousUsers);
        Assert.Null(review.Users);
        Assert.Contains(review.Count.Issues, issue => issue.Contains("Duplicate Entra user identifiers"));
    }

    [Theory]
    [InlineData(false, false, 1, 0)]
    [InlineData(true, false, 0, 1)]
    [InlineData(false, true, 1, 0)]
    public void Missing_sync_state_can_be_resolved_by_a_unique_ad_anchor(bool adTest, bool entraTest, long domain, long entra)
    {
        var summary = Pair();
        summary.EntraTotals.Items[0].Raw = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["edsvaAzureObjectId"] = UserId,
            ["edsaAzureUserAccountEnabled"] = true,
            ["edsvaAzureOnPremImmutabaleId"] = Anchor
        });
        var config = new LicensingConfig();
        if (adTest) config.ExcludedSources[$"Domain.{DomainId}"] = "Test domain";
        if (entraTest) config.ExcludedSources[$"Azure.{TenantId}"] = "Test tenant";

        var result = LicensingIdentityCalculator.Calculate(summary, config);

        Assert.True(result.Available, string.Join("; ", result.Issues));
        Assert.Equal(domain, result.Domain);
        Assert.Equal(entra, result.Entra);
        Assert.Equal(domain + entra + 7, result.Total);
        Assert.Equal(1, result.Diagnostics!.EntraSyncMissing);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Missing_sync_state_without_unique_anchor_match_remains_unavailable(bool unmatched)
    {
        var summary = Pair();
        summary.EntraTotals.Items[0].Raw = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["edsvaAzureObjectId"] = UserId,
            ["edsaAzureUserAccountEnabled"] = true,
            ["edsvaAzureOnPremImmutabaleId"] = unmatched ? Convert.ToBase64String(Guid.NewGuid().ToByteArray()) : null
        });
        var result = LicensingIdentityCalculator.Calculate(summary, new());
        Assert.False(result.Available);
        Assert.Null(result.Total);
        Assert.Equal(8, result.ConfirmedMinimum);
        Assert.Equal(9, result.ConservativeEstimate);
        Assert.Equal(1, result.AmbiguousUsers);
        Assert.Contains(result.Issues, issue => issue.Contains("synchronization state"));
    }

    [Fact]
    public void Tenant_diagnostics_attribute_matches_missing_and_unmatched_to_their_sources()
    {
        var summary = Pair();
        const string secondTenant = "other.onmicrosoft.com";
        const string secondId = "66666666-6666-6666-6666-666666666666";
        summary.EntraTotals.Tenants.Add(secondTenant);
        summary.ManagedObjects.DataPoints[0].Items.Add(new()
        {
            Category = "Azure", SourceGuid = secondId, DisplayName = secondTenant,
            DistinguishedName = "CN=other.onmicrosoft.com,CN=Azure Tenants,CN=Azure Configuration,CN=Azure,CN=Configuration",
            Count = 2, HybridCount = 2, CountsValid = true, CollectionFailure = "false"
        });
        var unmatched = Cloud(Convert.ToBase64String(Guid.NewGuid().ToByteArray()));
        unmatched.Tenant = secondTenant;
        unmatched.Raw = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["edsvaAzureObjectId"] = "77777777-7777-7777-7777-777777777777",
            ["edsaAzureUserAccountEnabled"] = false,
            ["edsvaOnPremisesSyncEnabled"] = true,
            ["edsvaAzureOnPremImmutabaleId"] = Convert.ToBase64String(Guid.NewGuid().ToByteArray())
        });
        var missing = Cloud(null);
        missing.Tenant = secondTenant;
        missing.Raw = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["edsvaAzureObjectId"] = "88888888-8888-8888-8888-888888888888",
            ["edsaAzureUserAccountEnabled"] = true,
            ["edsvaOnPremisesSyncEnabled"] = true
        });
        summary.EntraTotals.Items.AddRange([unmatched, missing]);
        summary.EntraTotals.ByObjectType[0].TotalCount += 2;
        var config = new LicensingConfig();
        config.ExcludedSources[$"Azure.{secondId}"] = "Test tenant";

        var result = LicensingIdentityCalculator.Calculate(summary, config);

        Assert.True(result.Available, string.Join("; ", result.Issues));
        Assert.Equal(8, result.Total);
        var first = Assert.Single(result.Diagnostics!.Tenants, tenant => tenant.Name == "test.onmicrosoft.com");
        Assert.Equal(1, first.Users);
        Assert.Equal(1, first.MatchedAnchor);
        Assert.Equal(0, first.UnmatchedAnchor);
        var second = Assert.Single(result.Diagnostics.Tenants, tenant => tenant.Name == secondTenant);
        Assert.Equal(2, second.Users);
        Assert.Equal(1, second.SyncedWithoutAnchor);
        Assert.Equal(1, second.UnmatchedAnchor);
        Assert.Equal(0, second.MatchedAnchor);
        Assert.Equal(1, result.Diagnostics.EntraUnmatchedAnchor);
        Assert.Equal(1, result.Diagnostics.EntraSyncedWithoutAnchor);
    }

    [Theory]
    [InlineData("test", "unmatched")]
    [InlineData("test", "missing")]
    [InlineData("test", "unknown")]
    [InlineData("disabled", "unmatched")]
    [InlineData("disabled", "missing")]
    [InlineData("disabled", "unknown")]
    [InlineData("management", "unmatched")]
    [InlineData("management", "missing")]
    [InlineData("management", "unknown")]
    public void Ineligible_entra_identity_problems_do_not_remove_eligible_ad_user(string exclusion, string problem)
    {
        var summary = Pair();
        var raw = new Dictionary<string, object?>
        {
            ["edsvaAzureObjectId"] = UserId,
            ["edsaAzureUserAccountEnabled"] = exclusion != "disabled",
            ["edsvaAPOLinksEffective"] = exclusion == "management" ? new[] { "CN=Exclude" } : Array.Empty<string>()
        };
        if (problem != "unknown") raw["edsvaOnPremisesSyncEnabled"] = true;
        if (problem == "unmatched") raw["edsvaAzureOnPremImmutabaleId"] = Convert.ToBase64String(Guid.NewGuid().ToByteArray());
        summary.EntraTotals.Items[0].Raw = JsonSerializer.SerializeToElement(raw);
        summary.ExcludeFromManagementLinkDns = ["CN=Exclude"];
        var config = new LicensingConfig();
        if (exclusion == "test") config.ExcludedSources[$"Azure.{TenantId}"] = "Test tenant";

        var result = LicensingIdentityCalculator.Calculate(summary, config);

        Assert.True(result.Available, string.Join("; ", result.Issues));
        Assert.Equal(8, result.Total);
        Assert.Equal(1, result.Domain);
        Assert.Equal(0, result.Entra);
        Assert.Equal(0, result.Unresolved);
        Assert.Equal(8, result.ConfirmedMinimum);
        Assert.Equal(8, result.ConservativeEstimate);
        Assert.Equal(0, result.AmbiguousUsers);
        if (problem == "unmatched") Assert.Equal(1, result.Diagnostics!.EntraUnmatchedAnchor);
        if (problem == "missing") Assert.Equal(1, result.Diagnostics!.EntraSyncedWithoutAnchor);
        if (problem == "unknown") Assert.Equal(1, result.Diagnostics!.EntraSyncMissingWithoutAnchor);
    }

    [Fact]
    public void Potentially_eligible_unknown_enabled_state_still_withholds_total()
    {
        var summary = Pair();
        summary.EntraTotals.Items[0].Raw = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["edsvaAzureObjectId"] = UserId,
            ["edsvaOnPremisesSyncEnabled"] = true,
            ["edsvaAzureOnPremImmutabaleId"] = Anchor
        });
        var result = LicensingIdentityCalculator.Calculate(summary, new());
        Assert.False(result.Available);
        Assert.Null(result.Total);
        Assert.Equal(8, result.ConfirmedMinimum);
        Assert.Equal(8, result.ConservativeEstimate);
        Assert.Equal(0, result.AmbiguousUsers);
        Assert.Equal(new LicensingIdentityClassification(1, 0, 0, 0, 0, 7), result.Classification);
        Assert.Equal(1, result.Diagnostics!.EntraEnabledUnknown);
    }

    [Fact]
    public void Diagnostics_distinguish_source_mapping_and_invalid_identity_data()
    {
        var summary = Pair();
        summary.ManagedObjects.DataPoints[0].Items[0].DistinguishedName = "";
        var member = Cloud("not-base64");
        member.Raw = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["edsvaAzureObjectId"] = UserId,
            ["edsaAzureUserAccountEnabled"] = true,
            ["edsvaOnPremisesSyncEnabled"] = "invalid",
            ["edsvaAzureOnPremImmutabaleId"] = "not-base64"
        });
        summary.EntraTotals.Items = [member];

        var result = LicensingIdentityCalculator.Calculate(summary, new());

        Assert.False(result.Available);
        Assert.NotNull(result.Diagnostics);
        Assert.Equal(1, result.Diagnostics.AdUsersWithoutSource);
        Assert.Equal(1, result.Diagnostics.SourcesWithoutDistinguishedName);
        Assert.Equal(1, result.Diagnostics.NonzeroSourcesWithoutMappedUsers);
        Assert.Equal(1, result.Diagnostics.EntraSyncInvalid);
        Assert.Equal(1, result.Diagnostics.EntraInvalidAnchor);
        Assert.Equal(0, result.Diagnostics.EntraSyncMissing);
    }

    [Theory]
    [InlineData("guid")]
    [InlineData("base64")]
    [InlineData("bytes")]
    public void Consistency_guid_is_preferred_over_object_guid(string representation)
    {
        var summary = Pair();
        var guid = Guid.Parse("55555555-5555-5555-5555-555555555555");
        object value = representation switch
        {
            "guid" => guid.ToString(),
            "base64" => Convert.ToBase64String(guid.ToByteArray()),
            _ => guid.ToByteArray().Select(b => (int)b).ToArray()
        };
        summary.ADUserAccounts.Items = [Ad(consistency: value)];
        summary.EntraTotals.Items = [Cloud(Convert.ToBase64String(guid.ToByteArray()))];
        var result = LicensingIdentityCalculator.Calculate(summary, new());
        Assert.True(result.Available);
        Assert.Equal(8, result.Total);
        Assert.Equal(1, result.Correlated);
    }

    [Theory]
    [InlineData("missing-anchor")]
    [InlineData("invalid-anchor")]
    [InlineData("unmatched")]
    [InlineData("duplicate-ad")]
    [InlineData("duplicate-cloud")]
    [InlineData("source")]
    [InlineData("scope")]
    [InlineData("user-error")]
    [InlineData("missing-collection")]
    [InlineData("empty-ad")]
    [InlineData("incomplete")]
    [InlineData("invalid-consistency")]
    [InlineData("invalid-byte-array")]
    [InlineData("missing-domain")]
    public void Incomplete_or_conflicting_identity_data_withholds_all_totals(string problem)
    {
        var summary = Pair();
        switch (problem)
        {
            case "missing-anchor": summary.EntraTotals.Items = [Cloud(null)]; break;
            case "invalid-anchor": summary.EntraTotals.Items = [Cloud("invalid")]; break;
            case "unmatched": summary.EntraTotals.Items = [Cloud(Convert.ToBase64String(Guid.NewGuid().ToByteArray()))]; break;
            case "duplicate-ad": summary.ADUserAccounts.Items.Add(Ad()); summary.ADUserAccounts.TotalCount++; break;
            case "duplicate-cloud": summary.EntraTotals.Items.Add(Cloud(Anchor)); summary.EntraTotals.ByObjectType[0].TotalCount++; break;
            case "source": summary.ManagedObjects.DataPoints[0].Items[0].DistinguishedName = ""; break;
            case "scope": summary.LicensingScopeError = "Scope unavailable"; break;
            case "user-error": summary.EntraTotals.ByObjectType[0].Error = "Failed"; break;
            case "missing-collection": summary.EntraTotals.ByObjectType.Clear(); break;
            case "empty-ad": summary.ADUserAccounts.Items.Clear(); summary.ADUserAccounts.TotalCount = 0; break;
            case "incomplete": summary.ADUserAccounts.TotalCount++; break;
            case "invalid-consistency": summary.ADUserAccounts.Items = [Ad(consistency: "invalid")]; break;
            case "invalid-byte-array": summary.ADUserAccounts.Items = [Ad(consistency: new[] { "invalid" })]; break;
            case "missing-domain": summary.ManagedObjects.DataPoints[0].Items.Add(new()
            {
                Category = "Domain", SourceGuid = "66666666-6666-6666-6666-666666666666", DistinguishedName = "DC=missing,DC=local",
                Count = 1, CountsValid = true, CollectionFailure = "false"
            }); break;
        }
        var result = LicensingIdentityCalculator.Calculate(summary, new());
        Assert.False(result.Available);
        Assert.Null(result.Total);
        Assert.Null(result.Domain);
        Assert.Null(result.Entra);
        Assert.Null(result.Partition);
        if (problem is not ("missing-anchor" or "invalid-anchor" or "unmatched"))
            Assert.Null(result.Classification);
        if (problem is not ("missing-anchor" or "invalid-anchor" or "unmatched"))
        {
            Assert.Null(result.ConfirmedMinimum);
            Assert.Null(result.ConservativeEstimate);
        }
        else
        {
            Assert.Equal(8, result.ConfirmedMinimum);
            Assert.Equal(9, result.ConservativeEstimate);
            Assert.Equal(1, result.AmbiguousUsers);
            Assert.Equal(problem == "unmatched"
                ? new LicensingIdentityClassification(1, 0, 0, 1, 0, 7)
                : new LicensingIdentityClassification(1, 0, 0, 0, 1, 7), result.Classification);
        }
        Assert.NotEmpty(result.Issues);
    }

    [Fact]
    public void Exo_group_failure_does_not_block_user_correlation()
    {
        var summary = Pair();
        summary.EntraTotals.ByObjectType.Add(new() { ObjectType = EntraObjectType.DynamicDistributionGroup, Error = "EXO unavailable" });
        var result = LicensingIdentityCalculator.Calculate(summary, new());
        Assert.True(result.Available);
        Assert.Equal(8, result.Total);
    }

    [Fact]
    public void Child_domain_uses_its_own_source_classification_not_the_parent_domain()
    {
        var summary = Pair();
        const string childId = "66666666-6666-6666-6666-666666666666";
        const string childDn = "DC=child,DC=test,DC=local";
        summary.ManagedObjects.DataPoints[0].Items.Add(new()
        {
            Category = "Domain", SourceGuid = childId, DistinguishedName = childDn, Count = 1, CountsValid = true, CollectionFailure = "false"
        });
        summary.ADUserAccounts.Items.Add(Ad("77777777-7777-7777-7777-777777777777", domainDn: childDn));
        summary.ADUserAccounts.TotalCount++;
        var config = new LicensingConfig();
        config.ExcludedSources[$"Domain.{childId}"] = "Test child domain";
        var result = LicensingIdentityCalculator.Calculate(summary, config);
        Assert.True(result.Available, string.Join("; ", result.Issues));
        Assert.Equal(1, result.Domain);
        Assert.Equal(8, result.Total);
    }

    [Fact]
    public void Large_two_domain_inventory_correlates_every_pair_without_changing_summary()
    {
        const int count = 121000;
        var summary = Pair();
        summary.ADUserAccounts.Items.Clear();
        summary.EntraTotals.Items.Clear();
        summary.ManagedObjects.DataPoints[0].Items.Add(new()
        {
            Category = "Domain", SourceGuid = "66666666-6666-6666-6666-666666666666", DistinguishedName = "DC=second,DC=local",
            Count = 1000, CountsValid = true, CollectionFailure = "false"
        });
        for (var i = 0; i < count; i++)
        {
            var id = Guid.NewGuid();
            summary.ADUserAccounts.Items.Add(Ad(id.ToString(), domainDn: i < 1000 ? "DC=second,DC=local" : DomainDn));
            var cloud = Cloud(Convert.ToBase64String(id.ToByteArray()));
            cloud.Raw = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
            {
                ["edsvaAzureObjectId"] = id.ToString(), ["edsvaAzureOnPremImmutabaleId"] = Convert.ToBase64String(id.ToByteArray()),
                ["edsvaOnPremisesSyncEnabled"] = true, ["edsaAzureUserAccountEnabled"] = true
            });
            summary.EntraTotals.Items.Add(cloud);
        }
        summary.ADUserAccounts.TotalCount = count;
        summary.EntraTotals.ByObjectType[0].TotalCount = count;
        var result = LicensingIdentityCalculator.Calculate(summary, new());
        Assert.True(result.Available, string.Join("; ", result.Issues));
        Assert.Equal(count, result.Domain);
        Assert.Equal(count, result.Correlated);
        Assert.Equal(0, result.Entra);
        Assert.Equal(count + 7, result.Total);
        Assert.Equal(count, summary.ADUserAccounts.Items.Count);
    }
}
