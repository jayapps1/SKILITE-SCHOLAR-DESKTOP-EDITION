using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Domain.Export;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>
/// Phase 7B.3 Document Studio presentation state &amp; commands:
/// context-aware export scope visibility, collapsible configuration &amp; validation panels,
/// fit-page/fit-width preview controls, clean status bar (no raw page markers in the document body),
/// and quick Open in Word / Default Viewer for the most recently exported document.
/// </summary>
public sealed partial class ExportDocumentsViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfigPanelToggleLabel))]
    public partial bool IsConfigPanelVisible { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationPanelToggleLabel))]
    public partial bool IsValidationPanelVisible { get; set; } = true;

    [ObservableProperty] public partial string PreviewPageStatusBarText { get; set; } = "Click 'Compile & Preview' to inspect your academic document.";
    [ObservableProperty] public partial string PreviewAccuracyNotice { get; set; } = "Approximate layout preview compiled from the same canonical document model as export. Open the exported .docx in Microsoft Word to update the Table of Contents field and verify final pagination.";
    [ObservableProperty] public partial string? LastExportedFilePath { get; set; }

    public string ConfigPanelToggleLabel => IsConfigPanelVisible ? "Hide Settings" : "Show Settings";
    public string ValidationPanelToggleLabel => IsValidationPanelVisible
        ? $"Hide Validation ({ValidationIssues.Count})"
        : $"Show Validation ({ValidationIssues.Count})";

    public bool ShowSingleSectionSelector =>
        SelectedScope is ExportScopeKind.IndividualSection or ExportScopeKind.IndividualChapter;

    public bool ShowMultiChapterSelector =>
        SelectedScope == ExportScopeKind.SelectedChapters;

    public bool ShowDocxExportModeSelector =>
        SelectedFormat == ExportFormat.Docx;

    public bool HasLastExportedFile =>
        !string.IsNullOrWhiteSpace(LastExportedFilePath) && File.Exists(LastExportedFilePath);

    partial void OnSelectedScopeChanged(ExportScopeKind value)
    {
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

    [RelayCommand]
    private void ToggleConfigPanel() => IsConfigPanelVisible = !IsConfigPanelVisible;

    [RelayCommand]
    private void ToggleValidationPanel() => IsValidationPanelVisible = !IsValidationPanelVisible;

    [RelayCommand]
    private void FitPageZoom() => PreviewZoom = 0.85;

    [RelayCommand]
    private void FitWidthZoom() => PreviewZoom = 1.0;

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
