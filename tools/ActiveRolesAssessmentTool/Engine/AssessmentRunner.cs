using System.Text.Json;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Models.Definitions;

namespace ActiveRoles.Dashboard.AssessmentTool.Engine;

/// <summary>
/// Runs a complete assessment over every selected domain and tenant: collects each selected area,
/// evaluates it and keeps only the teaser. Progress is reported per action to the UI; nothing is
/// logged or persisted.
/// </summary>
public sealed class AssessmentRunner(AssessmentEngine engine)
{
    /// <summary>Datasets supplied through typed summary properties rather than the generic collector.</summary>
    private static readonly HashSet<string> TypedDatasets = new(StringComparer.OrdinalIgnoreCase)
    {
        "ADUserAccounts", "ADGroups", "Computers", "EntraObjects"
    };

    /// <summary>One reportable action. Updates flow to the UI as <see cref="StepUpdate"/> values.</summary>
    private sealed class Step(int id, string action, IProgress<StepUpdate> sink)
    {
        public string Action { get; } = action;
        public void Start(string detail = "") => sink.Report(new StepUpdate(id, Action, StepState.InProgress, null, detail));
        public void Detail(string detail) => sink.Report(new StepUpdate(id, Action, StepState.InProgress, null, detail));
        public void Done(bool success, string detail = "") => sink.Report(new StepUpdate(id, Action, StepState.Completed, success, detail));
        public IProgress<string> AsDetail() => new SyncProgress(Detail);
    }

    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    public async Task<IReadOnlyList<TeaserResult>> RunAsync(ToolOptions options, IProgress<StepUpdate> progress, CancellationToken ct)
    {
        var results = new List<TeaserResult>();
        var nextId = 0;
        Step NewStep(string action)
        {
            var s = new Step(nextId++, action, progress);
            progress.Report(new StepUpdate(nextId - 1, action, StepState.Pending));
            return s;
        }

        var onPremExchange = options.AssessExchange && options.ExchangeSource == ExchangeSource.OnPremises;
        var onlineExchange = options.AssessExchange && options.ExchangeSource == ExchangeSource.Online;

        var domainPlans = options.NeedsLdap
            ? options.Domains.Select(d => (Target: d,
                Connect: NewStep($"Connect to {d.Display}"),
                Ad: options.AssessActiveDirectory ? NewStep($"Assess Active Directory ({d.Display})") : null,
                Exchange: onPremExchange ? NewStep($"Assess Exchange ({d.Display})") : null)).ToList()
            : [];
        var tenantPlans = options.NeedsGraph
            ? options.Tenants.Select(t => (Target: t,
                Connect: NewStep($"Sign in to {t.Display}"),
                Entra: options.AssessEntraId ? NewStep($"Assess Entra ID ({t.Display})") : null,
                Exchange: onlineExchange ? NewStep($"Assess Exchange Online ({t.Display})") : null)).ToList()
            : [];
        var cleanup = NewStep("Discard collected data");

        try
        {
            foreach (var plan in domainPlans)
            {
                ct.ThrowIfCancellationRequested();
                LdapSource? ldap = null;
                try
                {
                    plan.Connect.Start();
                    try
                    {
                        ldap = new LdapSource(plan.Target.Server, plan.Target.User, plan.Target.Password);
                        await ldap.ConnectAsync(ct);
                        plan.Connect.Done(true, ldap.DomainDn);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        plan.Connect.Done(false, ex.Message);
                        Skip(plan.Ad, AssessmentArea.ActiveDirectory, plan.Target.Display, results, ex.Message);
                        Skip(plan.Exchange, AssessmentArea.Exchange, plan.Target.Display, results, ex.Message);
                        continue;
                    }

                    var source = ldap;
                    if (plan.Ad != null)
                        await AssessAsync(plan.Ad, AssessmentArea.ActiveDirectory, plan.Target.Display, results,
                            s => CollectActiveDirectoryAsync(source, s, ct));
                    if (plan.Exchange != null)
                        await AssessAsync(plan.Exchange, AssessmentArea.Exchange, plan.Target.Display, results,
                            s => CollectLdapAreaAsync(AssessmentArea.Exchange, source, s, ct));
                }
                finally
                {
                    ldap?.Dispose();
                }
            }

            foreach (var plan in tenantPlans)
            {
                ct.ThrowIfCancellationRequested();
                GraphSource? graph = null;
                try
                {
                    plan.Connect.Start("Complete the sign-in in your browser");
                    try
                    {
                        graph = new GraphSource(plan.Target.TenantId, plan.Target.ClientId);
                        await graph.ConnectAsync(ct);
                        plan.Connect.Done(true, graph.TenantName);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        plan.Connect.Done(false, ex.Message);
                        Skip(plan.Entra, AssessmentArea.EntraId, plan.Target.Display, results, ex.Message);
                        Skip(plan.Exchange, AssessmentArea.Exchange, plan.Target.Display, results, ex.Message);
                        continue;
                    }

                    var source = graph;
                    var name = string.IsNullOrWhiteSpace(graph.TenantName) ? plan.Target.Display : graph.TenantName;
                    if (plan.Entra != null)
                        await AssessAsync(plan.Entra, AssessmentArea.EntraId, name, results,
                            s => CollectEntraAsync(source, s, ct));
                    if (plan.Exchange != null)
                        await AssessAsync(plan.Exchange, AssessmentArea.Exchange, name, results,
                            s => CollectExchangeOnlineAsync(source, s, ct));
                }
                finally
                {
                    graph?.Dispose();
                }
            }
        }
        finally
        {
            cleanup.Start();
            options.ClearSecrets();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            cleanup.Done(true);
        }

        return results;
    }

