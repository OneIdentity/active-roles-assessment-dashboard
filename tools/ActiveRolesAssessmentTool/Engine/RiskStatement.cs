namespace ActiveRoles.Dashboard.AssessmentTool.Engine;

/// <summary>
/// Builds the business-impact statement shown under an area's grade. Uses published industry
/// averages for context (not a prediction) and stays general: findings are counted, never mapped
/// to specific attack techniques.
/// </summary>
public static class RiskStatement
{
    // Industry figures (IBM Cost of a Data Breach Report 2024). Update annually.
    public const string AverageBreachCost = "USD 4.88 million";
    public const int DaysToIdentifyAndContain = 292;
    public const string Source = "IBM Cost of a Data Breach Report 2024";

    public const string Disclaimer = "Industry averages are provided for context and are not a prediction for your organization.";

    /// <summary>Summary across all successfully assessed areas; null when nothing was assessed.</summary>
    public static string? For(IReadOnlyList<TeaserResult> results)
    {
        var assessed = results.Where(r => r.Error == null).ToList();
        if (assessed.Count == 0) return null;
        var worst = assessed.Select(r => r.Grade).Max(StringComparer.Ordinal)!;
        return For(new TeaserResult(assessed[0].Area, worst, 0,
            assessed.Sum(r => r.TotalChecks), assessed.Sum(r => r.FailCount), assessed.Sum(r => r.WarnCount), []));
    }

    public static string For(TeaserResult r)
    {
        var exposure = r.Grade switch
        {
            "A" => "Your environment shows strong identity hygiene in the areas checked.",
            "B" => "Your environment is in good shape, but some weaknesses remain that attackers commonly look for.",
            "C" => "Your environment has several weaknesses of the kind commonly exploited in identity-based attacks.",
            "D" => "Your environment has significant weaknesses of the kind commonly exploited in identity-based attacks.",
            _ => "Your environment has serious weaknesses of the kind commonly exploited in identity-based attacks."
        };

        var issues = r.FailCount + r.WarnCount;
        var findings = issues switch
        {
            0 => string.Empty,
            1 => " 1 of the checks performed identified an issue that could give an attacker a foothold or widen their access.",
            _ => $" {issues} of the {r.TotalChecks} checks performed identified issues that could give an attacker a foothold or widen their access."
        };

        return exposure + findings +
            $" Breaches involving compromised Active Directory and Entra ID identities cost organizations an average of {AverageBreachCost}" +
            $" and take around {DaysToIdentifyAndContain} days to identify and contain ({Source}).";
    }
}
