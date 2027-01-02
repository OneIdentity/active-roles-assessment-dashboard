using ActiveRoles.Dashboard.Collection;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Scheduling;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Services.Scheduling;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace ActiveRoles.Dashboard.Pages;

/// <summary>
/// Lists, creates, edits, runs and removes scheduled tasks. Every handler re-checks
/// permissions server-side via <see cref="RolePermissionRegistry.CanManageScheduledTask"/>.
/// </summary>
public class ScheduledTasksModel : DashboardPageModel
{
    private readonly ScheduledTaskDefinitionStore _store;
    private readonly ScheduledTaskRunStore _runs;
    private readonly ScheduledTaskSchedulerService _scheduler;
    private readonly IOptionsMonitor<ScheduledTasksConfig> _tasksConfig;

    public ScheduledTasksModel(
        ActiveRolesService arService,
        UserSettingsService userSettingsService,
        IOptionsMonitor<ActiveRolesConfig> arConfig,
        IOptionsMonitor<ScheduledTasksConfig> tasksConfig,
        ScheduledTaskDefinitionStore store,
        ScheduledTaskRunStore runs,
        ScheduledTaskSchedulerService scheduler)
        : base(arService, userSettingsService, arConfig)
    {
        _tasksConfig = tasksConfig;
        _store = store;
        _runs = runs;
        _scheduler = scheduler;
    }

    public sealed record TaskRow(ScheduledTaskDefinition Task, ScheduledTaskRunRecord? LastRun, DateTimeOffset? NextRun, bool CanManage);

    public List<TaskRow> Tasks { get; private set; } = new();
    public string DataRefreshTime { get; private set; } = string.Empty;
    public IReadOnlyList<ScheduledTaskRunRecord> History { get; private set; } = [];
    public List<string> Errors { get; private set; } = new();

