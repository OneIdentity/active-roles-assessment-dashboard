using System.Security.Claims;
using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Models.Definitions;
using ActiveRoles.Dashboard.Models.Definitions.Evaluation;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Services.Definitions;
using ActiveRoles.Dashboard.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace ActiveRoles.Dashboard.Tests.DataLoading;

/// <summary>
/// AD LDS application users and groups in the main dashboard overview: per-partition totals,
/// composite KPIs, the source split, the partition segment and per-viewer gating.
/// </summary>
[Trait("Stage", "DataLoad")]
public class AdLdsOverviewTests : IDisposable
{
    private const string Config = "CN=Configuration,CN={11111111-1111-1111-1111-111111111111}";
    private const string First = "DC=first,DC=example";
    private const string Second = "DC=second,DC=example";

    private readonly FakeActiveRolesServer _server = new FakeActiveRolesServer().WithHealthyDefaults();
    private readonly DashboardAppFactory _factory;

    public AdLdsOverviewTests() => _factory = new DashboardAppFactory(activeRoles: _server);

    private DashboardDataService Data => _factory.Services.GetRequiredService<DashboardDataService>();
    private DefinitionKpiCalculator Calculator => _factory.Services.GetRequiredService<DefinitionKpiCalculator>();

    private static JsonElement Item(string name, string partition) =>
        JsonSerializer.SerializeToElement(new { name, distinguishedName = $"CN={name},{partition}" });

    private static JsonElement User(string name, string partition, bool notRequired = false, bool neverExpires = false,
        bool expired = false, bool locked = false) => JsonSerializer.SerializeToElement(new Dictionary<string, object>
    {
        ["name"] = name,
        ["distinguishedName"] = $"CN={name},{partition}",
        ["ms-DS-UserPasswordNotRequired"] = notRequired,
        ["msDS-UserDontExpirePassword"] = neverExpires,
        ["msDS-UserPasswordExpired"] = expired,
        ["ms-DS-UserAccountAutoLocked"] = locked
    });

    private static JsonElement AdUser(string name) => JsonSerializer.SerializeToElement(new Dictionary<string, object>
    {
        ["name"] = name,
        ["distinguishedName"] = $"CN={name},DC=contoso,DC=local",
        [SegmentAttributes.DomainAttribute] = "CONTOSO"
    });

    /// <summary>
    /// First: one locked application user plus a bind proxy with every risky state, and one group;
    /// Second: two groups.
    /// </summary>
    private static AdLdsInventory Inventory()
    {
        var app = User("App", First, locked: true);
        var proxy = User("Proxy", First, notRequired: true, neverExpires: true, expired: true, locked: true);
        return new AdLdsInventory(
        [
            new(new AdLdsPartitionReference(First, Config, []), new DatasetResult([app, proxy], null),
                new DatasetResult([Item("Team", First)], null), PasswordUsers: new DatasetResult([app], null)),
            new(new AdLdsPartitionReference(Second, Config, []), new DatasetResult([], null),
                new DatasetResult([Item("Ops", Second), Item("Sales", Second)], null), PasswordUsers: new DatasetResult([], null))
        ], null);
    }

    private static DashboardSummary Summary(AdLdsOverviewTotals totals) => new()
    {
        ADUserAccounts = new ADUserAccountsSummary { Items = [AdUser("u1"), AdUser("u2")], TotalCount = 2 },
        AdLdsTotals = totals
    };

    private DashboardSummary Evaluated(AdLdsOverviewTotals totals)
    {
        var summary = Summary(totals);
        Calculator.Populate(summary, new KpiSettings(), new EvaluationContext());
        return summary;
    }

    private static double Value(DashboardSummary summary, string kpi)
    {
        var result = summary.KpiResults[kpi];
        Assert.Null(result.Error);
        return result.Value;
    }