    private static void Skip(Step? step, AssessmentArea area, string target, List<TeaserResult> results, string reason)
    {
        if (step == null) return;
        step.Done(false, "Skipped: connection failed");
        results.Add(TeaserResult.Failed(area, $"Connection failed. {reason}") with { Target = target });
    }

    private async Task AssessAsync(Step step, AssessmentArea area, string target, List<TeaserResult> results, Func<Step, Task<DashboardSummary>> collect)
    {
        step.Start();
        try
        {
            var summary = await collect(step);
            step.Detail("Calculating score...");
            var result = engine.Assess(area, summary) with { Target = target };
            results.Add(result);
            step.Done(true, $"Grade {result.Grade} ({result.Score}/100)");
        }
        catch (OperationCanceledException)
        {
            step.Done(false, "Cancelled");
            throw;
        }
        catch (Exception ex)
        {
            step.Done(false, ex.Message);
            results.Add(TeaserResult.Failed(area, ex.Message) with { Target = target });
        }
    }

    private async Task<DashboardSummary> CollectActiveDirectoryAsync(LdapSource ldap, Step step, CancellationToken ct)
    {
        var config = engine.Config;
        step.Detail("Loading users...");
        var users = await ldap.SearchAsync(ldap.DomainDn, config.DefaultFilters.ADUserAccounts, "sub", config.DefaultADUserAccountAttributes, ct);

        step.Detail("Loading groups...");
        var groups = await ldap.LoadGroupsAsync(ct);

        step.Detail("Loading computers...");
        var computers = await ldap.SearchAsync(ldap.DomainDn, "(objectClass=computer)", "sub",
            ["name", "distinguishedName", "operatingSystem", "operatingSystemVersion", "lastLogonTimestamp", "pwdLastSet", "userAccountControl"], ct);

        var summary = new DashboardSummary();
        summary.ADUserAccounts.Items = users;
        summary.ADGroups = groups;
        summary.Computers.Items = computers;
        await CollectGenericAsync(AssessmentArea.ActiveDirectory, ldap, summary, new Lazy<Task<ADGroupsSummary>>(Task.FromResult(groups)), step, ct);
        return summary;
    }

    private async Task<DashboardSummary> CollectLdapAreaAsync(AssessmentArea area, LdapSource ldap, Step step, CancellationToken ct)
    {
        var summary = new DashboardSummary();
        await CollectGenericAsync(area, ldap, summary, new Lazy<Task<ADGroupsSummary>>(() => ldap.LoadGroupsAsync(ct)), step, ct);
        return summary;
    }

    private async Task CollectGenericAsync(AssessmentArea area, LdapSource ldap, DashboardSummary summary, Lazy<Task<ADGroupsSummary>> groups, Step step, CancellationToken ct)
    {
        var ids = engine.DatasetIdsFor(area).Where(id => !TypedDatasets.Contains(id)).ToList();
        if (ids.Count == 0) return;

        step.Detail("Loading additional data...");
        var gate = new SemaphoreSlim(4);
        var collected = await engine.CollectAsync(ids, async request =>
        {
            await gate.WaitAsync(ct);
            try { return await ldap.SearchDatasetAsync(request, _ => groups.Value, ct); }
            finally { gate.Release(); }
        });
        summary.CollectedDatasets = new Dictionary<string, DatasetResult>(collected, StringComparer.OrdinalIgnoreCase);
    }

    private async Task<DashboardSummary> CollectEntraAsync(GraphSource graph, Step step, CancellationToken ct)
    {
        var summary = new DashboardSummary();
        summary.EntraTotals = await graph.LoadEntraObjectsAsync(step.AsDetail(), ct);
        MarkUncollected(AssessmentArea.EntraId, summary, "Not available without Active Roles");
        return summary;
    }

    private async Task<DashboardSummary> CollectExchangeOnlineAsync(GraphSource graph, Step step, CancellationToken ct)
    {
        var summary = new DashboardSummary();
        step.Detail("Loading mailboxes and groups...");
        var datasets = await graph.LoadExchangeOnlineDatasetsAsync(ct);
        foreach (var (id, items) in datasets)
            summary.CollectedDatasets[id] = new DatasetResult(items, null);
        MarkUncollected(AssessmentArea.Exchange, summary, "Not available for Exchange Online");
        return summary;
    }

    /// <summary>Datasets a source cannot provide are failed explicitly so their checks are Not Assessed.</summary>
    private void MarkUncollected(AssessmentArea area, DashboardSummary summary, string reason)
    {
        foreach (var id in engine.DatasetIdsFor(area))
        {
            if (!TypedDatasets.Contains(id) && !summary.CollectedDatasets.ContainsKey(id))
                summary.CollectedDatasets[id] = DatasetResult.Failed(reason);
        }
    }

    internal static JsonElement Json(Dictionary<string, object?> item) => JsonSerializer.SerializeToElement(item);
}
