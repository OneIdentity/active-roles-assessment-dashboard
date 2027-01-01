using System.DirectoryServices.Protocols;
using System.Net;
using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Services.Definitions;

namespace ActiveRoles.Dashboard.AssessmentTool.Engine;

/// <summary>
/// Reads Active Directory (and on-premises Exchange attributes stored in AD) over LDAP and shapes
/// entries like Active Roles REST items: flat JSON attribute bags with a synthesized
/// <c>edsaDomainNetbiosName</c>. Nothing is cached beyond the lifetime of the instance.
/// </summary>
public sealed class LdapSource : IDisposable
{
    private const int PageSize = 500;

    /// <summary>Integer-syntax attributes emitted as JSON numbers, as the REST API does.</summary>
    private static readonly HashSet<string> NumericAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "userAccountControl", "pwdLastSet", "lastLogonTimestamp", "accountExpires", "lockoutTime", "adminCount",
        "badPwdCount", "groupType", "primaryGroupID", "msDS-SupportedEncryptionTypes", "sAMAccountType"
    };

    private readonly LdapConnection _connection;
    private string _domainDn = string.Empty;
    private string _netbios = string.Empty;

    public LdapSource(string server, string user, string password)
    {
        var identifier = new LdapDirectoryIdentifier(string.IsNullOrWhiteSpace(server) ? null : server.Trim(), 389);
        _connection = string.IsNullOrWhiteSpace(user)
            ? new LdapConnection(identifier)
            : new LdapConnection(identifier, new NetworkCredential(user.Trim(), password));
        _connection.AuthType = AuthType.Negotiate;
        _connection.SessionOptions.ProtocolVersion = 3;
        _connection.SessionOptions.Signing = true;
        _connection.SessionOptions.Sealing = true;
        _connection.SessionOptions.ReferralChasing = ReferralChasingOptions.None;
        _connection.Timeout = TimeSpan.FromMinutes(5);
    }

    public string DomainDn => _domainDn;

    /// <summary>Binds and discovers the default naming context and NetBIOS domain name.</summary>
    public async Task ConnectAsync(CancellationToken ct)
    {
        await Task.Run(() =>
        {
            _connection.Bind();
            var rootDse = (SearchResponse)_connection.SendRequest(new SearchRequest(null, "(objectClass=*)", SearchScope.Base,
                "defaultNamingContext", "configurationNamingContext"));
            var entry = rootDse.Entries[0];
            _domainDn = First(entry, "defaultNamingContext") ?? throw new InvalidOperationException("The domain naming context could not be determined.");
            var configDn = First(entry, "configurationNamingContext");
            if (configDn != null)
            {
                var partitions = (SearchResponse)_connection.SendRequest(new SearchRequest($"CN=Partitions,{configDn}",
                    $"(&(objectClass=crossRef)(nCName={EscapeFilter(_domainDn)}))", SearchScope.OneLevel, "nETBIOSName"));
                if (partitions.Entries.Count > 0) _netbios = First(partitions.Entries[0], "nETBIOSName") ?? string.Empty;
            }
            if (_netbios.Length == 0) _netbios = DnToNetbiosFallback(_domainDn);
        }, ct);
    }

    /// <summary>Paged subtree search returning REST-shaped JSON items.</summary>
    public Task<List<JsonElement>> SearchAsync(string baseDn, string filter, string scope, IEnumerable<string> attributes, CancellationToken ct) =>
        Task.Run(() =>
        {
            var requested = attributes.Where(a => !IsSynthesized(a)).Append("distinguishedName").Append("name")
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var request = new SearchRequest(baseDn, filter, ParseScope(scope), requested);
            var paging = new PageResultRequestControl(PageSize);
            request.Controls.Add(paging);

            var items = new List<JsonElement>();
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var response = (SearchResponse)_connection.SendRequest(request);
                foreach (SearchResultEntry entry in response.Entries)
                    items.Add(ToJson(entry, _netbios));

                var cookie = response.Controls.OfType<PageResultResponseControl>().FirstOrDefault()?.Cookie;
                if (cookie is not { Length: > 0 }) break;
                paging.Cookie = cookie;
            }
            return items;
        }, ct);

    /// <summary>
    /// Runs a definition dataset request, mapping the Active Roles virtual base to the domain DN and
    /// expanding fixed group objects into members like the dashboard does.
    /// </summary>
    public async Task<List<JsonElement>> SearchDatasetAsync(DatasetRequest request, Func<CancellationToken, Task<ADGroupsSummary>> groups, CancellationToken ct)
    {
        var baseDn = IsDomainBase(request.Base) ? _domainDn : request.Base;
        var items = await SearchAsync(baseDn, request.Filter, request.Scope, request.Attributes, ct);
        if (!request.ExpandMembers) return items;

        var all = await groups(ct);
        return MembershipExpander.Expand(items, dn => all.IndirectByDn.TryGetValue(dn, out var m) ? m : null);
    }

    /// <summary>Loads all groups and computes each group's indirect (nested) members.</summary>
    public async Task<ADGroupsSummary> LoadGroupsAsync(CancellationToken ct)
    {
        var items = await SearchAsync(_domainDn, "(objectClass=group)", "sub",
            ["name", "distinguishedName", "member", "managedBy", "groupType", "description", "mail", "objectSid"], ct);
        var summary = new ADGroupsSummary { Items = items };
        foreach (var (dn, members) in ComputeIndirectMembers(items))
            summary.IndirectByDn[dn] = members;
        return summary;
    }

    /// <summary>Members reached only through nested groups, per group DN. Cycles are tolerated.</summary>
    public static Dictionary<string, List<string>> ComputeIndirectMembers(IEnumerable<JsonElement> groups)
    {
        var direct = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in groups)
        {
            var dn = Text(g, "distinguishedName");
            if (dn.Length > 0) direct[dn] = Strings(g, "member").ToList();
        }

        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (dn, members) in direct)
        {
            var directSet = new HashSet<string>(members, StringComparer.OrdinalIgnoreCase);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { dn };
            var indirect = new List<string>();
            var stack = new Stack<string>(members.Where(direct.ContainsKey));
            while (stack.Count > 0)
            {
                var nested = stack.Pop();
                if (!visited.Add(nested)) continue;
                foreach (var m in direct[nested])
                {
                    if (!directSet.Contains(m) && !string.Equals(m, dn, StringComparison.OrdinalIgnoreCase)
                        && !indirect.Contains(m, StringComparer.OrdinalIgnoreCase))
                        indirect.Add(m);
                    if (direct.ContainsKey(m)) stack.Push(m);
                }
            }
            if (indirect.Count > 0) result[dn] = indirect;
        }
        return result;
    }

    /// <summary>Converts an LDAP entry to a REST-shaped JSON attribute bag.</summary>
    public static JsonElement ToJson(SearchResultEntry entry, string netbios)
    {
        var values = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in entry.Attributes.AttributeNames)
        {
            var attribute = entry.Attributes[name];
            values[name] = string.Equals(name, "objectSid", StringComparison.OrdinalIgnoreCase)
                ? attribute.GetValues(typeof(byte[])).Cast<byte[]>().Select(b => new System.Security.Principal.SecurityIdentifier(b, 0).Value).ToArray()
                : attribute.GetValues(typeof(string)).Cast<string>().ToArray();
        }
        values["distinguishedName"] = [entry.DistinguishedName];
        return ToJson(values, netbios);
    }

    /// <summary>Shapes attribute values: single values become scalars, integers become numbers.</summary>
    public static JsonElement ToJson(IReadOnlyDictionary<string, string[]> values, string netbios)
    {
        var item = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, raw) in values)
        {
            if (raw.Length == 0) continue;
            if (NumericAttributes.Contains(name) && raw.Length == 1 && long.TryParse(raw[0], out var number))
                item[name] = number;
            else
                item[name] = raw.Length == 1 && !string.Equals(name, "member", StringComparison.OrdinalIgnoreCase) ? raw[0] : raw;
        }
        item["edsaDomainNetbiosName"] = netbios;
        return JsonSerializer.SerializeToElement(item);
    }

    private static bool IsSynthesized(string attribute) =>
        attribute.StartsWith("edsa", StringComparison.OrdinalIgnoreCase) || attribute.StartsWith("edsva", StringComparison.OrdinalIgnoreCase);

    private static bool IsDomainBase(string baseDn) =>
        string.IsNullOrWhiteSpace(baseDn) || string.Equals(baseDn.Trim(), "CN=Active Directory", StringComparison.OrdinalIgnoreCase);

    private static SearchScope ParseScope(string scope) => scope?.ToLowerInvariant() switch
    {
        "base" => SearchScope.Base,
        "one" or "onelevel" => SearchScope.OneLevel,
        _ => SearchScope.Subtree
    };

    private static string? First(SearchResultEntry entry, string name) =>
        entry.Attributes.Contains(name) ? entry.Attributes[name].GetValues(typeof(string)).Cast<string>().FirstOrDefault() : null;

    private static string DnToNetbiosFallback(string dn) =>
        dn.Split(',').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("DC=", StringComparison.OrdinalIgnoreCase))?[3..].ToUpperInvariant() ?? string.Empty;

    private static string EscapeFilter(string value) =>
        value.Replace("\\", "\\5c").Replace("*", "\\2a").Replace("(", "\\28").Replace(")", "\\29").Replace("\0", "\\00");

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;

    private static IEnumerable<string> Strings(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return [];
        return v.ValueKind switch
        {
            JsonValueKind.Array => v.EnumerateArray().Select(x => x.GetString()).OfType<string>(),
            JsonValueKind.String => [v.GetString()!],
            _ => []
        };
    }

    public void Dispose() => _connection.Dispose();
}
