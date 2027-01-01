namespace ActiveRoles.Dashboard.Core;

/// <summary>A plain-text email message.</summary>
public sealed record EmailMessage(IReadOnlyList<string> To, string Subject, string Body);

/// <summary>Sends notification emails.</summary>
public interface IEmailSender
{
    /// <summary>True when the SMTP host and From address are configured.</summary>
    bool IsConfigured { get; }

    Task SendAsync(EmailMessage message, CancellationToken ct = default);
}
