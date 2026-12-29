using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Desktop.Controls;
using SkiliteScholar.Desktop.ViewModels.Pages;

namespace SkiliteScholar.Desktop.Views.Pages;

public partial class ExportDocumentsView : UserControl
{
    private ExportDocumentsViewModel? _vm;
    private readonly DispatcherTimer _autosaveTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    public ExportDocumentsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
        _autosaveTimer.Tick += async (_, _) =>
        {
            _autosaveTimer.Stop();
            if (_vm is not null && !await _vm.FlushPendingEditorChangesAsync())
            {
                if ((_vm.HasUnsavedStructureChanges && (_vm.ActiveSectionSaveStatus.Contains("newer", StringComparison.OrdinalIgnoreCase) || _vm.ActiveSectionSaveStatus.Contains("pending", StringComparison.OrdinalIgnoreCase)))
                    || (_vm.HasUnsavedFinalDocumentChanges && (_vm.FinalEditorSaveStatusText.Contains("newer", StringComparison.OrdinalIgnoreCase) || _vm.FinalEditorSaveStatusText.Contains("pending", StringComparison.OrdinalIgnoreCase))))
                    _autosaveTimer.Start();
            }
        };

        StructureSectionEditor.SaveRequested += OnStructureEditorSaveRequested;
        StructureSectionEditor.InsertCitationRequested += (_, _) => _vm?.OpenInsertCitationModal(forFinalEditor: false);
        StructureSectionEditor.InsertFigureRequested += (_, _) => _vm?.OpenDiagramStudioCommand.Execute(null);
        StructureSectionEditor.ContentModified += (_, _) =>
        {
            _vm?.NotifyStructureEditorModified();
            _autosaveTimer.Stop();
            _autosaveTimer.Start();
        };
        StructureSectionEditor.FocusModeToggled += (_, isFocus) =>
        {
            if (_vm is not null) _vm.IsStructureSidebarVisible = !isFocus;
        };

