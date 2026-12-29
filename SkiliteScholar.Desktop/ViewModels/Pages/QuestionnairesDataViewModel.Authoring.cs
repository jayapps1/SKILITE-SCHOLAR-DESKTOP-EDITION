using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Questionnaires;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>Extends the existing manager with explicitly loaded, revision-guarded authoring metadata.</summary>
public sealed partial class QuestionnairesDataViewModel
{
    /// <summary>Clears private in-memory previews before another workspace becomes active.</summary>
    private void ResetInstrumentAuthoringState()
    {
        QuestionnaireExportSelections.Clear(); ContentReviewReason = ""; SelectedContentReviewSection = null;
        InstrumentSections.Clear(); InstrumentBranches.Clear(); InstrumentRouteAnswers.Clear(); BranchSource = null; BranchDestination = null;
        _questionnaireGenerationCancellation?.Cancel();
        _generationFingerprint = null; _generationProfile = null; _generationModel = null;
        _generatedDraft = null; _generatedRequest = null; _designQuestionnaireId = null;
        GenerationTransmissionApproved = false; GenerationDraftText = ""; GenerationContextPreview = "Refresh the approved context and provider.";
        GenerationRelationshipPreview = "";
        SelectedGenerationQuestion = null; GenerateIntoActiveInstrument = false; GenerationSectionTitle = ""; _generatedImpactFingerprint = null;
        GenerationTitle = ""; GenerationPopulation = ""; GenerationPurpose = ""; GenerationInstructions = "";
        QuestionnaireGenerationPlans.Clear(); SelectedManualInstrumentPlan = null; QuestionnaireBatchStatus = ""; _batchOperationId = Guid.NewGuid();
        InstrumentIntroduction = ""; InstrumentInstructions = ""; InstrumentConsent = ""; InstrumentClosing = "";
        InstrumentHistory.Clear(); QuestionnaireQualityFindings.Clear(); BulkQuestionPreview.Clear();
        SelectedQualityFinding = null; SelectedQualityQuestion = null; QualityDecisionJustification = ""; QualityDecisionStatus = "";
        ApprovedInstrumentPreview = ""; _matrixRows = []; AlignmentMatrixRows.Clear();
        AlignmentMatrixGroups.Clear(); AlignmentMatrixSearch = "";
        _matrixQuestions = new Dictionary<Guid, string>(); _matrixQuestionnaires = new Dictionary<Guid, string>();
        _matrixInstruments = new Dictionary<Guid, string>(); _matrixInstrumentTargets = new Dictionary<Guid, Guid?>();
        AlignmentMatrixSummary = "Refresh to read saved research relationships.";
        _evidenceSnapshot = null; SelectedSupportObjective = null; EvidenceLifecycleRows.Clear(); ObjectiveEvidenceChoices.Clear();
        SupportJustification = ""; SupportEvidenceReviewed = false; EvidenceLifecycleSummary = "Refresh to read current linked evidence.";
    }
    private Guid? _designQuestionnaireId;
    private int _designRevision;
    private QuestionnaireInstrumentDesign _loadedDesign = QuestionnaireInstrumentDesign.Empty;
    private string? _structureImpactFingerprint;
    private string? _bulkImpactFingerprint;
    [ObservableProperty] public partial string InstrumentImpactSummary { get; set; } = "Preview amendment impact before changing an instrument with collected responses.";
    [ObservableProperty] public partial string InstrumentIntroduction { get; set; } = "";
    [ObservableProperty] public partial string InstrumentInstructions { get; set; } = "";
    [ObservableProperty] public partial string InstrumentConsent { get; set; } = "";
    [ObservableProperty] public partial string InstrumentClosing { get; set; } = "";
    [ObservableProperty] public partial string InstrumentLanguage { get; set; } = "";
    [ObservableProperty] public partial string InstrumentCollectionStage { get; set; } = "Undocumented";
    [ObservableProperty] public partial string InstrumentAmendmentReason { get; set; } = "";
    [ObservableProperty] public partial bool InstrumentImpactReviewed { get; set; }
    [ObservableProperty] public partial string InstrumentStateText { get; set; } = "Load the saved design before editing.";
    public ObservableCollection<QuestionnaireInstrumentRevisionDto> InstrumentHistory { get; } = [];

