namespace ActiveRoles.Dashboard.Controllers;

/// <summary>Named chart colour tokens → hex (kept in sync with <c>wwwroot/js/dashboard.js</c>).</summary>
internal static class DashboardChartPalette
{
    private static readonly IReadOnlyDictionary<string, string> Colors =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["blue"] = "#2563eb",
            ["green"] = "#16a34a",
            ["purple"] = "#7c3aed",
            ["teal"] = "#0d9488",
            ["amber"] = "#d97706",
            ["pink"] = "#db2777",
            ["slate"] = "#475569",
            ["red"] = "#dc2626",
            ["orange"] = "#ea580c",
            ["indigo"] = "#4f46e5"
        };

    public const string Fallback = "#94a3b8";

    public static string Resolve(string? token) =>
        !string.IsNullOrEmpty(token) && Colors.TryGetValue(token, out var hex) ? hex : Fallback;
}
