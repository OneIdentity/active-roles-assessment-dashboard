using System.Text.Json;
using System.Text.Json.Nodes;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Services;
using Microsoft.AspNetCore.Mvc;

namespace ActiveRoles.Dashboard.Pages;

public partial class SettingsModel
{
    // Email notifications (SMTP). The password is never rendered back to the client.
    [BindProperty] public string SmtpHost { get; set; } = string.Empty;
    [BindProperty] public int SmtpPort { get; set; } = 25;
    [BindProperty] public bool SmtpEnableSsl { get; set; } = true;
    [BindProperty] public string SmtpUsername { get; set; } = string.Empty;
    [BindProperty] public string SmtpPassword { get; set; } = string.Empty;
    [BindProperty] public bool SmtpClearPassword { get; set; }
    [BindProperty] public string SmtpFrom { get; set; } = string.Empty;
    public bool SmtpHasPassword { get; private set; }

    // Certificate alerts
    [BindProperty] public bool CertAlertsEnabled { get; set; }
    [BindProperty] public string CertAlertRecipients { get; set; } = string.Empty;
    [BindProperty] public List<ActiveRoles.Dashboard.Services.Certificates.CertificateStatus> CertAlertStatuses { get; set; } = new();
    public List<string> NotificationErrors { get; private set; } = new();
    public string? TestEmailError { get; private set; }

    public static IReadOnlyList<ActiveRoles.Dashboard.Services.Certificates.CertificateStatus> AlertableStatuses => CertificateAlertConfig.DefaultStatuses;

    private void LoadNotificationSettings(NotificationsConfig notifications, CertificateMonitoringConfig certificates)
    {
        var smtp = notifications.Smtp;
        SmtpHost = smtp.Host;
        SmtpPort = smtp.Port;
        SmtpEnableSsl = smtp.EnableSsl;
        SmtpUsername = smtp.Username;
        SmtpPassword = string.Empty;
        SmtpFrom = smtp.From;
        SmtpHasPassword = !string.IsNullOrEmpty(smtp.ProtectedPassword);

        var alerts = certificates.Alerts;
        CertAlertsEnabled = alerts.Enabled;
        CertAlertRecipients = string.Join("\n", alerts.Recipients);
        CertAlertStatuses = alerts.EffectiveStatuses.ToList();
    }

    /// <summary>Normalizes posted SMTP/alert values; invalid entries are dropped and reported.</summary>
    private void ValidateNotificationSettings()
    {
        SmtpHost = SmtpHost?.Trim() ?? string.Empty;
        SmtpUsername = SmtpUsername?.Trim() ?? string.Empty;
        SmtpFrom = SmtpFrom?.Trim() ?? string.Empty;
        if (SmtpPort < 1 || SmtpPort > 65535)
        {
            NotificationErrors.Add(_localizer["Error_SmtpPortRange"]);
            SmtpPort = _notificationsConfig.CurrentValue.Smtp.Port;
        }
        if (SmtpFrom.Length > 0 && !System.Net.Mail.MailAddress.TryCreate(SmtpFrom, out _))
        {
            NotificationErrors.Add(string.Format(_localizer["Error_InvalidEmail"].Value, SmtpFrom));
            SmtpFrom = _notificationsConfig.CurrentValue.Smtp.From;
        }
        var (valid, invalid) = ActiveRoles.Dashboard.Services.Notifications.SmtpEmailSender.ParseRecipients(CertAlertRecipients);
        foreach (var bad in invalid)
            NotificationErrors.Add(string.Format(_localizer["Error_InvalidEmail"].Value, bad));
        CertAlertRecipients = string.Join("\n", valid);
        CertAlertStatuses = (CertAlertStatuses ?? new()).Where(AlertableStatuses.Contains).Distinct().ToList();
    }

