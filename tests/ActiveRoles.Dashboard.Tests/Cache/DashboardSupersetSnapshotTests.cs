using ActiveRoles.Dashboard.Collection;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.AdLds;

namespace ActiveRoles.Dashboard.Tests.Cache;

public class DashboardSupersetSnapshotTests
{
    [Fact]
    public void Published_snapshots_keep_their_own_inventory_and_permission_model_across_refreshes()
    {
        var cache = new DashboardCacheHolder();
        var firstSummary = new DashboardSummary();
        var firstInventory = new AdLdsInventory([], null);
        var firstModel = new ArPermissionModel { LinksByGuid = new Dictionary<string, AccessTemplateLinkModel>() };
        var first = new DashboardSupersetSnapshot(firstSummary, DateTimeOffset.UtcNow, firstInventory, firstModel);
        cache.Publish(first);
        var captured = cache.Current!;

        var secondSummary = new DashboardSummary();
        var secondInventory = new AdLdsInventory([], "discovery failed");
        var secondModel = new ArPermissionModel { LinksByGuid = new Dictionary<string, AccessTemplateLinkModel>() };
        var second = new DashboardSupersetSnapshot(secondSummary, DateTimeOffset.UtcNow, secondInventory, secondModel);
        cache.MarkLoading();
        cache.Publish(second);

        Assert.Same(first, captured);
        Assert.Same(firstSummary, captured.Summary);
        Assert.Same(firstInventory, captured.AdLdsInventory);
        Assert.Same(firstModel, captured.PermissionModel);
        Assert.Same(second, cache.Current);
        Assert.Same(secondSummary, cache.Current!.Summary);
        Assert.Same(secondInventory, cache.Current.AdLdsInventory);
        Assert.Same(secondModel, cache.Current.PermissionModel);
        Assert.Same(secondModel, cache.PermissionModel);
    }

    [Fact]
    public void Publishing_without_a_permission_model_does_not_reuse_the_previous_model()
    {
        var cache = new DashboardCacheHolder();
        var model = new ArPermissionModel { LinksByGuid = new Dictionary<string, AccessTemplateLinkModel>() };
        cache.Publish(new DashboardSupersetSnapshot(new DashboardSummary(), DateTimeOffset.UtcNow, permissionModel: model));

        cache.Publish(new DashboardSupersetSnapshot(new DashboardSummary(), DateTimeOffset.UtcNow));

        Assert.Same(ArPermissionModel.Empty, cache.Current!.PermissionModel);
        Assert.Same(ArPermissionModel.Empty, cache.PermissionModel);
    }
}
