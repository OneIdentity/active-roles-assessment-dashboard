using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;

namespace ActiveRoles.Dashboard.Services;

public sealed record LicensingIdentityResult(bool Available, long? Total, long? Domain, long? Partition,
    long? Entra, long Correlated, long Unresolved, IReadOnlyList<string> Issues, LicensingIdentityDiagnostics? Diagnostics,
    long? ConfirmedMinimum, long? ConservativeEstimate, long? AmbiguousUsers,
    LicensingIdentityClassification? Classification, LicensingExcludedIdentities? ExcludedIdentities);

public sealed record LicensingIdentityClassification(long AdOnly, long TrueHybrid, long CloudOnly,
    long HybridOther, long Ambiguous, long Partition);

public sealed record LicensingExcludedIdentities(long AdTest, long AdManagement, long AdDisabled,
    long EntraTest, long EntraManagement, long EntraDisabled);

public sealed record LicensingReviewUser(string Name, string UserPrincipalName, string Tenant,
    string DistinguishedName, IReadOnlyList<string> Reasons);

public sealed record LicensingDiagnosticUser(string Source, string DistinguishedName);

public sealed record LicensingReviewResult(LicensingIdentityResult Count, IReadOnlyList<LicensingReviewUser>? Users,
    IReadOnlyDictionary<string, IReadOnlyList<LicensingDiagnosticUser>>? DiagnosticDetails);

public sealed class LicensingIdentityDiagnostics
{
    public long AdUsers { get; set; }
    public long EntraUsers { get; set; }
    public long AdUsersWithoutSource { get; set; }
    public long EntraUsersWithoutSource { get; set; }
    public long SourcesWithoutDistinguishedName { get; set; }
    public long NonzeroSourcesWithoutMappedUsers { get; set; }
    public long EntraInvalidObjectIds { get; set; }
    public long EntraEnabledUnknown { get; set; }
    public long EntraSyncMissing { get; set; }
    public long EntraSyncInvalid { get; set; }
    public long EntraSyncMissingWithoutAnchor { get; set; }
    public long EntraSyncedWithoutAnchor { get; set; }
    public long EntraInvalidAnchor { get; set; }
    public long EntraUnmatchedAnchor { get; set; }
    public List<LicensingTenantDiagnostics> Tenants { get; set; } = [];
}

public sealed class LicensingTenantDiagnostics
{
    public string? Name { get; set; }
    public long Users { get; set; }
    public long MissingSyncAndAnchor { get; set; }
    public long SyncedWithoutAnchor { get; set; }
    public long MatchedAnchor { get; set; }
    public long UnmatchedAnchor { get; set; }
}

/// <summary>Licence-only current identity calculation using the Cloud Sync source-anchor convention.</summary>
public static class LicensingIdentityCalculator
{
    private enum ExclusionReason { Test, Management, Disabled }

    private sealed record Account(string? Anchor, bool Included, LicensingTenantDiagnostics? Tenant = null,
        bool MissingSyncState = false, bool PotentiallyIncluded = false, bool KnownCloudOnly = false,
        bool ObservedCloudOnly = false, bool Synced = false, ExclusionReason? Exclusion = null,
        EntraObjectInfo? ReviewSource = null);

    public static LicensingIdentityResult Calculate(DashboardSummary summary, LicensingConfig config) =>
        CalculateCore(summary, config, null);