    private void SaveNotificationSettings(JsonObject activeRoles)
    {
        var notifications = activeRoles["Notifications"]?.AsObject();
        if (notifications is null)
        {
            notifications = new JsonObject();
            activeRoles["Notifications"] = notifications;
        }
        var smtp = notifications["Smtp"]?.AsObject();
        if (smtp is null)
        {
            smtp = new JsonObject();
            notifications["Smtp"] = smtp;
        }
        smtp["Host"] = SmtpHost;
        smtp["Port"] = SmtpPort;
        smtp["EnableSsl"] = SmtpEnableSsl;
        smtp["Username"] = SmtpUsername;
        smtp["From"] = SmtpFrom;
        // A blank password keeps the stored one; the explicit clear option removes it.
        if (!string.IsNullOrEmpty(SmtpPassword))
            smtp["ProtectedPassword"] = _smtpProtector.Protect(SmtpPassword);
        else if (SmtpClearPassword)
            smtp["ProtectedPassword"] = "";

        var certificates = activeRoles["Certificates"]?.AsObject();
        if (certificates is null)
        {
            certificates = new JsonObject();
            activeRoles["Certificates"] = certificates;
        }
        certificates["Alerts"] = new JsonObject
        {
            ["Enabled"] = CertAlertsEnabled,
            ["Recipients"] = new JsonArray(SplitPatterns(CertAlertRecipients).Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()),
            ["Statuses"] = new JsonArray(CertAlertStatuses.Select(s => (JsonNode)JsonValue.Create(s.ToString())!).ToArray())
        };
    }

    /// <summary>Sends a test email using the posted (unsaved) SMTP settings to the posted recipients.</summary>
    public async Task<IActionResult> OnPostSendTestEmailAsync(CancellationToken ct)
    {
        await ResolvePermissionsAsync();
        if (!CanManageSystemSettings)
        {
            Message = _localizer["AccessDenied"];
            return Page();
        }

        var postedPassword = SmtpPassword;
        var postedHost = SmtpHost; var postedPort = SmtpPort; var postedSsl = SmtpEnableSsl;
        var postedUser = SmtpUsername; var postedFrom = SmtpFrom; var postedRecipients = CertAlertRecipients;
        var postedClear = SmtpClearPassword; var postedEnabled = CertAlertsEnabled; var postedStatuses = CertAlertStatuses;
        await OnGet();
        SmtpHost = postedHost; SmtpPort = postedPort; SmtpEnableSsl = postedSsl;
        SmtpUsername = postedUser; SmtpFrom = postedFrom; CertAlertRecipients = postedRecipients;
        SmtpPassword = postedPassword; SmtpClearPassword = postedClear;
        CertAlertsEnabled = postedEnabled; CertAlertStatuses = postedStatuses;
        ValidateNotificationSettings();

        // Persist the notification settings so they survive the re-rendered form (which never
        // echoes the password back) and application restarts.
        if (NotificationErrors.Count == 0)
        {
            PersistNotificationSettings();
            SmtpHasPassword = !string.IsNullOrEmpty(postedPassword) || (!postedClear && SmtpHasPassword);
        }

        var stored = _notificationsConfig.CurrentValue.Smtp;
        var smtp = new SmtpConfig
        {
            Host = SmtpHost, Port = SmtpPort, EnableSsl = SmtpEnableSsl, Username = SmtpUsername, From = SmtpFrom,
            ProtectedPassword = string.IsNullOrEmpty(postedPassword) ? stored.ProtectedPassword : _smtpProtector.Protect(postedPassword)
        };
        var recipients = SplitPatterns(CertAlertRecipients).ToList();
        if (NotificationErrors.Count > 0)
            TestEmailError = string.Join(" ", NotificationErrors);
        else if (!smtp.IsConfigured || recipients.Count == 0)
            TestEmailError = _localizer["TestEmail_NotConfigured"];
        else
        {
            try
            {
                await _emailSender.SendAsync(smtp, new ActiveRoles.Dashboard.Core.EmailMessage(recipients,
                    "[Active Roles Dashboard] Test email", "This is a test message from the Active Roles Dashboard notification settings."), ct);
                Message = _localizer["TestEmail_Sent"];
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                TestEmailError = string.Format(_localizer["TestEmail_Failed"].Value, ex.Message);
            }
        }
        return Page();
    }

    private void PersistNotificationSettings()
    {
        var appSettingsPath = AppSettingsPath.Resolve(_env);
        var jsonNode = JsonNode.Parse(System.IO.File.ReadAllText(appSettingsPath), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        var root = jsonNode as JsonObject ?? throw new InvalidDataException($"Settings file '{appSettingsPath}' must contain a JSON object.");
        if (root["ActiveRoles"] is null)
            root["ActiveRoles"] = new JsonObject();
        var activeRoles = root["ActiveRoles"] as JsonObject ?? throw new InvalidDataException($"ActiveRoles in '{appSettingsPath}' must be a JSON object.");
        SaveNotificationSettings(activeRoles);
        System.IO.File.WriteAllText(appSettingsPath, jsonNode.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
        (_configuration as IConfigurationRoot)?.Reload();
    }
}