        FinalDocumentEditor.SaveRequested += OnFinalEditorSaveRequested;
        FinalDocumentEditor.InsertCitationRequested += (_, _) =>
        {
            if (_vm is null) return;
            var selectedSections = FinalDocumentEditor.GetSelectedSectionIds();
            var caretSection = FinalDocumentEditor.TryGetActiveSectionIdAtCaret();
            _vm.OpenInsertCitationModal(
                forFinalEditor: true,
                caretSectionId: caretSection,
                isCrossSectionSelection: selectedSections.Count > 1);
        };
        FinalDocumentEditor.InsertFigureRequested += (_, _) => _vm?.OpenDiagramStudioCommand.Execute(null);
        FinalDocumentEditor.ContentModified += (_, _) =>
        {
            _vm?.NotifyFinalEditorModified();
            _autosaveTimer.Stop();
            _autosaveTimer.Start();
        };
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachVm();
        _vm = e.NewValue as ExportDocumentsViewModel;
        if (_vm is not null)
        {
            _vm.RegisterEditorFlushProvider(PersistPendingEditorChangesAsync);
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.SectionEditorLoadRequested += OnSectionEditorLoadRequested;
            _vm.FinalDocumentLoadRequested += OnFinalDocumentLoadRequested;
            _vm.EditorCitationInserted += OnEditorCitationInserted;
            _vm.EditorCitationLabelsRefreshed += OnEditorCitationLabelsRefreshed;
            _vm.EditorBibliographyRefreshed += OnEditorBibliographyRefreshed;
        }
    }

    private async void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _autosaveTimer.Stop();
        if (_vm is not null) await _vm.FlushPendingEditorChangesAsync();
        DetachVm();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null) return;
        if (e.PropertyName == nameof(ExportDocumentsViewModel.ActiveSectionSaveStatus))
            StructureSectionEditor.SetSaveStatus(_vm.ActiveSectionSaveStatus);
        if (e.PropertyName == nameof(ExportDocumentsViewModel.FinalEditorSaveStatusText))
            FinalDocumentEditor.SetSaveStatus(_vm.FinalEditorSaveStatusText);
    }

    private async Task<bool> PersistPendingEditorChangesAsync()
    {
        var vm = _vm;
        if (vm is null) return false;
        _autosaveTimer.Stop();
        if (vm.HasUnsavedStructureChanges && vm.HasUnsavedFinalDocumentChanges)
        {
            vm.ActiveSectionSaveStatus = "Both editors have pending edits. Save and review one editor before reconciling the other.";
            vm.FinalEditorSaveStatusText = vm.ActiveSectionSaveStatus;
            return false;
        }
        try
        {
            if (vm.HasUnsavedStructureChanges)
            {
                var (content, plainText) = StructureSectionEditor.CaptureStructuredSection();
                return await vm.SaveActiveSectionFromEditorAsync(content, plainText);
            }
            if (vm.HasUnsavedFinalDocumentChanges)
                return await vm.SaveFinalDocumentFromEditorAsync(FinalDocumentEditor.CaptureAssembledSectionsById());
            return true;
        }
        catch (Exception ex)
        {
            vm.FinalEditorSaveStatusText = $"Save failed; edits preserved. Retry Save. {ex.Message}";
            return false;
        }
    }

    private void DetachVm()
    {
        if (_vm is null) return;
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.SectionEditorLoadRequested -= OnSectionEditorLoadRequested;
        _vm.FinalDocumentLoadRequested -= OnFinalDocumentLoadRequested;
        _vm.EditorCitationInserted -= OnEditorCitationInserted;
        _vm.EditorCitationLabelsRefreshed -= OnEditorCitationLabelsRefreshed;
        _vm.EditorBibliographyRefreshed -= OnEditorBibliographyRefreshed;
    }

    private void OnSectionEditorLoadRequested(object? sender, ResearchDocumentSectionDetailDto detail)
    {
        if (_vm is null) return;
        var fmt = new DocumentFormattingSettingsDto(
            string.IsNullOrWhiteSpace(_vm.FontFamily) ? "Times New Roman" : _vm.FontFamily,
            _vm.BodyFontSizePt > 0 ? _vm.BodyFontSizePt : 12.0,
            _vm.LineSpacing is >= 1.0 and <= 3.0 ? _vm.LineSpacing : 1.5,
            6.0,
            Domain.Writer.DocumentPaperAppearance.LightPaper);

        StructureSectionEditor.ConfigurePageLayout(
            fmt, _vm.MarginLeftInches, _vm.MarginRightInches, _vm.MarginTopInches, _vm.MarginBottomInches);
        StructureSectionEditor.LoadStructuredSection(detail.Content, fmt, workspaceRootPath: _vm.ActiveWorkspaceRootPath);
    }

    private void OnFinalDocumentLoadRequested(object? sender, AssembledFinalDocumentPayload payload)
    {
        FinalDocumentEditor.ConfigurePageLayout(
            payload.Formatting,
            payload.MarginLeftInches,
            payload.MarginRightInches,
            payload.MarginTopInches,
            payload.MarginBottomInches);

        var inputs = payload.Sections
            .Select(s => new FlowDocumentStructuredSerializer.AssembledSectionInput(
                s.Id,
                string.IsNullOrWhiteSpace(s.DisplayNumber) ? s.Title : $"{s.DisplayNumber} {s.Title}",
                s.NestingLevel,
                s.Content))
            .ToList();

        var assembled = FlowDocumentStructuredSerializer.BuildAssembledFinalFlowDocument(
            payload.DocumentTitle,
            payload.Subtitle,
            payload.InstitutionName,
            payload.StudentName,
            payload.SupervisorName,
            payload.AcademicYear,
            inputs,
            payload.BibliographyEntries,
            payload.Formatting,
            workspaceRootPath: _vm?.ActiveWorkspaceRootPath,
            FinalDocumentEditor.Foreground);

        FinalDocumentEditor.Document = assembled;
        FinalDocumentEditor.SetSaveStatus("Assembled & Ready");
    }

    private void OnEditorCitationInserted(object? sender, (bool IsFinalEditor, Guid AnchorId, string FormattedInTextLabel) item)
    {
        var target = item.IsFinalEditor ? FinalDocumentEditor : StructureSectionEditor;
        target.InsertLiveCitationRun(item.AnchorId, item.FormattedInTextLabel);
    }

    private void OnEditorBibliographyRefreshed(object? sender, IReadOnlyList<string> entries) =>
        FinalDocumentEditor.RefreshBibliographyMetadata(entries);

    private void OnEditorCitationLabelsRefreshed(object? sender, IReadOnlyDictionary<Guid, string> labelMap)
    {
        StructureSectionEditor.RefreshCitationLabels(labelMap);
        FinalDocumentEditor.RefreshCitationLabels(labelMap);
    }

    private async void OnStructureEditorSaveRequested(object? sender, EventArgs e)
    {
        if (_vm is null) return;
        var (content, plainText) = StructureSectionEditor.CaptureStructuredSection();
        if (await _vm.SaveActiveSectionFromEditorAsync(content, plainText))
            await _vm.CompilePreviewCommand.ExecuteAsync(null);
        StructureSectionEditor.SetSaveStatus(_vm.ActiveSectionSaveStatus);
    }

    private async void OnFinalEditorSaveRequested(object? sender, EventArgs e)
    {
        if (_vm is null) return;
        var map = FinalDocumentEditor.CaptureAssembledSectionsById();
        if (await _vm.SaveFinalDocumentFromEditorAsync(map))
            await _vm.CompilePreviewCommand.ExecuteAsync(null);
        FinalDocumentEditor.SetSaveStatus(_vm.FinalEditorSaveStatusText);
    }

    private void OnSaveFinalDocumentButtonClick(object sender, RoutedEventArgs e)
    {
        OnFinalEditorSaveRequested(sender, EventArgs.Empty);
    }
}
