using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class ResearchStarterViewModel
{
    private readonly IResearchAlignmentService? _alignmentService;
    private readonly IAiProviderConfigurationService? _alignmentProviderConfiguration;
    private readonly IAiModelRoutingService? _alignmentRouting;
    private Guid? _alignmentProviderProfileId;
    private string? _alignmentModelId;
    private bool _alignmentProviderInfoLoaded;
    private AlignmentReview? _alignmentReview;
    private CancellationTokenSource? _alignmentCancellation;
    private string? _manualAlignmentImpactFingerprint;
    public ObservableCollection<AlignmentEntryDto> AlignmentEntries { get; } = [];
    public ObservableCollection<AlignmentIssue> AlignmentIssues { get; } = [];
    public ObservableCollection<PlanningChoice<Guid?>> AlignmentQuestionnaireLinks { get; } = [];
    public IReadOnlyList<PlanningChoice<ResearchPlanningMode>> PlanningModes { get; } =
    [new(ResearchPlanningMode.Manual, "Manual research planning"), new(ResearchPlanningMode.Assisted, "AI-assisted research planning"), new(ResearchPlanningMode.ExistingProject, "Existing research project alignment")];
    public IReadOnlyList<PlanningChoice<ResearchPlanningTask>> PlanningTasks { get; } =
    [new(ResearchPlanningTask.CheckAlignment, "Check alignment and missing information"), new(ResearchPlanningTask.CompletePlan, "Recommend missing research components"),
     new(ResearchPlanningTask.Aim, "Generate research aim"), new(ResearchPlanningTask.Objectives, "Generate specific objectives"),
     new(ResearchPlanningTask.Questions, "Generate academic research questions"), new(ResearchPlanningTask.ObjectivesAndQuestions, "Generate objectives and research questions"),
     new(ResearchPlanningTask.ImproveObjective, "Review selected objective"), new(ResearchPlanningTask.ImproveQuestion, "Review selected academic question"),
     new(ResearchPlanningTask.Methodology, "Suggest methodology"), new(ResearchPlanningTask.Populations, "Identify target populations"),
     new(ResearchPlanningTask.Instruments, "Recommend research instruments"), new(ResearchPlanningTask.Questionnaires, "Analyse existing questionnaires")];
    [ObservableProperty] public partial ResearchPlanningMode PlanningMode { get; set; }
    [ObservableProperty] public partial ResearchPlanningTask PlanningTask { get; set; }
    [ObservableProperty] public partial bool UseAlignmentAi { get; set; }
    [ObservableProperty] public partial bool ApproveAlignmentTransmission { get; set; }
    [ObservableProperty] public partial bool IsAlignmentBusy { get; set; }
    [ObservableProperty] public partial string AlignmentProviderInfo { get; set; } = "Local planning makes no AI or embedding request. Refresh to inspect the configured provider.";
    [ObservableProperty] public partial string AlignmentSummary { get; set; } = "Review the saved research plan, instruments and evidence requirements. Suggestions never apply automatically.";
    [ObservableProperty] public partial AlignmentEntryDto? SelectedAlignmentEntry { get; set; }
    [ObservableProperty] public partial string AlignmentEditedText { get; set; } = "";
    [ObservableProperty] public partial string AlignmentImpactText { get; set; } = "";
    [ObservableProperty] public partial string AlignmentAmendmentReason { get; set; } = "";
    [ObservableProperty] public partial bool ApproveAlignmentReplacement { get; set; }
    [ObservableProperty] public partial bool AlignmentImpactReviewed { get; set; }
    [ObservableProperty] public partial EditableObjectiveItem? AlignmentSelectedObjective { get; set; }
    [ObservableProperty] public partial EditableQuestionItem? AlignmentSelectedQuestion { get; set; }
    [ObservableProperty] public partial string InstrumentTypeText { get; set; } = "";
    [ObservableProperty] public partial string InstrumentPopulationText { get; set; } = "";
    [ObservableProperty] public partial string InstrumentPurposeText { get; set; } = "";
    [ObservableProperty] public partial string InstrumentStageText { get; set; } = "";
    [ObservableProperty] public partial Guid? InstrumentQuestionnaireLink { get; set; }
    [ObservableProperty] public partial AlignmentEntryDto? SecondInstrumentPlan { get; set; }
    partial void OnSelectedAlignmentEntryChanged(AlignmentEntryDto? value)
    {
        AlignmentEditedText = value?.Suggestion.Text ?? ""; AlignmentImpactText = "";
        AlignmentImpactReviewed = false; ApproveAlignmentReplacement = false;
        if (value?.Suggestion.Instrument is { } p)
        {
            InstrumentTypeText = p.InstrumentType; InstrumentPopulationText = p.Population;
            InstrumentPurposeText = p.Purpose; InstrumentStageText = p.Stage; InstrumentQuestionnaireLink = p.QuestionnaireId;
        }
    }
    [RelayCommand] private void CancelAlignment() => _alignmentCancellation?.Cancel();
    [RelayCommand] private async Task PreviewManualAlignmentImpactAsync()
    {
        if (IsAlignmentBusy || _alignmentService is null || !_loadedWorkspaceId.HasValue) return;
        IsAlignmentBusy = true;
        try
        {
            // Read the saved plan while retaining unsaved form edits. Saving is deliberately not a prerequisite for impact review.
            var review = await _alignmentService.ReviewAsync(_loadedWorkspaceId.Value);
            _manualAlignmentImpactFingerprint = review.Input.Fingerprint;
            var selected = AlignmentSelectedObjective?.Id ?? AlignmentSelectedQuestion?.Id;
            if (selected.HasValue)
            {
                var impact = await _alignmentService.PreviewImpactAsync(_loadedWorkspaceId.Value, selected.Value);
                AlignmentImpactText = $"Selected component affects {impact.Questions.Count} questions, {impact.Questionnaires.Count} questionnaires, {impact.Mappings.Count} mappings, {impact.Findings.Count} findings, {impact.Sections.Count} sections and {impact.InstrumentPlans.Count} plans. Repeat for other changed components. Untagged prose is not counted.";
            }
            else AlignmentImpactText = "Select each changed objective or academic question to inspect its linked components. The saved plan fingerprint has been captured; concurrent changes will reject this preview.";
            AlignmentImpactReviewed = false;
        }
        catch (Exception ex) { AlignmentSummary = ex.Message; }
        finally { IsAlignmentBusy = false; }
    }
    private async Task WithAlignmentAsync(Func<CancellationToken, Task> operation)
    {
        if (IsAlignmentBusy || _alignmentService is null || !_loadedWorkspaceId.HasValue) return;
        // Pending forms must persist successfully before recommendations use their canonical snapshot.
        if (HasUnsavedChanges) await SaveDraftCoreAsync(silent: true);
        if (HasUnsavedChanges) { AlignmentSummary = "Save pending edits successfully before reviewing alignment."; return; }
        var workspace = _loadedWorkspaceId;
        IsAlignmentBusy = true;
        _alignmentCancellation = new();
        try { await operation(_alignmentCancellation.Token); }
        catch (OperationCanceledException) { AlignmentSummary = "Cancelled. Saved research was preserved."; }
        catch (Exception ex) { AlignmentSummary = ex.Message; }
        finally { IsAlignmentBusy = false; _alignmentCancellation.Dispose(); _alignmentCancellation = null; }
        if (_loadedWorkspaceId != workspace) { AlignmentEntries.Clear(); AlignmentIssues.Clear(); _alignmentReview = null; }
    }
    private void DisplayAlignment(AlignmentReview review)
    {
        if (_loadedWorkspaceId != review.Input.WorkspaceId) return;
        _alignmentReview = review; AlignmentEntries.Clear(); AlignmentIssues.Clear();
        AlignmentQuestionnaireLinks.Clear(); AlignmentQuestionnaireLinks.Add(new(null, "No existing questionnaire linked"));
        foreach (var q in review.Input.Components.Where(c => c.Kind == AlignmentComponentKind.Questionnaire)) AlignmentQuestionnaireLinks.Add(new(q.Id, q.Text + " | " + q.Population));
        foreach (var e in review.Entries) AlignmentEntries.Add(e);
        foreach (var issue in review.Issues) AlignmentIssues.Add(issue);
        var plannedObjectives = review.Entries.Where(e => e.Status is AlignmentReviewStatus.Approved or AlignmentReviewStatus.Manual)
            .SelectMany(e => e.Suggestion.Instrument?.ObjectiveIds ?? (e.Suggestion.Kind == AlignmentComponentKind.Evidence && e.Suggestion.SourceId.HasValue ? [e.Suggestion.SourceId.Value] : Array.Empty<Guid>())).Distinct().Count();
        AlignmentSummary = $"{review.Input.Components.Count(c => c.Kind == AlignmentComponentKind.Objective)} objectives; " +
            $"{review.Input.Components.Count(c => c.Kind == AlignmentComponentKind.Question)} academic questions; " +
            $"{review.Input.Components.Count(c => c.Kind == AlignmentComponentKind.Questionnaire)} independent questionnaires; " +
            $"{plannedObjectives} objectives with approved evidence plans; " +
            $"{Math.Max(0, review.Input.Components.Count(c => c.Kind == AlignmentComponentKind.Objective) - plannedObjectives)} objectives requiring evidence planning; " +
            $"{review.Entries.Count(e => e.Status == AlignmentReviewStatus.Suggested)} suggestions awaiting review. Planned evidence does not mean an objective is achieved.";
    }
    [RelayCommand] private Task RefreshAlignmentAsync() => WithAlignmentAsync(async ct =>
    {
        var workspace = _loadedWorkspaceId!.Value;
        DisplayAlignment(await _alignmentService!.ReviewAsync(workspace, ct));
        ApproveAlignmentTransmission = false;
        var route = _alignmentRouting is null ? null : await _alignmentRouting.ResolveRouteAsync(AiTaskRole.ResearchAssistant, workspace, ct);
        if (route is { } selectedRoute)
        {
            _alignmentProviderProfileId = selectedRoute.Profile.Id;
            _alignmentModelId = selectedRoute.ModelId;
            AlignmentProviderInfo = $"Optional AI provider: {selectedRoute.Profile.ProviderDisplayName} ({selectedRoute.Profile.ConnectionName}); model: {selectedRoute.ModelId}. Existing entitlement and credit controls apply. Only planning structure and documented project text are sent, without respondent rows or findings. Review personal information before approving transmission.";
            _alignmentProviderInfoLoaded = true;
            return;
        }
        if (_alignmentProviderConfiguration is not null)
        {
            var provider = await _alignmentProviderConfiguration.GetActiveProviderKindAsync(ct);
            var config = await _alignmentProviderConfiguration.GetForCurrentResearcherAsync(provider, ct);
            var providerName = _alignmentProviderConfiguration.GetSupportedProviders().FirstOrDefault(p => p.Kind == provider)?.DisplayName ?? "Configured provider";
            _alignmentProviderProfileId = null;
            _alignmentModelId = config.GenerationModelId;
            _alignmentProviderInfoLoaded = true;
            AlignmentProviderInfo = $"Optional AI provider: {providerName}; model: {config.GenerationModelId}. Existing entitlement, provider and credit controls apply. Only planning structure is sent; no respondent rows are loaded. Review project text for personal information before enabling transmission.";
        }
    });
    [RelayCommand] private Task RecommendAlignmentAsync() => WithAlignmentAsync(async ct =>
    {
        var workspace = _loadedWorkspaceId!.Value;
        var review = await _alignmentService!.ReviewAsync(workspace, ct);
        var useAi = PlanningMode == ResearchPlanningMode.Assisted && UseAlignmentAi;
        if (useAi && !_alignmentProviderInfoLoaded) throw new InvalidOperationException("Refresh the plan summary to review the provider and model before AI planning.");
        DisplayAlignment(await _alignmentService.RecommendAsync(new(workspace, review.Input.Fingerprint, PlanningTask, useAi,
            ApproveAlignmentTransmission, PlanningTask == ResearchPlanningTask.ImproveObjective ? AlignmentSelectedObjective?.Id
                : PlanningTask == ResearchPlanningTask.ImproveQuestion ? AlignmentSelectedQuestion?.Id : null,
            useAi ? _alignmentProviderProfileId : null, useAi ? _alignmentModelId : null), ct));
    });
    [RelayCommand] private Task PreviewAlignmentImpactAsync() => WithAlignmentAsync(async ct =>
    {
        if (SelectedAlignmentEntry is not { } entry) return;
        var id = entry.Suggestion.TargetId ?? entry.Suggestion.SourceId;
        if (!id.HasValue) { AlignmentImpactText = "Adds planning content. No existing linked component is being replaced. Review collected-data safeguards before approval."; return; }
        var impact = await _alignmentService!.PreviewImpactAsync(_loadedWorkspaceId!.Value, id.Value, ct);
        AlignmentImpactText = $"Affected: {impact.Questions.Count} academic questions; {impact.Questionnaires.Count} questionnaires; {impact.Mappings.Count} mappings; {impact.Findings.Count} approved findings; {impact.Sections.Count} linked institutional sections; {impact.InstrumentPlans.Count} instrument plans. Counts use stored relationships. Untagged prose is not counted.";
    });
    [RelayCommand] private Task ApproveAlignmentAsync() => DecideAlignmentAsync(AlignmentReviewStatus.Approved);
    [RelayCommand] private Task RejectAlignmentAsync() => DecideAlignmentAsync(AlignmentReviewStatus.Rejected);
    private InstrumentPlan EditedInstrument(InstrumentPlan? existing = null) => new(InstrumentTypeText, InstrumentPopulationText,
        InstrumentPurposeText, InstrumentStageText, existing?.ObjectiveIds ?? (AlignmentSelectedObjective is { } o ? [o.Id] : []),
        existing?.QuestionIds ?? (AlignmentSelectedQuestion is { } q ? [q.Id] : []), existing?.Constructs ?? [],
        existing?.Limitations ?? "Researcher-defined plan; confirm scope, sampling, ethics and administration stage. This is not completed research.", InstrumentQuestionnaireLink);
    [RelayCommand] private Task AddInstrumentPlanAsync() => WithAlignmentAsync(async ct =>
    {
        var workspace = _loadedWorkspaceId!.Value; var review = await _alignmentService!.ReviewAsync(workspace, ct);
        await _alignmentService.ProposeInstrumentAsync(workspace, review.Input.Fingerprint, EditedInstrument(), ct);
        DisplayAlignment(await _alignmentService.ReviewAsync(workspace, ct));
    });
    [RelayCommand] private Task CombineInstrumentPlansAsync() => WithAlignmentAsync(async ct =>
    {
        if (SelectedAlignmentEntry is not { } first || SecondInstrumentPlan is not { } second || _alignmentReview is null) return;
        var workspace = _loadedWorkspaceId!.Value;
        await _alignmentService!.CombineInstrumentPlansAsync(workspace, _alignmentReview.Input.Fingerprint, first.Id, second.Id, ct);
        DisplayAlignment(await _alignmentService.ReviewAsync(workspace, ct));
    });
    private Task DecideAlignmentAsync(AlignmentReviewStatus status) => WithAlignmentAsync(async ct =>
    {
        if (SelectedAlignmentEntry is not { } selected || _alignmentReview is null) return;
        var workspace = _loadedWorkspaceId!.Value;
        await _alignmentService!.DecideAsync(new(workspace, selected.Id, selected.Version, _alignmentReview.Input.Fingerprint, status,
            AlignmentEditedText, ApproveAlignmentReplacement, AlignmentImpactReviewed, AlignmentAmendmentReason,
            selected.Suggestion.Instrument is { } p ? EditedInstrument(p) : null), ct);
        // Reuse existing projection loading only after persistence succeeds and pending form edits have saved.
        var saved = await _starterService.GetForWorkspaceAsync(workspace, ct);
        if (_loadedWorkspaceId != workspace) return;
        var hasPendingFormEdits = HasUnsavedChanges;
        if (saved is not null && !hasPendingFormEdits) ApplyDto(saved);
        DisplayAlignment(await _alignmentService.ReviewAsync(workspace, ct));
        if (hasPendingFormEdits) AlignmentSummary += " The recommendation was saved. New pending form edits were retained; reconcile them with the saved plan before saving again.";
    });
}
