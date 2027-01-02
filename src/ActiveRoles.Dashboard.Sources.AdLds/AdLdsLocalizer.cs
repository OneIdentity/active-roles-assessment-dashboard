using System.Globalization;
using System.Resources;

namespace ActiveRoles.Dashboard.Sources.AdLds;

internal static class AdLdsLocalizer
{
    private static readonly ResourceManager Resources = new("ActiveRoles.Dashboard.Resources.AdLdsResources", typeof(AdLdsLocalizer).Assembly);

    public static string Text(string key, params object[] arguments)
    {
        var template = Resources.GetString(key, CultureInfo.CurrentUICulture)
            ?? throw new MissingManifestResourceException($"Missing AD LDS resource '{key}'.");
        return string.Format(CultureInfo.CurrentCulture, template, arguments);
    }
}
