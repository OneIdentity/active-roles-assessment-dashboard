using Microsoft.AspNetCore.DataProtection;

namespace ActiveRoles.Dashboard.Services.Notifications;

/// <summary>
/// Encrypts and decrypts the SMTP password using ASP.NET Core Data Protection. The encrypted value is
/// stored in appsettings under <c>ActiveRoles:Notifications:Smtp:ProtectedPassword</c>.
/// </summary>
public class SmtpSecretProtector
{
    // Stable purpose string; changing it invalidates existing protected values.
    internal const string Purpose = "ActiveRoles.Dashboard.Notifications.Smtp.Password.v1";

    private readonly IDataProtector _protector;

    public SmtpSecretProtector(IDataProtectionProvider provider)
    {
        _protector = provider.CreateProtector(Purpose);
    }

    public string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
            throw new ArgumentException("Secret to protect must not be empty.", nameof(plaintext));
        return _protector.Protect(plaintext);
    }

    public string Unprotect(string protectedPayload)
    {
        if (string.IsNullOrEmpty(protectedPayload))
            throw new InvalidOperationException("The SMTP password is not configured.");
        return _protector.Unprotect(protectedPayload);
    }
}
