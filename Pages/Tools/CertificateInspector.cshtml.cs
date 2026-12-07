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
    private readonly CertificateEndpointStore _endpoints;
    private readonly CertificateResultStore _results;
    private readonly CertificateAlertService _alerts;

    public CertificateInspectorModel(
        ActiveRolesService arService,
        UserSettingsService userSettingsService,
        IOptionsMonitor<ActiveRolesConfig> arConfig,
        CertificateInspector inspector,
        CertificateEndpointStore endpoints,
        CertificateResultStore results,
        CertificateAlertService alerts)
        : base(arService, userSettingsService, arConfig)
    {
        _inspector = inspector;
        _endpoints = endpoints;
        _results = results;
        _alerts = alerts;
    }

    [BindProperty] public string? Host { get; set; }
    [BindProperty] public int Port { get; set; } = 443;
    [BindProperty] public CertificateEndpointProtocol Protocol { get; set; } = CertificateEndpointProtocol.Tls;
    [BindProperty] public int WarningDays { get; set; } = CertificateInspector.DefaultWarningDays;

    [BindProperty] public MonitoredCertificateEndpoint NewEndpoint { get; set; } = new();

    public CertificateInspectionResult? Result { get; private set; }

    public sealed record MonitoredRow(MonitoredCertificateEndpoint Endpoint, CertificateInspectionResult? Latest);

    public List<MonitoredRow> Monitored { get; private set; } = new();
    public int MonitorWarningDays { get; private set; }
    public List<string> EndpointErrors { get; private set; } = new();

    /// <summary>Monitored endpoints are global configuration; changing them requires system settings management.</summary>
    public bool CanManageEndpoints => IsActiveRolesAdmin || CanManageSystemSettings;

    public override async Task<IActionResult> OnGetAsync([FromQuery] bool cached = false)
    {
        var redirect = await InitializePageAsync();
        if (redirect != null) return redirect;
        if (!CanUseCertificateInspector)
            return Redirect($"{Request.PathBase}/app/");
        LoadMonitored();
        return Page();
    }

    public async Task<IActionResult> OnPostInspectAsync(CancellationToken ct)
    {
        var redirect = await InitializePageAsync();
        if (redirect != null) return redirect;
        if (!CanUseCertificateInspector) return Forbid();

        WarningDays = Math.Clamp(WarningDays, 0, 3650);
        Result = await _inspector.InspectAsync((Host ?? string.Empty).Trim(), Port, Protocol, WarningDays, ct: ct);
        NewEndpoint = new MonitoredCertificateEndpoint { Host = (Host ?? string.Empty).Trim(), Port = Port, Protocol = Protocol };
        LoadMonitored();
        return Page();
    }

    public async Task<IActionResult> OnPostAddEndpointAsync()
    {
        var redirect = await InitializePageAsync();
        if (redirect != null) return redirect;
        if (!CanUseCertificateInspector || !CanManageEndpoints) return Forbid();

        NewEndpoint.Id = string.Empty;
        EndpointErrors = CertificateEndpointStore.Validate(NewEndpoint).ToList();
        if (EndpointErrors.Count > 0)
        {
            LoadMonitored();
            return Page();
        }
        _endpoints.Save(NewEndpoint);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostToggleEndpointAsync(string id)
    {
        var redirect = await InitializePageAsync();
        if (redirect != null) return redirect;
        if (!CanUseCertificateInspector || !CanManageEndpoints) return Forbid();

        var endpoint = FindEndpoint(id);
        if (endpoint == null) return NotFound();
        endpoint.Enabled = !endpoint.Enabled;
        _endpoints.Save(endpoint);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteEndpointAsync(string id)
    {
        var redirect = await InitializePageAsync();
        if (redirect != null) return redirect;
        if (!CanUseCertificateInspector || !CanManageEndpoints) return Forbid();

        if (!_endpoints.Delete(id)) return NotFound();
        _results.Prune(ArConfig.CurrentValue.Certificates.Endpoints.Select(e => e.Id));
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostCheckEndpointAsync(string id, CancellationToken ct)
    {
        var redirect = await InitializePageAsync();
        if (redirect != null) return redirect;
        if (!CanUseCertificateInspector || !CanManageEndpoints) return Forbid();

        var endpoint = FindEndpoint(id);
        if (endpoint == null) return NotFound();
        var days = Math.Clamp(ArConfig.CurrentValue.Certificates.WarningDays, 1, 3650);
        var previous = _results.Get(endpoint.Id)?.Result.Status;
        var result = await _inspector.InspectAsync(endpoint.Host, endpoint.Port, endpoint.Protocol, days, ct: ct);
        _results.Set(new CertificateEndpointResult { EndpointId = endpoint.Id, Environment = endpoint.Environment, Result = result });
        await _alerts.NotifyAsync([new CertificateStatusTransition(endpoint, previous, result)], ct);
        return RedirectToPage();
    }

    private MonitoredCertificateEndpoint? FindEndpoint(string id)
    {
        var e = ArConfig.CurrentValue.Certificates.Endpoints.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        return e == null ? null : new MonitoredCertificateEndpoint
        {
            Id = e.Id, Name = e.Name, Host = e.Host, Port = e.Port, Protocol = e.Protocol, Environment = e.Environment, Enabled = e.Enabled
        };
    }

    private void LoadMonitored()
    {
        var config = ArConfig.CurrentValue.Certificates;
        MonitorWarningDays = config.WarningDays;
        Monitored = config.Endpoints
            .Where(e => !string.IsNullOrWhiteSpace(e.Id))
            .OrderBy(e => e.Environment, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(e => e.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Select(e => new MonitoredRow(e, _results.Get(e.Id)?.Result))
            .ToList();
    }
}
