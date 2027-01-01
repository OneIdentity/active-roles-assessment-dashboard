using System.Net.Http.Headers;
using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using Azure.Core;
using Azure.Identity;

namespace ActiveRoles.Dashboard.AssessmentTool.Engine;

/// <summary>
/// Reads Entra ID and Exchange Online data from Microsoft Graph using a customer-registered public
/// client app and interactive (delegated) sign-in. Objects are shaped like Active Roles Entra items
/// keyed by Graph object id. Tokens are held in memory only.
/// </summary>
public sealed class GraphSource : IDisposable
{
    private static readonly string[] Scopes =
        ["https://graph.microsoft.com/User.Read.All", "https://graph.microsoft.com/Group.Read.All", "https://graph.microsoft.com/Directory.Read.All"];

    private readonly HttpClient _http = new() { BaseAddress = new Uri("https://graph.microsoft.com/v1.0/"), Timeout = TimeSpan.FromMinutes(2) };
    private readonly TokenCredential _credential;
    private AccessToken _token;
    private string _tenant = string.Empty;

    public GraphSource(string tenantId, string clientId)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(clientId))
            throw new InvalidOperationException("A tenant ID and an application (client) ID are required for Entra ID and Exchange Online.");
        _credential = new InteractiveBrowserCredential(new InteractiveBrowserCredentialOptions
        {
            TenantId = tenantId.Trim(),
            ClientId = clientId.Trim(),
            RedirectUri = new Uri("http://localhost")
        });
    }

    public string TenantName => _tenant;

    public async Task ConnectAsync(CancellationToken ct)
    {
        await EnsureTokenAsync(ct);
        var org = await GetAsync("organization?$select=displayName", ct);
        _tenant = org.GetProperty("value").EnumerateArray().Select(o => Str(o, "displayName")).FirstOrDefault() ?? string.Empty;
    }

    /// <summary>Users, guests and groups with members and owners, as an <see cref="EntraTotalsSummary"/>.</summary>
    public async Task<EntraTotalsSummary> LoadEntraObjectsAsync(IProgress<string> progress, CancellationToken ct)
    {
        var items = new List<EntraObjectInfo>();

        progress.Report("Loading Entra ID users...");
        await foreach (var u in PageAsync("users?$select=id,displayName,userPrincipalName,userType,accountEnabled&$top=999", ct))
        {
            var guest = string.Equals(Str(u, "userType"), "Guest", StringComparison.OrdinalIgnoreCase);
            items.Add(Make(u, guest ? EntraObjectType.GuestUser : EntraObjectType.User, new()
            {
                ["edsaAzureUserPrincipalName"] = Str(u, "userPrincipalName"),
                ["edsaAzureAccountEnabled"] = u.TryGetProperty("accountEnabled", out var e) && e.ValueKind == JsonValueKind.True
            }));
        }

        progress.Report("Loading Entra ID groups...");
        var groups = new List<JsonElement>();
        await foreach (var g in PageAsync("groups?$select=id,displayName,groupTypes,mailEnabled,securityEnabled&$top=999", ct))
            groups.Add(g);

        var done = 0;
        foreach (var g in groups)
        {
            ct.ThrowIfCancellationRequested();
            if (++done % 100 == 0) progress.Report($"Loading Entra ID group members ({done} of {groups.Count})...");
            var id = Str(g, "id");
            var members = new List<string>();
            await foreach (var m in PageAsync($"groups/{id}/members?$select=id&$top=999", ct)) members.Add(Str(m, "id"));
            var owners = new List<string>();
            await foreach (var o in PageAsync($"groups/{id}/owners?$select=id&$top=999", ct)) owners.Add(Str(o, "id"));

            items.Add(Make(g, GroupType(g), new()
            {
                ["member"] = members,
                ["edsaAzureGroupManagedBy"] = owners.Count == 0 ? null : owners
            }));
        }
        groups.Clear();

        return new EntraTotalsSummary
        {
            Items = items,
            TotalCount = items.Count,
            Tenants = [_tenant],
            MembershipLoaded = true
        };
    }

    /// <summary>
    /// Exchange Online equivalents of the on-premises LDAP datasets that Graph can answer:
    /// disabled users that still have a mailbox, and mail-enabled groups without owners.
    /// </summary>
    public async Task<Dictionary<string, List<JsonElement>>> LoadExchangeOnlineDatasetsAsync(CancellationToken ct)
    {
        var orphaned = new List<JsonElement>();
        await foreach (var u in PageAsync("users?$filter=accountEnabled eq false and mail ne null&$count=true&$select=id,displayName,mail&$top=999", ct, eventual: true))
            orphaned.Add(Row(u));

        var noOwner = new List<JsonElement>();
        await foreach (var g in PageAsync("groups?$filter=mailEnabled eq true&$select=id,displayName&$expand=owners($select=id)&$top=999", ct))
        {
            if (!g.TryGetProperty("owners", out var owners) || owners.GetArrayLength() == 0)
                noOwner.Add(Row(g));
        }

        return new(StringComparer.OrdinalIgnoreCase)
        {
            ["ExchangeOrphanedMailboxesKpi"] = orphaned,
            ["ExchangeGroupsNoOwnerKpi"] = noOwner
        };
    }

    private JsonElement Row(JsonElement o) => AssessmentRunner.Json(new()
    {
        ["name"] = Str(o, "displayName"),
        ["distinguishedName"] = Str(o, "id"),
        ["edsaDomainNetbiosName"] = _tenant
    });

    private EntraObjectInfo Make(JsonElement o, EntraObjectType type, Dictionary<string, object?> extra)
    {
        var id = Str(o, "id");
        var raw = new Dictionary<string, object?>(extra)
        {
            ["name"] = Str(o, "displayName"),
            ["distinguishedName"] = id,
            ["entraObjectType"] = type.ToString(),
            ["entraTenant"] = _tenant
        };
        return new EntraObjectInfo { Name = Str(o, "displayName"), Dn = id, Tenant = _tenant, ObjectType = type, Raw = AssessmentRunner.Json(raw) };
    }

    internal static EntraObjectType GroupType(JsonElement g)
    {
        var types = g.TryGetProperty("groupTypes", out var t) && t.ValueKind == JsonValueKind.Array
            ? t.EnumerateArray().Select(x => x.GetString()).ToList()
            : [];
        var security = g.TryGetProperty("securityEnabled", out var s) && s.ValueKind == JsonValueKind.True;
        if (types.Contains("Unified")) return EntraObjectType.Microsoft365Group;
        if (security) return EntraObjectType.SecurityGroup;
        return types.Contains("DynamicMembership") ? EntraObjectType.DynamicDistributionGroup : EntraObjectType.DistributionGroup;
    }

    private async IAsyncEnumerable<JsonElement> PageAsync(string url, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool eventual = false)
    {
        string? next = url;
        while (next != null)
        {
            var page = await GetAsync(next, ct, eventual);
            foreach (var item in page.GetProperty("value").EnumerateArray()) yield return item;
            next = page.TryGetProperty("@odata.nextLink", out var n) ? n.GetString() : null;
        }
    }

    private async Task<JsonElement> GetAsync(string url, CancellationToken ct, bool eventual = false)
    {
        for (var attempt = 0; ; attempt++)
        {
            await EnsureTokenAsync(ct);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token.Token);
            if (eventual) request.Headers.Add("ConsistencyLevel", "eventual");
            using var response = await _http.SendAsync(request, ct);
            if ((int)response.StatusCode == 429 && attempt < 5)
            {
                await Task.Delay(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5), ct);
                continue;
            }
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Microsoft Graph returned {(int)response.StatusCode} {response.ReasonPhrase}. {await GraphErrorAsync(response, ct)}".Trim());
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            return doc.RootElement.Clone();
        }
    }

    private async Task EnsureTokenAsync(CancellationToken ct)
    {
        if (_token.ExpiresOn > DateTimeOffset.UtcNow.AddMinutes(2)) return;
        try
        {
            _token = await _credential.GetTokenAsync(new TokenRequestContext(Scopes), ct);
        }
        catch (AuthenticationFailedException ex)
        {
            throw new InvalidOperationException($"Sign-in failed: {ex.InnerException?.Message ?? ex.Message}", ex);
        }
    }

    private static async Task<string> GraphErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var error = doc.RootElement.GetProperty("error");
            return $"{Str(error, "code")}: {Str(error, "message")}";
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;

    public void Dispose()
    {
        _token = default;
        _http.Dispose();
    }
}