    /// <summary>Returns user details separately from the aggregate result for authorized drilldowns.</summary>
    public static LicensingReviewResult CalculateReview(DashboardSummary summary, LicensingConfig config)
    {
        var users = new List<LicensingReviewUser>();
        var diagnosticDetails = new Dictionary<string, List<LicensingDiagnosticUser>>(StringComparer.OrdinalIgnoreCase);
        var count = CalculateCore(summary, config, users, diagnosticDetails);
        var details = count.Diagnostics is null
            ? null
            : diagnosticDetails.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<LicensingDiagnosticUser>)pair.Value,
                StringComparer.OrdinalIgnoreCase);
        return new(count, count.AmbiguousUsers is null ? null : users, details);
    }

    private static LicensingIdentityResult CalculateCore(DashboardSummary summary, LicensingConfig config,
        List<LicensingReviewUser>? reviewUsers, Dictionary<string, List<LicensingDiagnosticUser>>? diagnosticDetails = null)
    {
        var issues = new HashSet<string>(StringComparer.Ordinal);
        var identityIssues = new HashSet<string>(StringComparer.Ordinal);
        long? confirmedMinimum = null, conservativeEstimate = null, ambiguousUsers = null;
        LicensingIdentityClassification? classification = null;
        LicensingExcludedIdentities? excludedIdentities = null;
        LicensingIdentityDiagnostics? diagnostics = null;
        var projection = LicensingSourceExclusions.Project(summary.ManagedObjectStatistics, config.ExcludedSources);
        foreach (var issue in projection.Issues) issues.Add(issue);
        if (summary.LicensingScopeError is not null) issues.Add(summary.LicensingScopeError);
        if (summary.ADUserAccounts.Error is not null) issues.Add("AD user collection is unavailable.");
        if (summary.EntraTotals.Error is not null) issues.Add("Entra collection is unavailable.");
        var userCollection = summary.EntraTotals.ByObjectType.FirstOrDefault(c => c.ObjectType == EntraObjectType.User);
        if (userCollection is null || userCollection.Error is not null)
            issues.Add("Entra user collection is unavailable; rebuild the cache.");
        if (summary.ADUserAccounts.TotalCount != summary.ADUserAccounts.Items.Count
            || userCollection is not null && userCollection.TotalCount != summary.EntraTotals.Items.Count(i => i.ObjectType == EntraObjectType.User))
            issues.Add("User collection is incomplete.");
        if (issues.Count > 0) return Result(0, 0, 0, 0, 0);

        var latest = summary.ManagedObjectStatistics.DataPoints.OrderBy(p => p.RunTime).Last();
        var domains = latest.Items.Where(i => i.Category.Equals("Domain", StringComparison.OrdinalIgnoreCase)).ToList();
        var tenants = latest.Items.Where(i => i.Category.Equals("Azure", StringComparison.OrdinalIgnoreCase)).ToList();
        var discoveredTenants = summary.EntraTotals.Tenants
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .GroupBy(name => name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tenantSources = tenants
            .Where(source => !string.IsNullOrWhiteSpace(source.DisplayName))
            .GroupBy(source => source.DisplayName.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1 && discoveredTenants.Contains(group.Key))
            .Where(group => TenantConfigurationName(group.Single().DistinguishedName)
                .Equals(group.Key, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);
        diagnostics = new LicensingIdentityDiagnostics
        {
            AdUsers = summary.ADUserAccounts.Items.Count,
            EntraUsers = userCollection!.TotalCount,
            SourcesWithoutDistinguishedName = domains.Concat(tenants).LongCount(s => string.IsNullOrWhiteSpace(s.DistinguishedName))
        };
        foreach (var source in domains.Concat(tenants).Where(source => string.IsNullOrWhiteSpace(source.DistinguishedName)))
            AddDiagnostic("LicensingDiagMissingDn", SourceName(source.DisplayName, source.Category), source.DistinguishedName);
        if (summary.ADUserAccounts.Items.Count == 0 && domains.Any(s => s.Count > 0)
            || userCollection!.TotalCount == 0 && tenants.Any(s => s.CloudOnlyCount > 0 || s.HybridCount > 0))
        {
            issues.Add("The current user inventory is empty despite nonzero source statistics; rebuild the cache.");
            diagnostics = null;
            return Result(0, 0, 0, 0, 0);
        }
        var excluded = projection.Sources.Where(s => s.Excluded).Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var managementLinks = summary.ExcludeFromManagementLinkDns.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ad = new List<Account>();
        var cloud = new List<Account>();
        var tenantDiagnostics = new Dictionary<string, LicensingTenantDiagnostics>(StringComparer.OrdinalIgnoreCase);
        LicensingTenantDiagnostics? unmappedTenantDiagnostics = null;
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var collectedSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long unresolved = 0;

        bool Production(ManagedObjectItem? source)
        {
            if (source is null)
            {
                issues.Add("A user's source cannot be matched uniquely to the statistics inventory.");
                return false;
            }
            LicensingSourceExclusions.TryKey(source.Category, source.SourceGuid, out var key);
            collectedSources.Add(key);
            return !excluded.Contains(key);
        }
        bool Managed(JsonElement raw) => !SegmentAttributes.MultiAttrOf(raw, "edsvaAPOLinksEffective")
            .Any(link => managementLinks.Contains(link.Trim()));
        void AddDiagnostic(string key, string source, string distinguishedName)
        {
            if (diagnosticDetails is null) return;
            if (!diagnosticDetails.TryGetValue(key, out var records))
                diagnosticDetails.Add(key, records = []);
            records.Add(new(source, distinguishedName));
        }
        static string SourceName(string? preferred, string? fallback) =>
            !string.IsNullOrWhiteSpace(preferred) ? preferred
            : !string.IsNullOrWhiteSpace(fallback) ? fallback
            : "Unmapped source";

        foreach (var raw in summary.ADUserAccounts.Items)
        {
            var dn = SegmentAttributes.AttrOf(raw, "distinguishedName");
            var source = FindSource(dn, domains);
            var sourceName = SourceName(source?.DisplayName, null);
            AddDiagnostic("LicensingDiagAdUsers", sourceName, dn);
            if (source is null)
            {
                diagnostics.AdUsersWithoutSource++;
                AddDiagnostic("LicensingDiagAdSource", sourceName, dn);
            }
            var production = Production(source);
            if (!Guid.TryParse(SegmentAttributes.AttrOf(raw, "objectGUID"), out var id) || id == Guid.Empty)
            {
                issues.Add("An AD user has a missing or invalid object GUID.");
                continue;
            }
            if (!ids.Add($"AD:{id:D}")) issues.Add("Duplicate AD user identifiers were collected.");
            if (!int.TryParse(SegmentAttributes.AttrOf(raw, "userAccountControl"), out var flags))
                issues.Add("An AD user's enabled state is unavailable.");
            var consistency = OptionalAnchor(raw, "ms-DS-ConsistencyGuid");
            var anchor = string.IsNullOrWhiteSpace(consistency) ? Convert.ToBase64String(id.ToByteArray()) : BinaryAnchor(consistency);
            if (anchor is null) issues.Add("An AD source anchor has an unsupported or invalid representation.");
            var managed = Managed(raw);
            ExclusionReason? reason = !production ? ExclusionReason.Test : !managed ? ExclusionReason.Management
                : (flags & 2) != 0 ? ExclusionReason.Disabled : null;
            ad.Add(new(anchor, reason is null, Exclusion: reason));
        }

        foreach (var user in summary.EntraTotals.Items.Where(i => i.ObjectType == EntraObjectType.User))
        {
            var source = !string.IsNullOrWhiteSpace(user.Tenant)
                && tenantSources.TryGetValue(user.Tenant.Trim(), out var matchedTenant) ? matchedTenant : null;
            var sourceName = SourceName(source?.DisplayName, user.Tenant);
            AddDiagnostic("LicensingDiagEntraUsers", sourceName, user.Dn);
            if (source is null)
            {
                diagnostics.EntraUsersWithoutSource++;
                AddDiagnostic("LicensingDiagEntraSource", sourceName, user.Dn);
            }
            LicensingTenantDiagnostics tenantDiagnostic;
            if (source is null)
            {
                tenantDiagnostic = unmappedTenantDiagnostics ??= new LicensingTenantDiagnostics();
                if (tenantDiagnostic.Users == 0) diagnostics.Tenants.Add(tenantDiagnostic);
            }
            else if (tenantDiagnostics.TryGetValue(source.SourceGuid, out var existingTenant))
            {
                tenantDiagnostic = existingTenant;
            }
            else
            {
                tenantDiagnostic = new LicensingTenantDiagnostics { Name = source.DisplayName };
                tenantDiagnostics.Add(source.SourceGuid, tenantDiagnostic);
                diagnostics.Tenants.Add(tenantDiagnostic);
            }
            tenantDiagnostic.Users++;
            var production = Production(source);
            var raw = user.Raw;
            var enabled = Boolean(SegmentAttributes.AttrOf(raw, "edsaAzureUserAccountEnabled"));
            if (enabled is null) AddDiagnostic("LicensingDiagEnabled", sourceName, user.Dn);
            var managed = Managed(raw);
            var potentiallyIncluded = production && managed && enabled != false;
            ExclusionReason? reason = !production ? ExclusionReason.Test : !managed ? ExclusionReason.Management
                : enabled == false ? ExclusionReason.Disabled : null;
            var syncValue = OptionalAnchor(raw, "edsvaOnPremisesSyncEnabled");
            var synced = Boolean(syncValue);
            if (enabled is null) diagnostics.EntraEnabledUnknown++;
            if (synced is null)
            {
                if (string.IsNullOrWhiteSpace(syncValue)) diagnostics.EntraSyncMissing++;
                else
                {
                    diagnostics.EntraSyncInvalid++;
                    AddDiagnostic("LicensingDiagSyncInvalid", sourceName, user.Dn);
                }
            }
            if (potentiallyIncluded && (enabled is null || synced is null && !string.IsNullOrWhiteSpace(syncValue)))
                identityIssues.Add("A potentially eligible Entra user's enabled or synchronization state is unavailable.");
            var immutable = OptionalAnchor(raw, "edsvaAzureOnPremImmutabaleId");
            var anchor = string.IsNullOrWhiteSpace(immutable) ? null : Base64Anchor(immutable);
            if (synced is null && string.IsNullOrWhiteSpace(syncValue) && string.IsNullOrWhiteSpace(immutable))
            {
                diagnostics.EntraSyncMissingWithoutAnchor++;
                tenantDiagnostic.MissingSyncAndAnchor++;
                AddDiagnostic("LicensingDiagSyncAnchorMissing", sourceName, user.Dn);
            }
            if (synced == true && string.IsNullOrWhiteSpace(immutable))
            {
                diagnostics.EntraSyncedWithoutAnchor++;
                tenantDiagnostic.SyncedWithoutAnchor++;
                AddDiagnostic("LicensingDiagSyncedNoAnchor", sourceName, user.Dn);
            }
            if (!string.IsNullOrWhiteSpace(immutable) && anchor is null)
            {
                diagnostics.EntraInvalidAnchor++;
                AddDiagnostic("LicensingDiagInvalidAnchor", sourceName, user.Dn);
            }
            if (potentiallyIncluded && (synced == true || !string.IsNullOrWhiteSpace(immutable)) && anchor is null)
            {
                unresolved++;
                identityIssues.Add("A potentially eligible Entra user's immutable ID is missing or invalid.");
            }
            if (!Guid.TryParse(SegmentAttributes.AttrOf(raw, "edsvaAzureObjectId"), out var id) || id == Guid.Empty)
            {
                diagnostics.EntraInvalidObjectIds++;
                AddDiagnostic("LicensingDiagInvalidId", sourceName, user.Dn);
                issues.Add("An Entra user has a missing or invalid object ID; rebuild the cache.");
                continue;
            }
            if (!ids.Add($"Entra:{source?.SourceGuid}:{id:D}")) issues.Add("Duplicate Entra user identifiers were collected.");
            // An immutable ID can remain after synchronization stops; the flag alone cannot rule out overlap.
            cloud.Add(new(anchor, potentiallyIncluded && enabled == true, tenantDiagnostic,
                synced is null && string.IsNullOrWhiteSpace(syncValue), potentiallyIncluded,
                synced == false && string.IsNullOrWhiteSpace(immutable),
                (synced == false || synced is null && string.IsNullOrWhiteSpace(syncValue)) && string.IsNullOrWhiteSpace(immutable),
                synced == true, reason, reviewUsers is null ? null : user));
        }

        foreach (var source in domains.Where(s => s.Count > 0).Concat(tenants.Where(s => s.CloudOnlyCount > 0 || s.HybridCount > 0)))
        {
            LicensingSourceExclusions.TryKey(source.Category, source.SourceGuid, out var key);
            if (!collectedSources.Contains(key))
            {
                diagnostics.NonzeroSourcesWithoutMappedUsers++;
                AddDiagnostic("LicensingDiagUnmapped", SourceName(source.DisplayName, source.Category), source.DistinguishedName);
                issues.Add("A source with nonzero statistics has no mapped users. Source mapping or collection may be incomplete, or statistics may differ from the current inventory.");
            }
        }

        var adByAnchor = ad.Where(a => a.Anchor is not null).GroupBy(a => a.Anchor!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var cloudByAnchor = cloud.Where(a => a.Anchor is not null).GroupBy(a => a.Anchor!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        foreach (var group in adByAnchor.Values.Concat(cloudByAnchor.Values).Where(g => g.Count > 1))
        {
            unresolved += group.Count;
            issues.Add("Duplicate source anchors make identity correlation ambiguous.");
        }
        long domainCount = ad.LongCount(a => a.Included);
        long entraCount = 0;
        long confirmedAdditional = 0;
        long estimatedAdditional = 0;
        long ambiguous = 0;
        long correlated = 0;
        long cloudOnly = 0, hybridOther = 0, unclassified = 0;
        foreach (var user in cloud)
        {
            Account? linked = null;
            if (user.Anchor is not null)
            {
                if (adByAnchor.TryGetValue(user.Anchor, out var matches) && matches.Count == 1)
                {
                    linked = matches[0];
                    user.Tenant!.MatchedAnchor++;
                    if (user.ReviewSource is { } matchedUser)
                        AddDiagnostic("LicensingDiagMatchedAnchor", SourceName(user.Tenant.Name, matchedUser.Tenant), matchedUser.Dn);
                }
                else if (!adByAnchor.ContainsKey(user.Anchor))
                {
                    diagnostics.EntraUnmatchedAnchor++;
                    user.Tenant!.UnmatchedAnchor++;
                    if (user.ReviewSource is { } unmatchedUser)
                        AddDiagnostic("LicensingDiagUnmatched", SourceName(user.Tenant.Name, unmatchedUser.Tenant), unmatchedUser.Dn);
                    if (user.Included)
                    {
                        unresolved++;
                        identityIssues.Add("An eligible Entra user's immutable ID has no collected AD counterpart.");
                    }
                }
            }
            if (user.PotentiallyIncluded && linked?.Included != true)
            {
                estimatedAdditional++;
                if (user.Included && (linked is not null || user.KnownCloudOnly)) confirmedAdditional++;
                else
                {
                    ambiguous++;
                    if (reviewUsers is not null)
                    {
                        var source = user.ReviewSource!;
                        var sync = OptionalAnchor(source.Raw, "edsvaOnPremisesSyncEnabled");
                        var immutable = OptionalAnchor(source.Raw, "edsvaAzureOnPremImmutabaleId");
                        var reasons = new List<string>();
                        if (!user.Included) reasons.Add("Enabled state is unknown");
                        if (Boolean(sync) is null && (!string.IsNullOrWhiteSpace(sync) || linked is null))
                            reasons.Add(string.IsNullOrWhiteSpace(sync)
                                ? "Synchronization state is missing" : "Synchronization state is invalid");
                        if (linked is null && !user.KnownCloudOnly)
                        {
                            if (string.IsNullOrWhiteSpace(immutable)) reasons.Add("Immutable ID is missing");
                            else if (user.Anchor is null) reasons.Add("Immutable ID is invalid");
                            else reasons.Add("No collected AD anchor match");
                        }
                        reviewUsers.Add(new(source.Name, SegmentAttributes.AttrOf(source.Raw, "edsaAzureUserPrincipalName"),
                            source.Tenant, source.Dn, reasons));
                    }
                }
                if (!user.Included) unclassified++;
                else if (linked is not null) hybridOther++;
                else if (user.ObservedCloudOnly) cloudOnly++;
                else if (user.Synced && user.Anchor is not null && !adByAnchor.ContainsKey(user.Anchor)) hybridOther++;
                else unclassified++;
            }
            if (!user.Included) continue;
            if (user.MissingSyncState && linked is null)
                identityIssues.Add("An eligible Entra user's synchronization state is unavailable and has no verified AD match.");
            if (linked?.Included == true) correlated++;
            else entraCount++;
        }
        var partitionCount = projection.Totals(false)!.Partition;
        if (issues.Count == 0)
        {
            confirmedMinimum = domainCount + partitionCount + confirmedAdditional;
            conservativeEstimate = domainCount + partitionCount + estimatedAdditional;
            ambiguousUsers = ambiguous;
            classification = new(domainCount - correlated, correlated, cloudOnly, hybridOther, unclassified, partitionCount);

            var excludedAd = ad.Where(account => account.Exclusion is not null
                && (account.Anchor is null || !cloudByAnchor.TryGetValue(account.Anchor, out var matches)
                    || !matches[0].PotentiallyIncluded)).ToList();
            var excludedCloud = cloud.Where(account => account.Exclusion is not null
                && (account.Anchor is null || !adByAnchor.ContainsKey(account.Anchor))).ToList();
            excludedIdentities = new(
                excludedAd.LongCount(a => a.Exclusion == ExclusionReason.Test),
                excludedAd.LongCount(a => a.Exclusion == ExclusionReason.Management),
                excludedAd.LongCount(a => a.Exclusion == ExclusionReason.Disabled),
                excludedCloud.LongCount(a => a.Exclusion == ExclusionReason.Test),
                excludedCloud.LongCount(a => a.Exclusion == ExclusionReason.Management),
                excludedCloud.LongCount(a => a.Exclusion == ExclusionReason.Disabled));
        }
        return Result(domainCount, partitionCount, entraCount, correlated, unresolved);

        LicensingIdentityResult Result(long domain, long partition, long entra, long correlated, long unresolvedCount)
        {
            var available = issues.Count == 0 && identityIssues.Count == 0;
            return new(available, available ? domain + partition + entra : null,
                available ? domain : null, available ? partition : null, available ? entra : null,
                correlated, unresolvedCount, issues.Concat(identityIssues).Order(StringComparer.Ordinal).ToList(), diagnostics,
                confirmedMinimum, conservativeEstimate, ambiguousUsers, classification, excludedIdentities);
        }
    }

    private static string TenantConfigurationName(string dn)
    {
        if (string.IsNullOrWhiteSpace(dn)) return string.Empty;
        var comma = dn.IndexOf(',');
        if (comma < 0) return string.Empty;
        var rdn = dn[..comma].Trim();
        return rdn.StartsWith("CN=", StringComparison.OrdinalIgnoreCase) ? rdn[3..].Trim() : string.Empty;
    }

    private static ManagedObjectItem? FindSource(string dn, IEnumerable<ManagedObjectItem> sources)
    {
        var matches = sources.Where(s => IsWithin(dn, s.DistinguishedName))
            .OrderByDescending(s => s.DistinguishedName.Length).Take(2).ToArray();
        return matches.Length > 0 && (matches.Length == 1 || matches[0].DistinguishedName.Length != matches[1].DistinguishedName.Length)
            ? matches[0] : null;
    }

    private static bool IsWithin(string dn, string sourceDn) => !string.IsNullOrWhiteSpace(sourceDn)
        && (dn.Equals(sourceDn, StringComparison.OrdinalIgnoreCase) || dn.EndsWith("," + sourceDn, StringComparison.OrdinalIgnoreCase));

    private static bool? Boolean(string value) => value.Trim().ToUpperInvariant() switch
    {
        "TRUE" or "1" => true,
        "FALSE" or "0" => false,
        _ => null
    };

    private static string OptionalAnchor(JsonElement raw, string attribute)
    {
        if (raw.ValueKind != JsonValueKind.Object) return string.Empty;
        if (!raw.TryGetProperty(attribute, out var value)
            && !(raw.TryGetProperty("attributes", out var attributes) && attributes.ValueKind == JsonValueKind.Object
                && attributes.TryGetProperty(attribute, out value))) return string.Empty;
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            || value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 0) return string.Empty;
        return SegmentAttributes.AttrOf(raw, attribute);
    }

    private static string? BinaryAnchor(string value)
    {
        if (Guid.TryParse(value, out var guid)) return guid == Guid.Empty ? null : Convert.ToBase64String(guid.ToByteArray());
        if (value.TrimStart().StartsWith('['))
        {
            try
            {
                using var document = JsonDocument.Parse(value);
                var bytes = new List<byte>();
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Number || !item.TryGetByte(out var b)) return null;
                    bytes.Add(b);
                }
                return bytes.Count == 16 && bytes.Any(b => b != 0) ? Convert.ToBase64String(bytes.ToArray()) : null;
            }
            catch (JsonException) { return null; }
        }
        return Base64Anchor(value);
    }

    private static string? Base64Anchor(string value)
    {
        Span<byte> bytes = stackalloc byte[16];
        if (!Convert.TryFromBase64String(value, bytes, out var length) || length != 16) return null;
        foreach (var b in bytes)
            if (b != 0) return Convert.ToBase64String(bytes);
        return null;
    }
}
