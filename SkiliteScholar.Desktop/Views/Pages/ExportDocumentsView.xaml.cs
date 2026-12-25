using System.Windows;
using System.Windows.Controls;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Desktop.Controls;
using SkiliteScholar.Desktop.ViewModels.Pages;

namespace SkiliteScholar.Desktop.Views.Pages;

public partial class ExportDocumentsView : UserControl
{
    private ExportDocumentsViewModel? _vm;

    public ExportDocumentsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;

        StructureSectionEditor.SaveRequested += OnStructureEditorSaveRequested;
        StructureSectionEditor.InsertCitationRequested += (_, _) => _vm?.OpenInsertCitationModal(forFinalEditor: false);
        StructureSectionEditor.InsertFigureRequested += (_, _) => _vm?.OpenDiagramStudioCommand.Execute(null);
        StructureSectionEditor.ContentModified += (_, _) =>
        {
            if (_vm is not null) _vm.ActiveSectionSaveStatus = "Unsaved edits";
        };
        StructureSectionEditor.FocusModeToggled += (_, isFocus) =>
        {
            if (_vm is not null) _vm.IsStructureSidebarVisible = !isFocus;
        };

        FinalDocumentEditor.SaveRequested += OnFinalEditorSaveRequested;
        FinalDocumentEditor.InsertCitationRequested += (_, _) => _vm?.OpenInsertCitationModal(forFinalEditor: true);
        FinalDocumentEditor.InsertFigureRequested += (_, _) => _vm?.OpenDiagramStudioCommand.Execute(null);
        FinalDocumentEditor.ContentModified += (_, _) =>
        {
            if (_vm is not null) _vm.HasUnsavedFinalDocumentChanges = true;
        };
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachVm();
        _vm = e.NewValue as ExportDocumentsViewModel;
        if (_vm is not null)
        {
            _vm.SectionEditorLoadRequested += OnSectionEditorLoadRequested;
            _vm.FinalDocumentLoadRequested += OnFinalDocumentLoadRequested;
            _vm.EditorCitationInserted += OnEditorCitationInserted;
            _vm.EditorCitationLabelsRefreshed += OnEditorCitationLabelsRefreshed;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => DetachVm();

    private void DetachVm()
    {
        if (_vm is null) return;
        _vm.SectionEditorLoadRequested -= OnSectionEditorLoadRequested;
        _vm.FinalDocumentLoadRequested -= OnFinalDocumentLoadRequested;
        _vm.EditorCitationInserted -= OnEditorCitationInserted;
        _vm.EditorCitationLabelsRefreshed -= OnEditorCitationLabelsRefreshed;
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
        StructureSectionEditor.LoadStructuredSection(detail.Content, fmt, workspaceRootPath: null);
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
            workspaceRootPath: null,
            FinalDocumentEditor.Foreground);

        FinalDocumentEditor.Document = assembled;
        FinalDocumentEditor.SetSaveStatus("Assembled & Ready");
    }

    private void OnEditorCitationInserted(object? sender, (bool IsFinalEditor, Guid AnchorId, string FormattedInTextLabel) item)
    {
        var target = item.IsFinalEditor ? FinalDocumentEditor : StructureSectionEditor;
        target.InsertLiveCitationRun(item.AnchorId, item.FormattedInTextLabel);
    }

    private void OnEditorCitationLabelsRefreshed(object? sender, IReadOnlyDictionary<Guid, string> labelMap)
    {
        StructureSectionEditor.RefreshCitationLabels(labelMap);
        FinalDocumentEditor.RefreshCitationLabels(labelMap);
    }

    private async void OnStructureEditorSaveRequested(object? sender, EventArgs e)
    {
        if (_vm is null) return;
        var (content, plainText) = StructureSectionEditor.CaptureStructuredSection();
        await _vm.SaveActiveSectionFromEditorAsync(content, plainText);
        StructureSectionEditor.SetSaveStatus("Saved");
    }

    private async void OnFinalEditorSaveRequested(object? sender, EventArgs e)
    {
        if (_vm is null) return;
        var map = FinalDocumentEditor.CaptureAssembledSectionsById();
        await _vm.SaveFinalDocumentFromEditorAsync(map);
        FinalDocumentEditor.SetSaveStatus("Saved");
    }

    private void OnSaveFinalDocumentButtonClick(object sender, RoutedEventArgs e)
    {
        OnFinalEditorSaveRequested(sender, EventArgs.Empty);
    }
}
