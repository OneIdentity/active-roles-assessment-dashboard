namespace ActiveRoles.Dashboard.Services;

/// <summary>Resolves the existing environment-specific settings file, or the base settings file.</summary>
public static class AppSettingsPath
{
    public static string Resolve(IWebHostEnvironment environment)
    {
        var environmentPath = Path.Combine(environment.ContentRootPath, $"appsettings.{environment.EnvironmentName}.json");
        return File.Exists(environmentPath)
            ? environmentPath
            : Path.Combine(environment.ContentRootPath, "appsettings.json");
    }
}
