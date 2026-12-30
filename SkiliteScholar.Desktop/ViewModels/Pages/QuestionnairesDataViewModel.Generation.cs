using System.Text;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>Editable per-instrument settings keep populations and purposes independent during a batch.</summary>
public sealed partial class SelectableQuestionnaireGenerationPlan : ObservableObject
{
    public Guid Id { get; init; }
    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string Population { get; set; } = "";
    [ObservableProperty] public partial string Purpose { get; set; } = "";
    [ObservableProperty] public partial string Stage { get; set; } = "";
}

/// <summary>Researcher-initiated AI drafts are editable and require a separate explicit save.</summary>
public sealed partial class QuestionnairesDataViewModel
{
    private string? _generationFingerprint;
    private Guid? _generationProfile;
    private string? _generationModel;
    private GeneratedQuestionnaireDraft? _generatedDraft;
    private QuestionnaireGenerationRequest? _generatedRequest;
    private CancellationTokenSource? _questionnaireGenerationCancellation;
    private Guid _batchOperationId = Guid.NewGuid();
    public ObservableCollection<SelectableQuestionnaireGenerationPlan> QuestionnaireGenerationPlans { get; } = [];
    [ObservableProperty] public partial string QuestionnaireBatchStatus { get; set; } = "";
    [ObservableProperty] public partial string GenerationTitle { get; set; } = "";
    [ObservableProperty] public partial string GenerationPopulation { get; set; } = "";
    [ObservableProperty] public partial string GenerationPurpose { get; set; } = "";
    [ObservableProperty] public partial string GenerationStage { get; set; } = "Undocumented";
    [ObservableProperty] public partial string GenerationLanguage { get; set; } = "";
    [ObservableProperty] public partial int GenerationQuestionCount { get; set; } = 10;
    [ObservableProperty] public partial string GenerationInstructions { get; set; } = "";
    [ObservableProperty] public partial bool GenerationTransmissionApproved { get; set; }
    [ObservableProperty] public partial string GenerationContextPreview { get; set; } = "Refresh the approved research context and provider before generating.";
    [ObservableProperty] public partial string GenerationDraftText { get; set; } = "";
    [ObservableProperty] public partial string GenerationRelationshipPreview { get; set; } = "";
    public IReadOnlyList<PlanningChoice<QuestionnaireGenerationOperation>> QuestionnaireGenerationOperations { get; } =
    [new(QuestionnaireGenerationOperation.CompleteInstrument, "Complete questionnaire"), new(QuestionnaireGenerationOperation.Section, "One section"),
     new(QuestionnaireGenerationOperation.AdditionalItems, "Additional questions"), new(QuestionnaireGenerationOperation.AlternativeWording, "Alternative wording for selected question"),
     new(QuestionnaireGenerationOperation.ResponseOptions, "Improved options for selected question"), new(QuestionnaireGenerationOperation.QualitySuggestions, "Quality improvement suggestions")];
    [ObservableProperty] public partial PlanningChoice<QuestionnaireGenerationOperation>? SelectedQuestionnaireGenerationOperation { get; set; }
    [ObservableProperty] public partial EditableQuestionnaireQuestionItem? SelectedGenerationQuestion { get; set; }
    [ObservableProperty] public partial bool GenerateIntoActiveInstrument { get; set; }
    [ObservableProperty] public partial string GenerationSectionTitle { get; set; } = "";
    private string? _generatedImpactFingerprint;

