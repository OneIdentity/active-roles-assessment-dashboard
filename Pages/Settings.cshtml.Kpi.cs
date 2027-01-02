using System.Text.Json.Nodes;
using ActiveRoles.Dashboard.Assessments;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using Microsoft.AspNetCore.Mvc;

namespace ActiveRoles.Dashboard.Pages;

public partial class SettingsModel
{
    /// <summary>Editable per-KPI Medium/High thresholds (ActiveRoles:KpiThresholds).</summary>
    [BindProperty]
    public List<KpiThresholdRow> KpiThresholdRows { get; set; } = new();

    /// <summary>Validation errors for KPI threshold rows (rows with errors are not saved).</summary>
    public List<string> KpiThresholdErrors { get; } = new();

    public class KpiThresholdRow
    {
        public string Key { get; set; } = string.Empty;
        public KpiThresholdMode Mode { get; set; } = KpiThresholdMode.Count;
        public double Medium { get; set; }
        public double High { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public int DefaultMedium { get; set; }
        public int DefaultHigh { get; set; }
        public bool IsCustomized { get; set; }
    }

    private void LoadKpiThresholdRows(ActiveRolesConfig config)
    {
        KpiThresholdRows = KpiThresholdDefaults.BuiltIn
            .Select(kv =>
            {
                config.KpiThresholds.TryGetValue(kv.Key, out var configured);
                if (configured?.Validate() != null) configured = null;
                return new KpiThresholdRow
                {
                    Key = kv.Key,
                    DisplayName = KpiInfo.Find(kv.Key)?.DisplayName ?? kv.Key,
                    DefaultMedium = kv.Value.Medium,
                    DefaultHigh = kv.Value.High,
                    Mode = configured?.Mode ?? KpiThresholdMode.Count,
                    Medium = configured?.Medium ?? kv.Value.Medium,
                    High = configured?.High ?? kv.Value.High,
                    IsCustomized = configured != null
                };
            })
            .OrderBy(r => r.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Builds the KpiThresholds JSON section. Only rows that differ from the built-in Count defaults
    /// are persisted; invalid rows are reported and keep their previously saved value.
    /// </summary>
    private JsonObject BuildKpiThresholdsJson(ActiveRolesConfig config)
    {
        var section = new JsonObject();
        foreach (var (key, value) in config.KpiThresholds.Where(kv => !KpiThresholdDefaults.BuiltIn.ContainsKey(kv.Key)))
        {
            var preserved = new JsonObject { ["Mode"] = value.Mode.ToString(), ["Medium"] = value.Medium, ["High"] = value.High };
            if (!string.IsNullOrWhiteSpace(value.TotalKpiKey)) preserved["TotalKpiKey"] = value.TotalKpiKey;
            section[key] = preserved;
        }
        foreach (var row in KpiThresholdRows)
        {
            if (!KpiThresholdDefaults.BuiltIn.TryGetValue(row.Key, out var builtIn)) continue;
            var candidate = new KpiThresholdConfig { Mode = row.Mode, Medium = row.Medium, High = row.High };
            if (config.KpiThresholds.TryGetValue(row.Key, out var existing))
                candidate.TotalKpiKey = existing.TotalKpiKey;
            var error = candidate.Validate();
            if (error != null)
            {
                var name = KpiInfo.Find(row.Key)?.DisplayName ?? row.Key;
                KpiThresholdErrors.Add($"{name}: {error}");
                if (config.KpiThresholds.TryGetValue(row.Key, out var previous) && previous.Validate() == null)
                    candidate = previous;
                else
                    continue;
            }
            if (candidate.Mode == KpiThresholdMode.Count
                && candidate.Medium == builtIn.Medium && candidate.High == builtIn.High)
                continue;
            var entry = new JsonObject
            {
                ["Mode"] = candidate.Mode.ToString(),
                ["Medium"] = candidate.Medium,
                ["High"] = candidate.High
            };
            if (!string.IsNullOrWhiteSpace(candidate.TotalKpiKey))
                entry["TotalKpiKey"] = candidate.TotalKpiKey;
            section[row.Key] = entry;
        }
        return section;
    }

    /// <summary>Global exclusion patterns, one per line (ActiveRoles:KpiExclusions:Global).</summary>
    [BindProperty]
    public string GlobalKpiExclusions { get; set; } = string.Empty;

    /// <summary>Per-KPI exclusion patterns (ActiveRoles:KpiExclusions:PerKpi).</summary>
    [BindProperty]
    public List<KpiExclusionRow> KpiExclusionRows { get; set; } = new();

    /// <summary>Validation messages for KPI exclusions (duplicates of global patterns are dropped).</summary>
    public List<string> KpiExclusionErrors { get; } = new();

    public class KpiExclusionRow
    {
        public string Key { get; set; } = string.Empty;
        public string Patterns { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
    }

    private static List<string> SplitPatterns(string? text) =>
        KpiExclusionConfig.Normalize((text ?? string.Empty).Split('\n'));

    private void LoadKpiExclusionRows(ActiveRolesConfig config)
    {
        var cfg = config.KpiExclusions ?? new KpiExclusionConfig();
        GlobalKpiExclusions = string.Join("\n", KpiExclusionConfig.Normalize(cfg.Global));
        KpiExclusionRows = KpiInfo.All
            .Where(k => k.HasDrilldown)
            .Select(k =>
            {
                var perKpi = cfg.PerKpi?.FirstOrDefault(kv => string.Equals(kv.Key, k.Key, StringComparison.OrdinalIgnoreCase)).Value;
                return new KpiExclusionRow
                {
                    Key = k.Key,
                    DisplayName = k.DisplayName,
                    Patterns = string.Join("\n", KpiExclusionConfig.Normalize(perKpi))
                };
            })
            .OrderBy(r => r.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Builds the KpiExclusions JSON section from the posted values. Per-KPI patterns that duplicate a
    /// global pattern are dropped and reported. Per-KPI entries for KPIs not shown in the UI are preserved.
    /// </summary>
    private JsonObject BuildKpiExclusionsJson(ActiveRolesConfig config)
    {
        var global = SplitPatterns(GlobalKpiExclusions);
        var globalSet = new HashSet<string>(global, StringComparer.OrdinalIgnoreCase);
        var perKpi = new JsonObject();

        var shownKeys = new HashSet<string>(KpiExclusionRows.Select(r => r.Key), StringComparer.OrdinalIgnoreCase);
        foreach (var (key, patterns) in config.KpiExclusions?.PerKpi ?? new())
        {
            if (shownKeys.Contains(key)) continue;
            var kept = KpiExclusionConfig.Normalize(patterns).Where(p => !globalSet.Contains(p)).ToList();
            if (kept.Count > 0) perKpi[key] = new JsonArray(kept.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray());
        }

        foreach (var row in KpiExclusionRows)
        {
            if (string.IsNullOrWhiteSpace(row.Key)) continue;
            var patterns = SplitPatterns(row.Patterns);
            var duplicates = patterns.Where(globalSet.Contains).ToList();
            if (duplicates.Count > 0)
            {
                var name = KpiInfo.All.FirstOrDefault(k => string.Equals(k.Key, row.Key, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? row.Key;
                KpiExclusionErrors.Add(string.Format(_localizer["Error_ExclusionDuplicatesGlobal"], name, string.Join(", ", duplicates)));
                patterns = patterns.Where(p => !globalSet.Contains(p)).ToList();
            }
            if (patterns.Count > 0)
                perKpi[row.Key] = new JsonArray(patterns.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray());
        }

        return new JsonObject
        {
            ["Global"] = new JsonArray(global.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray()),
            ["PerKpi"] = perKpi
        };
    }
}