    private IReadOnlyList<SaveQuestionnaireQuestionRequest> BuildStagedQuestionRequests()
    {
        if (ActiveQuestionnaire is not null && (ActiveQuestionnaire.Id != _designQuestionnaireId || ActiveQuestionnaire.DatasetRevision != _designRevision)
            && Questions.Any(q => ActiveQuestionnaire.Questions.Any(saved => saved.Id == q.Id) && q.ReadMetadata() is not null))
            throw new InvalidOperationException("Load the saved instrument design before editing existing item metadata, so original authorship and attribution are preserved.");
        return Questions.Select((q, index) =>
        new SaveQuestionnaireQuestionRequest(q.Id, q.SectionTitle, q.VariableCode, q.QuestionText, q.QuestionType, q.IsRequired, index,
            q.ReadOptions(),
            q.ScaleMin, q.ScaleMax, q.ScaleMinLabel, q.ScaleMaxLabel) { Design = q.ReadMetadata() }).ToArray();
    }

    private bool HasStagedQuestionEdits() => ActiveQuestionnaire is not null && (Questions.Count != ActiveQuestionnaire.Questions.Count
        || Questions.Select((item, index) => (item, index)).Any(entry =>
        {
            var saved = ActiveQuestionnaire.Questions[entry.index]; var item = entry.item;
            return saved.Id != item.Id || saved.QuestionText != item.QuestionText || saved.SectionTitle != item.SectionTitle
                || saved.QuestionType != item.QuestionType || saved.IsRequired != item.IsRequired || saved.VariableCode != item.VariableCode
                || saved.ScaleMin != item.ScaleMin || saved.ScaleMax != item.ScaleMax || saved.ScaleMinLabel != item.ScaleMinLabel || saved.ScaleMaxLabel != item.ScaleMaxLabel
                || !saved.Options.Select(o => o.Label).SequenceEqual(item.ReadOptions())
                || System.Text.Json.JsonSerializer.Serialize(item.ReadMetadata()) != System.Text.Json.JsonSerializer.Serialize(item.LoadedMetadata);
        }));

