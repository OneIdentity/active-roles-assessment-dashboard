namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Represents the active segment filter for a dashboard (AD domains or Entra tenants).
/// Encodes the invariant agreed for filtering: the effective set is the caller's
/// selection intersected with the currently-available segments; if that intersection
/// is empty (nothing selected, or a stale selection that no longer matches any
/// available segment) it is coerced to "all available". This guarantees a minimum of
/// one effective segment whenever any segment exists, so a dashboard is never empty.
/// The same resolved set drives both live tiles and the per-segment export.
/// </summary>
public readonly struct SegmentSelection
{
    private readonly IReadOnlyCollection<string>? _selected;

    /// <summary>
    /// True when the caller explicitly cleared the selection (an empty set). This is
    /// distinct from an unset selection: an explicit-none selection resolves to zero
    /// segments (hiding the dependent tile / dashboard / export section), whereas an
    /// unset selection resolves to all available segments.
    /// </summary>
    private readonly bool _explicitNone;

    private SegmentSelection(IReadOnlyCollection<string>? selected, bool explicitNone = false)
    {
        _selected = selected;
        _explicitNone = explicitNone;
    }

    /// <summary>A selection that resolves to all available segments (the default when unset).</summary>
    public static SegmentSelection All => new(null);

    /// <summary>A selection that explicitly resolves to no segments.</summary>
    public static SegmentSelection None => new(null, explicitNone: true);

    /// <summary>Creates a selection from an explicit list of segment names (case-insensitive).</summary>
    public static SegmentSelection Of(IEnumerable<string>? selected)
    {
        if (selected == null)
            return All;

        var set = selected
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .ToArray();

        return set.Length == 0 ? All : new SegmentSelection(set);
    }

    /// <summary>
    /// Creates a selection from an explicit list of segment names, preserving an empty
    /// list as an explicit "none" (rather than collapsing it to "all"). Use this for the
    /// user-driven segment filter, where clearing every checkbox means "show nothing".
    /// A null list still means "unset ? all".
    /// </summary>
    public static SegmentSelection ExplicitOf(IEnumerable<string>? selected)
    {
        if (selected == null)
            return All;

        var set = selected
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .ToArray();

        return set.Length == 0 ? None : new SegmentSelection(set);
    }

    /// <summary>
    /// Resolves this selection against the segments actually available. An unset selection
    /// resolves to all available segments; an explicit-none selection resolves to an empty
    /// set; otherwise the selection is intersected with the available segments. Returns a
    /// stable, de-duplicated set preserving the order of <paramref name="available"/>.
    /// </summary>
    public IReadOnlyList<string> Resolve(IEnumerable<string> available)
    {
        var availableList = available?
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? new List<string>();

        if (_explicitNone)
            return new List<string>();

        if (_selected == null || _selected.Count == 0)
            return availableList;

        var selectedSet = new HashSet<string>(_selected, StringComparer.OrdinalIgnoreCase);
        return availableList.Where(selectedSet.Contains).ToList();
    }

    /// <summary>True when no explicit selection is held (i.e. resolves to all available).</summary>
    public bool IsAll => !_explicitNone && (_selected == null || _selected.Count == 0);

    /// <summary>True when the selection was explicitly cleared (i.e. resolves to no segments).</summary>
    public bool IsNone => _explicitNone;
}
