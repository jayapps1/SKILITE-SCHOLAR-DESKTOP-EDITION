using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Navigation;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>
/// Phase 8 Research Writer integration for inserting, updating, and managing dynamically linked
/// Diagram Studio figures and the automatic List of Figures.
/// </summary>
public sealed partial class ResearchWriterViewModel
{
    public event EventHandler<IReadOnlyDictionary<Guid, string>>? RefreshLiveFigureReferencesRequested;
    public event EventHandler<IReadOnlyDictionary<Guid, string>>? RefreshLiveTableReferencesRequested;
    public ObservableCollection<DiagramArtifactDto> WorkspaceDiagrams { get; } = [];
    public ObservableCollection<DocumentFigureAnchorDto> SectionFigures { get; } = [];
    public ObservableCollection<DocumentTableAnchorDto> DocumentTables { get; } = [];

    [ObservableProperty] public partial DiagramArtifactDto? SelectedDiagramToInsert { get; set; }
    [ObservableProperty] public partial string ListOfFiguresPreviewText { get; set; } = "No figures inserted yet.";
    [ObservableProperty] public partial string ListOfTablesPreviewText { get; set; } = "No academic tables inserted yet.";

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
        var scope = CaptureVisualScope();
        try
        {
            var diagrams = await _diagramStudioService.ListForWorkspaceAsync(workspaceId);
            if (!VisualScopeCurrent(scope)) return;
            WorkspaceDiagrams.Clear();
            foreach (var d in diagrams) WorkspaceDiagrams.Add(d);
            SelectedDiagramToInsert ??= WorkspaceDiagrams.FirstOrDefault();

            var lof = await _documentFigureService.BuildListOfFiguresAsync(workspaceId);
            if (!VisualScopeCurrent(scope)) return;
            ListOfFiguresPreviewText = lof.FormattedListText;
            RefreshLiveFigureReferencesRequested?.Invoke(this, lof.Entries.ToDictionary(f => f.Id, f => f.FigureNumberLabel));

            SectionFigures.Clear();
            if (SelectedSectionId.HasValue)
            {
                foreach (var f in lof.Entries.Where(e => e.ResearchDocumentSectionId == SelectedSectionId.Value))
                {
                    SectionFigures.Add(f);
                }
            }

            if (_activeDocumentId.HasValue)
            {
                var tables = await _documentTableService.GetDocumentTablesAsync(workspaceId, _activeDocumentId.Value);
                if (!VisualScopeCurrent(scope)) return;
                DocumentTables.Clear();
                foreach (var t in tables) DocumentTables.Add(t);
                RefreshLiveTableReferencesRequested?.Invoke(this, tables.ToDictionary(t => t.Id, t => t.FormattedLabel));
                ListOfTablesPreviewText = tables.Count == 0
                    ? "No academic tables inserted yet."
                    : string.Join("\n", tables.Select(t => $"{t.FormattedLabel}: {t.Caption} ({t.SectionTitle}){(t.IsOutdated ? " [Update Available]" : string.Empty)}"));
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
        var scope = CaptureVisualScope();
        if (!await _dialogService.ConfirmAsync("Replace inserted figure revision?",
            $"Replace {fig.FigureNumberLabel} revision {fig.SyncedDiagramRevision} with revision {fig.LatestDiagramRevision}? Review the latest image in Diagram Studio first. Existing explanatory prose will remain and may need review.",
            "Replace Figure", "Keep Current") || !VisualScopeCurrent(scope)) return;
        await _documentFigureService.UpdateFigureCaptionOrSyncAsync(scope.Workspace, fig.Id, syncToLatestRevision: true,
            expectedSyncedRevision: fig.SyncedDiagramRevision, expectedLatestDiagramRevision: fig.LatestDiagramRevision);
        if (!VisualScopeCurrent(scope)) return;
        await LoadSectionInternalAsync(scope.Workspace, scope.Section!.Value, preserveStagedVisuals: true);
        _notifications.ShowSuccess("Figure updated", $"Updated {fig.FigureNumberLabel}. Review the stored explanation against its current image.");
    }

    [RelayCommand]
    private async Task ConfirmFigureExplanationReviewedAsync(DocumentFigureAnchorDto? figure)
    {
        var scope = CaptureVisualScope();
        if (figure is null || !figure.RequiresExplanationReview || !VisualScopeCurrent(scope)) return;
        if (!await _dialogService.ConfirmAsync("Confirm explanation review", "Have you checked that this explanation accurately describes the currently inserted visual revision?",
            "Mark Reviewed", "Keep Pending") || !VisualScopeCurrent(scope)) return;
        await _documentFigureService.UpdateFigureCaptionOrSyncAsync(scope.Workspace, figure.Id, newExplanation: figure.AcademicExplanation,
            syncToLatestRevision: false, expectedSyncedRevision: figure.SyncedDiagramRevision);
        if (VisualScopeCurrent(scope)) await LoadFiguresAndDiagramsAsync(scope.Workspace);
    }

    [RelayCommand]
    private async Task RemoveSectionFigureAsync(DocumentFigureAnchorDto? fig)
    {
        if (IsReadOnly || fig is null || _workspaceContext.Current is null || !SelectedSectionId.HasValue) return;
        var scope = CaptureVisualScope();
        await _documentFigureService.RemoveFigureAsync(scope.Workspace, fig.Id);
        if (!VisualScopeCurrent(scope)) return;
        await LoadSectionInternalAsync(scope.Workspace, scope.Section!.Value, preserveStagedVisuals: true);
        _notifications.ShowSuccess("Figure removed", "Removed linked figure and recalculated figure numbering.");
    }

    [RelayCommand]
    private void InsertListOfFiguresIntoSection()
    {
        if (IsReadOnly || string.IsNullOrWhiteSpace(ListOfFiguresPreviewText)) return;
        InsertFormattedTextRequested?.Invoke(this, $"\n\n{ListOfFiguresPreviewText}\n");
        _notifications.ShowSuccess("List of Figures inserted", "Inserted dynamic List of Figures into the active section.");
    }

    [RelayCommand]
    private void OpenLiteratureMatrix() => _navigationService.NavigateTo(AppRoutes.LiteratureMatrix);

    [RelayCommand]
    private async Task SyncTableToLatestAsync(DocumentTableAnchorDto? tbl)
    {
        if (IsReadOnly || tbl is null || _workspaceContext.Current is null) return;
        await _documentTableService.SyncLinkedTableAsync(_workspaceContext.Current.Id, tbl.Id);
        if (SelectedSectionId.HasValue)
        {
            await LoadSectionInternalAsync(_workspaceContext.Current.Id, SelectedSectionId.Value);
        }
        await LoadFiguresAndDiagramsAsync(_workspaceContext.Current.Id);
        _notifications.ShowSuccess("Table updated", $"Synchronized {tbl.FormattedLabel} to the latest Literature Matrix revision.");
    }

    [RelayCommand]
    private void InsertListOfTablesIntoSection()
    {
        if (IsReadOnly || string.IsNullOrWhiteSpace(ListOfTablesPreviewText)) return;
        InsertFormattedTextRequested?.Invoke(this, $"\n\nLIST OF TABLES\n{ListOfTablesPreviewText}\n");
        _notifications.ShowSuccess("List of Tables inserted", "Inserted dynamic List of Tables into the active section.");
    }
}
