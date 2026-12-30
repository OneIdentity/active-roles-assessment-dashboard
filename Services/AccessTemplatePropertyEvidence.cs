namespace ActiveRolesDashboard.Services;

/// <summary>
/// Evaluates observed List Object and unscoped Read Property entries conservatively. These are not
/// complete authorization decisions and must not be used by themselves to expose collected data.
/// </summary>
public static class AccessTemplatePropertyEvidence
{
    private static readonly HashSet<string> KnownRights = new(StringComparer.OrdinalIgnoreCase)
    {
        "CC", "DC", "LC", "SW", "RP", "WP", "DT", "LO", "CR", "CO", "SD", "RC", "WD", "WO", "MT", "MF"
    };

    public static bool HasObservedReadAllGrant(IEnumerable<string> linkIds, string objectClass, UserSidSet viewer, ArPermissionModel model) =>
        HasObservedGrant(linkIds, objectClass, viewer, model, "RP");

    public static bool HasObservedListObjectGrant(IEnumerable<string> linkIds, string objectClass, UserSidSet viewer, ArPermissionModel model) =>
        HasObservedGrant(linkIds, objectClass, viewer, model, "LO");

    private static bool HasObservedGrant(IEnumerable<string> linkIds, string objectClass, UserSidSet viewer, ArPermissionModel model, string right)
    {
        ArgumentNullException.ThrowIfNull(linkIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(objectClass);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(model);

        var allow = false;
        var deny = false;
        foreach (var id in linkIds)
        {
            if (!model.LinksByGuid.TryGetValue(id, out var link))
                throw new InvalidOperationException("Cannot evaluate property evidence because an effective Access Template Link is unavailable.");
            if (!link.TrusteeSids.Overlaps(viewer.Sids))
                continue;
            if (link.Template?.EffectiveTemplates is not { } templates || link.Template.EffectivePermissionsUnavailable)
                throw new InvalidOperationException("Cannot evaluate property evidence because effective Access Template permissions are unavailable.");

            foreach (var permission in ParseTemplates(templates))
            {
                if (!permission.Rights.Contains(right))
                    continue;

                var className = string.IsNullOrEmpty(permission.Target) ? "Any" : ArPermissionModelService.ClassNameFromGuid(Guid.Parse(permission.Target).ToString());
                if (string.IsNullOrEmpty(className))
                {
                    if (permission.IsDeny) deny = true;
                    continue;
                }
                if (!AccessTemplateReadModel.MatchesTarget(className, objectClass))
                    continue;
                if (permission.IsDeny) deny = true;
                else if (string.IsNullOrEmpty(permission.Property)) allow = true;
            }
        }
        return allow && !deny;
    }

    internal static void ValidateTemplates(IEnumerable<EffectiveTemplateEntry> templates)
    {
        foreach (var _ in ParseTemplates(templates)) { }
    }

    private sealed record Permission(bool IsDeny, HashSet<string> Rights, string Property, string Target);

    private static IEnumerable<Permission> ParseTemplates(IEnumerable<EffectiveTemplateEntry> templates)
    {
        foreach (var entry in templates)
        foreach (var value in entry.PermissionValues)
        foreach (var token in Tokens(value))
        {
            var fields = token.Split(';');
            if (fields.Length != 5 || !string.IsNullOrWhiteSpace(fields[1]))
                throw new InvalidDataException("An Access Template permission has an unsupported evidence format.");
            var type = fields[0].Trim();
            var isAllow = type.Equals("A", StringComparison.OrdinalIgnoreCase) || type.Equals("OA", StringComparison.OrdinalIgnoreCase);
            var isDeny = type.Equals("D", StringComparison.OrdinalIgnoreCase) || type.Equals("OD", StringComparison.OrdinalIgnoreCase);
            if (!isAllow && !isDeny)
                throw new InvalidDataException("An Access Template permission has an unsupported ACE type.");
            var rights = ParseRights(fields[2]);
            var property = fields[3].Trim();
            var target = fields[4].Trim();
            if ((!string.IsNullOrEmpty(property) && !Guid.TryParse(property, out _))
                || (!string.IsNullOrEmpty(target) && !Guid.TryParse(target, out _)))
                throw new InvalidDataException("An Access Template permission has an invalid class or property identifier.");
            if (rights.Contains("LO") && !string.IsNullOrEmpty(property))
                throw new InvalidDataException("A List Object permission has an unsupported object scope.");
            yield return new Permission(isDeny, rights, property, target);
        }
    }

    private static HashSet<string> ParseRights(string mask)
    {
        mask = mask.Trim();
        if (mask.Length == 0 || mask.Length % 2 != 0)
            throw new InvalidDataException("An Access Template permission has an invalid rights mask.");
        var rights = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < mask.Length; i += 2)
        {
            var right = mask.Substring(i, 2);
            if (!KnownRights.Contains(right))
                throw new InvalidDataException("An Access Template permission has an unsupported right.");
            rights.Add(right);
        }
        return rights;
    }

    private static IEnumerable<string> Tokens(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidDataException("An Access Template permission value is empty.");
        var offset = 0;
        while (offset < value.Length)
        {
            while (offset < value.Length && char.IsWhiteSpace(value[offset])) offset++;
            if (offset == value.Length) yield break;
            if (value[offset] != '[')
                throw new InvalidDataException("An Access Template permission value is not bracketed.");
            var end = value.IndexOf(']', offset + 1);
            if (end < 0 || value.AsSpan(offset + 1, end - offset - 1).Contains('['))
                throw new InvalidDataException("An Access Template permission value has invalid brackets.");
            yield return value[(offset + 1)..end];
            offset = end + 1;
        }
    }
}
