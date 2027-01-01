using System.Net.Http.Headers;
using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Services;

/// <summary>
/// List Object grant summary for a single Access Template, reduced to what the visibility
/// filter needs: which object classes (Targets) the template grants List Object on, and whether
/// a List Object Deny is present for a class. Read Property rights do not affect visibility. Empirically validated against the "Custom: Help Desk -
/// View Users and Groups" (Target = User, Group) and "Custom: View PROD domain" (Target =
/// Domain-DNS) templates.
/// </summary>
public sealed class AccessTemplateReadModel
{
    public required string Name { get; init; }

    /// <summary>Whether the template search returned one object with a well-formed permission-list attribute.</summary>
    public bool PermissionListResponseComplete { get; init; }

    /// <summary>Templates and raw ACE values from a structurally valid effective XML response, or null when unavailable.</summary>
    public IReadOnlyList<EffectiveTemplateEntry>? EffectiveTemplates { get; init; }

    /// <summary>True when the direct list was read without usable effective nested-template evidence.</summary>
    public bool EffectivePermissionsUnavailable { get; init; }

    /// <summary>Object classes (AR Target names, lowercased) the template grants List Object on.</summary>
    public HashSet<string> AllowReadTargets { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Object classes (AR Target names, lowercased) explicitly Denied List Object by this template.</summary>
    public HashSet<string> DenyReadTargets { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool GrantsReadOn(string target) =>
        !string.IsNullOrEmpty(target)
        && !DeniesReadOn(target)
        && MatchesTarget(AllowReadTargets, target);

    public bool DeniesReadOn(string target) =>
        !string.IsNullOrEmpty(target)
        && MatchesTarget(DenyReadTargets, target);

    private static bool MatchesTarget(HashSet<string> targets, string target) =>
        targets.Contains(target) || targets.Contains("Any") || targets.Contains("All")
        || (target.Equals("domainDNS", StringComparison.OrdinalIgnoreCase) && targets.Contains("domain"));
}

/// <summary>
/// A single Access Template Link keyed by its GUID (as it appears in an object's
/// <c>edsvaATLinksEffective</c> DN: <c>CN=&lt;LinkGuid&gt;,CN=AT Links,CN=Configuration</c>),
/// carrying the trustee SIDs and the linked template's read model.
/// </summary>
public sealed class AccessTemplateLinkModel
{
    public required string LinkGuid { get; init; }
    public required string AccessTemplateName { get; init; }
    public HashSet<string> TrusteeSids { get; } = new(StringComparer.OrdinalIgnoreCase);
    public AccessTemplateReadModel? Template { get; set; }
}

/// <summary>
/// The full permission model captured with the service-account identity: a map of AT Link
/// GUID -> link (trustee SIDs + template read model). Immutable once built; rebuilt per refresh.
/// </summary>
public sealed class ArPermissionModel
{
    public required IReadOnlyDictionary<string, AccessTemplateLinkModel> LinksByGuid { get; init; }
    public DateTimeOffset BuiltAtUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Whether the link search returned all its pages with valid response envelopes. This does not
    /// verify link contents, template parsing, trustee resolution, or authorization completeness.
    /// </summary>
    public bool AccessTemplateLinkPagesComplete { get; init; }

    /// <summary>
    /// Whether every observed link identified a template whose permission-list response was complete.
    /// This does not certify link enumeration, trustee membership, ACE interpretation, or attribute access.
    /// </summary>
    public bool ObservedLinkTemplateResponsesComplete { get; init; }

    /// <summary>
    /// Whether observed links have usable, non-conflicting identities and well-formed trustee SIDs.
    /// This does not certify enumeration, template interpretation, membership, or authorization.
    /// </summary>
    public bool ObservedLinkIdentitiesAndTrusteesValid { get; init; }

    /// <summary>
    /// A single real <c>edsManagedObjectStatisticsData</c> object captured with the service account,
    /// reduced to the two things the visibility engine needs: the Access Template Link GUIDs
    /// effective on it and its structural class. Used to decide whether a viewer may see the
    /// Licensing dashboard (they must have List Object on that class). Null when no statistics object exists / could be read.
    /// </summary>
    public LicensingVisibilityProbe? LicensingProbe { get; init; }

    /// <summary>
    /// Owner references for the Active Roles placeholder trustees on visibility-relevant links, or null
    /// when not collected; placeholder trustees are undeterminable without it.
    /// </summary>
    public OwnerReferenceIndex? OwnerReferences { get; init; }

    public static ArPermissionModel Empty { get; } = new()
    {
        LinksByGuid = new Dictionary<string, AccessTemplateLinkModel>(StringComparer.OrdinalIgnoreCase)
    };

    /// <summary>True when the raw AR item is visible to <paramref name="user"/> under this model.</summary>
    public bool IsVisible(JsonElement item, UserSidSet user) => PermissionScope.IsVisibleTo(item, user, this);

    /// <summary>True when the enriched typed item is visible to <paramref name="user"/> under this model.</summary>
    public bool IsVisible(IPermissionScoped item, UserSidSet user) => PermissionScope.IsVisibleTo(item, user, this);

    /// <summary>
    /// True when <paramref name="user"/> is permitted to see the Licensing dashboard: they must be
    /// list a <c>edsManagedObjectStatisticsData</c> object (List Object). Evaluated with the same Allow/Deny link engine used for AD objects
    /// against the captured <see cref="LicensingProbe"/>. Returns false when no probe was captured
    /// (least-privilege default).
    /// </summary>
    public bool GrantsLicensingVisibility(UserSidSet user)
        => LicensingProbe is { } probe
           && PermissionScope.IsVisibleTo(probe.EffectiveLinkGuids, probe.ObjectClass, user, this, probe.Dn);

    /// <summary>
    /// True when <paramref name="user"/> matches a trustee on a link with a loaded template.
    /// A false result does not establish that effective links or template evidence are complete.
    /// </summary>
    public bool HasAnyDelegation(UserSidSet user)
    {
        if (user is null || user.Sids.Count == 0)
            return false;

        foreach (var link in LinksByGuid.Values)
        {
            if (link.Template != null && link.TrusteeSids.Overlaps(user.Sids))
                return true;
        }

        return false;
    }
}

/// <summary>
/// Minimal snapshot of a real <c>edsManagedObjectStatisticsData</c> object needed to evaluate
/// Licensing-dashboard visibility: the effective AT Link GUIDs on it plus its structural class.
/// </summary>
public sealed class LicensingVisibilityProbe
{
    public required IReadOnlyList<string> EffectiveLinkGuids { get; init; }
    public required string ObjectClass { get; init; }
    public string Dn { get; init; } = string.Empty;
}

/// <summary>
/// Owner references (managedBy, Active Roles secondary owners, manager) collected with the service
/// account under the AD and AD LDS roots, for each Active Roles placeholder trustee whose collection
/// completed. Active Roles substitutes these placeholders with the referenced principals during its
/// access check.
/// </summary>
public sealed class OwnerReferenceIndex
{
    /// <summary>Placeholder SID -> object DN -> referenced principal DNs. Only completely collected placeholders are present.</summary>
    public required IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> ReferencesByPlaceholder { get; init; }

    /// <summary>The Active Roles configuration root; objects under it were not searched.</summary>
    public string ConfigurationDn { get; init; } = "CN=Configuration";

    /// <summary>
    /// The principals <paramref name="placeholderSid"/> stands for on <paramref name="objectDn"/>,
    /// or null when that cannot be determined.
    /// </summary>
    public IReadOnlyList<string>? ReferencesOf(string placeholderSid, string? objectDn)
    {
        if (string.IsNullOrWhiteSpace(objectDn)
            || string.Equals(objectDn, ConfigurationDn, StringComparison.OrdinalIgnoreCase)
            || objectDn.EndsWith("," + ConfigurationDn, StringComparison.OrdinalIgnoreCase)
            || !ReferencesByPlaceholder.TryGetValue(placeholderSid, out var byDn))
            return null;
        return byDn.TryGetValue(objectDn, out var references) ? references : [];
    }
}

/// <summary>
/// Trustee SIDs that are not resolved from a viewer's objectSid and tokenGroups, and how the
/// visibility gate treats them.
/// </summary>
public static class WellKnownTrustees
{
    public const string Everyone = "S-1-1-0";
    public const string AuthenticatedUsers = "S-1-5-11";
    public const string Self = "S-1-5-10";

    // Active Roles built-in placeholders under CN=Well-Known Accounts by ActiveRoles Server.
    public const string PrimaryOwner = "S-1-107144191112803-1-1";
    public const string SecondaryOwners = "S-1-107144191112803-1-2";
    public const string Manager = "S-1-107144191112803-1-3";

    private static readonly HashSet<string> NotInViewerToken = new(StringComparer.OrdinalIgnoreCase)
    {
        "S-1-0-0", "S-1-5-7", "S-1-5-9", "S-1-5-18", "S-1-5-19", "S-1-5-20"
    };

    private static readonly string[] DirectoryResolvedPrefixes =
    [
        "S-1-5-21-", "S-1-5-32-", "S-1-5-80-", "S-1-5-83-", "S-1-12-1-"
    ];

    /// <summary>Every signed-in viewer's token holds Everyone and Authenticated Users.</summary>
    public static bool IsHeldByEveryViewer(string sid) =>
        string.Equals(sid, Everyone, StringComparison.OrdinalIgnoreCase)
        || string.Equals(sid, AuthenticatedUsers, StringComparison.OrdinalIgnoreCase);

    /// <summary>The owner attribute an Active Roles placeholder stands for, or null for other SIDs.</summary>
    public static string? OwnerAttributeOf(string sid) =>
        string.Equals(sid, PrimaryOwner, StringComparison.OrdinalIgnoreCase) ? "managedBy"
        : string.Equals(sid, SecondaryOwners, StringComparison.OrdinalIgnoreCase) ? "edsvaSecondaryOwners"
        : string.Equals(sid, Manager, StringComparison.OrdinalIgnoreCase) ? "manager"
        : null;

    /// <summary>
    /// True when the viewer holds <paramref name="sid"/> only if it is in their resolved objectSid and
    /// tokenGroups (directory principals and service, system or anonymous identities). Other
    /// well-known SIDs depend on the logon or the object and cannot be determined.
    /// </summary>
    public static bool IsResolvedFromDirectory(string sid) =>
        NotInViewerToken.Contains(sid)
        || DirectoryResolvedPrefixes.Any(prefix => sid.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The resolved SID set for a principal: their own objectSid plus the SIDs of every group
/// they are a (transitive) member of. Delegation in Active Roles is SID-based and frequently
/// Indirect (via nested groups), so visibility must be evaluated against the whole set.
/// </summary>
public sealed class UserSidSet
{
    public required string Username { get; init; }
    public HashSet<string> Sids { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the account search returned one user on complete pages and its returned name matched
    /// the supplied account name and, when provided, its domain or UPN. This does not bind the
    /// result to a trusted authenticated identity claim.
    /// </summary>
    public bool UniqueUserSearchResult { get; internal set; }

    /// <summary>
    /// Whether the fetched object contained a well-formed tokenGroups attribute. This does not
    /// certify group membership, token equivalence, or that the object is the authenticated user.
    /// </summary>
    public bool TokenGroupsResponseWellFormed { get; internal set; }

    /// <summary>The viewer's own DN, used to resolve the Self trustee. Empty when unknown.</summary>
    public string DistinguishedName { get; set; } = string.Empty;

    /// <summary>DNs of the viewer and of the groups in their token, used to resolve Active Roles owner placeholders.</summary>
    public HashSet<string> PrincipalDns { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the viewer and every token SID resolved to a DN; otherwise an unmatched placeholder is undeterminable.</summary>
    public bool PrincipalDnsComplete { get; set; }
}

/// <summary>
/// Builds the Active Roles permission model (Access Template Links + template read grants) and
/// resolves per-user SID sets, all using the SERVICE-ACCOUNT token. End-user tokens cannot read
/// this configuration, so this service is the sole source of the data the per-user filter needs.
/// </summary>
public class ArPermissionModelService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOptionsMonitor<ActiveRolesConfig> _config;
    private readonly ILogger<ArPermissionModelService> _logger;

    public ArPermissionModelService(
        IHttpClientFactory httpClientFactory,
        IOptionsMonitor<ActiveRolesConfig> config,
        ILogger<ArPermissionModelService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _config = config;
        _logger = logger;
    }

    private string BaseUrl => _config.CurrentValue.ApiBaseUrl.TrimEnd('/');
    private string ConfigDn => string.IsNullOrWhiteSpace(_config.CurrentValue.DefaultARConfigurationDN)
        ? "CN=Configuration"
        : _config.CurrentValue.DefaultARConfigurationDN;
    private string DirectoryDn => string.IsNullOrWhiteSpace(_config.CurrentValue.DefaultActiveDirectoryDN)
        ? "CN=Active Directory"
        : _config.CurrentValue.DefaultActiveDirectoryDN;

    /// <summary>
    /// Builds the permission model: enumerates Access Template Links under CN=AT Links,
    /// resolves each link's trustee SIDs and its Access Template's read grants (Target class +
    /// Deny), keyed by link GUID for O(1) lookup during per-object filtering.
    /// </summary>
    public async Task<ArPermissionModel> BuildAsync(string serviceToken, CancellationToken ct = default)
    {
        // AT Link (edsACE) objects live under CN=AT Links. The AR REST API does NOT accept
        // 'CN=AT Links,CN=Configuration' as a base (400), and it also rejects an
        // '(objectClass=edsACE)' filter at the configuration root (400). Enumerating by the presence
        // of the trustee-SID attribute — '(edsaTrusteeSID=*)' under CN=Configuration, subtree — is
        // accepted and returns every link, plus the CN=AT Links container itself (edsCACEs, with an
        // all-zero placeholder trustee), which is skipped by objectClass below. The AT Link's key
        // attributes are:
        //   edsaTrusteeSID        - the trustee SID (BINARY, base64-encoded in REST JSON)
        //   edsvaAccessTemplateDN - the DN of the linked Access Template
        //   edsaAccessTemplateGUID- the GUID of the linked Access Template (alternative to the DN)
        //   edsvaSecObjectDN      - the directory object the template is linked to
        var linkPagesComplete = true;
        var linkItems = await SearchAsync(
            serviceToken, ConfigDn, "(edsaTrusteeSID=*)", "sub",
            new[] { "objectClass", "name", "objectGUID", "edsaTrusteeSID", "edsvaAccessTemplateDN", "edsaAccessTemplateGUID", "edsvaSecObjectDN" }, ct,
            onIncomplete: () => linkPagesComplete = false);

        // 2. Cache Access Template read models on demand (many links share a template).
        var templateCache = new Dictionary<string, AccessTemplateReadModel?>(StringComparer.OrdinalIgnoreCase);
        var linksByGuid = new Dictionary<string, AccessTemplateLinkModel>(StringComparer.OrdinalIgnoreCase);
        var templateResponsesComplete = true;
        var linkIdentitiesAndTrusteesValid = true;

        foreach (var item in linkItems)
        {
            ct.ThrowIfCancellationRequested();

            if (item.ValueKind != JsonValueKind.Object)
            {
                templateResponsesComplete = false;
                linkIdentitiesAndTrusteesValid = false;
                _logger.LogWarning("An Access Template Link response contains a non-object item.");
                continue;
            }

            if (IsNonLinkObject(item))
            {
                _logger.LogDebug("Skipping non-link object {Name} returned by the Access Template Link search.", GetAttr(item, "name"));
                continue;
            }

            // Objects reference their effective links by the link's CN (the value that appears in
            // edsvaATLinksEffective, e.g. CN=<name>,CN=AT Links,...). For AR-generated custom links
            // the CN is a distinct GUID that is NOT the object's objectGUID, so the join key MUST be
            // the CN (name). We index by name AND by normalized objectGUID so lookups succeed no
            // matter which form an object's effective-link DN carries.
            var name = GetAttr(item, "name");
            var rawObjectGuid = GetAttr(item, "objectGUID");
            var objectGuid = NormalizeGuid(rawObjectGuid);

            var linkGuid = !string.IsNullOrEmpty(name) ? name : objectGuid;
            if (string.IsNullOrWhiteSpace(linkGuid))
            {
                templateResponsesComplete = false;
                linkIdentitiesAndTrusteesValid = false;
                _logger.LogWarning("An Access Template Link has no usable identity; its template response cannot be checked.");
                continue;
            }

            if (!HasValidOptionalSingleString(item, "name")
                || !HasValidOptionalSingleString(item, "objectGUID")
                || (!string.IsNullOrEmpty(rawObjectGuid) && !Guid.TryParse(rawObjectGuid, out _))
                || !HasValidTrusteeSids(item))
            {
                linkIdentitiesAndTrusteesValid = false;
                _logger.LogWarning("Access Template Link {LinkId} has malformed identity or trustee SID data.", linkGuid);
            }

            var templateDn = GetAttr(item, "edsvaAccessTemplateDN");

            var link = new AccessTemplateLinkModel
            {
                LinkGuid = linkGuid,
                AccessTemplateName = templateDn
            };

            // The trustee SID is a binary value (base64 in JSON). Decode it to canonical S-1-5-...
            // string form so it can be compared against the user's objectSid / tokenGroups.
            foreach (var rawSid in GetMulti(item, "edsaTrusteeSID"))
            {
                var sidString = SidToString(rawSid);
                if (!string.IsNullOrEmpty(sidString))
                    link.TrusteeSids.Add(sidString);
            }

            if (!string.IsNullOrEmpty(templateDn))
            {
                if (!templateCache.TryGetValue(templateDn, out var tmpl))
                {
                    tmpl = await LoadTemplateReadModelAsync(serviceToken, templateDn, ct);
                    templateCache[templateDn] = tmpl;
                }
                link.Template = tmpl;
            }

            if (link.Template?.PermissionListResponseComplete != true)
            {
                templateResponsesComplete = false;
                _logger.LogWarning("Access Template Link {LinkId} has no complete template permission-list response.", linkGuid);
            }

            // Register under both keys so an object referencing the link by either CN or objectGUID
            // resolves to the same link model.
            foreach (var key in new[] { name, objectGuid }.OfType<string>().Where(key => key.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (linksByGuid.ContainsKey(key))
                {
                    linkIdentitiesAndTrusteesValid = false;
                    _logger.LogWarning("Multiple Access Template Links have the same identity {LinkId}.", key);
                }
                linksByGuid[key] = link;
            }
        }

        _logger.LogInformation("Built AR permission model: {LinkCount} AT links, {TemplateCount} templates.",
            linksByGuid.Count, templateCache.Count);

        var licensingProbe = await BuildLicensingProbeAsync(serviceToken, ct);
        var ownerReferences = await BuildOwnerReferenceIndexAsync(serviceToken, linksByGuid.Values, ct);

        return new ArPermissionModel
        {
            LinksByGuid = linksByGuid,
            LicensingProbe = licensingProbe,
            OwnerReferences = ownerReferences,
            AccessTemplateLinkPagesComplete = linkPagesComplete,
            ObservedLinkTemplateResponsesComplete = templateResponsesComplete,
            ObservedLinkIdentitiesAndTrusteesValid = linkIdentitiesAndTrusteesValid
        };
    }

    /// <summary>
    /// Collects owner references for each Active Roles placeholder trustee on a link that can affect
    /// visibility. A placeholder whose searches fail or return malformed data is left out, so it
    /// stays undeterminable.
    /// </summary>
    private async Task<OwnerReferenceIndex> BuildOwnerReferenceIndexAsync(
        string serviceToken, IEnumerable<AccessTemplateLinkModel> links, CancellationToken ct)
    {
        var placeholders = links.Distinct()
            .Where(link => link.Template is null || link.Template.EffectivePermissionsUnavailable
                || link.Template.AllowReadTargets.Count > 0 || link.Template.DenyReadTargets.Count > 0)
            .SelectMany(link => link.TrusteeSids)
            .Where(sid => WellKnownTrustees.OwnerAttributeOf(sid) is not null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var referencesByPlaceholder = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>(StringComparer.OrdinalIgnoreCase);
        foreach (var placeholder in placeholders)
        {
            var attribute = WellKnownTrustees.OwnerAttributeOf(placeholder)!;
            var complete = true;
            var byDn = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var baseDn in new[] { DirectoryDn, AdLdsPartitionDiscovery.BaseDn })
            {
                try
                {
                    var items = await SearchAsync(
                        serviceToken, baseDn, $"({attribute}=*)", "sub", new[] { "distinguishedName", attribute }, ct,
                        onIncomplete: () => complete = false);
                    foreach (var item in items)
                    {
                        if (!TryReadOwnerReferences(item, attribute, out var dn, out var references))
                        {
                            complete = false;
                            continue;
                        }
                        byDn[dn] = byDn.TryGetValue(dn, out var existing)
                            ? existing.Concat(references).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                            : references;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    complete = false;
                    _logger.LogWarning(ex, "Owner reference search for {Attribute} under {BaseDn} failed.", attribute, baseDn);
                }
            }

            if (complete)
            {
                referencesByPlaceholder[placeholder] = byDn;
                _logger.LogInformation("Collected {Attribute} owner references for placeholder {Placeholder}: {Count} objects.",
                    attribute, placeholder, byDn.Count);
            }
            else
            {
                _logger.LogWarning("Owner references for placeholder {Placeholder} ({Attribute}) are incomplete; links trusteed to it cannot grant visibility and hide objects where they could deny it.",
                    placeholder, attribute);
            }
        }

        return new OwnerReferenceIndex { ReferencesByPlaceholder = referencesByPlaceholder, ConfigurationDn = ConfigDn };
    }

    private static bool TryReadOwnerReferences(JsonElement item, string attribute, out string dn, out IReadOnlyList<string> references)
    {
        dn = string.Empty;
        references = [];
        if (item.ValueKind != JsonValueKind.Object || !HasValidOptionalSingleString(item, "distinguishedName"))
            return false;
        dn = GetAttr(item, "distinguishedName");
        if (dn.Length == 0 || !item.TryGetProperty(attribute, out var value))
            return false;
        var values = value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : [value];
        if (values.Length == 0 || values.Any(v => v.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(v.GetString())))
            return false;
        references = values.Select(v => v.GetString()!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return true;
    }

    /// <summary>
    /// Loads every Access Template Link with its secured object, trustees and the linked template's raw
    /// <c>edsaATEList</c> entries, for the Permission Tracker. Uses the SERVICE-ACCOUNT token because
    /// end-user tokens cannot read the Active Roles configuration.
    /// </summary>
    public async Task<IReadOnlyList<ActiveRoles.Dashboard.Services.PermissionTracker.ArTemplateLinkRecord>> LoadAccessTemplateLinksAsync(string serviceToken, CancellationToken ct = default)
    {
        var linkItems = await SearchAsync(
            serviceToken, ConfigDn, "(edsaTrusteeSID=*)", "sub",
            new[] { "name", "objectGUID", "edsaTrusteeSID", "edsvaAccessTemplateDN", "edsvaSecObjectDN" }, ct);

        var templates = new Dictionary<string, (string Name, IReadOnlyList<string> Aces)>(StringComparer.OrdinalIgnoreCase);
        var records = new List<ActiveRoles.Dashboard.Services.PermissionTracker.ArTemplateLinkRecord>(linkItems.Count);

        foreach (var item in linkItems)
        {
            ct.ThrowIfCancellationRequested();
            var securedDn = GetAttr(item, "edsvaSecObjectDN");
            var templateDn = GetAttr(item, "edsvaAccessTemplateDN");
            if (string.IsNullOrEmpty(securedDn) || string.IsNullOrEmpty(templateDn)) continue;

            if (!templates.TryGetValue(templateDn, out var template))
            {
                var items = await SearchAsync(serviceToken, templateDn, "(objectClass=*)", "base", new[] { "name", "edsaATEList" }, ct);
                template = items.Count == 0
                    ? (DnLeaf(templateDn), Array.Empty<string>())
                    : (GetAttr(items[0], "name"), GetMulti(items[0], "edsaATEList").SelectMany(SplitAceTokens).ToList());
                templates[templateDn] = template;
            }

            var trustees = GetMulti(item, "edsaTrusteeSID").Select(SidToString).Where(s => s.Length > 0).ToList();
            records.Add(new ActiveRoles.Dashboard.Services.PermissionTracker.ArTemplateLinkRecord(
                GetAttr(item, "name"), securedDn, templateDn, template.Name, trustees, template.Aces));
        }

        _logger.LogInformation("Permission Tracker: loaded {LinkCount} AT links across {TemplateCount} templates.", records.Count, templates.Count);
        return records;
    }

    private static string DnLeaf(string dn)
    {
        var first = dn.Split(',', 2)[0];
        var eq = first.IndexOf('=');
        return eq >= 0 ? first[(eq + 1)..] : first;
    }

    // Base DN under which Active Roles keeps the per-run managed-object-statistics data. The class
    // 'edsManagedObjectStatisticsData' is what a user must be able to read to see the Licensing
    // dashboard, so we probe a real instance and evaluate its effective AT Links per viewer.
    private const string ManagedObjectStatisticsBaseDn =
        "CN=Managed Object Statistics,CN=Server Configuration,CN=Configuration";

    /// <summary>
    /// Captures one real <c>edsManagedObjectStatisticsData</c> object (with its effective AT Links
    /// and structural class) so the per-user filter can decide Licensing-dashboard visibility using
    /// the same Allow/Deny engine that governs AD objects. Returns null when no statistics object
    /// exists or the search fails, in which case non-admins are denied the dashboard.
    /// </summary>
    private async Task<LicensingVisibilityProbe?> BuildLicensingProbeAsync(string serviceToken, CancellationToken ct)
    {
        try
        {
            var items = await SearchAsync(
                serviceToken, ManagedObjectStatisticsBaseDn,
                "(objectClass=edsManagedObjectStatisticsData)", "sub",
                new[] { "name", "distinguishedName", "objectClass", SegmentAttributes.EffectiveLinksAttribute }, ct);

            if (items.Count == 0)
            {
                _logger.LogInformation("Licensing visibility probe: no edsManagedObjectStatisticsData object found.");
                return null;
            }

            var probeItem = items[0];
            var probe = new LicensingVisibilityProbe
            {
                EffectiveLinkGuids = SegmentAttributes.EffectiveLinksOf(probeItem).ToList(),
                ObjectClass = SegmentAttributes.ClassOf(probeItem),
                Dn = GetAttr(probeItem, "distinguishedName")
            };

            _logger.LogInformation(
                "Licensing visibility probe: captured 1 statistics object with {LinkCount} effective AT links (class '{Class}').",
                probe.EffectiveLinkGuids.Count, probe.ObjectClass);
            return probe;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Licensing visibility probe failed; Licensing dashboard will be hidden from non-admins.");
            return null;
        }
    }

    /// <summary>
    /// Resolves a user's SID set: their own objectSid plus the group SIDs in tokenGroups.
    /// Throws <see cref="InvalidDataException"/> rather than returning a partial set, because a
    /// missing group could hide a Deny link.
    /// </summary>
    public async Task<UserSidSet> ResolveUserSidSetAsync(string serviceToken, string username, CancellationToken ct = default)
    {
        var result = new UserSidSet { Username = username };

        if (!DirectoryAccountName.TryParse(username, out var account))
        {
            _logger.LogWarning("Cannot resolve SID set for a malformed account name.");
            throw new InvalidDataException("The account name is malformed.");
        }
        var escaped = EscapeLdapValue(account.SearchValue);

        // NOTE: requesting 'tokenGroups' as a SEARCH attribute triggers an AR REST API bug where the
        // search silently returns an empty result set. We therefore resolve in two steps:
        //   1. SEARCH (without tokenGroups) to locate the account and get its objectGUID.
        //   2. GET the single object by GUID with includeAttributes=all to obtain tokenGroups
        //      (includeAttributes=all only works on a single-object GET, not on a search).
        var attrs = new[] { "objectGUID", "objectSid", "objectClass", "sAMAccountName", "userPrincipalName", "distinguishedName", SegmentAttributes.DomainAttribute };

        // The virtual provider is case-sensitive for samAccountName. UPNs are searched intact;
        // DOMAIN\\name searches are matched against the returned NetBIOS domain before using a SID.
        var searchPagesComplete = true;
        var attribute = account.SearchAttribute;
        var users = await SearchAsync(
            serviceToken, DirectoryDn,
            $"(&(objectClass=user)({attribute}={escaped}))", "sub", attrs, ct,
            onIncomplete: () => searchPagesComplete = false);

        if (!account.IsUpn && users.Count == 0)
        {
            users = await SearchAsync(
                serviceToken, DirectoryDn,
                $"(&(objectClass=user)(sAMAccountName={escaped}))", "sub", attrs, ct,
                onIncomplete: () => searchPagesComplete = false);
        }

        if (users.Count == 0)
        {
            users = await SearchAsync(
                serviceToken, DirectoryDn,
                $"({attribute}={escaped})", "sub", attrs, ct,
                onIncomplete: () => searchPagesComplete = false);
        }

        // Match the role resolver's case-insensitive provider fallback.
        if (!account.IsUpn && users.Count == 0 && searchPagesComplete)
            users = await SearchAsync(serviceToken, DirectoryDn,
                $"(&(objectClass=user)(anr={escaped}))", "sub", attrs, ct,
                onIncomplete: () => searchPagesComplete = false);

        var unique = account.TrySelectUnique(users, out var searchHit);
        result.UniqueUserSearchResult = searchPagesComplete && unique;
        if (!result.UniqueUserSearchResult)
        {
            _logger.LogWarning("Cannot resolve SID set for user '{User}' (search='{Search}', base='{Base}'): account search returned {Count} candidates; response complete={Complete}.",
                username, account.SearchValue, DirectoryDn, users.Count, searchPagesComplete);
            throw new InvalidDataException("The directory account could not be uniquely resolved.");
        }

        // Compare identity attributes returned by the membership read before using its group SIDs.
        var ownSid = ReadOptionalAccountSid(searchHit);
        if (ownSid is not null)
            result.Sids.Add(ownSid);

        // Step 2: fetch the full object by GUID with includeAttributes=all to obtain tokenGroups,
        // which cannot be requested via search (AR REST bug). A well-formed response does not by
        // itself establish that the group set is complete or equivalent to the authenticated token.
        var rawGuid = GetAttr(searchHit, "objectGUID");
        if (!HasValidOptionalSingleString(searchHit, "objectGUID")
            || (!string.IsNullOrEmpty(rawGuid) && !Guid.TryParse(rawGuid, out _)))
            throw new InvalidDataException("The directory returned an invalid account objectGUID.");
        var objectGuid = NormalizeGuid(rawGuid);
        if (await GetObjectAllAttributesAsync(serviceToken, objectGuid, ct) is not { } fullObj)
        {
            _logger.LogWarning("Cannot resolve SID set for '{User}': the account object could not be read.", username);
            throw new InvalidDataException("The directory account could not be read, so group membership is unknown.");
        }

        var returnedGuid = GetAttr(fullObj, "objectGUID");
        if (!HasValidOptionalSingleString(fullObj, "objectGUID")
            || (!string.IsNullOrEmpty(returnedGuid)
                && (!Guid.TryParse(returnedGuid, out var actualGuid)
                    || !Guid.TryParse(objectGuid, out var expectedGuid) || actualGuid != expectedGuid)))
            throw new InvalidDataException("The directory returned a mismatched account objectGUID.");
        var returnedSid = ReadOptionalAccountSid(fullObj);
        if (ownSid is not null && returnedSid is not null
            && !string.Equals(ownSid, returnedSid, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The directory returned a mismatched account objectSid.");
        if (ownSid is null)
            result.Sids.Add(returnedSid
                ?? throw new InvalidDataException("The directory returned no objectSid for the account."));

        result.TokenGroupsResponseWellFormed = HasValidSidValues(fullObj, "tokenGroups", allowEmpty: true);
        if (!result.TokenGroupsResponseWellFormed)
        {
            _logger.LogWarning("Cannot resolve SID set for '{User}': tokenGroups is missing or malformed.", username);
            throw new InvalidDataException("The directory returned missing or invalid tokenGroups, so group membership is unknown.");
        }
        var tokenGroupSids = GetMulti(fullObj, "tokenGroups").Select(SidToString).ToList();
        foreach (var sid in tokenGroupSids)
            result.Sids.Add(sid);

        if (HasValidOptionalSingleString(searchHit, "distinguishedName"))
            result.DistinguishedName = GetAttr(searchHit, "distinguishedName");
        await ResolvePrincipalDnsAsync(serviceToken, result, tokenGroupSids, ct);

        _logger.LogInformation("Resolved {Count} SIDs for user '{User}' ({DnCount} principal DNs, complete={Complete}).",
            result.Sids.Count, username, result.PrincipalDns.Count, result.PrincipalDnsComplete);
        return result;
    }

    /// <summary>
    /// Resolves the viewer's DN and the DNs of their token groups, so Active Roles owner placeholders
    /// can be matched against managedBy, manager and secondary-owner references. Failures leave
    /// <see cref="UserSidSet.PrincipalDnsComplete"/> false rather than throwing.
    /// </summary>
    private async Task ResolvePrincipalDnsAsync(string serviceToken, UserSidSet result, IReadOnlyCollection<string> groupSids, CancellationToken ct)
    {
        var complete = result.DistinguishedName.Length > 0;
        if (complete)
            result.PrincipalDns.Add(result.DistinguishedName);
        var viewerDomain = DomainOf(result.DistinguishedName);

        var pending = groupSids.Where(sid => sid.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var resolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var batch in pending.Chunk(20))
        {
            var batchSids = new HashSet<string>(batch, StringComparer.OrdinalIgnoreCase);
            var filter = "(|" + string.Concat(batch.Select(sid => $"(objectSid={EscapeLdapValue(sid)})")) + ")";
            try
            {
                var items = await SearchAsync(
                    serviceToken, DirectoryDn, filter, "sub", new[] { "distinguishedName", "objectSid" }, ct,
                    onIncomplete: () => complete = false);
                foreach (var item in items)
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var sid = SidToString(GetAttr(item, "objectSid"));
                    var dn = GetAttr(item, "distinguishedName");
                    if (dn.Length == 0 || !batchSids.Contains(sid)) continue;
                    // BUILTIN aliases share their SID across domains; only the viewer's own domain's is in the token.
                    if (sid.StartsWith("S-1-5-32-", StringComparison.OrdinalIgnoreCase)
                        && (viewerDomain is null || !string.Equals(DomainOf(dn), viewerDomain, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    result.PrincipalDns.Add(dn);
                    resolved.Add(sid);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                complete = false;
                _logger.LogWarning(ex, "Resolving group DNs for '{User}' failed.", result.Username);
            }
        }

        var unresolved = pending.Count(sid => !resolved.Contains(sid));
        if (unresolved > 0)
        {
            complete = false;
            _logger.LogInformation("{Count} token group SIDs for '{User}' did not resolve to a directory object.", unresolved, result.Username);
        }
        result.PrincipalDnsComplete = complete;
    }

    // The DC= suffix of a DN, or null when it has none.
    private static string? DomainOf(string dn)
    {
        if (dn.StartsWith("DC=", StringComparison.OrdinalIgnoreCase)) return dn;
        var index = dn.IndexOf(",DC=", StringComparison.OrdinalIgnoreCase);
        return index < 0 ? null : dn[(index + 1)..];
    }

    /// <summary>
    /// Fetches a single directory object by its objectGUID with includeAttributes=all. This is the
    /// only reliable way to obtain 'tokenGroups' from the AR REST API — requesting tokenGroups as a
    /// search attribute triggers an API bug that returns an empty result set, and includeAttributes=all
    /// is only honoured on a single-object GET (not on a search). Returns null if not found/failed.
    /// </summary>
    private async Task<JsonElement?> GetObjectAllAttributesAsync(string serviceToken, string? objectGuid, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(objectGuid))
            return null;

        var client = CreateClient(serviceToken);
        var url = $"{BaseUrl}/objects/{Uri.EscapeDataString(objectGuid)}?includeAttributes=all";

        const int maxAttempts = 4;
        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var response = await client.GetAsync(url, ct);
                response.EnsureSuccessStatusCode();
                var body = await response.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(body);

                // The endpoint may return the object directly or wrapped in an 'items' array.
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("The directory returned an invalid account object response.");
                if (doc.RootElement.TryGetProperty("items", out var items))
                {
                    if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() != 1
                        || items[0].ValueKind != JsonValueKind.Object)
                        throw new InvalidDataException("The directory returned an ambiguous account object response.");
                    return items[0].Clone();
                }

                return doc.RootElement.Clone();
            }
            catch (InvalidDataException ex)
            {
                _logger.LogWarning(ex, "Invalid account object response for '{Guid}'.", objectGuid);
                throw;
            }
            catch (Exception ex)
            {
                if (attempt >= maxAttempts)
                {
                    _logger.LogWarning(ex, "Failed to GET object '{Guid}' with includeAttributes=all after {Attempts} attempts.", objectGuid, attempt);
                    return null;
                }
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), ct);
            }
        }
    }

    private async Task<AccessTemplateReadModel?> LoadTemplateReadModelAsync(string serviceToken, string templateDn, CancellationToken ct)
    {
        // Read both the direct list and the effective XML; retry the legacy query if the extended request fails.
        var pagesComplete = true;
        var items = await SearchAsync(
            serviceToken, templateDn, "(objectClass=*)", "base",
            new[] { "name", "edsaATEList", "edsvaEffectiveATEListXML" }, ct, onIncomplete: () => pagesComplete = false);
        var effectiveResponseComplete = pagesComplete;
        if (!pagesComplete)
        {
            _logger.LogWarning("Effective Access Template response for {TemplateDn} was incomplete; retrying the direct permission list.", templateDn);
            pagesComplete = true;
            items = await SearchAsync(
                serviceToken, templateDn, "(objectClass=*)", "base",
                new[] { "name", "edsaATEList" }, ct, onIncomplete: () => pagesComplete = false);
        }
        if (items.Count == 0 || items[0].ValueKind != JsonValueKind.Object)
            return null;

        IReadOnlyList<EffectiveTemplateEntry>? effectiveTemplates = null;
        if (effectiveResponseComplete && items.Count == 1
            && EffectiveAccessTemplateEvidence.TryParse(items[0], templateDn, out var parsedTemplates))
            effectiveTemplates = parsedTemplates;
        else
            _logger.LogWarning("Effective Access Template XML for {TemplateDn} is missing or invalid; delegated visibility cannot be evaluated for matching trustees.", templateDn);

        var hasPermissionList = items[0].TryGetProperty("edsaATEList", out var permissionList)
            && (permissionList.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(permissionList.GetString())
                || permissionList.ValueKind == JsonValueKind.Array
                && permissionList.EnumerateArray().All(value => value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())));
        var effectivePermissionsUnavailable = effectiveTemplates is null;
        if (effectiveTemplates is not null)
        {
            try
            {
                AccessTemplatePermissionValidator.ValidateTemplates(effectiveTemplates);
            }
            catch (InvalidDataException ex)
            {
                effectivePermissionsUnavailable = true;
                _logger.LogWarning(ex, "Effective Access Template permissions for {TemplateDn} contain unsupported entries; delegated visibility cannot be evaluated for matching trustees.", templateDn);
            }
        }
        var model = new AccessTemplateReadModel
        {
            Name = GetAttr(items[0], "name"),
            PermissionListResponseComplete = pagesComplete && items.Count == 1 && hasPermissionList,
            EffectiveTemplates = effectiveTemplates,
            EffectivePermissionsUnavailable = effectivePermissionsUnavailable
        };

        // edsaATEList encodes ACEs in an SDDL-like form, one per bracketed token, e.g.
        //   [A;;LO;;;bf967a9c-...][A;;RP;;;bf967aba-...]
        // Each token splits on ';' into the standard ACE fields:
        //   [0]=AceType (A=Allow, D=Deny)   [1]=Flags   [2]=Rights (access mask mnemonics)
        //   [3]=ObjectType (a specific attribute / property-set / extended-right GUID; empty = all)
        //   [4]=InheritedObjectType (the CLASS the ACE applies to; empty = all classes)
        //
        // Visibility is decided by List Object alone: without it an object is not visible, whatever
        // Read Property rights apply, and a List Object Deny hides it. Effective entries must first pass the stricter syntax check above; that check
        // does not prove complete Active Roles authorization or individual attribute access.
        var permissionValues = effectiveTemplates is null
            ? GetMulti(items[0], "edsaATEList")
            : effectiveTemplates.SelectMany(template => template.PermissionValues);
        var reportedClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ace in permissionValues)
        {
            if (string.IsNullOrEmpty(ace)) continue;

            foreach (var token in SplitAceTokens(ace))
            {
                var fields = token.Split(';');
                if (fields.Length < 3) continue;

                var aceType = fields[0].Trim();
                var isAllow = aceType.Equals("A", StringComparison.OrdinalIgnoreCase)
                              || aceType.Equals("OA", StringComparison.OrdinalIgnoreCase);
                var isDeny = aceType.Equals("D", StringComparison.OrdinalIgnoreCase)
                             || aceType.Equals("OD", StringComparison.OrdinalIgnoreCase);
                if (!isAllow && !isDeny) continue;

                var mask = fields[2].Trim();
                var inheritedType = fields.Length > 4 ? fields[4].Trim().TrimEnd(']').Trim() : string.Empty; // target class

                // A mask may contain rights from several categories. Do not lose a List Object
                // deny merely because the same entry also contains a property or creation right.
                if (!mask.Contains("LO", StringComparison.OrdinalIgnoreCase)) continue;

                // Missing or unknown class fields are not explicitly unscoped ACEs.
                var target = fields.Length <= 4 ? string.Empty
                    : string.IsNullOrWhiteSpace(inheritedType) ? "Any" : ClassNameFromGuid(inheritedType);
                if (string.IsNullOrEmpty(target))
                {
                    if (reportedClasses.Add($"{aceType}|{inheritedType}"))
                        _logger.LogWarning("Access template {TemplateDn} has a missing or unrecognized visibility class {ClassGuid}; {AceType} is handled conservatively.",
                            templateDn, inheritedType, aceType);
                    if (isDeny) model.DenyReadTargets.Add("Any");
                    continue;
                }

                if (isDeny) model.DenyReadTargets.Add(target);
                else model.AllowReadTargets.Add(target);
            }
        }

        return model;
    }

    // Splits an edsaATEList value into individual '[...]' ACE tokens (contents without the brackets).
    private static IEnumerable<string> SplitAceTokens(string ace)
    {
        int start = -1;
        for (var i = 0; i < ace.Length; i++)
        {
            if (ace[i] == '[') start = i + 1;
            else if (ace[i] == ']' && start >= 0)
            {
                yield return ace[start..i];
                start = -1;
            }
        }

        // Fall back to the whole string if it wasn't bracketed.
        if (start == -1 && !ace.Contains('['))
            yield return ace;
    }

    // Well-known AD schema class GUIDs used in edsaATEList inheritedObjectType fields.
    internal static string ClassNameFromGuid(string? guid)
    {
        if (string.IsNullOrWhiteSpace(guid)) return string.Empty;
        return guid.Trim().ToLowerInvariant() switch
        {
            "19195a5a-6da0-11d0-afd3-00c04fd930c9" => "domain",
            "19195a5b-6da0-11d0-afd3-00c04fd930c9" => "domaindns",
            "bf967aba-0de6-11d0-a285-00aa003049e2" => "user",
            "bf967a9c-0de6-11d0-a285-00aa003049e2" => "group",
            "bf967a86-0de6-11d0-a285-00aa003049e2" => "computer",
            "4828cc14-1437-45bc-9b07-ad6f015e5f28" => "inetorgperson",
            "bf967aa8-0de6-11d0-a285-00aa003049e2" => "printqueue",
            "5cb41ed0-0e4c-11d0-a286-00aa003049e2" => "contact",
            "bf967a8b-0de6-11d0-a285-00aa003049e2" => "container",
            "bf967aa5-0de6-11d0-a285-00aa003049e2" => "organizationalunit",
            "89e31c12-8530-11d0-afda-00c04fd930c9" => "foreignsecurityprincipal",
            // Active Roles class from CN=Schema,CN=Application Configuration,CN=Configuration.
            "63b0f323-d477-4ca4-aed8-fce0e626080c" => "edsmanagedunit",
            "63b0f3db-d477-4ca4-aed8-fce0e626080c" => "edsmanagedobjectstatisticsdata",
            _ => string.Empty
        };
    }

    // ---- HTTP + JSON helpers (mirror ActiveRolesService conventions) ----

    private HttpClient CreateClient(string token)
    {
        var client = _httpClientFactory.CreateClient("ActiveRolesApi");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Accept.Clear();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    private async Task<List<JsonElement>> SearchAsync(
        string token, string baseDn, string filter, string scope, IEnumerable<string> attributes, CancellationToken ct,
        [System.Runtime.CompilerServices.CallerMemberName] string queryLabel = "", Action? onIncomplete = null)
    {
        var client = CreateClient(token);
        var query = QueryLogInfo.From(queryLabel, baseDn, filter, scope);
        using var logScope = _logger.BeginScope(query.ToScope());
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var pageSize = _config.CurrentValue.EffectivePageSize;
        _logger.LogInformation(
            "[q:{QueryId}] Query start {QueryLabel}: target={QueryTarget} domain={QueryDomain} types={ObjectTypes} scope={Scope} pageSize={PageSize} filter={Filter}",
            query.QueryId, query.Label, query.Target, query.Domain, query.ObjectTypes, query.Scope, pageSize, query.Filter);
        // Mirror the proven-working ActiveRolesService URL shape: escape only '&' in values and let
        // HttpClient percent-encode spaces. DNs keep their literal '=' and ',' (the AR REST API
        // expects a literal DN in the base parameter). Attributes MUST be repeated
        // (attributes=a&attributes=b), never comma-separated.
        var attrQuery = string.Join("&", attributes.Select(a => $"attributes={EscapeAmp(a)}"));
        var url = $"{BaseUrl}/objects?base={EscapeAmp(baseDn)}&filter={EscapeAmp(filter)}&scope={scope}&pageSize={pageSize}&{attrQuery}";
        var all = new List<JsonElement>();
        var pageNumber = 0;
        var continuationTokens = onIncomplete is null ? null : new HashSet<string>(StringComparer.Ordinal);

        while (url != null)
        {
            ct.ThrowIfCancellationRequested();
            pageNumber++;
            HttpResponseMessage response;
            var pageStopwatch = System.Diagnostics.Stopwatch.StartNew();

            // The AR REST endpoint is intermittently flaky and can transiently fail an otherwise
            // valid request. A permanently-empty SID set silently disables a user's entire view, so
            // retry transient failures a few times before giving up.
            const int maxAttempts = 4;
            var attempt = 0;
            while (true)
            {
                attempt++;
                int? statusCode = null;
                try
                {
                    _logger.LogDebug("[q:{QueryId}] ActiveRoles API request (page {Page}, attempt {Attempt}): {Url}", query.QueryId, pageNumber, attempt, url);
                    response = await client.GetAsync(url, ct);
                    statusCode = (int)response.StatusCode;
                    response.EnsureSuccessStatusCode();
                    break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    var status = statusCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none";
                    if (attempt >= maxAttempts)
                    {
                        _logger.LogWarning(ex,
                            "[q:{QueryId}] Query failed {QueryLabel}: page {Page} HTTP {StatusCode} after {Attempts} attempts, {Total} items, {ElapsedMs} ms (target={QueryTarget} domain={QueryDomain} types={ObjectTypes} filter={Filter})",
                            query.QueryId, query.Label, pageNumber, status, attempt, all.Count, stopwatch.ElapsedMilliseconds, query.Target, query.Domain, query.ObjectTypes, query.Filter);
                        onIncomplete?.Invoke();
                        return all;
                    }

                    _logger.LogWarning(
                        "[q:{QueryId}] Transient failure {QueryLabel}: page {Page} HTTP {StatusCode} (attempt {Attempt}/{Max}): {Error}; retrying.",
                        query.QueryId, query.Label, pageNumber, status, attempt, maxAttempts, ex.Message);
                    await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), ct);
                }
            }

            var body = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);

            var pageItemCount = 0;
            if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                foreach (var item in items.EnumerateArray())
                {
                    all.Add(item.Clone());
                    pageItemCount++;
                }
            else if (onIncomplete is not null)
            {
                _logger.LogWarning("[q:{QueryId}] Query {QueryLabel} returned a page without an items array.", query.QueryId, query.Label);
                onIncomplete();
                return all;
            }

            var hasNextPageValue = doc.RootElement.TryGetProperty("nextPage", out var next);
            var hasNextPage = hasNextPageValue && next.ValueKind == JsonValueKind.String;
            if (onIncomplete is not null && hasNextPageValue && next.ValueKind != JsonValueKind.Null && !hasNextPage)
            {
                _logger.LogWarning("[q:{QueryId}] Query {QueryLabel} returned an invalid continuation token.", query.QueryId, query.Label);
                onIncomplete();
                return all;
            }
            if (onIncomplete is not null && hasNextPage
                && (string.IsNullOrWhiteSpace(next.GetString()) || !continuationTokens!.Add(next.GetString()!)))
            {
                _logger.LogWarning("[q:{QueryId}] Query {QueryLabel} returned an empty or repeated continuation token.", query.QueryId, query.Label);
                onIncomplete();
                return all;
            }
            var pageLevel = hasNextPage || pageNumber > 1 ? LogLevel.Information : LogLevel.Debug;
            _logger.Log(pageLevel,
                "[q:{QueryId}] Page {Page} {QueryLabel}: HTTP {StatusCode}, {PageItems} items, {Total} total, more={HasNext}, {PageMs} ms",
                query.QueryId, pageNumber, query.Label, (int)response.StatusCode, pageItemCount, all.Count, hasNextPage, pageStopwatch.ElapsedMilliseconds);

            // Pagination continuation sends ONLY the nextPage parameter.
            var tokenValue = hasNextPage ? next.GetString() : null;
            url = hasNextPage
                ? $"{BaseUrl}/objects?nextPage={(onIncomplete is null ? tokenValue : Uri.EscapeDataString(tokenValue!))}"
                : null;
        }

        _logger.LogInformation(
            "[q:{QueryId}] Query done {QueryLabel}: {Total} items across {Pages} page(s) in {ElapsedMs} ms (target={QueryTarget} domain={QueryDomain} types={ObjectTypes})",
            query.QueryId, query.Label, all.Count, pageNumber, stopwatch.ElapsedMilliseconds, query.Target, query.Domain, query.ObjectTypes);
        return all;
    }

    private static string GetAttr(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var val)) return string.Empty;
        return val.ValueKind switch
        {
            JsonValueKind.String => val.GetString() ?? string.Empty,
            JsonValueKind.Array => val.EnumerateArray().FirstOrDefault().ValueKind == JsonValueKind.String
                ? val.EnumerateArray().First().GetString() ?? string.Empty
                : string.Empty,
            JsonValueKind.Number => val.ToString(),
            _ => string.Empty
        };
    }

    private static List<string> GetMulti(JsonElement item, string name)
    {
        var list = new List<string>();
        if (!item.TryGetProperty(name, out var val)) return list;
        if (val.ValueKind == JsonValueKind.String)
            list.Add(val.GetString() ?? string.Empty);
        else if (val.ValueKind == JsonValueKind.Array)
            foreach (var e in val.EnumerateArray())
                if (e.ValueKind == JsonValueKind.String)
                    list.Add(e.GetString() ?? string.Empty);
        return list;
    }

    private static bool HasValidOptionalSingleString(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value)) return true;
        if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 1)
            value = value[0];
        if (value.ValueKind != JsonValueKind.String) return false;
        var text = value.GetString();
        return text != null && (text.Length == 0 || !string.IsNullOrWhiteSpace(text));
    }

    private static bool HasValidTrusteeSids(JsonElement item) =>
        HasValidSidValues(item, "edsaTrusteeSID", allowEmpty: false);

    // Only an explicit non-edsACE class is skipped; a missing or malformed objectClass is still
    // validated as a link so the evidence flags stay fail-closed.
    private static bool IsNonLinkObject(JsonElement item)
    {
        if (!item.TryGetProperty("objectClass", out var value)) return false;
        if (value.ValueKind == JsonValueKind.String)
            return !string.Equals(value.GetString(), "edsACE", StringComparison.OrdinalIgnoreCase);
        if (value.ValueKind != JsonValueKind.Array
            || value.GetArrayLength() == 0
            || value.EnumerateArray().Any(c => c.ValueKind != JsonValueKind.String))
            return false;
        return !value.EnumerateArray().Any(c => string.Equals(c.GetString(), "edsACE", StringComparison.OrdinalIgnoreCase));
    }

    private static string? ReadOptionalAccountSid(JsonElement item)
    {
        if (!item.TryGetProperty("objectSid", out var value)) return null;
        if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 1) value = value[0];
        if (value.ValueKind != JsonValueKind.String || !IsValidSid(value.GetString()))
            throw new InvalidDataException("The directory returned an invalid account objectSid.");
        return SidToString(value.GetString()!);
    }

    private static bool HasValidSidValues(JsonElement item, string name, bool allowEmpty)
    {
        if (!item.TryGetProperty(name, out var value)) return false;
        if (value.ValueKind == JsonValueKind.String) return IsValidSid(value.GetString());
        return value.ValueKind == JsonValueKind.Array && (allowEmpty || value.GetArrayLength() > 0)
            && value.EnumerateArray().All(sid => sid.ValueKind == JsonValueKind.String && IsValidSid(sid.GetString()));
    }

    private static bool IsValidSid(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try
        {
            if (LooksLikeSid(raw))
            {
                var sid = new System.Security.Principal.SecurityIdentifier(raw);
                if (!string.Equals(raw, sid.Value, StringComparison.OrdinalIgnoreCase)) return false;
            }
            else
            {
                // AR stores trustee SIDs in a fixed 28-byte field, zero-padding shorter SIDs such as
                // S-1-1-0 or S-1-5-32-545; any non-zero trailing byte is still malformed.
                var bytes = Convert.FromBase64String(raw);
                var sid = new System.Security.Principal.SecurityIdentifier(bytes, 0);
                if (bytes.AsSpan(sid.BinaryLength).ContainsAnyExcept((byte)0)) return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or IndexOutOfRangeException)
        {
            return false;
        }
    }

    private static string? NormalizeGuid(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        return Guid.TryParse(raw, out var g) ? g.ToString() : raw;
    }

    private static bool LooksLikeSid(string value) =>
        value.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Converts an AR REST SID value to canonical S-1-5-... string form. AR returns SIDs either as
    /// a base64-encoded binary blob (e.g. edsaTrusteeSID, and often tokenGroups/objectSid) or, in
    /// some responses, already as an S-1-... string. Handles both; returns empty on failure.
    /// </summary>
    private static string SidToString(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        if (LooksLikeSid(raw)) return raw;

        try
        {
            var bytes = Convert.FromBase64String(raw);
            if (bytes.Length == 0) return string.Empty;
            return new System.Security.Principal.SecurityIdentifier(bytes, 0).Value;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string EscapeAmp(string value) => value.Replace("&", "%26");

    private static string EscapeLdapValue(string value) =>
        value.Replace("\\", "\\5c").Replace("*", "\\2a").Replace("(", "\\28").Replace(")", "\\29").Replace("\0", "\\00");
}

/// <summary>
/// The single per-user visibility gate. An object is visible to a user when at least one Access
/// Template Link effective on it (a) is trusteed to a SID the user holds (own SID or a nested
/// group SID) and (b) links a template that grants List Object on the object's class, with no
/// matching List Object Deny. Read Property rights neither grant nor remove visibility. Every filtered item list — for both totals and drilldowns — flows through this predicate,
/// so Overview totals and all derived KPI counts stay consistent with what the user can actually
/// see. AR admins bypass this entirely (handled by the caller).
/// </summary>
public static class PermissionScope
{
    /// <summary>
    /// Evaluates visibility for a raw AR item that still carries <c>edsvaATLinksEffective</c> and
    /// <c>objectClass</c> (the shape returned by the service-account collection).
    /// </summary>
    public static bool IsVisibleTo(JsonElement element, UserSidSet user, ArPermissionModel model)
        => IsVisibleTo(SegmentAttributes.EffectiveLinksOf(element), SegmentAttributes.ClassOf(element), user, model, DnOf(element));

    /// <summary>Evaluates visibility for a typed item that has been enriched during collection.</summary>
    public static bool IsVisibleTo(IPermissionScoped item, UserSidSet user, ArPermissionModel model)
        => item != null && IsVisibleTo(item.EffectiveLinkGuids, item.ObjectClass, user, model, DnOf(item));

    /// <summary>
    /// Core evaluation over an object's effective link GUIDs, structural class and DN. The DN resolves
    /// the Self trustee and Active Roles owner placeholders; without it they are undeterminable.
    /// A link whose trustee cannot be determined never grants visibility and hides the object when its
    /// template could deny List Object.
    /// </summary>
    public static bool IsVisibleTo(
        IEnumerable<string> effectiveLinkGuids,
        string objectClass,
        UserSidSet user,
        ArPermissionModel model,
        string? objectDn = null)
    {
        if (user == null || model == null || effectiveLinkGuids == null)
            return false;

        var sawDeny = false;
        var sawAllow = false;

        foreach (var guid in effectiveLinkGuids)
        {
            if (!model.LinksByGuid.TryGetValue(guid, out var link))
                throw new InvalidOperationException("Cannot evaluate delegated visibility because an effective Access Template Link is unavailable.");

            // The link must be trusteed to a SID the user holds (direct or via nested groups).
            var match = MatchLink(link, user, model, objectDn);
            if (match == TrusteeMatch.No)
                continue;

            if (match == TrusteeMatch.Unknown)
            {
                if (link.Template is null || link.Template.EffectivePermissionsUnavailable || link.Template.DeniesReadOn(objectClass))
                    sawDeny = true;
                continue;
            }

            if (link.Template is null)
                throw new InvalidOperationException("Cannot evaluate delegated visibility because a matching Access Template is unavailable.");

            if (link.Template.EffectivePermissionsUnavailable)
                throw new InvalidOperationException("Cannot evaluate delegated visibility because effective Access Template permissions are unavailable.");

            if (link.Template.DeniesReadOn(objectClass))
                sawDeny = true;
            else if (link.Template.GrantsReadOn(objectClass))
                sawAllow = true;
        }

        // Deny (from a link the user is trusteed on) wins over any Allow.
        return sawAllow && !sawDeny;
    }

    private enum TrusteeMatch { No, Unknown, Yes }

    private static TrusteeMatch MatchLink(AccessTemplateLinkModel link, UserSidSet user, ArPermissionModel model, string? objectDn)
    {
        var result = TrusteeMatch.No;
        foreach (var sid in link.TrusteeSids)
        {
            var match = MatchTrustee(sid, user, model, objectDn);
            if (match == TrusteeMatch.Yes)
                return match;
            if (match == TrusteeMatch.Unknown)
                result = match;
        }
        return result;
    }

    private static TrusteeMatch MatchTrustee(string sid, UserSidSet user, ArPermissionModel model, string? objectDn)
    {
        if (user.Sids.Contains(sid) || WellKnownTrustees.IsHeldByEveryViewer(sid))
            return TrusteeMatch.Yes;

        if (string.Equals(sid, WellKnownTrustees.Self, StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(objectDn) || string.IsNullOrWhiteSpace(user.DistinguishedName))
                return TrusteeMatch.Unknown;
            return string.Equals(objectDn, user.DistinguishedName, StringComparison.OrdinalIgnoreCase)
                ? TrusteeMatch.Yes
                : TrusteeMatch.No;
        }

        if (WellKnownTrustees.OwnerAttributeOf(sid) is not null)
        {
            var references = model.OwnerReferences?.ReferencesOf(sid, objectDn);
            if (references is null)
                return TrusteeMatch.Unknown;
            foreach (var reference in references)
            {
                if (user.PrincipalDns.Contains(reference))
                    return TrusteeMatch.Yes;
                if (ForeignPrincipalSid(reference) is { } foreignSid
                    && (user.Sids.Contains(foreignSid) || WellKnownTrustees.IsHeldByEveryViewer(foreignSid)))
                    return TrusteeMatch.Yes;
            }
            return references.Count == 0 || user.PrincipalDnsComplete ? TrusteeMatch.No : TrusteeMatch.Unknown;
        }

        return WellKnownTrustees.IsResolvedFromDirectory(sid) ? TrusteeMatch.No : TrusteeMatch.Unknown;
    }

    // The SID named by a CN=<SID>,CN=ForeignSecurityPrincipals,... reference, or null.
    private static string? ForeignPrincipalSid(string dn)
    {
        var parts = dn.Split(',', 3);
        if (parts.Length < 2
            || !parts[0].StartsWith("CN=S-1-", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(parts[1].Trim(), "CN=ForeignSecurityPrincipals", StringComparison.OrdinalIgnoreCase))
            return null;
        return parts[0][3..].Trim();
    }

    private static string DnOf(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty("distinguishedName", out var dn) && dn.ValueKind == JsonValueKind.String
            ? dn.GetString() ?? string.Empty
            : string.Empty;

    /// <summary>Reads the DN of a typed permission-scoped item (property names vary by type).</summary>
    internal static string DnOf(IPermissionScoped item) => item switch
    {
        ADUserAccountDetailInfo u => u.Dn,
        ExpiringUserInfo e => e.Dn,
        ComputerBreakdownInfo c => c.Dn,
        GovernanceKpiInfo k => k.Dn,
        DomainInfo d => d.Dn,
        ServerInfo => string.Empty, // ServerInfo has no DN
        DomainControllerInfo dc => dc.Dn,
        _ => string.Empty
    } ?? string.Empty;

    /// <summary>
    /// Filters a sequence of raw AR items to those visible to <paramref name="user"/>. Returns the
    /// same reference semantics as the input (a materialized list) so callers can both count and
    /// enumerate the drilldown rows from a single projection.
    /// </summary>
    public static List<JsonElement> VisibleItems(
        IEnumerable<JsonElement> items, UserSidSet user, ArPermissionModel model)
        => items == null
            ? new List<JsonElement>()
            : items.Where(i => IsVisibleTo(i, user, model)).ToList();

    /// <summary>Filters a sequence of enriched typed items to those visible to <paramref name="user"/>.</summary>
    public static List<T> VisibleItems<T>(
        IEnumerable<T> items, UserSidSet user, ArPermissionModel model) where T : IPermissionScoped
        => items == null
            ? new List<T>()
            : items.Where(i => IsVisibleTo(i, user, model)).ToList();
}
