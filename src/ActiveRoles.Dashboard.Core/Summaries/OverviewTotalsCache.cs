namespace ActiveRoles.Dashboard.Core;

public class OverviewTotalsCache
{
    public ADUserAccountsSummary ADUserAccounts { get; set; } = new();
    public ADGroupsSummary ADGroups { get; set; } = new();
    public ComputersSummary Computers { get; set; } = new();
    public EntraTotalsSummary EntraTotals { get; set; } = new();
    public AdLdsOverviewTotals AdLdsTotals { get; set; } = new();
}