    private static DefaultHttpContext Http(string user = "TEST\\alice")
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, user)], "Test")),
            Session = new DashboardDataServiceTests.InMemorySession()
        };
        http.Session.SetString("AccessToken", FakeActiveRolesServer.ValidToken);
        return http;
    }

    private static DashboardAccess FullVisibility(bool adLds) => new()
    {
        Permissions = adLds
            ? new HashSet<DashboardPermission> { DashboardPermission.ViewActiveDirectoryDashboard, DashboardPermission.ViewAdLdsDashboard }
            : new HashSet<DashboardPermission> { DashboardPermission.ViewActiveDirectoryDashboard }
    };

    // ------------------------------------------------------------------ totals

    [Fact]
    public void Totals_count_application_users_without_bind_proxies_and_groups_per_partition()
    {
        var totals = AdLdsKpiProjection.CreateOverviewTotals(Inventory());

        Assert.Null(totals.Error);
        Assert.Collection(totals.Partitions,
            p => { Assert.Equal(First, p.NamingContext); Assert.Equal(Config, p.ConfigurationNamingContext); Assert.Equal(1, p.ApplicationUsers); Assert.Equal(1, p.Groups); },
            p => { Assert.Equal(Second, p.NamingContext); Assert.Equal(0, p.ApplicationUsers); Assert.Equal(2, p.Groups); });
        Assert.All(totals.Partitions, p => { Assert.Null(p.ApplicationUsersError); Assert.Null(p.GroupsError); });
    }

    [Fact]
    public void Missing_application_user_population_fails_users_but_keeps_groups()
    {
        var partition = new AdLdsPartitionInventory(new AdLdsPartitionReference(First, Config, []),
            new DatasetResult([Item("App", First)], null), new DatasetResult([Item("Team", First)], null));

        var totals = AdLdsKpiProjection.CreateOverviewTotals(new AdLdsInventory([partition], null));

        Assert.NotNull(totals.UsersDataset().Error);
        Assert.Null(totals.GroupsDataset().Error);
        Assert.Single(totals.GroupsDataset().Items);
    }

    [Fact]
    public void Discovery_failure_makes_both_overview_datasets_unavailable()
    {
        var totals = AdLdsKpiProjection.CreateOverviewTotals(new AdLdsInventory([], "discovery failed"));

        Assert.Equal("discovery failed", totals.Error);
        Assert.Equal("discovery failed", totals.UsersDataset().Error);
        Assert.Equal("discovery failed", totals.GroupsDataset().Error);
        Assert.All(totals.ToDatasets().Values, d => Assert.Equal("discovery failed", d.Error));
        Assert.False(totals.IsAvailable);
    }

    // ------------------------------------------------------------------ exposure counts

    [Fact]
    public void Exposure_counts_cover_application_users_only()
    {
        var users = new[]
        {
            User("A", First, notRequired: true, expired: true),
            User("B", First, neverExpires: true, locked: true),
            User("C", First)
        };
        var proxy = User("Proxy", First, notRequired: true, neverExpires: true, expired: true, locked: true);
        var partition = new AdLdsPartitionInventory(new AdLdsPartitionReference(First, Config, []),
            new DatasetResult([.. users, proxy], null), new DatasetResult([], null), PasswordUsers: new DatasetResult(users, null));

        var p = Assert.Single(AdLdsKpiProjection.CreateOverviewTotals(new AdLdsInventory([partition], null)).Partitions);

        Assert.Equal((1, 1, 1, 1), (p.AppPasswordNotRequired, p.AppPasswordNeverExpires, p.AppPasswordExpired, p.AppLockedUsers));
        Assert.All(new[] { p.AppPasswordNotRequiredError, p.AppPasswordNeverExpiresError, p.AppPasswordExpiredError, p.AppLockedUsersError }, Assert.Null);
    }

    [Fact]
    public void Unreadable_state_fails_only_its_exposure_count()
    {
        var user = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["name"] = "A",
            ["distinguishedName"] = $"CN=A,{First}",
            ["ms-DS-UserPasswordNotRequired"] = true,
            ["msDS-UserDontExpirePassword"] = false,
            ["msDS-UserPasswordExpired"] = false
        });
        var partition = new AdLdsPartitionInventory(new AdLdsPartitionReference(First, Config, []),
            new DatasetResult([user], null), new DatasetResult([], null), PasswordUsers: new DatasetResult([user], null));

        var p = Assert.Single(AdLdsKpiProjection.CreateOverviewTotals(new AdLdsInventory([partition], null)).Partitions);

        Assert.NotNull(p.AppLockedUsersError);
        Assert.Null(p.AppPasswordNotRequiredError);
        Assert.Equal(1, p.AppPasswordNotRequired);
    }

    [Fact]
    public void Exposure_kpis_sum_the_partition_counts_and_carry_localized_names()
    {
        var summary = Evaluated(AdLdsKpiProjection.CreateOverviewTotals(Inventory()));

        Assert.Equal(1, Value(summary, AdLdsOverviewTotals.LockedUsersKpiId));
        Assert.Equal(0, Value(summary, AdLdsOverviewTotals.PasswordNotRequiredKpiId));
        Assert.Equal(0, Value(summary, AdLdsOverviewTotals.PasswordNeverExpiresKpiId));
        Assert.Equal(0, Value(summary, AdLdsOverviewTotals.PasswordExpiredKpiId));
        Assert.All(AdLdsOverviewTotals.KpiIds, id => Assert.NotEqual(id, KpiInfo.Find(id)?.DisplayName ?? id));
        Assert.All(AdLdsOverviewTotals.KpiIds, id => Assert.DoesNotContain(KpiInfo.All, k => k.Key == id));
    }

    // ------------------------------------------------------------------ composites and source split

    [Fact]
    public void Overview_composites_add_ad_lds_and_quietly_omit_it_when_unavailable()
    {
        var without = Evaluated(new AdLdsOverviewTotals());
        var with = Evaluated(AdLdsKpiProjection.CreateOverviewTotals(Inventory()));
        var failed = Evaluated(new AdLdsOverviewTotals { Error = "boom" });

        Assert.Equal(Value(without, "ADUserAccounts") + 1, Value(with, "ADUserAccounts"));
        Assert.Equal(Value(without, "ADGroups") + 3, Value(with, "ADGroups"));
        Assert.Equal(Value(without, "ADUserAccounts"), Value(failed, "ADUserAccounts"));
        Assert.Equal(Value(without, "ADGroups"), Value(failed, "ADGroups"));
        Assert.NotNull(failed.KpiResults["AdLdsOverviewUsers"].Error);
    }

    [Fact]
    public void Refresh_replaces_only_the_ad_lds_sources_and_their_composites()
    {
        var baseline = Evaluated(new AdLdsOverviewTotals());
        var summary = Evaluated(AdLdsKpiProjection.CreateOverviewTotals(Inventory()));
        var keys = summary.KpiResults.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tables = summary.DefinitionDetailTables.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        summary.AdLdsTotals = new AdLdsOverviewTotals();
        Calculator.Refresh(summary, new EvaluationContext(), summary.AdLdsTotals.ToDatasets(), AdLdsOverviewTotals.KpiIds);

        Assert.Equal(keys.Order(StringComparer.OrdinalIgnoreCase), summary.KpiResults.Keys.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(tables.Order(StringComparer.OrdinalIgnoreCase), summary.DefinitionDetailTables.Keys.Order(StringComparer.OrdinalIgnoreCase));
        foreach (var (id, result) in baseline.KpiResults)
            Assert.True(result == summary.KpiResults[id], $"{id}: expected {result}, actual {summary.KpiResults[id]}");
    }

    [Fact]
    public void Source_split_has_an_ad_lds_slice_only_when_partition_counts_are_available()
    {
        static IReadOnlyList<string> Sources(AdLdsOverviewTotals totals, string kpi) =>
            Summary(totals).GetSourceSplit(kpi).Select(s => s.Source).ToList();

        var users = Summary(AdLdsKpiProjection.CreateOverviewTotals(Inventory())).GetSourceSplit("ADUserAccounts");
        var groups = Summary(AdLdsKpiProjection.CreateOverviewTotals(Inventory())).GetSourceSplit("ADGroups");

        Assert.Contains((AdLdsOverviewTotals.SourceName, 1), users);
        Assert.Contains((AdLdsOverviewTotals.SourceName, 3), groups);
        Assert.DoesNotContain(AdLdsOverviewTotals.SourceName, Sources(new AdLdsOverviewTotals(), "ADUserAccounts"));
        Assert.DoesNotContain(AdLdsOverviewTotals.SourceName, Sources(new AdLdsOverviewTotals { Error = "boom" }, "ADGroups"));
    }

    // ------------------------------------------------------------------ partition segment

    [Fact]
    public void Partition_segment_filters_the_overview_totals_and_keeps_the_available_list()
    {
        var http = Http();
        var second = AdLdsOverviewTotals.PartitionId(Config, Second);
        Data.SetSegmentFilter(http, "Partition", [second]);
        var summary = Summary(AdLdsKpiProjection.CreateOverviewTotals(Inventory()));

        var view = Data.ApplyActiveSegmentFilter(http, summary);

        Assert.Equal(2, view.AvailablePartitions.Count);
        Assert.Equal([second], view.SelectedPartitions);
        Assert.Equal(Second, Assert.Single(summary.AdLdsTotals.Partitions).NamingContext);
        Assert.Equal(2, summary.GetSourceSplit("ADGroups").Single(s => s.Source == AdLdsOverviewTotals.SourceName).Count);
    }

    [Fact]
    public void Default_partition_segment_selects_every_partition()
    {
        var summary = Summary(AdLdsKpiProjection.CreateOverviewTotals(Inventory()));

        var view = Data.ApplyActiveSegmentFilter(Http(), summary);

        Assert.Equal(view.AvailablePartitions.Select(p => p.Id), view.SelectedPartitions);
        Assert.Equal(2, summary.AdLdsTotals.Partitions.Count);
    }

    // ------------------------------------------------------------------ viewer gating

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Full_visibility_viewer_sees_ad_lds_only_with_the_ad_lds_permission(bool adLds)
    {
        var baseline = Value(Evaluated(new AdLdsOverviewTotals()), "ADUserAccounts");
        var superset = Evaluated(AdLdsKpiProjection.CreateOverviewTotals(Inventory()));
        var supersetUsers = Value(superset, "ADUserAccounts");
        _factory.Services.GetRequiredService<DashboardCacheHolder>()
            .Publish(new DashboardSupersetSnapshot(superset, DateTimeOffset.UtcNow, Inventory()));

        var summary = await Data.LoadFullSummaryAsync(Http(), FakeActiveRolesServer.ValidToken, FullVisibility(adLds), new KpiSettings());

        Assert.Equal(adLds ? 2 : 0, summary.AdLdsTotals.Partitions.Count);
        Assert.Equal(adLds ? baseline + 1 : baseline, Value(summary, "ADUserAccounts"));
        Assert.Equal(adLds ? 1 : 0, Value(summary, AdLdsOverviewTotals.LockedUsersKpiId));
        Assert.Equal(adLds, summary.AdLdsTotals.IsAvailable);
        Assert.Equal(adLds, summary.GetSourceSplit("ADUserAccounts").Any(s => s.Source == AdLdsOverviewTotals.SourceName));
        // The shared superset is never changed by a viewer's projection.
        Assert.Equal(2, superset.AdLdsTotals.Partitions.Count);
        Assert.Equal(supersetUsers, Value(superset, "ADUserAccounts"));
    }

    public void Dispose()
    {
        _factory.Dispose();
        _server.Dispose();
    }
}
