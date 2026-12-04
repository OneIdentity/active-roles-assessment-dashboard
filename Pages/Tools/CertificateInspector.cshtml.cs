using ActiveRolesDashboard.Models;
using ActiveRolesDashboard.Services;
using ActiveRolesDashboard.Services.Certificates;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace ActiveRolesDashboard.Pages.Tools;

/// <summary>
/// Certificate Inspector tool: connects to an endpoint and reports the certificate it presents
/// (validity, expiry status, hostname match and chain). Read-only; requires
/// <see cref="DashboardPermission.UseCertificateInspector"/>.
/// </summary>
public class CertificateInspectorModel : DashboardPageModel
{
    private readonly CertificateInspector _inspector;

    public CertificateInspectorModel(
        ActiveRolesService arService,
        UserSettingsService userSettingsService,
        IOptionsMonitor<ActiveRolesConfig> arConfig,
        CertificateInspector inspector)
        : base(arService, userSettingsService, arConfig)
    {
        _inspector = inspector;
    }

    [BindProperty] public string? Host { get; set; }
    [BindProperty] public int Port { get; set; } = 443;
    [BindProperty] public CertificateEndpointProtocol Protocol { get; set; } = CertificateEndpointProtocol.Tls;
    [BindProperty] public int WarningDays { get; set; } = CertificateInspector.DefaultWarningDays;

    public CertificateInspectionResult? Result { get; private set; }

    public override async Task<IActionResult> OnGetAsync([FromQuery] bool cached = false)
    {
        var redirect = await InitializePageAsync();
        if (redirect != null) return redirect;
        if (!CanUseCertificateInspector)
            return Redirect($"{Request.PathBase}/app/");
        return Page();
    }

    public async Task<IActionResult> OnPostInspectAsync(CancellationToken ct)
    {
        var redirect = await InitializePageAsync();
        if (redirect != null) return redirect;
        if (!CanUseCertificateInspector) return Forbid();

        WarningDays = Math.Clamp(WarningDays, 0, 3650);
        Result = await _inspector.InspectAsync((Host ?? string.Empty).Trim(), Port, Protocol, WarningDays, ct: ct);
        return Page();
    }
}
