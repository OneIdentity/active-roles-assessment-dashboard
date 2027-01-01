namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Metadata describing a language available in the UI language selector.
/// The flag is a static image under wwwroot/img/flags.
/// </summary>
public class SupportedLanguage
{
    public const string DefaultCode = "en";

    public string Code { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string FlagImage { get; init; } = string.Empty;

    /// <summary>
    /// Languages currently supported by the dashboard.
    /// </summary>
    public static readonly IReadOnlyList<SupportedLanguage> All = new List<SupportedLanguage>
    {
        new() { Code = "en", DisplayName = "English", FlagImage = "img/flags/en.svg" },
        new() { Code = "en-US", DisplayName = "US English", FlagImage = "img/flags/en-US.svg" },
        new() { Code = "fr", DisplayName = "Fran\u00e7ais", FlagImage = "img/flags/fr.svg" },
        new() { Code = "it", DisplayName = "Italiano", FlagImage = "img/flags/it.svg" },
        new() { Code = "es", DisplayName = "Espa\u00f1ol", FlagImage = "img/flags/es.svg" },
        new() { Code = "de", DisplayName = "Deutsch", FlagImage = "img/flags/de.svg" },
        new() { Code = "hu", DisplayName = "Magyar", FlagImage = "img/flags/hu.svg" }
    };
}
