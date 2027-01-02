using ActiveRoles.Dashboard.Assessments;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Services.Certificates;

namespace ActiveRoles.Dashboard.Controllers;

public partial class DashboardController
{
    private const string CertificatesKey = "Certificates";
    private static string CertificatesTitle => ToolCatalog.Localize("Dashboard_Certificates", "Certificates");

    /// <summary>The Certificates tab is shown to Certificate Inspector users once at least one endpoint is monitored.</summary>
    private bool CanViewCertificates(DashboardAccess access) =>
        RolePermissionRegistry.CanUseCertificateInspector(access.Permissions, access.IsActiveRolesAdmin)
        && _certificatesConfig.CurrentValue.Endpoints.Any(e => !string.IsNullOrWhiteSpace(e.Id));

    private CertificatesView BuildCertificates()
    {
        var config = _certificatesConfig.CurrentValue;
        var view = new CertificatesView { WarningDays = config.WarningDays };
        foreach (var endpoint in config.Endpoints.Where(e => !string.IsNullOrWhiteSpace(e.Id)))
        {
            var result = _certificateResults.Get(endpoint.Id)?.Result;
            var row = new CertificateRow
            {
                Id = endpoint.Id,
                Name = endpoint.DisplayName,
                Environment = endpoint.Environment ?? string.Empty,
                Host = endpoint.Host,
                Port = endpoint.Port,
                Protocol = endpoint.Protocol.ToString(),
                Enabled = endpoint.Enabled,
                Status = result?.Status.ToString() ?? "NotChecked"
            };
            if (result is not null)
            {
                row.Subject = result.Subject;
                row.Issuer = result.Issuer;
                row.NotAfterUtc = result.NotAfterUtc;
                row.DaysRemaining = result.DaysRemaining;
                row.Error = result.Error;
                row.CheckedAtUtc = result.CheckedAtUtc;
                if (result.Subject is not null)
                {
                    row.HostnameMatches = result.HostnameMatches;
                    row.SelfSigned = result.SelfSigned;
                    row.ChainErrorCount = result.ChainErrors.Count;
                }
            }
            view.Endpoints.Add(row);
        }

        view.Endpoints = view.Endpoints
            .OrderBy(r => StatusRank(r.Status))
            .ThenBy(r => r.DaysRemaining ?? int.MaxValue)
            .ThenBy(r => r.Environment, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var active = view.Endpoints.Where(r => r.Enabled).ToList();
        view.Total = active.Count;
        view.Ok = active.Count(r => r.Status == nameof(CertificateStatus.Ok));
        view.Expiring = active.Count(r => r.Status == nameof(CertificateStatus.Expiring));
        view.Expired = active.Count(r => r.Status == nameof(CertificateStatus.Expired));
        view.NotYetValid = active.Count(r => r.Status == nameof(CertificateStatus.NotYetValid));
        view.Unreachable = active.Count(r => r.Status == nameof(CertificateStatus.Error));
        view.NotChecked = active.Count(r => r.Status == "NotChecked");
        view.TrustIssues = active.Count(r => r.HostnameMatches == false || r.SelfSigned == true || r.ChainErrorCount > 0);
        view.Kpis =
        [
            CertificateKpi("CertificatesMonitored", "Monitored endpoints", view.Total, false),
            CertificateKpi("CertificatesValid", "Valid", view.Ok, false),
            CertificateKpi("CertificatesExpiring", "Expiring", view.Expiring, true),
            CertificateKpi("CertificatesExpired", "Expired", view.Expired, true),
            CertificateKpi("CertificatesNotYetValid", "Not yet valid", view.NotYetValid, true),
            CertificateKpi("CertificatesUnreachable", "Unreachable", view.Unreachable, true),
            CertificateKpi("CertificatesTrustIssues", "Trust issues", view.TrustIssues, true),
            CertificateKpi("CertificatesNotChecked", "Not checked", view.NotChecked, false),
        ];
        return view;
    }

    private ViewKpi CertificateKpi(string key, string label, int count, bool isRisk)
    {
        ResolvedKpiThresholds? thresholds = KpiThresholdDefaults.BuiltIn.TryGetValue(key, out var builtIn)
            ? _thresholds.Resolve(key, builtIn, null)
            : _thresholds.GetConfigured(key) is { } configured
                ? KpiThresholdService.Resolve(configured, key, new ResolvedKpiThresholds(1, 1), null)
                : null;
        return new ViewKpi
        {
            Key = key,
            Label = ToolCatalog.Localize($"Kpi_{key}", label),
            Count = count,
            SectionId = "cert-endpoints-title",
            IsRisk = isRisk,
            Severity = thresholds is { } t ? KpiThresholdService.LevelFor(count, t).ToString().ToLowerInvariant() : null,
            WarnThreshold = thresholds?.Medium,
            FailThreshold = thresholds?.High
        };
    }

    private static int StatusRank(string status) => status switch
    {
        nameof(CertificateStatus.Expired) => 0,
        nameof(CertificateStatus.Error) => 1,
        nameof(CertificateStatus.NotYetValid) => 2,
        nameof(CertificateStatus.Expiring) => 3,
        "NotChecked" => 4,
        _ => 5
    };
}
