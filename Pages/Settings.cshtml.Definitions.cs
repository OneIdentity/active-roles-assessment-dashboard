using Microsoft.AspNetCore.Mvc;

namespace ActiveRoles.Dashboard.Pages;

public partial class SettingsModel
{
    /// <summary>Custom and built-in definitions shown in the admin list.</summary>
    public IReadOnlyList<ActiveRoles.Dashboard.Services.Definitions.DefinitionEntry> DefinitionEntries { get; private set; } = [];

    public string? DefinitionMessage { get; private set; }

    public IReadOnlyList<string> DefinitionErrors { get; private set; } = [];

    public async Task<IActionResult> OnPostRemoveDefinitionAsync(ActiveRoles.Dashboard.Services.Definitions.DefinitionKind kind, string id)
    {
        await ResolvePermissionsAsync();
        if (!IsActiveRolesAdmin)
            return Forbid();

        DefinitionErrors = _definitionAdmin.Remove(kind, id);
        if (DefinitionErrors.Count == 0)
            DefinitionMessage = _localizer["Definitions_Removed", id];
        await OnGet();
        return Page();
    }

    /// <summary>Removes editable <c>Kind:Id:File</c> selections as one validated change.</summary>
    public async Task<IActionResult> OnPostRemoveDefinitionsAsync(string[]? selectedDefinitions)
    {
        await ResolvePermissionsAsync();
        if (!IsActiveRolesAdmin)
            return Forbid();

        var selectionBindingFailed = ModelState.Any(entry =>
            (string.Equals(entry.Key, nameof(selectedDefinitions), StringComparison.OrdinalIgnoreCase) ||
             entry.Key.StartsWith(nameof(selectedDefinitions) + "[", StringComparison.OrdinalIgnoreCase)) &&
            entry.Value?.Errors.Count > 0);
        DefinitionErrors = selectionBindingFailed
            ? ["Invalid definition selection."]
            : _definitionAdmin.RemoveMany(selectedDefinitions);
        if (DefinitionErrors.Count == 0)
            DefinitionMessage = _localizer["Definitions_RemovedSelected"];
        await OnGet();
        return Page();
    }

    /// <summary>State of the KPI definition override files (Active Roles administrators only).</summary>
    public DefinitionOverrideStatus? Definitions { get; private set; }

    /// <summary>True after an Apply and restart request was accepted; the host is stopping.</summary>
    public bool DefinitionsRestarting { get; private set; }

    public sealed record DefinitionOverrideStatus(
        bool OverridesApplied,
        IReadOnlyList<string> LoadedErrors,
        bool HasPendingChanges,
        IReadOnlyList<string> Files,
        IReadOnlyList<string> PendingErrors);

    private void LoadDefinitionStatus()
    {
        if (!IsActiveRolesAdmin) return;
        var pending = _definitionStore.HasPendingChanges;
        Definitions = new DefinitionOverrideStatus(
            _definitionStore.OverridesApplied,
            _definitionStore.OverrideErrors,
            pending,
            _definitionStore.CurrentOverrideFiles,
            pending ? _definitionStore.ValidateCurrentOverrides() : []);
        DefinitionEntries = _definitionAdmin.List();
        if (TempData["DefinitionMessage"] is string saved)
            DefinitionMessage ??= saved;
    }

    /// <summary>
    /// Stops the application so the hosting environment (IIS / Windows service) restarts it and
    /// loads the changed definition override files. Refused when the pending files are invalid.
    /// </summary>
    public async Task<IActionResult> OnPostApplyDefinitionsAsync()
    {
        await ResolvePermissionsAsync();
        if (!IsActiveRolesAdmin)
            return Forbid();

        LoadDefinitionStatus();
        if (Definitions is { HasPendingChanges: true, PendingErrors.Count: 0 })
        {
            DefinitionsRestarting = true;
            Response.OnCompleted(() => { _lifetime.StopApplication(); return Task.CompletedTask; });
        }
        await OnGet();
        return Page();
    }
}