    /// <summary>Restoration is explicit and refuses to discard unsaved item edits in the active editor.</summary>
    [RelayCommand]
    private async Task RestoreInstrumentRevisionAsync(QuestionnaireInstrumentRevisionDto? revision)
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null || revision is null) return;
        if (HasStagedQuestionEdits())
        {
            _notifications.ShowWarning("Unsaved question edits", "Save or reload the current question edits before restoring a historical draft.");
            return;
        }
        var workspace = _loadedWorkspaceId.Value; var id = ActiveQuestionnaire.Id; var expected = ActiveQuestionnaire.DatasetRevision;
        await RunBusyAsync(async () =>
        {
            var restored = await _workbenchService.RestoreInstrumentRevisionAsync(workspace, id, revision.Id, expected, InstrumentAmendmentReason);
            if (_loadedWorkspaceId != workspace || ActiveQuestionnaire?.Id != id) return;
            ApplyDetail(restored); _designQuestionnaireId = null; InstrumentHistory.Clear();
            InstrumentStateText = "Historical structure restored as a new draft revision. Reload design/history and review its mappings before approval.";
            await RefreshListOnlyAsync(id);
        }, "Restoring historical draft as a new revision…", "Could not restore this draft revision.", _logger);
    }

    /// <summary>Binds approval to the exact staged structure so edits made after the preview require another review.</summary>
    [RelayCommand]
    private async Task PreviewInstrumentAmendmentAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null) return;
        var workspace = _loadedWorkspaceId.Value; var id = ActiveQuestionnaire.Id;
        var request = new AmendQuestionnaireStructureRequest(workspace, id, ActiveQuestionnaire.DatasetRevision, BuildStagedQuestionRequests(), InstrumentAmendmentReason);
        await RunBusyAsync(async () =>
        {
            var impact = await _workbenchService.PreviewAmendmentAsync(request);
            if (_loadedWorkspaceId != workspace || ActiveQuestionnaire?.Id != id) return;
            _structureImpactFingerprint = impact.Fingerprint; InstrumentImpactSummary = impact.Description;
            InstrumentImpactReviewed = false;
        }, "Reviewing saved dependencies…", "Could not preview the instrument amendment.", _logger);
    }

    [RelayCommand]
    private async Task PreviewBulkAmendmentAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null) return;
        var workspace = _loadedWorkspaceId.Value; var id = ActiveQuestionnaire.Id;
        var request = new AppendQuestionnaireBulkRequest(workspace, id, ActiveQuestionnaire.DatasetRevision, BulkQuestionsText,
            NewQuestionSection, NewQuestionType, InstrumentAmendmentReason);
        await RunBusyAsync(async () =>
        {
            var impact = await _workbenchService.PreviewBulkAmendmentAsync(request);
            if (_loadedWorkspaceId != workspace || ActiveQuestionnaire?.Id != id) return;
            _bulkImpactFingerprint = impact.Fingerprint; InstrumentImpactSummary = impact.Description;
            InstrumentImpactReviewed = false;
        }, "Reviewing bulk append impact…", "Could not preview the bulk amendment.", _logger);
    }

    /// <summary>Captures the revision being edited; a later save cannot overwrite a newer view.</summary>
    [RelayCommand]
    private async Task LoadInstrumentDesignAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null) return;
        var workspace = _loadedWorkspaceId.Value; var id = ActiveQuestionnaire.Id;
        await RunBusyAsync(async () =>
        {
            var detail = await _workbenchService.GetByIdAsync(workspace, id);
            var design = await _workbenchService.GetInstrumentDesignAsync(workspace, id);
            var history = await _workbenchService.GetInstrumentHistoryAsync(workspace, id);
            if (detail is null || _loadedWorkspaceId != workspace || ActiveQuestionnaire?.Id != id) return;
            _designQuestionnaireId = id; _designRevision = detail.DatasetRevision; _loadedDesign = design;
            foreach (var item in Questions)
            {
                var metadata = design.Items.SingleOrDefault(i => i.QuestionId == item.Id);
                item.ContentReviewLabel = metadata?.ContentReview.ToString() ?? "Pending";
                item.LoadedMetadata = metadata; item.Origin = metadata?.Origin ?? QuestionnaireItemOrigin.ResearcherCreated;
                item.Construct = metadata?.Construct; item.AnalysisMethod = metadata?.AnalysisMethod;
                item.Attribution = metadata?.Attribution; item.UseRestrictions = metadata?.UseRestrictions;
                item.IsConsent = metadata?.IsConsent ?? false; item.AllowOtherOption = metadata?.AllowOtherOption ?? false; item.OtherOptionLabel = metadata?.OtherOptionLabel ?? "Other";
                item.GridRowsText = string.Join("\n", metadata?.GridRows ?? []); item.GridColumnsText = string.Join("\n", metadata?.GridColumns ?? []);
                item.MinimumSelections = metadata?.MinimumSelections; item.MaximumSelections = metadata?.MaximumSelections;
                item.MinimumTextLength = metadata?.MinimumTextLength; item.MaximumTextLength = metadata?.MaximumTextLength;
                item.MinimumNumericValue = metadata?.MinimumNumericValue; item.MaximumNumericValue = metadata?.MaximumNumericValue;
            }
            LoadRoutingEditor(design);
            InstrumentIntroduction = design.Introduction; InstrumentInstructions = design.Instructions;
            InstrumentConsent = design.ConsentWording ?? ""; InstrumentClosing = design.ClosingStatement;
            InstrumentLanguage = design.Language; InstrumentCollectionStage = design.CollectionStage;
            InstrumentImpactReviewed = false;
            InstrumentStateText = $"Local instrument state: {detail.InstrumentApproval}. Revision {detail.DatasetRevision}. This is not institutional ethics approval.";
            InstrumentHistory.Clear(); foreach (var revision in history) InstrumentHistory.Add(revision);
        }, "Loading instrument design…", "Could not load instrument design.", _logger);
    }

    /// <summary>Saves authoring text only; canonical question edits remain on the structure save command.</summary>
    [RelayCommand]
    private async Task SaveInstrumentDesignAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire?.Id != _designQuestionnaireId || !_designQuestionnaireId.HasValue) return;
        var workspace = _loadedWorkspaceId.Value; var id = _designQuestionnaireId.Value;
        if (HasStagedQuestionEdits())
        { _notifications.ShowWarning("Staged question edits", "Save or reload question edits before saving design and routing. Reload the saved design afterward."); return; }
        var design = ReadRoutingDesign(_loadedDesign) with
        {
            Introduction = InstrumentIntroduction, Instructions = InstrumentInstructions, ConsentWording = InstrumentConsent,
            ClosingStatement = InstrumentClosing, Language = InstrumentLanguage, CollectionStage = InstrumentCollectionStage
        };
        await RunBusyAsync(async () =>
        {
            var saved = await _workbenchService.SaveInstrumentDesignAsync(workspace, id, _designRevision, design, InstrumentAmendmentReason, InstrumentImpactReviewed);
            if (_loadedWorkspaceId != workspace || ActiveQuestionnaire?.Id != id) return;
            _designRevision = saved.DatasetRevision; _loadedDesign = design;
            ActiveQuestionnaire = ActiveQuestionnaire! with { DatasetRevision = saved.DatasetRevision, InstrumentApproval = saved.InstrumentApproval };
            InstrumentStateText = $"Draft saved at revision {saved.DatasetRevision}. Reload design to refresh history.";
            InstrumentImpactReviewed = false;
            await RefreshListOnlyAsync(id);
        }, "Saving instrument design…", "Could not save instrument design. Reload if the revision changed.", _logger);
    }

    /// <summary>Explicitly approves the revision that was loaded and reviewed, never unseen edits.</summary>
    [RelayCommand]
    private async Task ApproveInstrumentAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire?.Id != _designQuestionnaireId || !_designQuestionnaireId.HasValue) return;
        if (HasRoutingEdits() || HasStagedQuestionEdits() || InstrumentIntroduction != _loadedDesign.Introduction || InstrumentInstructions != _loadedDesign.Instructions
            || InstrumentConsent != (_loadedDesign.ConsentWording ?? "") || InstrumentClosing != _loadedDesign.ClosingStatement
            || InstrumentLanguage != _loadedDesign.Language || InstrumentCollectionStage != _loadedDesign.CollectionStage)
        {
            _notifications.ShowWarning("Unsaved instrument design", "Save or reload the design before approving its saved revision.");
            return;
        }
        var workspace = _loadedWorkspaceId.Value; var id = _designQuestionnaireId.Value;
        await RunBusyAsync(async () =>
        {
            var saved = await _workbenchService.SetInstrumentApprovalAsync(workspace, id, _designRevision, InstrumentApprovalState.Approved);
            if (_loadedWorkspaceId != workspace || ActiveQuestionnaire?.Id != id) return;
            _designRevision = saved.DatasetRevision;
            ActiveQuestionnaire = ActiveQuestionnaire! with { DatasetRevision = saved.DatasetRevision, InstrumentApproval = saved.InstrumentApproval };
            InstrumentStateText = "Instrument approved locally. This does not establish ethics approval, collection or scientific validity.";
        }, "Approving saved instrument…", "Could not approve this instrument.", _logger);
    }
}
