using System.Globalization;
using System.Resources;

namespace ActiveRolesDashboard.Services;

internal static class AdLdsLocalizer
{
    private static readonly ResourceManager Resources = new("ActiveRolesDashboard.Resources.AdLdsResources", typeof(AdLdsLocalizer).Assembly);

    public static string Text(string key, params object[] arguments)
    {
        var template = Resources.GetString(key, CultureInfo.CurrentUICulture)
            ?? throw new MissingManifestResourceException($"Missing AD LDS resource '{key}'.");
        return string.Format(CultureInfo.CurrentCulture, template, arguments);
    }
}
