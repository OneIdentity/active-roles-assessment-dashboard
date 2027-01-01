namespace ActiveRoles.Dashboard.Models;

public class ScriptModuleSummary
{
    public int TotalCount { get; set; }
    public List<ScriptModuleInfo> Items { get; set; } = new();

    /// <summary>Per-language counts, keyed by the human-readable language name.</summary>
    public Dictionary<string, int> LanguageBreakdown { get; set; } = new();
    public string? Error { get; set; }
}

public class ScriptModuleInfo
{
    public string Name { get; set; } = string.Empty;
    public string Dn { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;

    /// <summary>True when the module is an Active Roles system/predefined script
    /// (edsaSystemObject=TRUE and edsaIsPredefined=TRUE).</summary>
    public bool IsSystem { get; set; }
}
