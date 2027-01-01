namespace ActiveRoles.Dashboard.Models;

/// <summary>
/// Configuration for the background collection service account.
/// </summary>
public class ServiceAccountConfig
{
    /// <summary>Service-account username (e.g. "PROD\\svc_ars") used to acquire an RSTS token for collection.</summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>
    /// The service-account password, stored ENCRYPTED via ASP.NET Core Data Protection.
    /// Decrypted at runtime through <c>IDataProtector</c>. Never store plaintext here.
    /// Use the one-time protect utility to produce this value.
    /// </summary>
    public string ProtectedPassword { get; set; } = string.Empty;
}
