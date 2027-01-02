using ActiveRoles.Dashboard.Assessments;
using ActiveRoles.Dashboard.Services;
using Microsoft.AspNetCore.Mvc;

namespace ActiveRoles.Dashboard.Pages;

public partial class SettingsModel
{
    /// <summary>Installed assessment update packs (Settings &gt; Updates &gt; Assessments).</summary>
    public IReadOnlyList<AssessmentUpdatePackInfo> AssessmentUpdatePacks { get; private set; } = [];

    /// <summary>Validation result of the last uploaded pack (preview or import).</summary>
    public ActiveRoles.Dashboard.Assessments.AssessmentUpdateValidationResult? AssessmentUpdateResult { get; private set; }

    /// <summary>True when the last upload was only previewed (not installed).</summary>
    public bool AssessmentUpdatePreviewOnly { get; private set; }

    public string? AssessmentUpdateMessage { get; private set; }

    private void LoadAssessmentUpdates()
    {
        if (!CanManageAssessmentUpdates) return;
        AssessmentUpdatePacks = _assessmentUpdates.BuildRuleSet().Packs;
    }

    public async Task<IActionResult> OnPostAssessmentUpdateUploadAsync(IFormFile? packFile, bool install)
    {
        await ResolvePermissionsAsync();
        if (!CanManageAssessmentUpdates)
            return Forbid();

        if (packFile == null || packFile.Length == 0)
        {
            AssessmentUpdateMessage = _localizer["Updates_NoFile"];
        }
        else if (packFile.Length > ActiveRoles.Dashboard.Assessments.AssessmentUpdateValidator.MaxPackBytes)
        {
            AssessmentUpdateMessage = _localizer["Updates_TooLarge"];
        }
        else
        {
            using var reader = new StreamReader(packFile.OpenReadStream());
            var json = await reader.ReadToEndAsync();
            AssessmentUpdateResult = _assessmentUpdates.Import(json, User.Identity?.Name, commit: install);
            AssessmentUpdatePreviewOnly = !install;
            if (install && AssessmentUpdateResult.IsValid)
                AssessmentUpdateMessage = _localizer["Updates_Installed", AssessmentUpdateResult.Pack!.Id, AssessmentUpdateResult.Pack.Version];
        }
        await OnGet();
        return Page();
    }

    public async Task<IActionResult> OnPostAssessmentUpdateToggleAsync(string id, bool enabled)
    {
        await ResolvePermissionsAsync();
        if (!CanManageAssessmentUpdates)
            return Forbid();
        if (_assessmentUpdates.SetEnabled(id, enabled, User.Identity?.Name))
            AssessmentUpdateMessage = _localizer[enabled ? "Updates_Enabled" : "Updates_Disabled", id];
        await OnGet();
        return Page();
    }

    public async Task<IActionResult> OnPostAssessmentUpdateRemoveAsync(string id)
    {
        await ResolvePermissionsAsync();
        if (!CanManageAssessmentUpdates)
            return Forbid();
        if (_assessmentUpdates.Remove(id))
            AssessmentUpdateMessage = _localizer["Updates_Removed", id];
        await OnGet();
        return Page();
    }

    public async Task<IActionResult> OnPostAssessmentUpdateRevertAllAsync()
    {
        await ResolvePermissionsAsync();
        if (!CanManageAssessmentUpdates)
            return Forbid();
        _assessmentUpdates.RevertAll(User.Identity?.Name);
        AssessmentUpdateMessage = _localizer["Updates_Reverted"];
        await OnGet();
        return Page();
    }
}
