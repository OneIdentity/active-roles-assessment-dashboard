using System.Text.Json;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Models.Definitions;
using ActiveRoles.Dashboard.Models.Reporting;
using ActiveRoles.Dashboard.Models.Definitions.Evaluation;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Services.Definitions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace ActiveRoles.Dashboard.AssessmentTool.Engine;

/// <summary>
/// Runs the dashboard's definition KPIs and assessment rules over in-memory data and keeps only
/// the teaser projection. Raw data and full assessment results never leave <see cref="Assess"/>.
/// </summary>
public sealed class AssessmentEngine
{
    /// <summary>User attributes the dashboard ships in appsettings.json for the ADUserAccounts dataset.</summary>
    private static readonly string[] DefaultUserAttributes =
    [
        "name", "distinguishedName", "edsaDomainNetbiosName", "manager", "edsvaSecondaryOwners", "accountExpires",
        "pwdLastSet", "lockoutTime", "userAccountControl", "employeeType", "employeeID", "lastLogonTimestamp",
        "adminCount", "edsvaDeprovisionStatus", "description", "servicePrincipalName", "msDS-ExternalDirectoryObjectId"
    ];

    private readonly DefinitionRegistry _registry;
    private readonly DefinitionKpiCalculator _calculator;
    private readonly DatasetCollector _collector;
    private readonly AssessmentService _assessments;

    public AssessmentEngine()
    {
        Config = new ActiveRolesConfig { DefaultADUserAccountAttributes = [.. DefaultUserAttributes] };
        var options = new StaticOptionsMonitor<ActiveRolesConfig>(Config);

        var store = new DefinitionStore(DefinitionStore.LoadEmbedded(typeof(AssessmentEngine).Assembly), null, NullLogger<DefinitionStore>.Instance);
        _registry = store.Registry;
        _calculator = new DefinitionKpiCalculator(_registry, new KpiEvaluator(new KpiFunctionRegistry()));
        _collector = new DatasetCollector(_registry, NullLogger<DatasetCollector>.Instance);
        _assessments = new AssessmentService(
            new NoPersistenceEnvironment(), options,
            new KpiThresholdService(options), new KpiExclusionService(options),
            BuiltInAssessmentRuleProvider.Instance);
    }

    public ActiveRolesConfig Config { get; }

    public static DataSource SourceOf(AssessmentArea area) => area switch
    {
        AssessmentArea.ActiveDirectory => DataSource.ActiveDirectory,
        AssessmentArea.EntraId => DataSource.EntraId,
        _ => DataSource.Exchange
    };

    /// <summary>Datasets read by the enabled expression KPIs of an area.</summary>
    public IReadOnlyList<string> DatasetIdsFor(AssessmentArea area)
    {
        var source = SourceOf(area);
        return _registry.Set.Kpis
            .Where(k => k.Enabled && k.DataSource == source)
            .Select(k => k switch
            {
                SearchKpi s => s.DatasetId,
                ObjectKpi o => o.DatasetId,
                DerivedKpi d => d.SourceDatasetId,
                _ => null
            })
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Collects datasets through the shared collector using a source-specific search.</summary>
    public Task<IReadOnlyDictionary<string, DatasetResult>> CollectAsync(
        IEnumerable<string> datasetIds, Func<DatasetRequest, Task<List<JsonElement>>> search) =>
        _collector.CollectAsync(datasetIds, Config, search);

    /// <summary>
    /// Evaluates <paramref name="area"/> over <paramref name="summary"/> and returns only the
    /// score, grade and fixed findings. The summary is cleared before returning.
    /// </summary>
    public TeaserResult Assess(AssessmentArea area, DashboardSummary summary)
    {
        AssessmentResult? result = null;
        try
        {
            var source = SourceOf(area);
            _calculator.Populate(summary, k => k.DataSource == source,
                DefinitionKpiCalculator.CreateContext(Config, DateTimeOffset.Now));
            result = _assessments.Evaluate(summary, TeaserRules.TypeFor(area));

            var checks = result.Categories.SelectMany(c => c.Checks).ToDictionary(c => c.RuleId, StringComparer.OrdinalIgnoreCase);
            var findings = TeaserRules.For(area)
                .Select(id => checks.TryGetValue(id, out var c)
                    ? new TeaserFinding(c.RuleId, c.Severity, c.Title, c.Status, c.Recommendation)
                    : null)
                .OfType<TeaserFinding>()
                .ToList();

            return new TeaserResult(area, result.Grade, result.Score, result.TotalChecks, result.FailCount, result.WarnCount, findings);
        }
        finally
        {
            Clear(summary);
            result?.Categories.Clear();
        }
    }

    /// <summary>Drops every reference to collected directory data held by the summary.</summary>
    public static void Clear(DashboardSummary summary)
    {
        summary.ADUserAccounts.Items.Clear();
        summary.ADGroups.Items.Clear();
        summary.ADGroups.IndirectByDn.Clear();
        summary.Computers.Items.Clear();
        summary.EntraTotals.Items.Clear();
        summary.CollectedDatasets = [];
        summary.KpiResults = new Dictionary<string, KpiResult>(StringComparer.OrdinalIgnoreCase);
        summary.DefinitionDetailTables = new Dictionary<string, Lazy<ReportTable>>(StringComparer.OrdinalIgnoreCase);
    }
}

