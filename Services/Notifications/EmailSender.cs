using System.Net;
using System.Net.Mail;
using ActiveRoles.Dashboard.Models;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Services.Notifications;

/// <summary>A plain-text email message.</summary>
public sealed record EmailMessage(IReadOnlyList<string> To, string Subject, string Body);

/// <summary>Sends notification emails.</summary>
public interface IEmailSender
{
    /// <summary>True when the SMTP host and From address are configured.</summary>
    bool IsConfigured { get; }

    Task SendAsync(EmailMessage message, CancellationToken ct = default);
}

/// <summary>Sends email through the SMTP server configured in <c>ActiveRoles:Notifications:Smtp</c>.</summary>
public sealed class SmtpEmailSender : IEmailSender
{
    private const int TimeoutMilliseconds = 30_000;

    private readonly IOptionsMonitor<ActiveRolesConfig> _config;
    private readonly SmtpSecretProtector _protector;

    public SmtpEmailSender(IOptionsMonitor<ActiveRolesConfig> config, SmtpSecretProtector protector)
    {
        _config = config;
        _protector = protector;
    }

    public bool IsConfigured => _config.CurrentValue.Notifications.Smtp.IsConfigured;

    public Task SendAsync(EmailMessage message, CancellationToken ct = default) =>
        SendAsync(_config.CurrentValue.Notifications.Smtp, message, ct);

    /// <summary>Sends using explicit settings (used by the Settings page test-email action).</summary>
    public async Task SendAsync(SmtpConfig smtp, EmailMessage message, CancellationToken ct = default)
    {
        if (!smtp.IsConfigured)
            throw new InvalidOperationException("SMTP host and From address must be configured.");
        if (message.To.Count == 0)
            throw new InvalidOperationException("At least one recipient is required.");

        using var mail = new MailMessage { From = new MailAddress(smtp.From), Subject = message.Subject, Body = message.Body, IsBodyHtml = false };
        foreach (var to in message.To)
            mail.To.Add(to);

        using var client = new SmtpClient(smtp.Host, smtp.Port)
        {
            EnableSsl = smtp.EnableSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Timeout = TimeoutMilliseconds
        };
        if (!string.IsNullOrWhiteSpace(smtp.Username))
            client.Credentials = new NetworkCredential(smtp.Username,
                string.IsNullOrEmpty(smtp.ProtectedPassword) ? string.Empty : _protector.Unprotect(smtp.ProtectedPassword));
        else
            client.UseDefaultCredentials = false;

        await client.SendMailAsync(mail, ct);
    }

    /// <summary>Splits a recipient list typed as comma/semicolon/newline separated text and validates each address.</summary>
    public static (List<string> Valid, List<string> Invalid) ParseRecipients(string? text)
    {
        var valid = new List<string>();
        var invalid = new List<string>();
        foreach (var raw in (text ?? string.Empty).Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (MailAddress.TryCreate(raw, out var address))
            {
                if (!valid.Contains(address.Address, StringComparer.OrdinalIgnoreCase))
                    valid.Add(address.Address);
            }
            else
                invalid.Add(raw);
        }
        return (valid, invalid);
    }
}
