using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Domain.Diagrams;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class DiagramStudioViewModel
{
    private readonly IVisualAttachmentService? _visualAttachments;
    private readonly SkiliteScholar.Desktop.Services.VisualSectionSelection? _visualSectionSelection;
    public ObservableCollection<VisualEvidenceLibraryItemDto> VisualEvidence { get; } = [];
    public ObservableCollection<SkiliteScholar.Application.Diagrams.ExternalDiagramImportResult> OriginalSources { get; } = [];
    [ObservableProperty] public partial SkiliteScholar.Application.Diagrams.ExternalDiagramImportResult? SelectedOriginalSource { get; set; }
    partial void OnSelectedOriginalSourceChanged(SkiliteScholar.Application.Diagrams.ExternalDiagramImportResult? value) => OriginalSourceEvidenceId = value?.EvidenceId;
    [ObservableProperty] public partial VisualEvidenceLibraryItemDto? SelectedVisualEvidence { get; set; }
    [ObservableProperty] public partial VisualEvidenceClassification SelectedVisualClassification { get; set; } = VisualEvidenceClassification.OtherVisualEvidence;
    [ObservableProperty] public partial string ExternalVisualSourceLink { get; set; } = "";
    [ObservableProperty] public partial string VisualAccessibilityDescription { get; set; } = "";
    [ObservableProperty] public partial Guid? OriginalSourceEvidenceId { get; set; }
    [ObservableProperty] public partial int? OriginalSourcePageNumber { get; set; }
    public IReadOnlyList<VisualEvidenceClassification> VisualClassifications { get; } = Enum.GetValues<VisualEvidenceClassification>();
    private bool _updatingRepresentation;
    [ObservableProperty] public partial ResearchDocumentSectionSummaryDto? SuggestedReportSection { get; set; }
    private void UpdateVisualDestinationSuggestion()
    {
        var type = SelectedVisualEvidence is null ? EditDiagramType : SelectedVisualClassification switch
        {
            VisualEvidenceClassification.ConceptualFramework => DiagramType.ConceptualFramework,
            VisualEvidenceClassification.TheoreticalFramework => DiagramType.TheoreticalFramework,
            VisualEvidenceClassification.EntityRelationshipDiagram => DiagramType.EntityRelationshipDiagram,
            VisualEvidenceClassification.DatabaseSchema => DiagramType.DatabaseSchema,
            VisualEvidenceClassification.ClassDiagram => DiagramType.UmlClass,
            VisualEvidenceClassification.SequenceDiagram => DiagramType.UmlSequence,
            VisualEvidenceClassification.StateMachineDiagram => DiagramType.UmlState,
            VisualEvidenceClassification.UseCaseDiagram => DiagramType.UmlUseCase,
            VisualEvidenceClassification.ActivityDiagram => DiagramType.UmlActivity,
            VisualEvidenceClassification.DataFlowDiagram => DiagramType.DataFlowDiagram,
            VisualEvidenceClassification.Flowchart => DiagramType.Flowchart,
            VisualEvidenceClassification.SystemArchitecture => DiagramType.SystemArchitecture,
            VisualEvidenceClassification.ApplicationScreenshot => DiagramType.ApplicationScreenshot,
            VisualEvidenceClassification.InterfacePrototype => DiagramType.InterfacePrototype,
            VisualEvidenceClassification.ResearchMethodologyFlowchart => DiagramType.ResearchMethodologyFlowchart,
            VisualEvidenceClassification.ResearchProcessDiagram => DiagramType.ResearchProcessDiagram,
            VisualEvidenceClassification.StudyAreaMap => DiagramType.StudyAreaMap,
            _ => DiagramType.OtherAcademicIllustration
        };
        SuggestedReportSection = VisualSectionRecommendations.Suggest(ReportSections, type, EditTitle, SelectedVisualEvidence?.VisualMetadata?.EvidenceStatus ?? VisualEvidenceStatus.ProposedDesign);
    }
    [RelayCommand] private void UseSuggestedDestination() { if (SuggestedReportSection is not null) TargetReportSection = SuggestedReportSection; }
    partial void OnSelectedVisualClassificationChanged(VisualEvidenceClassification value) => UpdateVisualDestinationSuggestion();
    private async Task LoadDiagramDestinationAsync(DiagramArtifactDto diagram)
    {
        var scope = CaptureStudioScope(); var priorTarget = TargetReportSection?.Id;
        try
        {
            var report = await _figureService.BuildListOfFiguresAsync(scope.Workspace);
            if (!IsStudioScopeCurrent(scope) || SelectedDiagram?.Id != diagram.Id || TargetReportSection?.Id != priorTarget) return;
            var writer = _visualSectionSelection?.Get(scope.Owner, scope.Workspace);
            var associations = report.Entries.Where(f => f.DiagramArtifactId == diagram.Id).Select(f => f.ResearchDocumentSectionId).Distinct().ToArray();
            var destination = writer ?? (associations.Length == 1 ? associations[0] : (Guid?)null);
            TargetReportSection = ReportSections.FirstOrDefault(s => s.Id == destination);
        }
        catch (Exception) { /* A failed suggestion must not attach or change a manuscript. Manual destination remains available. */ }
    }
    internal void DerivedRepresentationPrepared(Guid evidenceId)
    {
        if (SelectedVisualEvidence?.EvidenceId != evidenceId) return;
        _updatingRepresentation = true;
        try { SelectedVisualEvidence = SelectedVisualEvidence with { ConcurrencyVersion = SelectedVisualEvidence.ConcurrencyVersion + 1 }; }
        finally { _updatingRepresentation = false; }
    }

    partial void OnSelectedVisualEvidenceChanged(VisualEvidenceLibraryItemDto? value)
    {
        if (value is null || _updatingRepresentation) return;
        SelectedDiagram = null; EditDiagramId = null; EditSourceSyntax = "";
        _hasAiProposal = false; GeneratedExplanationPreview = null;
        EditTitle = value.Title; EditCaption = value.Title; PreviewPngPath = value.FullLocalPath;
        SelectedVisualClassification = value.VisualMetadata?.Classification ?? VisualEvidenceClassification.OtherVisualEvidence;
        ExternalVisualSourceLink = value.VisualMetadata?.ExternalSourceLink ?? "";
        VisualAccessibilityDescription = value.VisualMetadata?.AccessibilityDescription ?? "";
        OriginalSourceEvidenceId = value.VisualMetadata?.OriginalSourceEvidenceId;
        OriginalSourcePageNumber = value.VisualMetadata?.OriginalSourcePageNumber;
        var writerSection = _visualSectionSelection?.Get(_currentUser.ResearcherId, value.WorkspaceId);
        var association = value.VisualMetadata?.SectionIds.Count == 1 ? value.VisualMetadata.SectionIds[0] : (Guid?)null;
        TargetReportSection = ReportSections.FirstOrDefault(s => s.Id == (writerSection ?? association));
        UpdateVisualDestinationSuggestion();
        ValidationStatusText = "Original visual evidence. Static images have no editable diagram model. Select a destination to attach.";
    }

    private async Task LoadVisualLibraryAsync(Guid workspace)
    {
        if (_visualAttachments is null) return;
        var scope = CaptureStudioScope();
        var items = await _visualAttachments.ListImageEvidenceForWorkspaceAsync(workspace);
        if (!IsStudioScopeCurrent(scope)) return;
        VisualEvidence.Clear();
        foreach (var item in items) VisualEvidence.Add(item);
        var originals = await _diagramService.ListExternalSourcesAsync(workspace);
        if (!IsStudioScopeCurrent(scope)) return;
        OriginalSources.Clear();
        foreach (var original in originals) OriginalSources.Add(original);
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task UploadVisualFilesAsync(CancellationToken ct)
    {
        var scope = CaptureStudioScope();
        if (_visualAttachments is null || !IsStudioScopeCurrent(scope)) return;
        var dialog = new OpenFileDialog { Title = "Upload visual evidence", Multiselect = true,
            Filter = "Visuals and source (*.png;*.jpg;*.jpeg;*.svg;*.webp;*.bmp;*.tif;*.tiff;*.drawio;*.xml;*.mmd;*.mermaid;*.puml;*.pdf)|*.png;*.jpg;*.jpeg;*.svg;*.webp;*.bmp;*.tif;*.tiff;*.drawio;*.xml;*.mmd;*.mermaid;*.puml;*.pdf|All files (*.*)|*.*" };
        if (dialog.ShowDialog() != true) return;
        var imported = 0;
        var duplicates = 0;
        foreach (var file in dialog.FileNames)
        {
            if (!IsStudioScopeCurrent(scope)) return;
            ValidationStatusText = $"Importing {Path.GetFileName(file)}; completed {imported + duplicates} of {dialog.FileNames.Length}.";
            if (!IsStudioScopeCurrent(scope)) return;
            if (ct.IsCancellationRequested) break;
            try
            {
                ValidationStatusText = $"Importing {Path.GetFileName(file)}…";
                if (Path.GetExtension(file).ToLowerInvariant() is ".drawio" or ".dio" or ".xml" or ".mmd" or ".mermaid" or ".puml" or ".plantuml" or ".pdf")
                {
                    var source = await _diagramService.ImportExternalSourceAsync(scope.Workspace, file, ct);
                    if (!IsStudioScopeCurrent(scope)) return;
                    _notifications.Show("Original source preserved", source.PreviewStatus);
                    if (source.EditableSource is not null)
                    {
                        EditDiagramId = null; SelectedDiagram = null; SelectedVisualEvidence = null;
                        EditSourceSyntax = source.EditableSource; EditTitle = Path.GetFileNameWithoutExtension(source.OriginalFileName);
                        _workingDefinition = SkiliteScholar.Application.Diagrams.DiagramDefinitionModel.Empty(EditDiagramType) with { OriginalSourceEvidenceId = source.EvidenceId };
                        _workingOrigin = DiagramOrigin.Imported; _hasAiProposal = false;
                        if (source.Classification.Type.HasValue) EditDiagramType = source.Classification.Type.Value;
                        IsSourceExpanded = true;
                    }
                    imported++;
                    continue;
                }
                var result = await _visualAttachments.ValidateAndStageFileAsync(scope.Workspace, file, ct: ct);
                if (!IsStudioScopeCurrent(scope)) return;
                if (!result.IsValid || result.Attachment is null)
                { _notifications.ShowWarning("File not imported", result.ErrorMessage ?? "Unsupported visual."); continue; }
                await _visualAttachments.SaveAttachmentToProjectEvidenceAsync(scope.Workspace, result.Attachment with
                    { OriginalSourceEvidenceId = OriginalSourceEvidenceId, OriginalSourcePageNumber = OriginalSourcePageNumber }, ct: ct);
                if (result.IsDuplicateInEvidence) duplicates++; else imported++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.Xml.XmlException)
            { if (IsStudioScopeCurrent(scope)) _notifications.ShowWarning("File not imported", ex.Message); }
        }
        if (!IsStudioScopeCurrent(scope)) return;
        await LoadVisualLibraryAsync(scope.Workspace);
        ValidationStatusText = $"{(ct.IsCancellationRequested ? "Import cancelled" : "Import finished")}: {imported} new, {duplicates} duplicate(s), {dialog.FileNames.Length} selected. Completed originals are preserved.";
    }

    private async Task InsertSelectedVisualAsync()
    {
        var scope = CaptureStudioScope();
        var visual = SelectedVisualEvidence;
        var section = TargetReportSection;
        if (_visualAttachments is null || visual is null || section is null || !IsStudioScopeCurrent(scope)) return;
        var staged = await _visualAttachments.ValidateAndStageFileAsync(scope.Workspace, visual.FullLocalPath);
        if (!IsStudioScopeCurrent(scope) || !staged.IsValid || staged.Attachment is null) return;
        var anchor = await _visualAttachments.InsertVisualAttachmentAsFigureAsync(scope.Workspace, section.Id,
            staged.Attachment with { Title = visual.Title }, captionOverride: EditCaption);
        if (IsStudioScopeCurrent(scope)) _notifications.ShowSuccess("Figure attached", $"Inserted {anchor.FigureNumberLabel} in {anchor.SectionHeading}.");
    }

    [RelayCommand] private void ShowAiTools() { IsRightPanelExpanded = true; IsLeftPanelExpanded = false; IsSourceExpanded = false; }
    [RelayCommand] private void ShowManualTools() { IsSourceExpanded = true; IsRightPanelExpanded = true; IsLeftPanelExpanded = false; CreateNewStarterDiagram(); }
    [RelayCommand] private void ExpandPreview() { IsLeftPanelExpanded = !IsLeftPanelExpanded; IsRightPanelExpanded = false; IsSourceExpanded = false; }

    private async Task SaveSelectedVisualMetadataAsync()
    {
        var scope = CaptureStudioScope();
        var visual = SelectedVisualEvidence;
        if (_visualAttachments is null || visual is null || !IsStudioScopeCurrent(scope)) return;
        var metadata = new VisualEvidenceMetadata(1, SelectedVisualClassification, true,
            visual.VisualMetadata?.EvidenceStatus ?? VisualEvidenceStatus.ProposedDesign, [], OriginalSourceEvidenceId,
            ExternalVisualSourceLink, VisualAccessibilityDescription, OriginalSourcePageNumber: OriginalSourcePageNumber);
        await _visualAttachments.UpdateVisualMetadataAsync(scope.Workspace, visual.EvidenceId, EditTitle, EditDescription,
            metadata, visual.ConcurrencyVersion);
        if (!IsStudioScopeCurrent(scope)) return;
        await LoadVisualLibraryAsync(scope.Workspace);
        SelectedVisualEvidence = VisualEvidence.FirstOrDefault(e => e.EvidenceId == visual.EvidenceId);
        ValidationStatusText = "Visual metadata saved. Original bytes and inserted occurrences are unchanged.";
    }

    [RelayCommand]
    private async Task AttachVisualToSectionAsync(string? mode)
    {
        var scope = CaptureStudioScope();
        var visual = SelectedVisualEvidence; var section = TargetReportSection;
        if (_visualAttachments is null || visual is null || section is null || !IsStudioScopeCurrent(scope))
        { _notifications.ShowWarning("Choose visual and section", "Select an uploaded visual and a destination section first."); return; }
        await _visualAttachments.SetSectionAssociationAsync(scope.Workspace, visual.EvidenceId, section.Id, mode != "remove");
        if (IsStudioScopeCurrent(scope)) ValidationStatusText = mode == "remove" ? "Context association removed. Original and inserted figures retained." : "Visual associated with the selected section. Choose Insert Figure to create a manuscript occurrence.";
    }

    [RelayCommand]
    private async Task ExportOriginalAsync()
    {
        var scope = CaptureStudioScope();
        var path = SelectedVisualEvidence?.FullLocalPath ?? SelectedOriginalSource?.ManagedOriginalPath;
        var name = SelectedVisualEvidence?.OriginalFileName ?? SelectedOriginalSource?.OriginalFileName;
        if (!IsStudioScopeCurrent(scope) || path is null || name is null) return;
        var dialog = new SaveFileDialog { Title = "Export unchanged original", FileName = Path.GetFileName(name), Filter = "Original file|*.*" };
        if (dialog.ShowDialog() != true || !IsStudioScopeCurrent(scope)) return;
        await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var destination = new FileStream(dialog.FileName, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await source.CopyToAsync(destination);
        if (IsStudioScopeCurrent(scope)) _notifications.ShowSuccess("Original exported", "The original bytes were copied without conversion.");
    }

    [RelayCommand]
    private async Task ArchiveSelectedVisualAsync()
    {
        var scope = CaptureStudioScope(); var visual = SelectedVisualEvidence;
        var evidenceId = visual?.EvidenceId ?? SelectedOriginalSource?.EvidenceId;
        if (!IsStudioScopeCurrent(scope) || evidenceId is null) return;
        var count = visual?.VisualMetadata?.SectionIds.Count ?? 0;
        if (!await _dialogService.ConfirmAsync("Archive visual evidence?",
            $"This item has {count} section context association(s). Archive it from active evidence? Its original file, inserted figures and revision/recovery dependencies will be retained. Restore it through Project Evidence.",
            "Archive", "Cancel") || !IsStudioScopeCurrent(scope)) return;
        await _diagramService.ArchiveEvidenceAsync(scope.Workspace, evidenceId.Value);
        if (!IsStudioScopeCurrent(scope)) return;
        SelectedVisualEvidence = null; SelectedOriginalSource = null; PreviewPngPath = null;
        await LoadVisualLibraryAsync(scope.Workspace);
        ValidationStatusText = "Visual archived. Originals and inserted manuscript figures are retained.";
    }

    [RelayCommand]
    private async Task RefineSelectedDiagramAsync()
    {
        if (SelectedDiagram is null || string.IsNullOrWhiteSpace(SelectedDiagram.SourceSyntax))
        { _notifications.ShowWarning("Editable source required", "Select an editable diagram. A static image is preserved as an original and is not an editable model."); return; }
        SelectedAiAction = SkiliteScholar.Application.Diagrams.AiDiagramAction.ModifyRelationships;
        await GenerateAiDiagramAndOptionallyInsertCommand.ExecuteAsync("preview");
    }

    [RelayCommand]
    private void RejectDiagramProposal()
    {
        if (SelectedDiagram is not null) OnSelectedDiagramChanged(SelectedDiagram);
        else CreateNewStarterDiagram();
        GeneratedExplanationPreview = null;
        ValidationStatusText = "Proposal rejected. Saved diagrams and manuscript figures were preserved.";
    }
}