    /// <summary>Shows the current research components and pins the resolved Research Assistant provider route.</summary>
    [RelayCommand]
    private async Task RefreshQuestionnaireGenerationAsync()
    {
        if (!_loadedWorkspaceId.HasValue || _researchAlignment is null || _questionnaireRouting is null) return;
        var workspace = _loadedWorkspaceId.Value;
        GenerationTransmissionApproved = false;
        _generationFingerprint = null; _generationProfile = null; _generationModel = null;
        await RunBusyAsync(async () =>
        {
            var review = await Task.Run(() => _researchAlignment.ReviewAsync(workspace));
            var route = await Task.Run(() => _questionnaireRouting.ResolveRouteAsync(AiTaskRole.ResearchAssistant, workspace));
            if (_loadedWorkspaceId != workspace) return;
            if (route is not { } selectedRoute)
            {
                PopulateInstrumentPlans(review);
                GenerationContextPreview = $"Saved research context: {review.Input.Title}. {QuestionnaireGenerationPlans.Count} approved instrument plan(s) available. "
                    + "Configure a Research Assistant provider in Settings before AI generation. Manual creation and supported imports remain available; no AI request has been made.";
                return;
            }
            _generationFingerprint = review.Input.Fingerprint; _generationProfile = selectedRoute.Profile.Id; _generationModel = selectedRoute.ModelId;
            PopulateInstrumentPlans(review);
            GenerationContextPreview = $"Project: {review.Input.Title}\nDescription: {review.Input.Description}\nScope: {review.Input.Scope}\nProject type: {review.Input.ProjectType}\nDocument stage: {review.Input.DocumentStage}; implementation stage: {review.Input.ImplementationStage}.\n"
                + $"Provider: {selectedRoute.Profile.ProviderDisplayName} ({selectedRoute.Profile.ConnectionName}); model: {selectedRoute.ModelId}. Existing credits and entitlement rules apply; a reliable cost estimate is unavailable. Only saved planning text and selected instrument wording are transmitted. Review this text for personal information before consenting.\n"
                + string.Join("\n", review.Input.Components.Where(c => c.Kind is SkiliteScholar.Domain.ResearchStarter.AlignmentComponentKind.Aim
                    or SkiliteScholar.Domain.ResearchStarter.AlignmentComponentKind.Problem
                    or SkiliteScholar.Domain.ResearchStarter.AlignmentComponentKind.Objective or SkiliteScholar.Domain.ResearchStarter.AlignmentComponentKind.Question
                    or SkiliteScholar.Domain.ResearchStarter.AlignmentComponentKind.Methodology or SkiliteScholar.Domain.ResearchStarter.AlignmentComponentKind.Population).Select(c => c.Text));
        }, "Reviewing generation context…", "Could not load generation context.", _logger);
    }

    [RelayCommand]
    private void CancelQuestionnaireGeneration() => _questionnaireGenerationCancellation?.Cancel();

    /// <summary>Persists each successful independent draft before proceeding; repeating this batch retries failed plans.</summary>
    [RelayCommand]
    private async Task GenerateSelectedQuestionnairesAsync()
    {
        if (!_loadedWorkspaceId.HasValue || _batchGeneration is null || _generationFingerprint is null) return;
        var workspace = _loadedWorkspaceId.Value;
        var requests = QuestionnaireGenerationPlans.Where(p => p.IsSelected).Select(p => new QuestionnaireGenerationRequest(workspace,
            _generationFingerprint, p.Title, p.Population, p.Purpose, p.Stage, GenerationQuestionCount, GenerationLanguage, GenerationInstructions,
            InstrumentPlanId: p.Id, ProviderProfileId: _generationProfile, ModelId: _generationModel, ExternalTransmissionApproved: GenerationTransmissionApproved)).ToArray();
        _questionnaireGenerationCancellation?.Dispose(); _questionnaireGenerationCancellation = new();
        var token = _questionnaireGenerationCancellation.Token;
        await RunBusyAsync(async () =>
        {
            var result = await _batchGeneration.GenerateAsync(_batchOperationId, requests, token);
            if (_loadedWorkspaceId != workspace) return;
            QuestionnaireBatchStatus = $"{result.Completed.Count} independent drafts preserved. {result.Errors.Count} failed instruments. "
                + string.Join("\n", result.Errors) + " Refresh context and repeat this batch to retry failed instruments; saved successes are reused.";
            await RefreshListOnlyAsync(ActiveQuestionnaire?.Id ?? Guid.Empty);
        }, "Generating selected independent questionnaire drafts…", "Batch generation stopped. Already saved drafts remain in the manager.", _logger);
    }

