using ActiveRoles.Dashboard.Assessments;
using ActiveRoles.Dashboard.Models;

namespace ActiveRoles.Dashboard.AssessmentTool.Engine;

/// <summary>Assessment areas offered by the tool.</summary>
public enum AssessmentArea
{
    ActiveDirectory,
    EntraId,
    Exchange
}

/// <summary>Where Exchange data is read from.</summary>
public enum ExchangeSource
{
    OnPremises,
    Online
}

/// <summary>Connection settings entered in the wizard. Held in memory only.</summary>
public sealed class ToolOptions
{
    public bool AssessActiveDirectory { get; set; } = true;
    public bool AssessEntraId { get; set; }
    public bool AssessExchange { get; set; }
    public ExchangeSource ExchangeSource { get; set; } = ExchangeSource.OnPremises;

    /// <summary>Active Directory domains to assess (also used for on-premises Exchange).</summary>
    public List<DomainTarget> Domains { get; } = [];

    /// <summary>Entra ID tenants to assess (also used for Exchange Online).</summary>
    public List<TenantTarget> Tenants { get; } = [];

    public bool NeedsLdap => AssessActiveDirectory || (AssessExchange && ExchangeSource == ExchangeSource.OnPremises);
    public bool NeedsGraph => AssessEntraId || (AssessExchange && ExchangeSource == ExchangeSource.Online);

    public IEnumerable<AssessmentArea> SelectedAreas()
    {
        if (AssessActiveDirectory) yield return AssessmentArea.ActiveDirectory;
        if (AssessEntraId) yield return AssessmentArea.EntraId;
        if (AssessExchange) yield return AssessmentArea.Exchange;
    }

    /// <summary>Clears secrets once a run has finished.</summary>
    public void ClearSecrets()
    {
        foreach (var d in Domains) d.Password = string.Empty;
    }
}

/// <summary>An Active Directory domain connection. Empty server uses the current logon domain; empty user uses the current Windows identity.</summary>
public sealed class DomainTarget
{
    public string Server { get; set; } = string.Empty;
    public string User { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;

    public string Display => string.IsNullOrWhiteSpace(Server) ? "Current domain" : Server.Trim();

    public override string ToString() => string.IsNullOrWhiteSpace(User) ? Display : $"{Display}  ({User.Trim()})";
}

/// <summary>An Entra ID tenant with the customer-registered application used for delegated sign-in.</summary>
public sealed class TenantTarget
{
    public string TenantId { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;

    public string Display => TenantId.Trim();

    public override string ToString() => Display;
}

public enum StepState
{
    Pending,
    InProgress,
    Completed
}

/// <summary>A progress update for one action in the run. <see cref="Success"/> is set once completed.</summary>
public sealed record StepUpdate(int Id, string Action, StepState State, bool? Success = null, string Detail = "");

/// <summary>A fixed finding shown to the customer: title and status only, never object details.</summary>
public sealed record TeaserFinding(string RuleId, AssessmentSeverity Severity, string Title, AssessmentStatus Status, string Recommendation);

/// <summary>The only data retained after an area has been assessed.</summary>
public sealed record TeaserResult(AssessmentArea Area, string Grade, int Score, int TotalChecks, int FailCount, int WarnCount, IReadOnlyList<TeaserFinding> Findings, string? Error = null)
{
    /// <summary>The domain or tenant the result belongs to.</summary>
    public string Target { get; init; } = string.Empty;

    public static TeaserResult Failed(AssessmentArea area, string error) => new(area, "-", 0, 0, 0, 0, [], error);
}

/// <summary>The predetermined High and Medium rule shown per area.</summary>
public static class TeaserRules
{
    public static AssessmentType TypeFor(AssessmentArea area) => area switch
    {
        AssessmentArea.ActiveDirectory => AssessmentType.ActiveDirectory,
        AssessmentArea.EntraId => AssessmentType.Entra,
        _ => AssessmentType.Exchange
    };

    public static IReadOnlyList<string> For(AssessmentArea area) => area switch
    {
        AssessmentArea.ActiveDirectory => ["PRIV-DomainAdmins", "HYG-StalePasswords"],
        AssessmentArea.EntraId => ["ENT-GuestContainingGroups", "ENT-NoGroupOwner"],
        _ => ["EXO-OrphanedMailboxes", "EXO-GroupsNoOwner"]
    };

    public static string DisplayName(AssessmentArea area) => area switch
    {
        AssessmentArea.ActiveDirectory => "Active Directory",
        AssessmentArea.EntraId => "Entra ID",
        _ => "Exchange"
    };
}
