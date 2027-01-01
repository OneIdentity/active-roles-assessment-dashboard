using ActiveRoles.Dashboard.Core;

namespace ActiveRoles.Dashboard.Models;

public class UserSettings
{
    public int AutoRefreshMinutes { get; set; }
    public KpiSettings KpiSettings { get; set; } = new();

    /// <summary>
    /// UI language / culture code (e.g. "en"). Defaults to English.
    /// </summary>
    public string Language { get; set; } = SupportedLanguage.DefaultCode;
}