    [BindProperty]
    public ScheduledTaskDefinition Editor { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public string? EditId { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? HistoryId { get; set; }

    /// <summary>Opens the side sheet with a blank task when true.</summary>
    [BindProperty(SupportsGet = true, Name = "new")]
    public bool NewTask { get; set; }

    /// <summary>True when the side sheet (new/edit) should be rendered open.</summary>
    public bool SheetOpen { get; private set; }

    /// <summary>True when the side sheet edits the built-in data refresh task (time only).</summary>
    public bool EditingDataRefresh { get; private set; }

    /// <summary>Resource key of the status message shown after an action; formatted with <see cref="StatusArg"/>.</summary>
    [TempData]
    public string? StatusKey { get; set; }

    [TempData]
    public string? StatusArg { get; set; }

    public bool CanManageAny => RolePermissionRegistry.CanManageAnyScheduledTask(DashboardPermissions, IsActiveRolesAdmin);

    public bool CanManage(ScheduledTaskType type) =>
        RolePermissionRegistry.CanManageScheduledTask(DashboardPermissions, IsActiveRolesAdmin, type);

    /// <summary>The built-in data refresh time is a global setting; only full scheduled-task managers may change it.</summary>
    public bool CanManageDataRefresh =>
        IsActiveRolesAdmin || DashboardPermissions.Contains(DashboardPermission.ManageScheduledTasks);

    public DateTimeOffset? DataRefreshNextRun { get; private set; }
    public ScheduledTaskRunRecord? DataRefreshLastRun { get; private set; }

    [BindProperty]
    public string? DataRefreshTimeInput { get; set; }

    public IEnumerable<ScheduledTaskType> ManageableTypes =>
        Enum.GetValues<ScheduledTaskType>().Where(CanManage);

    public override async Task<IActionResult> OnGetAsync([FromQuery] bool cached = false)
    {
        var redirect = await InitializePageAsync();
        if (redirect != null) return redirect;
        if (!CanManageAny) return Redirect($"{Request.PathBase}/app/");

        Load();
        if (string.Equals(EditId, ScheduledTaskConfiguration.DataRefreshTaskId, StringComparison.OrdinalIgnoreCase))
        {
            if (!CanManageDataRefresh) return RedirectToPage();
            EditingDataRefresh = true;
            SheetOpen = true;
            Editor = new ScheduledTaskDefinition { Type = ManageableTypes.FirstOrDefault(ScheduledTaskType.Assessment) };
        }
        else if (!string.IsNullOrWhiteSpace(EditId))
        {
            var existing = FindTask(EditId);
            if (existing == null || !CanManage(existing.Type))
                return RedirectToPage();
            Editor = Clone(existing);
            SheetOpen = true;
        }
        else
        {
            Editor = new ScheduledTaskDefinition { Type = ManageableTypes.FirstOrDefault(ScheduledTaskType.Assessment) };
            SheetOpen = NewTask;
        }
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync()
    {
        var redirect = await InitializePageAsync();
        if (redirect != null) return redirect;

        // Editing: the stored task's type must also be manageable, so a type change cannot
        // be used to take over a task the user is not allowed to manage.
        Editor.Id = EditId?.Trim() ?? string.Empty;
        var existing = string.IsNullOrWhiteSpace(Editor.Id) ? null : FindTask(Editor.Id);
        if (!CanManage(Editor.Type) || (existing != null && !CanManage(existing.Type)))
            return Forbid();
        if (!string.IsNullOrWhiteSpace(Editor.Id) && existing == null)
            Editor.Id = string.Empty;

        Editor.Parameters ??= new();
        Errors = _store.Validate(Editor).ToList();
        if (Errors.Count > 0)
        {
            Load();
            EditId = Editor.Id;
            SheetOpen = true;
            return Page();
        }

        var saved = _store.Save(Editor);
        SetStatus("Status_Saved", saved.Name);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDataRefreshAsync()
    {
        var redirect = await InitializePageAsync();
        if (redirect != null) return redirect;
        if (!CanManageDataRefresh) return Forbid();

        if (!ScheduleCalculator.TryParseTimeOfDay(DataRefreshTimeInput, out _))
        {
            Errors.Add("Time of day must be in HH:mm (24-hour) format.");
            Load();
            Editor = new ScheduledTaskDefinition { Type = ManageableTypes.FirstOrDefault(ScheduledTaskType.Assessment) };
            EditId = ScheduledTaskConfiguration.DataRefreshTaskId;
            EditingDataRefresh = true;
            SheetOpen = true;
            return Page();
        }

        _store.SetDataRefreshTime(DataRefreshTimeInput!);
        SetStatus("Status_Saved", Localizer_DataRefreshName);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRunDataRefreshAsync()
    {
        var redirect = await InitializePageAsync();
        if (redirect != null) return redirect;
        if (!CanManageDataRefresh) return Forbid();

        HttpContext.RequestServices.GetRequiredService<SupersetLoaderHostedService>().TriggerManualRefresh();
        SetStatus("Status_Queued", Localizer_DataRefreshName);
        return RedirectToPage();
    }

    /// <summary>Status argument placeholder resolved to the localized task name by the view.</summary>
    public const string Localizer_DataRefreshName = "@DataRefresh";

    public async Task<IActionResult> OnPostDeleteAsync(string id) =>
        await ManageExistingAsync(id, task =>
        {
            _store.Delete(task.Id);
            return "Status_Removed";
        });

    public async Task<IActionResult> OnPostToggleAsync(string id) =>
        await ManageExistingAsync(id, task =>
        {
            _store.SetEnabled(task.Id, !task.Enabled);
            return task.Enabled ? "Status_Disabled" : "Status_Enabled";
        });

    public async Task<IActionResult> OnPostDeleteSelectedAsync(List<string> ids) =>
        await ManageSelectedAsync(ids, task => _store.Delete(task.Id), "Status_Removed", "Status_RemovedMany");

    public async Task<IActionResult> OnPostSetEnabledSelectedAsync(List<string> ids, bool enable) =>
        await ManageSelectedAsync(ids, task => _store.SetEnabled(task.Id, enable),
            enable ? "Status_Enabled" : "Status_Disabled",
            enable ? "Status_EnabledMany" : "Status_DisabledMany");

    /// <summary>
    /// Applies an action to every selected task. All selected tasks must exist and be manageable;
    /// otherwise nothing is changed.
    /// </summary>
    private async Task<IActionResult> ManageSelectedAsync(List<string>? ids, Action<ScheduledTaskDefinition> action, string singleKey, string manyKey)
    {
        var redirect = await InitializePageAsync();
        if (redirect != null) return redirect;

        var tasks = (ids ?? new()).Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(FindTask)
            .ToList();
        if (tasks.Count == 0 || tasks.Any(t => t == null)) return NotFound();
        if (tasks.Any(t => t!.Type == ScheduledTaskType.DataRefresh || !CanManage(t.Type))) return Forbid();

        foreach (var task in tasks) action(task!);
        if (tasks.Count == 1) SetStatus(singleKey, tasks[0]!.Name);
        else SetStatus(manyKey, tasks.Count.ToString(System.Globalization.CultureInfo.CurrentCulture));
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRunNowAsync(string id) =>
        await ManageExistingAsync(id, task =>
        {
            _scheduler.RunNow(task.Id);
            return "Status_Queued";
        });

    private async Task<IActionResult> ManageExistingAsync(string id, Func<ScheduledTaskDefinition, string> action)
    {
        var redirect = await InitializePageAsync();
        if (redirect != null) return redirect;

        var task = FindTask(id);
        if (task == null) return NotFound();
        if (!CanManage(task.Type)) return Forbid();

        SetStatus(action(task), task.Name);
        return RedirectToPage();
    }

    private void SetStatus(string key, string arg)
    {
        StatusKey = key;
        StatusArg = arg;
    }

    private ScheduledTaskDefinition? FindTask(string id) =>
        _tasksConfig.CurrentValue.Tasks.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));

    private void Load()
    {
        var config = _tasksConfig.CurrentValue;
        var legacyRefresh = ArConfig.CurrentValue.DataRefresh;
        var now = DateTimeOffset.Now;
        DataRefreshTime = ScheduledTaskConfiguration.ResolveDataRefreshTime(config, legacyRefresh);
        DataRefreshTimeInput ??= DataRefreshTime;
        var refreshSchedule = ScheduledTaskConfiguration.DataRefreshSchedule(config, legacyRefresh);
        DataRefreshNextRun = ScheduleCalculator.Validate(refreshSchedule).Count == 0
            ? ScheduleCalculator.NextOccurrence(refreshSchedule, now, TimeZoneInfo.Local)
            : null;
        DataRefreshLastRun = _runs.GetLastRun(ScheduledTaskConfiguration.DataRefreshTaskId);
        Tasks = config.Tasks
            .Where(t => t.Type != ScheduledTaskType.DataRefresh)
            .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(t => new TaskRow(
                t,
                _runs.GetLastRun(t.Id),
                t.Enabled && ScheduleCalculator.Validate(t.Schedule).Count == 0
                    ? ScheduleCalculator.NextOccurrence(t.Schedule, now, TimeZoneInfo.Local)
                    : null,
                CanManage(t.Type)))
            .ToList();

        if (string.Equals(HistoryId, ScheduledTaskConfiguration.DataRefreshTaskId, StringComparison.OrdinalIgnoreCase))
            History = _runs.GetHistory(ScheduledTaskConfiguration.DataRefreshTaskId);
        else if (!string.IsNullOrWhiteSpace(HistoryId) && Tasks.Any(r => r.Task.Id == HistoryId))
            History = _runs.GetHistory(HistoryId);
    }

    private static ScheduledTaskDefinition Clone(ScheduledTaskDefinition t) => new()
    {
        Id = t.Id,
        Name = t.Name,
        Type = t.Type,
        Enabled = t.Enabled,
        ExecutingServer = t.ExecutingServer,
        RunAfterCacheRebuild = t.RunAfterCacheRebuild,
        RunMissedOnStartup = t.RunMissedOnStartup,
        Parameters = new Dictionary<string, string>(t.Parameters ?? new(), StringComparer.OrdinalIgnoreCase),
        Schedule = new ScheduleDefinition
        {
            Frequency = t.Schedule.Frequency,
            TimeOfDay = t.Schedule.TimeOfDay,
            IntervalHours = t.Schedule.IntervalHours,
            Weekdays = t.Schedule.Weekdays.ToList(),
            DayOfMonth = t.Schedule.DayOfMonth,
            Occurrence = t.Schedule.Occurrence,
            Weekday = t.Schedule.Weekday,
            MonthOfQuarter = t.Schedule.MonthOfQuarter,
            Month = t.Schedule.Month
        }
    };

    public string Param(string key) =>
        Editor.Parameters != null && Editor.Parameters.TryGetValue(key, out var v) ? v : string.Empty;
}
