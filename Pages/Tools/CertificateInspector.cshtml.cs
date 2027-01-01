using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Services.Certificates;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Pages.Tools;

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
    private readonly IOptionsMonitor<CertificateMonitoringConfig> _certificatesConfig;

    public CertificateInspectorModel(
        ActiveRolesService arService,
        UserSettingsService userSettingsService,
        IOptionsMonitor<ActiveRolesConfig> arConfig,
        IOptionsMonitor<CertificateMonitoringConfig> certificatesConfig,
        CertificateInspector inspector,
        CertificateEndpointStore endpoints,
        CertificateResultStore results,
        CertificateAlertService alerts)
        : base(arService, userSettingsService, arConfig)
    {
        _certificatesConfig = certificatesConfig;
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

    /// <summary>Id of the endpoint being edited in the side sheet; taken from the query/route only.</summary>
    [BindProperty(SupportsGet = true)] public string? EditId { get; set; }

    /// <summary>Opens the side sheet with a new endpoint when true.</summary>
    [BindProperty(SupportsGet = true, Name = "new")] public bool AddNew { get; set; }

    /// <summary>True when the add/edit side sheet should be rendered open.</summary>
    public bool SheetOpen { get; private set; }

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

        if (!CanManageEndpoints)
            return Page();
        if (!string.IsNullOrWhiteSpace(EditId))
        {
            var existing = FindEndpoint(EditId);
            if (existing == null) return RedirectToPage();
            NewEndpoint = existing;
            SheetOpen = true;
        }
        else if (AddNew)
        {
            // Optional prefill (e.g. from the Inspect result).
            var q = Request.Query;
            NewEndpoint = new MonitoredCertificateEndpoint { Host = q["host"].ToString().Trim() };
            if (int.TryParse(q["port"], out var port)) NewEndpoint.Port = port;
            if (Enum.TryParse<CertificateEndpointProtocol>(q["protocol"], out var protocol)) NewEndpoint.Protocol = protocol;
            SheetOpen = true;
        }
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

    public async Task<IActionResult> OnPostSaveEndpointAsync()
    {
        var redirect = await InitializePageAsync();
        if (redirect != null) return redirect;
        if (!CanUseCertificateInspector || !CanManageEndpoints) return Forbid();

        // The id comes from the route only, so a stale form value can never turn "Add" into an overwrite.
        MonitoredCertificateEndpoint? existing = null;
        if (!string.IsNullOrWhiteSpace(EditId))
        {
            existing = FindEndpoint(EditId);
            if (existing == null) return NotFound();
        }
        NewEndpoint.Id = existing?.Id ?? string.Empty;

        EndpointErrors = CertificateEndpointStore.Validate(NewEndpoint).ToList();
        if (EndpointErrors.Count > 0)
        {
            LoadMonitored();
            SheetOpen = true;
            return Page();
        }
        var saved = _endpoints.Save(NewEndpoint);

        // A result for a different host/port/protocol no longer describes this endpoint.
        if (existing != null && (!string.Equals(existing.Host, saved.Host, StringComparison.OrdinalIgnoreCase)
                                 || existing.Port != saved.Port || existing.Protocol != saved.Protocol))
        {
            _results.Prune(_certificatesConfig.CurrentValue.Endpoints
                .Select(e => e.Id)
                .Where(id => !string.Equals(id, saved.Id, StringComparison.OrdinalIgnoreCase)));
        }
        return RedirectToPage();
    }

    public Task<IActionResult> OnPostSetEnabledSelectedAsync(List<string> ids, bool enable) =>
        ManageSelectedAsync(ids, endpoints =>
        {
            foreach (var endpoint in endpoints)
            {
                endpoint.Enabled = enable;
                _endpoints.Save(endpoint);
            }
            return Task.CompletedTask;
        });

    public Task<IActionResult> OnPostDeleteSelectedAsync(List<string> ids) =>
        ManageSelectedAsync(ids, endpoints =>
        {
            foreach (var endpoint in endpoints)
                _endpoints.Delete(endpoint.Id);
            _results.Prune(_certificatesConfig.CurrentValue.Endpoints.Select(e => e.Id));
            return Task.CompletedTask;
        });

    public Task<IActionResult> OnPostCheckSelectedAsync(List<string> ids, CancellationToken ct) =>
        ManageSelectedAsync(ids, async endpoints =>
        {
            var days = Math.Clamp(_certificatesConfig.CurrentValue.WarningDays, 1, 3650);
            var transitions = new List<CertificateStatusTransition>();
            foreach (var endpoint in endpoints)
            {
                var previous = _results.Get(endpoint.Id)?.Result.Status;
                var result = await _inspector.InspectAsync(endpoint.Host, endpoint.Port, endpoint.Protocol, days, ct: ct);
                _results.Set(new CertificateEndpointResult { EndpointId = endpoint.Id, Environment = endpoint.Environment, Result = result });
                transitions.Add(new CertificateStatusTransition(endpoint, previous, result));
            }
            await _alerts.NotifyAsync(transitions, ct);
        });

    private async Task<IActionResult> ManageSelectedAsync(List<string> ids, Func<List<MonitoredCertificateEndpoint>, Task> action)
    {
        var redirect = await InitializePageAsync();
        if (redirect != null) return redirect;
        if (!CanUseCertificateInspector || !CanManageEndpoints) return Forbid();

        var distinct = (ids ?? new()).Where(i => !string.IsNullOrWhiteSpace(i)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (distinct.Count == 0) return BadRequest();
        var endpoints = new List<MonitoredCertificateEndpoint>();
        foreach (var id in distinct)
        {
            var endpoint = FindEndpoint(id);
            if (endpoint == null) return NotFound();
            endpoints.Add(endpoint);
        }
        await action(endpoints);
        return RedirectToPage();
    }

    private MonitoredCertificateEndpoint? FindEndpoint(string id)
    {
        var e = _certificatesConfig.CurrentValue.Endpoints.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        return e == null ? null : new MonitoredCertificateEndpoint
        {
            Id = e.Id, Name = e.Name, Host = e.Host, Port = e.Port, Protocol = e.Protocol, Environment = e.Environment, Enabled = e.Enabled
        };
    }

    private void LoadMonitored()
    {
        var config = _certificatesConfig.CurrentValue;
        MonitorWarningDays = config.WarningDays;
        Monitored = config.Endpoints
            .Where(e => !string.IsNullOrWhiteSpace(e.Id))
            .OrderBy(e => e.Environment, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(e => e.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Select(e => new MonitoredRow(e, _results.Get(e.Id)?.Result))
            .ToList();
    }
}
