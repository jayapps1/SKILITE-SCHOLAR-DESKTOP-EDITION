using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Application.Templates;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed record OutlineParentChoice(Guid? Id, string Label);

public sealed partial class ResearchWriterViewModel
{
    public ObservableCollection<OutlineParentChoice> OutlineParentChoices { get; } = [];
    [ObservableProperty] public partial string OutlineEditTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial OutlineParentChoice? OutlineEditParent { get; set; }
    [ObservableProperty] public partial int OutlineEditPosition { get; set; } = 1;
    public ObservableCollection<ResearchTemplateSummaryDto> ReplacementTemplates { get; } = [];
    public ObservableCollection<TemplateReplacementRow> TemplateReplacementRows { get; } = [];
    [ObservableProperty] public partial ResearchTemplateSummaryDto? ReplacementTemplate { get; set; }
    [ObservableProperty] public partial bool ApplyReplacementFormatting { get; set; }
    [ObservableProperty] public partial bool ResetResearcherOutline { get; set; }
    private TemplateReplacementPreview? _templateReplacementPreview;
    private void ClearOutlineEditingScope()
    {
        ReplacementTemplates.Clear(); TemplateReplacementRows.Clear(); OutlineParentChoices.Clear();
        ReplacementTemplate = null; OutlineEditParent = null; OutlineEditTitle = string.Empty;
        _templateReplacementPreview = null; ApplyReplacementFormatting = false;
        ResetResearcherOutline = false;
    }
    partial void OnResetResearcherOutlineChanged(bool value)
    {
        _templateReplacementPreview = null; TemplateReplacementRows.Clear();
    }

    partial void OnReplacementTemplateChanged(ResearchTemplateSummaryDto? value)
    {
        _templateReplacementPreview = null;
        TemplateReplacementRows.Clear();
    }

    [RelayCommand]
    private async Task PreviewTemplateReplacementAsync()
    {
        if (IsReadOnly || IsBusy || ReplacementTemplate is not { } target || _workspaceContext.Current is not { } workspace) return;
        var owner = _currentUser.ResearcherId; var session = _currentUser.ActiveSessionId;
        await FlushPendingSaveAsync();
        await RunBusyAsync(async () =>
        {
            var preview = await _documentService.PreviewTemplateReplacementAsync(workspace.Id, target.Id, ResetResearcherOutline);
            if (_workspaceContext.Current?.Id != workspace.Id || ReplacementTemplate?.Id != target.Id ||
                preview.ResetResearcherOutline != ResetResearcherOutline || _currentUser.ResearcherId != owner || _currentUser.ActiveSessionId != session || _currentUser.IsLocked) return;
            _templateReplacementPreview = preview;
            TemplateReplacementRows.Clear();
            foreach (var row in preview.Rows) TemplateReplacementRows.Add(row);
        }, "Reviewing template replacement…", "Could not review template replacement.", _logger);
    }

    [RelayCommand]
    private async Task ApplyTemplateReplacementAsync()
    {
        if (IsReadOnly || IsBusy || _templateReplacementPreview is not { } preview || _workspaceContext.Current is not { } workspace) return;
        var owner = _currentUser.ResearcherId; var session = _currentUser.ActiveSessionId;
        var applyFormatting = ApplyReplacementFormatting;
        var approved = await _dialogService.ConfirmAsync("Apply reviewed template replacement?",
            "Matched sections keep their identities and content. Unmatched template sections remain recoverable archives. A protected checkpoint retains the previous outline and formatting. Review all displayed changes before continuing.",
            "Apply replacement", "Cancel");
        if (!approved || _workspaceContext.Current?.Id != workspace.Id || _currentUser.ResearcherId != owner ||
            _currentUser.ActiveSessionId != session || _currentUser.IsLocked || _templateReplacementPreview != preview || ApplyReplacementFormatting != applyFormatting) return;
        await RunBusyAsync(async () =>
        {
            await _documentService.ReplaceTemplateAsync(new(workspace.Id, preview.TargetTemplateId,
                preview.TargetTemplateRevision, preview.DocumentRevision, true, applyFormatting, preview.ResetResearcherOutline));
            _templateReplacementPreview = null;
            TemplateReplacementRows.Clear();
        }, "Applying reviewed template…", "Could not replace the template. Review the latest outline before trying again.", _logger);
        if (_workspaceContext.Current?.Id == workspace.Id && _currentUser.ResearcherId == owner && _currentUser.ActiveSessionId == session)
            await LoadWorkspaceDocumentAsync();
    }

    [RelayCommand]
    private async Task EditOutlineAsync(string operation)
    {
        if (IsReadOnly || _workspaceContext.Current is not { } workspace || IsBusy) return;
        var owner = _currentUser.ResearcherId;
        var session = _currentUser.ActiveSessionId;
        var sectionId = SelectedSectionId;
        bool IsCurrent() => _workspaceContext.Current?.Id == workspace.Id && _currentUser.ResearcherId == owner &&
            _currentUser.ActiveSessionId == session && !_currentUser.IsLocked;
        await FlushPendingSaveAsync();
        if (!IsCurrent()) return;
        await RunBusyAsync(async () =>
        {
            var document = await _documentService.GetOrInitializeForWorkspaceAsync(workspace.Id);
            if (!IsCurrent()) return;
            var action = operation switch
            {
                "Add" => DocumentOutlineAction.Add, "Rename" => DocumentOutlineAction.Rename,
                "Move" => DocumentOutlineAction.Move, "Remove" => DocumentOutlineAction.Remove,
                "Restore" => DocumentOutlineAction.Restore,
                _ => throw new InvalidOperationException("Unknown outline action.")
            };
            var revision = document.ConcurrencyVersion;
            var confirm = false;
            if (action == DocumentOutlineAction.Remove && sectionId.HasValue)
            {
                var impact = await _documentService.PreviewOutlineRemovalAsync(workspace.Id, sectionId.Value);
                if (!IsCurrent()) return;
                confirm = await _dialogService.ConfirmAsync("Remove section and descendants?",
                    $"Retain {impact.SectionTitles.Count} section(s) in recovery: {impact.WordCount:N0} words, {impact.CitationCount} citations, {impact.FigureCount} figures and {impact.TableCount} tables. They will be excluded from the active manuscript. Restore from this outline or version history. Continue?",
                    "Remove and retain", "Cancel");
                revision = impact.DocumentRevision;
                if (!confirm || !IsCurrent()) return;
            }
            await _documentService.EditOutlineAsync(new(workspace.Id, action, sectionId, OutlineEditTitle,
                OutlineEditParent?.Id, Math.Max(0, OutlineEditPosition - 1), revision, confirm));
            if (!IsCurrent()) return;
            _notifications.ShowSuccess("Outline updated", "The previous manuscript outline is retained in protected version history.");
        }, "Updating outline…", "Could not update the document outline.", _logger);
        if (IsCurrent()) await LoadWorkspaceDocumentAsync();
    }
}