    /// <summary>Generates draft text only; researchers can edit the structured output before creating an instrument.</summary>
    [RelayCommand]
    private async Task GenerateQuestionnaireDraftAsync()
    {
        if (!_loadedWorkspaceId.HasValue || _draftGeneration is null || _generationFingerprint is null) return;
        var workspace = _loadedWorkspaceId.Value;
        var operation = SelectedQuestionnaireGenerationOperation?.Value ?? QuestionnaireGenerationOperation.CompleteInstrument;
        var selectedItem = operation is QuestionnaireGenerationOperation.AlternativeWording or QuestionnaireGenerationOperation.ResponseOptions;
        var existing = GenerateIntoActiveInstrument || selectedItem ? ActiveQuestionnaire : null;
        var request = new QuestionnaireGenerationRequest(workspace, _generationFingerprint, GenerationTitle, GenerationPopulation,
            GenerationPurpose, GenerationStage, selectedItem ? 1 : GenerationQuestionCount, GenerationLanguage, GenerationInstructions, operation,
            ExistingQuestionnaireId: existing?.Id, SelectedQuestionId: selectedItem ? SelectedGenerationQuestion?.Id : null,
            SectionTitle: GenerationSectionTitle, ProviderProfileId: _generationProfile, ModelId: _generationModel, ExternalTransmissionApproved: GenerationTransmissionApproved)
            { RetryAttemptId = Guid.NewGuid(), ExpectedInstrumentRevision = existing?.DatasetRevision };
        _questionnaireGenerationCancellation?.Dispose();
        _questionnaireGenerationCancellation = new();
        var token = _questionnaireGenerationCancellation.Token;
        await RunBusyAsync(async () =>
        {
            var draft = await _draftGeneration.GenerateAsync(request, token);
            if (_loadedWorkspaceId != workspace) return;
            _generatedDraft = draft; _generatedRequest = request;
            _generatedImpactFingerprint = null;
            var review = await _researchAlignment!.ReviewAsync(workspace, token);
            if (_loadedWorkspaceId != workspace) return;
            var labels = review.Input.Components.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First().Text);
            GenerationRelationshipPreview = string.Join("\n", draft.Items.Select(i => $"{i.Code}: {i.Explanation} Construct: {i.Construct}. "
                + "Suggested objectives: " + string.Join("; ", i.ObjectiveIds.Select(id => labels.GetValueOrDefault(id, "Requires refreshed review")))
                + ". Suggested research questions: " + string.Join("; ", i.ResearchQuestionIds.Select(id => labels.GetValueOrDefault(id, "Requires refreshed review")))));
            var text = new StringBuilder(); string? section = null;
            foreach (var item in draft.Items)
            {
                if (item.Section != section && !string.IsNullOrWhiteSpace(item.Section)) text.AppendLine("SECTION: " + item.Section);
                section = item.Section;
                text.AppendLine("QUESTION: " + item.Code + " | " + item.Wording).AppendLine("TYPE: " + item.Type);
                if (item.Options.Count > 0) text.AppendLine("OPTIONS: " + string.Join(" | ", item.Options));
                if (item.GridRows.Count > 0) text.AppendLine("ROWS: " + string.Join(" | ", item.GridRows));
                if (item.GridColumns.Count > 0) text.AppendLine("COLUMNS: " + string.Join(" | ", item.GridColumns));
                text.AppendLine("REQUIRED: " + item.Required.ToString().ToLowerInvariant()).AppendLine();
            }
            GenerationDraftText = text.ToString();
        }, "Generating editable questionnaire draft…", "Questionnaire generation did not complete. Saved instruments were preserved.", _logger);
    }

    /// <summary>Constructs only the explicitly requested edit; alternative wording and option correction retain the selected stable identity.</summary>
    private AmendQuestionnaireStructureRequest BuildGeneratedAmendment()
    {
        var request = _generatedRequest ?? throw new InvalidOperationException("Generate and review a draft first.");
        if (ActiveQuestionnaire is null || request.ExistingQuestionnaireId != ActiveQuestionnaire.Id || request.ExpectedInstrumentRevision != ActiveQuestionnaire.DatasetRevision)
            throw new InvalidOperationException("The target instrument changed. Refresh the context and regenerate or review the current instrument.");
        if (HasStagedQuestionEdits()) throw new InvalidOperationException("Save or reload existing manual edits before applying generated changes.");
        var parsed = QuestionnaireBulkParser.Parse(GenerationDraftText);
        if (!parsed.CanApply) throw new ArgumentException(string.Join("; ", parsed.Issues.Select(i => $"Line {i.LineNumber}: {i.Correction}")));
        if (request.Operation == QuestionnaireGenerationOperation.QualitySuggestions)
            throw new InvalidOperationException("Quality suggestions are review-only. Edit the affected item or request selected wording/options after review.");
        var items = BuildStagedQuestionRequests().ToList();
        if (request.Operation is QuestionnaireGenerationOperation.AlternativeWording or QuestionnaireGenerationOperation.ResponseOptions)
        {
            if (parsed.Questions.Count != 1) throw new ArgumentException("This operation requires exactly one reviewed item.");
            var index = items.FindIndex(i => i.Id == request.SelectedQuestionId);
            if (index < 0) throw new UnauthorizedAccessException("The selected target is no longer part of this instrument.");
            items[index] = request.Operation == QuestionnaireGenerationOperation.AlternativeWording
                ? items[index] with { QuestionText = parsed.Questions[0].QuestionText }
                : items[index] with { OptionLabels = parsed.Questions[0].OptionLabels };
        }
        else if (request.Operation == QuestionnaireGenerationOperation.Section && items.Any(i => i.SectionTitle == request.SectionTitle))
        {
            var oldSection = items.Where(i => i.SectionTitle == request.SectionTitle).ToArray();
            var offset = items.FindIndex(i => i.SectionTitle == request.SectionTitle);
            items.RemoveAll(i => i.SectionTitle == request.SectionTitle);
            items.InsertRange(offset, parsed.Questions.Select((item, index) => item with
            { Id = oldSection.SingleOrDefault(old => old.VariableCode == item.VariableCode)?.Id ?? item.Id,
              SectionTitle = request.SectionTitle, DisplayOrder = offset + index }));
        }
        else
        {
            var offset = items.Count;
            items.AddRange(parsed.Questions.Select((i, index) => i with { DisplayOrder = offset + index }));
        }
        return new(request.WorkspaceId, ActiveQuestionnaire.Id, ActiveQuestionnaire.DatasetRevision, items,
            InstrumentAmendmentReason, InstrumentImpactReviewed) { ImpactFingerprint = _generatedImpactFingerprint };
    }

    [RelayCommand]
    private async Task PreviewGeneratedAmendmentAsync()
    {
        await RunBusyAsync(async () =>
        {
            var request = BuildGeneratedAmendment();
            var impact = await _workbenchService.PreviewAmendmentAsync(request);
            if (_loadedWorkspaceId != request.WorkspaceId || ActiveQuestionnaire?.Id != request.QuestionnaireId) return;
            _generatedImpactFingerprint = impact.Fingerprint; InstrumentImpactSummary = impact.Description;
            InstrumentImpactReviewed = false;
        }, "Previewing the generated amendment…", "Could not review this generated amendment.", _logger);
    }

    [RelayCommand]
    private async Task ApplyGeneratedAmendmentAsync()
    {
        await RunBusyAsync(async () =>
        {
            var request = BuildGeneratedAmendment();
            var updated = await _workbenchService.AmendStructureAsync(request);
            if (_loadedWorkspaceId != request.WorkspaceId || ActiveQuestionnaire?.Id != request.QuestionnaireId) return;
            ApplyDetail(updated); _generatedRequest = null; _generatedDraft = null; _generatedImpactFingerprint = null;
            await RefreshListOnlyAsync(updated.Id);
            _notifications.ShowSuccess("Reviewed amendment saved", "Existing researcher mappings were retained and affected mappings require review.");
        }, "Applying the reviewed generated amendment…", "Could not apply this generated amendment.", _logger);
    }

    /// <summary>Persists reviewed wording into the existing manager, without automatically approving mappings or publishing.</summary>
    [RelayCommand]
    private async Task CreateGeneratedQuestionnaireAsync()
    {
        if (!_loadedWorkspaceId.HasValue || _generatedDraft is null || _generatedRequest?.WorkspaceId != _loadedWorkspaceId) return;
        var workspace = _loadedWorkspaceId.Value;
        if (_generatedRequest.ExistingQuestionnaireId.HasValue || _generatedRequest.Operation == QuestionnaireGenerationOperation.QualitySuggestions)
        { _notifications.ShowWarning("Scoped generation", "Apply the reviewed amendment to its selected instrument. Quality suggestions are review-only."); return; }
        var parsed = QuestionnaireBulkParser.Parse(GenerationDraftText);
        if (!parsed.CanApply)
        {
            _notifications.ShowWarning("Correct draft structure", string.Join("; ", parsed.Issues.Select(i => $"Line {i.LineNumber}: {i.Correction}")));
            return;
        }
        var draft = _generatedDraft; var request = _generatedRequest;
        await RunBusyAsync(async () =>
        {
            var design = QuestionnaireInstrumentDesign.Empty with { Introduction = draft.Introduction, Instructions = draft.Instructions,
                ConsentWording = draft.Consent, ClosingStatement = draft.Closing, Language = request.Language, CollectionStage = request.CollectionStage, InstrumentPlanId = request.InstrumentPlanId,
                Items = parsed.Questions.Select(q =>
                {
                    var suggestion = draft.Items.SingleOrDefault(i => i.Code == q.VariableCode);
                    return (q.Design ?? new QuestionnaireItemDesign(q.Id, null, QuestionnaireItemOrigin.AiGenerated)) with
                    { Origin = QuestionnaireItemOrigin.AiGenerated, Construct = suggestion?.Construct, AnalysisMethod = suggestion?.AnalysisMethod,
                        SuggestedObjectiveIds = suggestion?.ObjectiveIds ?? [], SuggestedResearchQuestionIds = suggestion?.ResearchQuestionIds ?? [],
                        MappingExplanation = suggestion?.Explanation
                    };
                }).ToArray() };
            var created = await _workbenchService.CreateAuthoredAsync(workspace, new(request.Title, null, request.Population, request.Purpose, design, parsed.Questions.Select(q => q with { Design = design.Items.Single(i => i.QuestionId == q.Id) }).ToArray()));
            if (_loadedWorkspaceId != workspace) return;
            _generatedDraft = null; _generatedRequest = null;
            ApplyDetail(created); await RefreshListOnlyAsync(created.Id);
            _notifications.ShowSuccess("Draft created", "Review its question quality and mappings before explicitly approving the instrument.");
        }, "Creating reviewed questionnaire draft…", "Could not create the draft instrument.", _logger);
    }
}
