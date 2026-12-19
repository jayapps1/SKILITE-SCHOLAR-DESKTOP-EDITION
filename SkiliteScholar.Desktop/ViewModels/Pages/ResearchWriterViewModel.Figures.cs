using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Navigation;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>
/// Phase 8 Research Writer integration for inserting, updating, and managing dynamically linked
/// Diagram Studio figures and the automatic List of Figures.
/// </summary>
public sealed partial class ResearchWriterViewModel
{
    public ObservableCollection<DiagramArtifactDto> WorkspaceDiagrams { get; } = [];
    public ObservableCollection<DocumentFigureAnchorDto> SectionFigures { get; } = [];

    [ObservableProperty] public partial DiagramArtifactDto? SelectedDiagramToInsert { get; set; }
    [ObservableProperty] public partial string ListOfFiguresPreviewText { get; set; } = "No figures inserted yet.";

    [RelayCommand]
    private void OpenFiguresTab()
    {
        IsRightPanelExpanded = true;
        RightPanelSelectedTabIndex = 5;
    }

    [RelayCommand]
    private void OpenDiagramStudio() => _navigationService.NavigateTo(AppRoutes.DiagramStudio);

    private async Task LoadFiguresAndDiagramsAsync(Guid workspaceId)
    {
        try
        {
            var diagrams = await _diagramStudioService.ListForWorkspaceAsync(workspaceId);
            WorkspaceDiagrams.Clear();
            foreach (var d in diagrams) WorkspaceDiagrams.Add(d);
            SelectedDiagramToInsert ??= WorkspaceDiagrams.FirstOrDefault();

            var lof = await _documentFigureService.BuildListOfFiguresAsync(workspaceId);
            ListOfFiguresPreviewText = lof.FormattedListText;

            SectionFigures.Clear();
            if (SelectedSectionId.HasValue)
            {
                foreach (var f in lof.Entries.Where(e => e.ResearchDocumentSectionId == SelectedSectionId.Value))
                {
                    SectionFigures.Add(f);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not load diagrams or List of Figures.");
        }
    }

    [RelayCommand]
    private async Task InsertExistingDiagramIntoSectionAsync()
    {
        if (IsReadOnly || _workspaceContext.Current is null || !SelectedSectionId.HasValue || SelectedDiagramToInsert is null)
        {
            _notifications.ShowWarning("Select a diagram", "Create or select a diagram in Diagram Studio first.");
            return;
        }

        await FlushPendingSaveAsync();
        try
        {
            var fig = await _documentFigureService.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(
                _workspaceContext.Current.Id,
                SelectedSectionId.Value,
                SelectedDiagramToInsert.Id,
                SelectedDiagramToInsert.Caption));

            await LoadSectionInternalAsync(_workspaceContext.Current.Id, SelectedSectionId.Value);
            await LoadFiguresAndDiagramsAsync(_workspaceContext.Current.Id);
            _notifications.ShowSuccess("Figure inserted", $"Inserted {fig.FigureNumberLabel}: {fig.Caption}");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not insert diagram", ex.Message);
        }
    }

    [RelayCommand]
    private async Task SyncFigureToLatestAsync(DocumentFigureAnchorDto? fig)
    {
        if (IsReadOnly || fig is null || _workspaceContext.Current is null || !SelectedSectionId.HasValue) return;
        await _documentFigureService.UpdateFigureCaptionOrSyncAsync(_workspaceContext.Current.Id, fig.Id, syncToLatestRevision: true);
        await LoadSectionInternalAsync(_workspaceContext.Current.Id, SelectedSectionId.Value);
        await LoadFiguresAndDiagramsAsync(_workspaceContext.Current.Id);
        _notifications.ShowSuccess("Figure updated", $"Synchronized {fig.FigureNumberLabel} to Revision {fig.LatestDiagramRevision}.");
    }

    [RelayCommand]
    private async Task RemoveSectionFigureAsync(DocumentFigureAnchorDto? fig)
    {
        if (IsReadOnly || fig is null || _workspaceContext.Current is null || !SelectedSectionId.HasValue) return;
        await _documentFigureService.RemoveFigureAsync(_workspaceContext.Current.Id, fig.Id);
        await LoadSectionInternalAsync(_workspaceContext.Current.Id, SelectedSectionId.Value);
        await LoadFiguresAndDiagramsAsync(_workspaceContext.Current.Id);
        _notifications.ShowSuccess("Figure removed", "Removed linked figure and recalculated figure numbering.");
    }

    [RelayCommand]
    private void InsertListOfFiguresIntoSection()
    {
        if (IsReadOnly || string.IsNullOrWhiteSpace(ListOfFiguresPreviewText)) return;
        InsertFormattedTextRequested?.Invoke(this, $"\n\n{ListOfFiguresPreviewText}\n");
        _notifications.ShowSuccess("List of Figures inserted", "Inserted dynamic List of Figures into the active section.");
    }
}
