using System.Net;
using System.Text.Json.Nodes;
using ActiveRoles.Dashboard.Collection;
using ActiveRoles.Dashboard.Connector;
using ActiveRoles.Dashboard.Security;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Sources.AdLds;
using ActiveRoles.Dashboard.Tests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ActiveRoles.Dashboard.Tests.Cache;

/// <summary>
/// Drives the real <see cref="SupersetLoaderHostedService"/> against the fake Active Roles server.
/// Covers the install/upgrade defects found in RC1 testing: setup values must apply without a
/// restart, and an undecryptable service-account password must fault the cache cleanly.
/// </summary>
[Trait("Stage", "Cache")]
public class CacheLifecycleTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    // ------------------------------------------------------------------ setup wizard

    [Fact]
    public async Task Setup_wizard_values_apply_without_restart()
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        using var app = new DashboardAppFactory(AppSettingsBuilder.Default(null).Build(), server);
        using var client = app.CreateNonRedirectingClient();
        await using var loader = await LoaderRun.StartAsync(app);

        var response = await client.PostAsync("/Setup", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["ApiBaseUrl"] = server.ApiBaseUrl,
            ["RstsUrl"] = server.RstsUrl,
            ["ServiceAccountUsername"] = FakeActiveRolesServer.ValidUser,
            ["ServiceAccountPassword"] = FakeActiveRolesServer.ValidPassword,
        }));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.EndsWith("/Login", response.Headers.Location!.OriginalString);

        await loader.WaitForRefreshAsync();

        Assert.Equal(CacheState.Ready, loader.Cache.State);
        Assert.Null(loader.Cache.LastError);
        Assert.Contains(server.Requests, r => r.RequestMessage.Path == "/RSTS/oauth2/token");
    }

    // ------------------------------------------------------------------ lost key ring

    [Fact]
    public async Task Password_from_lost_key_ring_faults_cache_without_contacting_rsts()
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        var foreignPayload = new ServiceAccountSecretProtector(new EphemeralDataProtectionProvider())
            .Protect(FakeActiveRolesServer.ValidPassword);
        var settings = ConfiguredSettings(server, foreignPayload).Set("ActiveRoles:DataRefresh:LoadOnStartup", true).Build();
        using var app = new DashboardAppFactory(settings, server);

        await using var loader = await LoaderRun.StartAsync(app, expectStartupRefresh: true);

        Assert.Equal(CacheState.Faulted, loader.Cache.State);
        Assert.False(string.IsNullOrWhiteSpace(loader.Cache.LastError));
        Assert.True(loader.Cache.LastRefreshFailed);
        Assert.DoesNotContain(server.Requests, r => r.RequestMessage.Path == "/RSTS/oauth2/token");
    }

    [Fact]
    public async Task Faulted_cache_shows_banner_and_disables_sign_in()
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        var foreignPayload = new ServiceAccountSecretProtector(new EphemeralDataProtectionProvider())
            .Protect(FakeActiveRolesServer.ValidPassword);
        var settings = ConfiguredSettings(server, foreignPayload).Set("ActiveRoles:DataRefresh:LoadOnStartup", true).Build();
        using var app = new DashboardAppFactory(settings, server);
        using var client = app.CreateNonRedirectingClient();
        await using var loader = await LoaderRun.StartAsync(app, expectStartupRefresh: true);

        var html = await client.GetStringAsync("/Login");

        Assert.Contains("id=\"cacheErrorBanner\" role=\"alert\">", html);
        Assert.Contains("id=\"btnSignIn\" disabled", html);
    }

    // ------------------------------------------------------------------ loader behaviour

    [Fact]
    public async Task Unconfigured_app_skips_collection()
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        using var app = new DashboardAppFactory(AppSettingsBuilder.Default(null).Build(), server);
        await using var loader = await LoaderRun.StartAsync(app);

        loader.Loader.TriggerManualRefresh();
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        Assert.Equal(CacheState.NotStarted, loader.Cache.State);
        Assert.Equal(0, loader.Cache.RefreshSequence);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task Unreachable_api_faults_cache()
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        using var app = ConfiguredApp(server, UnreachableApiBaseUrl);
        await using var loader = await LoaderRun.StartAsync(app);

        await loader.RefreshAsync();

        Assert.Contains("unreachable", loader.Cache.LastError, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(CacheState.Faulted, loader.Cache.State);
        Assert.Null(loader.Cache.Current);
        Assert.False(string.IsNullOrWhiteSpace(loader.Cache.LastError));
    }

    [Fact]
    public async Task Manual_refresh_publishes_snapshot()
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        using var app = ConfiguredApp(server);
        await using var loader = await LoaderRun.StartAsync(app);

        await loader.RefreshAsync();

        Assert.Equal(CacheState.Ready, loader.Cache.State);
        Assert.NotNull(loader.Cache.Current);
        Assert.False(loader.Cache.LastRefreshFailed);
    }

    [Fact]
    public async Task Refresh_collects_ad_lds_inventory_with_service_account_into_snapshot()
    {
        const string config = "CN=Configuration,CN={11111111-1111-1111-1111-111111111111}";
        const string partition = "DC=app,DC=example";
        static JsonNode Reference(string name, string nc) => new JsonObject
        {
            ["distinguishedName"] = $"CN={name},CN=Partitions,{config}", ["nCName"] = nc
        };
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        server.WithSearch("objectClass=crossRef", [Reference("Config", config), Reference("Schema", $"CN=Schema,{config}"), Reference("App", partition)]);
        server.WithSearch("objectClass=user", [new JsonObject { ["name"] = "Alice", ["distinguishedName"] = $"CN=Alice,{partition}" }]);
        using var app = ConfiguredApp(server);
        await using var loader = await LoaderRun.StartAsync(app);

        await loader.RefreshAsync();

        var inventory = Assert.IsType<AdLdsInventory>(loader.Cache.Current!.AdLdsInventory);
        Assert.Null(inventory.DiscoveryError);
        var entry = Assert.Single(inventory.Partitions);
        Assert.Equal(partition, entry.Partition.NamingContext);
        Assert.Equal("Alice", Assert.Single(entry.Users.Items).GetProperty("name").GetString());
        var searches = server.Requests.Where(r => r.RequestMessage.Path == "/api/objects"
            && (QueryValue(r, "base") == AdLdsPartitionDiscovery.BaseDn || QueryValue(r, "base") == partition)).ToList();
        Assert.Equal(5, searches.Count);
        Assert.All(searches, r => Assert.Contains("Bearer " + FakeActiveRolesServer.ValidToken, r.RequestMessage.Headers!["Authorization"]));

        server.WithSearchError("objectClass=crossRef", 403, priority: 1);
        await loader.RefreshAsync();

        var refreshed = Assert.IsType<AdLdsInventory>(loader.Cache.Current!.AdLdsInventory);
        Assert.NotSame(inventory, refreshed);
        Assert.NotNull(refreshed.DiscoveryError);
        Assert.Single(inventory.Partitions);
    }

    [Fact]
    public async Task Ad_lds_discovery_failure_is_preserved_in_snapshot_without_failing_ad_cache()
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        server.WithSearchError("objectClass=crossRef", 403);
        using var app = ConfiguredApp(server);
        await using var loader = await LoaderRun.StartAsync(app);

        await loader.RefreshAsync();

        Assert.Equal(CacheState.Ready, loader.Cache.State);
        var inventory = Assert.IsType<AdLdsInventory>(loader.Cache.Current!.AdLdsInventory);
        Assert.NotNull(inventory.DiscoveryError);
        Assert.Empty(inventory.Partitions);
    }

    [Fact]
    public async Task Failed_refresh_keeps_serving_previous_snapshot()
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        using var app = ConfiguredApp(server);
        await using var loader = await LoaderRun.StartAsync(app);
        await loader.RefreshAsync();
        var previous = loader.Cache.Current;

        Reconfigure(app, server, app.ContentRoot.ReadAppSettings()["ActiveRoles"]!["ServiceAccount"]!["ProtectedPassword"]!.GetValue<string>(), UnreachableApiBaseUrl);
        await loader.RefreshAsync();

        Assert.Equal(CacheState.Ready, loader.Cache.State);
        Assert.True(loader.Cache.LastRefreshFailed);
        Assert.Same(previous, loader.Cache.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unavailable_service_account_preserves_snapshot_and_caches_on_refresh(bool scheduled)
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        using var app = ConfiguredApp(server, dailyRefreshTime: "10:00");
        await using var loader = await LoaderRun.StartAsync(app);
        await loader.RefreshAsync();
        var previous = loader.Cache.Current;
        var userCache = app.Services.GetRequiredService<PerUserSummaryCache>();
        userCache.SetSummary("alice", "{}");
        userCache.SetRole("alice", "Auditor");
        var epoch = userCache.DirectoryFactsEpoch;
        var before = server.Requests.Count(r => r.RequestMessage.Path == "/api/objects");
        server.WithTokenEndpointStatus(503);
        app.Services.GetRequiredService<ServiceAccountTokenProvider>().Invalidate();

        if (scheduled)
        {
            await Settle();
            app.Clock.Advance(TimeSpan.FromHours(1));
            await loader.WaitForRefreshAsync();
        }
        else
            await loader.RefreshAsync();

        Assert.Equal(CacheState.Ready, loader.Cache.State);
        Assert.True(loader.Cache.LastRefreshFailed);
        Assert.Contains("Service-account authentication failed", loader.Cache.LastError);
        Assert.Same(previous, loader.Cache.Current);
        Assert.Equal("{}", userCache.GetSummary("alice"));
        Assert.Equal("Auditor", userCache.GetRole("alice"));
        Assert.Equal(epoch, userCache.DirectoryFactsEpoch);
        Assert.Equal(before, server.Requests.Count(r => r.RequestMessage.Path == "/api/objects"));
    }

    [Fact]
    public async Task Rebuild_invalidates_per_user_data_and_directory_facts()
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        using var app = ConfiguredApp(server);
        var userCache = app.Services.GetRequiredService<PerUserSummaryCache>();
        await using var loader = await LoaderRun.StartAsync(app);
        await loader.RefreshAsync();

        userCache.SetSummary("alice", "{}");
        userCache.SetRole("alice", "Auditor");
        var factsEpoch = userCache.DirectoryFactsEpoch;

        await loader.RefreshAsync();

        Assert.Null(userCache.GetSummary("alice"));
        Assert.Null(userCache.GetRole("alice"));
        Assert.True(userCache.DirectoryFactsEpoch > factsEpoch);
    }

    // ------------------------------------------------------------------ preflight bind
    // After a VM resume RSTS can issue tokens while the REST API cannot serve directory data yet.
    // The loader must bind to CN=Active Directory before collecting, and never collect on failure.

    private static string? QueryValue(WireMock.Logging.ILogEntry entry, string key) =>
        entry.RequestMessage.Query != null && entry.RequestMessage.Query.TryGetValue(key, out var values)
            ? values.FirstOrDefault()
            : null;

    private static int CollectionSearchCount(FakeActiveRolesServer server) =>
        server.Requests.Count(r => r.RequestMessage.Path == "/api/objects"
            && !string.Equals(QueryValue(r, "scope"), "base", StringComparison.OrdinalIgnoreCase));

    [Theory]
    [InlineData(503, "not ready", "HTTP 503")]
    [InlineData(500, "not ready", "HTTP 500")]
    [InlineData(401, "rejected", "HTTP 401")]
    [InlineData(403, "rejected", "HTTP 403")]
    public async Task Failed_preflight_bind_faults_cache_without_collecting(int status, string reason, string statusText)
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults().WithPreflightBind(status, "{\"message\":\"error\"}", priority: 1);
        using var app = ConfiguredApp(server);
        await using var loader = await LoaderRun.StartAsync(app);

        await loader.RefreshAsync();

        Assert.Equal(CacheState.Faulted, loader.Cache.State);
        Assert.Null(loader.Cache.Current);
        Assert.Contains(reason, loader.Cache.LastError, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(statusText, loader.Cache.LastError);
        Assert.Contains("CN=Active Directory", loader.Cache.LastError);
        Assert.Contains(server.Requests, r => r.RequestMessage.Path == "/RSTS/oauth2/token");
        Assert.Equal(0, CollectionSearchCount(server));
    }

    [Theory]
    [InlineData("{\"items\":[]}")]
    [InlineData("<html>Service Unavailable</html>")]
    [InlineData("{}")]
    public async Task Preflight_bind_with_unexpected_body_faults_cache(string body)
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults().WithPreflightBind(200, body, priority: 1);
        using var app = ConfiguredApp(server);
        await using var loader = await LoaderRun.StartAsync(app);

        await loader.RefreshAsync();

        Assert.Equal(CacheState.Faulted, loader.Cache.State);
        Assert.Contains("invalid response", loader.Cache.LastError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, CollectionSearchCount(server));
    }

    [Fact]
    public async Task Successful_preflight_binds_to_active_directory_root()
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        using var app = ConfiguredApp(server);
        await using var loader = await LoaderRun.StartAsync(app);

        await loader.RefreshAsync();

        Assert.Equal(CacheState.Ready, loader.Cache.State);
        var bind = Assert.Single(server.Requests, r => r.RequestMessage.Path == "/api/objects"
            && QueryValue(r, "base") == "CN=Active Directory"
            && QueryValue(r, "scope") == "base");
        Assert.Contains("Bearer " + FakeActiveRolesServer.ValidToken, bind.RequestMessage.Headers!["Authorization"]);
        Assert.True(CollectionSearchCount(server) > 0);
    }

    [Fact]
    public async Task Failed_initial_build_is_retried_until_rest_api_recovers()
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults().WithPreflightBind(503, priority: 1);
        var app = new DashboardAppFactory(activeRoles: server);
        using var _ = app;
        var payload = app.Services.GetRequiredService<ServiceAccountSecretProtector>().Protect(FakeActiveRolesServer.ValidPassword);
        app.ContentRoot.WriteAppSettings(ConfiguredSettings(server, payload)
            .Set("ActiveRoles:DataRefresh:LoadOnStartup", true).Set("ActiveRoles:DataRefresh:DailyRefreshTime", "10:00").Build());
        ((IConfigurationRoot)app.Services.GetRequiredService<IConfiguration>()).Reload();

        await using var loader = await LoaderRun.StartAsync(app, expectStartupRefresh: true);
        Assert.Equal(CacheState.Faulted, loader.Cache.State);
        await Settle();

        // Still down at the first retry (30s).
        app.Clock.Advance(TimeSpan.FromSeconds(30));
        await loader.WaitForRefreshAsync();
        Assert.Equal(CacheState.Faulted, loader.Cache.State);
        await Settle();

        // Backoff grows: nothing happens before the second retry (1 min).
        app.Clock.Advance(TimeSpan.FromSeconds(59));
        await AssertNoRefresh(loader);

        // REST API recovers; the next retry builds the cache without a manual refresh.
        server.WithPreflightBind(priority: 0);
        app.Clock.Advance(TimeSpan.FromSeconds(1));
        await loader.WaitForRefreshAsync();

        Assert.Equal(CacheState.Ready, loader.Cache.State);
        Assert.NotNull(loader.Cache.Current);
    }

    [Fact]
    public async Task Failed_refresh_with_existing_snapshot_waits_for_daily_schedule()
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        using var app = ConfiguredApp(server, dailyRefreshTime: "10:00");
        await using var loader = await LoaderRun.StartAsync(app);
        await loader.RefreshAsync();

        server.WithPreflightBind(503, priority: 0);
        await loader.RefreshAsync();
        Assert.True(loader.Cache.LastRefreshFailed);
        await Settle();

        app.Clock.Advance(TimeSpan.FromMinutes(5));
        await AssertNoRefresh(loader);
        Assert.Equal(CacheState.Ready, loader.Cache.State);
    }

    // ------------------------------------------------------------------ daily schedule
    // The factory clock starts at 2026-01-15 09:00 and FakeTimeProvider's local zone is UTC, so
    // the configured daily time is evaluated against 09:00.

    /// <summary>Lets the loop register its next scheduled delay before the clock is advanced.</summary>
    private static Task Settle() => Task.Delay(TimeSpan.FromMilliseconds(300));

    private static async Task AssertNoRefresh(LoaderRun loader)
    {
        var before = loader.Cache.RefreshSequence;
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        Assert.Equal(before, loader.Cache.RefreshSequence);
    }

    [Fact]
    public async Task Scheduled_refresh_runs_at_configured_daily_time()
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        using var app = ConfiguredApp(server, dailyRefreshTime: "10:00");
        await using var loader = await LoaderRun.StartAsync(app);
        await Settle();

        app.Clock.Advance(TimeSpan.FromMinutes(59));
        await AssertNoRefresh(loader);

        app.Clock.Advance(TimeSpan.FromMinutes(1));
        await loader.WaitForRefreshAsync();

        Assert.Equal(CacheState.Ready, loader.Cache.State);
        Assert.NotNull(loader.Cache.Current);
    }

    [Fact]
    public async Task Next_scheduled_refresh_is_one_day_later()
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        using var app = ConfiguredApp(server, dailyRefreshTime: "10:00");
        await using var loader = await LoaderRun.StartAsync(app);
        await Settle();
        app.Clock.Advance(TimeSpan.FromHours(1));
        await loader.WaitForRefreshAsync();
        await Settle();

        app.Clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromMinutes(1));
        await AssertNoRefresh(loader);

        app.Clock.Advance(TimeSpan.FromMinutes(1));
        await loader.WaitForRefreshAsync();
    }

    [Theory]
    [InlineData("08:00")]
    [InlineData("09:00")]
    public async Task Daily_time_already_reached_today_runs_tomorrow(string dailyTime)
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        using var app = ConfiguredApp(server, dailyRefreshTime: dailyTime);
        await using var loader = await LoaderRun.StartAsync(app);
        await Settle();
        var untilTomorrow = TimeSpan.Parse(dailyTime) + TimeSpan.FromHours(24) - TimeSpan.FromHours(9);

        app.Clock.Advance(untilTomorrow - TimeSpan.FromMinutes(1));
        await AssertNoRefresh(loader);

        app.Clock.Advance(TimeSpan.FromMinutes(1));
        await loader.WaitForRefreshAsync();
    }

    [Theory]
    [InlineData("not-a-time")]
    [InlineData("25:00")]
    [InlineData("")]
    public async Task Invalid_daily_time_falls_back_to_24_hours(string dailyTime)
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        using var app = ConfiguredApp(server, dailyRefreshTime: dailyTime);
        await using var loader = await LoaderRun.StartAsync(app);
        await Settle();

        app.Clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromMinutes(1));
        await AssertNoRefresh(loader);

        app.Clock.Advance(TimeSpan.FromMinutes(1));
        await loader.WaitForRefreshAsync();
    }

    [Fact]
    public async Task Manual_refresh_does_not_shift_the_daily_schedule()
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        using var app = ConfiguredApp(server, dailyRefreshTime: "10:00");
        await using var loader = await LoaderRun.StartAsync(app);
        await Settle();

        app.Clock.Advance(TimeSpan.FromMinutes(30));
        await loader.RefreshAsync();
        await Settle();

        app.Clock.Advance(TimeSpan.FromMinutes(29));
        await AssertNoRefresh(loader);

        app.Clock.Advance(TimeSpan.FromMinutes(1));
        await loader.WaitForRefreshAsync();
    }

    [Fact]
    public async Task Scheduled_refresh_while_unconfigured_does_not_collect()
    {
        using var server = new FakeActiveRolesServer().WithHealthyDefaults();
        using var app = new DashboardAppFactory(AppSettingsBuilder.Default(null).Set("ActiveRoles:DataRefresh:DailyRefreshTime", "10:00").Build(), server);
        await using var loader = await LoaderRun.StartAsync(app);
        await Settle();

        app.Clock.Advance(TimeSpan.FromHours(1));
        await AssertNoRefresh(loader);

        Assert.Equal(CacheState.NotStarted, loader.Cache.State);
        Assert.Empty(server.Requests);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Nothing listens on port 1, so connecting fails at the transport layer.</summary>
    private const string UnreachableApiBaseUrl = "http://127.0.0.1:1/api";

    private static AppSettingsBuilder ConfiguredSettings(FakeActiveRolesServer server, string protectedPassword, string? apiBaseUrl = null, string? dailyRefreshTime = null)
    {
        var b = AppSettingsBuilder.Default(server)
            .Set("ActiveRoles:ServiceAccount:Username", FakeActiveRolesServer.ValidUser)
            .Set("ActiveRoles:ServiceAccount:ProtectedPassword", protectedPassword);
        if (apiBaseUrl != null)
            b.Set("ActiveRoles:ApiBaseUrl", apiBaseUrl);
        if (dailyRefreshTime != null)
            b.Set("ActiveRoles:DataRefresh:DailyRefreshTime", dailyRefreshTime);
        return b;
    }

    private static void Reconfigure(DashboardAppFactory app, FakeActiveRolesServer server, string protectedPassword, string? apiBaseUrl = null, string? dailyRefreshTime = null)
    {
        app.ContentRoot.WriteAppSettings(ConfiguredSettings(server, protectedPassword, apiBaseUrl, dailyRefreshTime).Build());
        ((IConfigurationRoot)app.Services.GetRequiredService<IConfiguration>()).Reload();
    }

    /// <summary>
    /// Configured app whose service-account password is protected with the app's OWN key ring
    /// (written after the host starts, then reloaded, exactly as the setup wizard does).
    /// </summary>
    private static DashboardAppFactory ConfiguredApp(FakeActiveRolesServer server, string? apiBaseUrl = null, string? dailyRefreshTime = null)
    {
        var app = new DashboardAppFactory(AppSettingsBuilder.Default(server).Build(), server);
        var payload = app.Services.GetRequiredService<ServiceAccountSecretProtector>().Protect(FakeActiveRolesServer.ValidPassword);
        Reconfigure(app, server, payload, apiBaseUrl, dailyRefreshTime);
        return app;
    }

    /// <summary>Starts the loader's background loop and observes completed refresh attempts.</summary>
    private sealed class LoaderRun : IAsyncDisposable
    {
        private int _observedSequence;

        private LoaderRun(SupersetLoaderHostedService loader, DashboardCacheHolder cache)
        {
            Loader = loader;
            Cache = cache;
        }

        public SupersetLoaderHostedService Loader { get; }
        public DashboardCacheHolder Cache { get; }

        public static async Task<LoaderRun> StartAsync(DashboardAppFactory app, bool expectStartupRefresh = false)
        {
            var run = new LoaderRun(
                app.Services.GetRequiredService<SupersetLoaderHostedService>(),
                app.Services.GetRequiredService<DashboardCacheHolder>());
            await run.Loader.StartAsync(CancellationToken.None);
            if (expectStartupRefresh)
                await run.WaitForRefreshAsync();
            return run;
        }

        /// <summary>Triggers a manual refresh and waits until that attempt completes.</summary>
        public Task RefreshAsync()
        {
            Loader.TriggerManualRefresh();
            return WaitForRefreshAsync();
        }

        /// <summary>Waits until the next refresh attempt (success or failure) completes.</summary>
        public async Task WaitForRefreshAsync()
        {
            var deadline = DateTime.UtcNow + Timeout;
            while (Cache.RefreshSequence <= _observedSequence)
            {
                if (DateTime.UtcNow > deadline)
                    throw new TimeoutException($"Cache refresh did not complete within {Timeout}. State={Cache.State}, LastError={Cache.LastError}");
                await Task.Delay(25);
            }
            _observedSequence = Cache.RefreshSequence;
        }

        public async ValueTask DisposeAsync() => await Loader.StopAsync(CancellationToken.None);
    }
}
