using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class RepairableUnresolvedCitationItem : ObservableObject
{
    public UnresolvedManuscriptCitationDto Finding { get; }
    [ObservableProperty] public partial WorkspaceReferenceDto? SelectedReference { get; set; }

    public RepairableUnresolvedCitationItem(UnresolvedManuscriptCitationDto finding)
    {
        Finding = finding;
    }
}

/// <summary>
/// Phase 7B.3A Document Studio presentation state &amp; commands:
/// two-column A4 workspace, simplified Entire Project vs. Selected Content workflow,
/// collapsible settings &amp; on-demand Academic Quality Review drawer,
/// separated Draft vs. Final Publication exports, workspace citation-style synchronization,
/// and safe researcher-confirmed Review &amp; Repair Citations dialog.
/// </summary>
public sealed partial class ExportDocumentsViewModel
{
    public ObservableCollection<RepairableUnresolvedCitationItem> UnresolvedCitationItems { get; } = [];
    public ObservableCollection<WorkspaceReferenceDto> AvailableRepairReferences { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfigPanelToggleLabel))]
    public partial bool IsConfigPanelVisible { get; set; } = true;

    // On-demand Academic Quality Review drawer (default closed so A4 preview gets full ~70% width!)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationPanelToggleLabel))]
    public partial bool IsValidationPanelVisible { get; set; }

    [ObservableProperty] public partial bool IsCitationRepairDialogOpen { get; set; }
    [ObservableProperty] public partial string CitationRepairStatusText { get; set; } = string.Empty;
    [ObservableProperty] public partial int UnresolvedCitationCount { get; set; }

    [ObservableProperty] public partial string PreviewPageStatusBarText { get; set; } = "Click 'Compile & Preview' to inspect your academic document.";
    [ObservableProperty] public partial string PreviewAccuracyNotice { get; set; } = "Approximate layout preview compiled from the same canonical document model as export. Open the exported .docx in Microsoft Word to update the Table of Contents field and verify final pagination.";
    [ObservableProperty] public partial string? LastExportedFilePath { get; set; }

    public string ConfigPanelToggleLabel => IsConfigPanelVisible ? "Hide Settings" : "Show Settings";
    public string ValidationPanelToggleLabel => $"Academic Quality Review ({ValidationIssues.Count})";

    public bool IsEntireProjectSelected
    {
        get => SelectedScope == ExportScopeKind.CompleteProject;
        set
        {
            if (value && SelectedScope != ExportScopeKind.CompleteProject)
            {
                SelectedScope = ExportScopeKind.CompleteProject;
            }
        }
    }

    public bool IsSelectedContentMode
    {
        get => SelectedScope != ExportScopeKind.CompleteProject;
        set
        {
            if (value && SelectedScope == ExportScopeKind.CompleteProject)
            {
                SelectedScope = ExportScopeKind.SelectedChapters;
            }
        }
    }

    public bool ShowSingleSectionSelector =>
        SelectedScope is ExportScopeKind.IndividualSection or ExportScopeKind.IndividualChapter;

    public bool ShowMultiChapterSelector =>
        SelectedScope == ExportScopeKind.SelectedChapters;

    public bool ShowDocxExportModeSelector =>
        SelectedFormat == ExportFormat.Docx;

    public bool HasLastExportedFile =>
        !string.IsNullOrWhiteSpace(LastExportedFilePath) && File.Exists(LastExportedFilePath);

    public bool HasUnresolvedCitations => UnresolvedCitationCount > 0;

    partial void OnSelectedScopeChanged(ExportScopeKind value)
    {
        OnPropertyChanged(nameof(IsEntireProjectSelected));
        OnPropertyChanged(nameof(IsSelectedContentMode));
        OnPropertyChanged(nameof(ShowSingleSectionSelector));
        OnPropertyChanged(nameof(ShowMultiChapterSelector));
    }

    partial void OnSelectedFormatChanged(ExportFormat value)
    {
        OnPropertyChanged(nameof(ShowDocxExportModeSelector));
    }

    partial void OnLastExportedFilePathChanged(string? value)
    {
        OnPropertyChanged(nameof(HasLastExportedFile));
    }

    partial void OnUnresolvedCitationCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasUnresolvedCitations));
    }

    [RelayCommand]
    private void ToggleConfigPanel() => IsConfigPanelVisible = !IsConfigPanelVisible;

    [RelayCommand]
    private void ToggleValidationPanel() => IsValidationPanelVisible = !IsValidationPanelVisible;

    [RelayCommand]
    private void FitPageZoom() => PreviewZoom = 0.85;

    [RelayCommand]
    private void FitWidthZoom() => PreviewZoom = 1.0;

    [RelayCommand]
    private void SelectAllChapters()
    {
        foreach (var ch in TopChapters) ch.IsSelected = true;
    }

    [RelayCommand]
    private void ClearSelectedChapters()
    {
        foreach (var ch in TopChapters) ch.IsSelected = false;
    }

    [RelayCommand]
    private void OpenResearchWriter() => _navigationService.NavigateTo(AppRoutes.ResearchWriter);

    [RelayCommand]
    private void OpenReferenceLibrary() => _navigationService.NavigateTo(AppRoutes.ReferencesCitations);

    [RelayCommand]
    private async Task SyncWorkspaceCitationStyleAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null) return;

        if (_citationService is not null)
        {
            await RunBusyAsync(async () =>
            {
                await _citationService.SetDocumentCitationStyleAsync(active.Id, SelectedCitationStyle);
                await _citationService.RefreshInlineCitationsAsync(active.Id);
                await CompilePreviewCommand.ExecuteAsync(null);
                _notifications.ShowSuccess("Citation style synchronized", $"Updated manuscript citations and preview to {SelectedCitationStyle}.");
            }, "Synchronizing citation style…", "Could not update citation style.", _logger);
        }
        else
        {
            await CompilePreviewCommand.ExecuteAsync(null);
        }
    }

    [RelayCommand]
    private async Task ExportDraftDocxAsync()
    {
        SelectedFormat = ExportFormat.Docx;
        SelectedDocxExportMode = DocxExportMode.EditableResearchDocument;
        await ExportDocumentCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task ExportDraftPdfAsync()
    {
        SelectedFormat = ExportFormat.Pdf;
        await ExportDocumentCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task ExportFinalSubmissionDocxAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null) return;

        // Final academic submission must not silently export unresolved [E#] evidence markers!
        if (_citationRepairService is not null)
        {
            var unresolved = await _citationRepairService.ScanUnresolvedCitationsAsync(active.Id);
            UnresolvedCitationCount = unresolved.Count;
            if (unresolved.Count > 0)
            {
                _notifications.ShowWarning(
                    "Unresolved evidence markers detected",
                    $"Final publication export is blocked while {unresolved.Count} unresolved internal marker(s) (e.g. [E1]) remain. Use 'Review & Repair Citations' first, or use Draft Export.");
                await OpenCitationRepairDialogAsync();
                return;
            }
        }

        SelectedFormat = ExportFormat.Docx;
        SelectedDocxExportMode = DocxExportMode.AcademicSubmission;
        await ExportDocumentCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task OpenCitationRepairDialogAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null || _citationRepairService is null)
        {
            _notifications.ShowWarning("Citation repair unavailable", "Select an active workspace to inspect unresolved citations.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            var findings = await _citationRepairService.ScanUnresolvedCitationsAsync(active.Id);
            UnresolvedCitationItems.Clear();
            foreach (var f in findings)
            {
                UnresolvedCitationItems.Add(new RepairableUnresolvedCitationItem(f));
            }
            UnresolvedCitationCount = findings.Count;

            AvailableRepairReferences.Clear();
            if (_referenceLibrary is not null)
            {
                var refs = await _referenceLibrary.ListForWorkspaceAsync(active.Id);
                foreach (var r in refs) AvailableRepairReferences.Add(r);
            }

            CitationRepairStatusText = findings.Count == 0
                ? "No unresolved internal evidence markers ([E1], [E2], etc.) were found in this manuscript."
                : $"Found {findings.Count} unresolved marker(s). Select the matching verified reference for each marker you want to repair. A backup revision is created automatically before applying.";
            IsCitationRepairDialogOpen = true;
        }, "Scanning manuscript for unresolved citations…", "Could not scan citations.", _logger);
    }

    [RelayCommand]
    private void CloseCitationRepairDialog()
    {
        IsCitationRepairDialogOpen = false;
    }

    [RelayCommand]
    private async Task ApplyApprovedCitationRepairsAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null || _citationRepairService is null) return;

        var approved = UnresolvedCitationItems
            .Where(i => i.SelectedReference is not null)
            .Select(i => new ApprovedCitationRepairItem(i.Finding.SectionId, i.Finding.EvidenceOrdinal, i.SelectedReference!.Id))
            .ToList();

        if (approved.Count == 0)
        {
            _notifications.ShowWarning("No references selected", "Choose a target reference from your workspace library for at least one unresolved marker.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            var result = await _citationRepairService.ApplyApprovedRepairsAsync(
                new ApplyCitationRepairsRequest(active.Id, approved));
            UnresolvedCitationCount = result.RemainingUnresolvedCount;
            IsCitationRepairDialogOpen = false;
            await CompilePreviewCommand.ExecuteAsync(null);
            _notifications.ShowSuccess("Citations repaired", result.SummaryMessage);
        }, "Creating backup and applying citation repairs…", "Could not apply citation repairs.", _logger);
    }

    [RelayCommand]
    private void OpenLastExportedDocument()
    {
        if (string.IsNullOrWhiteSpace(LastExportedFilePath) || !File.Exists(LastExportedFilePath))
        {
            _notifications.ShowWarning("No exported file", "Export a Word or PDF document first.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(LastExportedFilePath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _notifications.ShowError("Cannot open document", ex.Message);
        }
    }
}
