using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Desktop.Services;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class ResearchStarterViewModel
{
    private readonly ResearchContextSubscription? _sharedResearchSubscription;
    private readonly IResearchComponentSynchronizationService? _researchSynchronization;
    private bool _sharedResearchRefreshPending;
    [ObservableProperty] public partial string ResearchContextStatus { get; set; } = "Saving research context makes these entered components available throughout the workspace; it does not establish objective achievement.";
    [ObservableProperty] public partial string ResearchRestorationReason { get; set; } = "";
    public ObservableCollection<AlignmentComponent> ArchivedResearchComponents { get; } = [];

    private void OnSharedResearchIdle(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IsBusy) or nameof(HasUnsavedChanges) && _sharedResearchRefreshPending && !IsBusy && !HasUnsavedChanges)
        { _sharedResearchRefreshPending = false; _sharedResearchSubscription?.RequestRefresh(); }
    }
    private async Task RefreshStarterSharedResearchAsync()
    {
        if (_workspaceContext.Current is not { } active || _loadedWorkspaceId != active.Id) return;
        if (HasUnsavedChanges || IsBusy || _isSaving)
        {
            _sharedResearchRefreshPending = true;
            ResearchContextStatus = "Shared research changed. Your unsaved entries are preserved. Use Review Shared Research before replacing or saving older components.";
            return;
        }
        var dto = await _starterService.GetForWorkspaceAsync(active.Id);
        if (_workspaceContext.Current != active || HasUnsavedChanges || _loadedWorkspaceId != active.Id) return;
        if (dto is not null && dto.WorkspaceId == active.Id) ApplyDto(dto);
        if (_researchSynchronization is not null)
        {
            var structure = await _researchSynchronization.GetCanonicalStructureAsync(active.Id);
            if (_workspaceContext.Current != active || HasUnsavedChanges || _loadedWorkspaceId != active.Id) return;
            ArchivedResearchComponents.Clear(); foreach (var c in structure.Archived) ArchivedResearchComponents.Add(c);
        }
        ResearchContextStatus = "Shared research objectives and questions are current and available to Writer, questionnaire mapping and analysis. Approval does not establish objective achievement.";
    }

    [RelayCommand] private async Task ReviewSharedResearchAsync()
    {
        if (HasUnsavedChanges && !await _dialogService.ConfirmAsync("Review shared research?",
            "Reloading shared research replaces your unsaved Starter entries. Cancel to preserve and review your local wording first.", "Reload shared research", "Keep local edits", isDestructive: true)) return;
        if (HasUnsavedChanges) HasUnsavedChanges = false;
        await RefreshStarterSharedResearchAsync();
    }

    [RelayCommand] private async Task RestoreResearchComponentAsync(AlignmentComponent? component)
    {
        if (component is null || _researchSynchronization is null || _workspaceContext.Current is not { } active || string.IsNullOrWhiteSpace(ResearchRestorationReason))
        { ResearchContextStatus = "Enter a reason before restoring an archived research component."; return; }
        try
        {
            var structure = await _researchSynchronization.GetCanonicalStructureAsync(active.Id);
            if (_workspaceContext.Current != active || structure.Archived.All(c => c.Id != component.Id || c.Kind != component.Kind)) return;
            var impact = _alignmentService is null ? null : await _alignmentService.PreviewImpactAsync(active.Id, component.Id);
            if (_workspaceContext.Current != active) return;
            if (!await _dialogService.ConfirmAsync("Restore archived research component?",
                $"{component.Text}\n\nReview {impact?.Questionnaires.Count ?? 0} affected instrument(s) and {impact?.Findings.Count ?? 0} finding(s). Historical responses and statistics will be preserved.", "Restore after review", "Cancel", isDestructive: false)) return;
            if (_workspaceContext.Current != active) return;
            await _researchSynchronization.SetComponentArchivedAsync(new(active.Id, component.Id, component.Kind, structure.Context.Fingerprint, true, ResearchRestorationReason), false);
            await RefreshStarterSharedResearchAsync();
        }
        catch (Exception ex) { ResearchContextStatus = "Restoration was not completed. Refresh the research context and retry after reviewing the impact."; _logger.LogWarning(ex, "Research component restoration failed"); }
    }
}
