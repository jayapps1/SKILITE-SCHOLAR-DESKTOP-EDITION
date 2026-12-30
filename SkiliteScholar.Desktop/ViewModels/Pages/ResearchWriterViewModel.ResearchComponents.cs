using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Writer;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class WriterResearchComponentReviewItem : ObservableObject
{
    public required ResearchComponentCandidate Candidate { get; set; }
    public required IReadOnlyList<AlignmentComponent> RevisionTargets { get; init; }
    public bool CanEditWording { get; init; }
    public bool IsWordingReadOnly => !CanEditWording;
    public string KindLabel => Candidate.Proposal.Kind switch { AlignmentComponentKind.Aim => "Research aim", AlignmentComponentKind.Objective => "Research objective", _ => "Research question" };
    public bool IsResearchQuestion => Candidate.Proposal.Kind == AlignmentComponentKind.Question;
    public string ImpactSummary => Candidate.Impact is { } impact ? $"Known impact: {impact.Questionnaires.Count} instrument(s), {impact.Mappings.Count} mapping(s), {impact.Findings.Count} finding(s). Existing responses/statistics are retained."
        : "Known dependency impact must be reviewed before revising approved research.";
    public ObservableCollection<SelectableMappingTargetItem> RelatedObjectives { get; } = [];
    [ObservableProperty] public partial string Wording { get; set; } = "";
    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial PlanningChoice<ResearchComponentDecision>? Decision { get; set; }
    [ObservableProperty] public partial AlignmentComponent? RevisionTarget { get; set; }
}

public sealed partial class ResearchWriterViewModel
{
    private readonly IResearchComponentSynchronizationService? _researchSynchronization;
    private readonly ResearchContextSubscription? _sharedResearchSubscription;
    private CanonicalResearchStructure? _writerResearch;
    private ResearchSynchronizationReview? _writerResearchReview;
    private ApproveResearchComponentsRequest? _pendingResearchApproval;
    private Guid? _writerResearchOwner;
    private long _writerResearchEpoch;
    private CancellationTokenSource? _researchSynchronizationCancellation;
    public ObservableCollection<WriterResearchComponentReviewItem> ResearchComponentReviewItems { get; } = [];
    public IReadOnlyList<PlanningChoice<ResearchComponentGenerationIntent>> ResearchComponentIntentChoices { get; } =
    [new(ResearchComponentGenerationIntent.UseApproved, "Use approved components (no AI when available)"),
     new(ResearchComponentGenerationIntent.ImprovePresentation, "Improve presentation; preserve approved meaning"),
     new(ResearchComponentGenerationIntent.ProposeRevisions, "Propose revised components for review"),
     new(ResearchComponentGenerationIntent.AddSuggestions, "Propose additional components for review")];
    public IReadOnlyList<PlanningChoice<ResearchComponentScope>> ResearchComponentPurposeChoices { get; } =
    [new(ResearchComponentScope.Unconfirmed, "Use this section's template purpose"), new(ResearchComponentScope.Aim, "Research aim"),
     new(ResearchComponentScope.Objectives, "Research objectives"), new(ResearchComponentScope.Questions, "Research questions"),
     new(ResearchComponentScope.Combined, "Combined aim, objectives and questions")];
    public IReadOnlyList<PlanningChoice<ResearchComponentDecision>> ResearchComponentDecisionChoices { get; } =
    [new(ResearchComponentDecision.ApproveNew, "Approve as a new component"), new(ResearchComponentDecision.ApproveRevision, "Approve a reviewed revision"),
     new(ResearchComponentDecision.KeepApproved, "Keep approved wording"), new(ResearchComponentDecision.Reject, "Reject proposal"),
     new(ResearchComponentDecision.ReviewLater, "Review later")];
    [ObservableProperty] public partial PlanningChoice<ResearchComponentGenerationIntent> SelectedResearchComponentIntent { get; set; } = new(ResearchComponentGenerationIntent.UseApproved, "Use approved components (no AI when available)");
    [ObservableProperty] public partial PlanningChoice<ResearchComponentScope> SelectedResearchComponentPurpose { get; set; } = new(ResearchComponentScope.Unconfirmed, "Use this section's template purpose");
    [ObservableProperty] public partial string SharedResearchSummary { get; set; } = "Shared objectives and research questions will appear here when approved. They can be proposed in Writer even when Starter is empty.";
    [ObservableProperty] public partial string ResearchSynchronizationStatus { get; set; } = "Accepting manuscript wording alone does not approve changes to shared research design.";
    [ObservableProperty] public partial bool ResearchComponentImpactReviewed { get; set; }
    [ObservableProperty] public partial string ResearchComponentAmendmentReason { get; set; } = "";
    [ObservableProperty] public partial bool IsResearchSynchronizationBusy { get; set; }
    public bool HasResearchComponentReview => ResearchComponentReviewItems.Count > 0;
    partial void OnSelectedSectionIdChanged(Guid? value)
    {
        ClearWriterQuestionnaireEvidence();
        _researchSynchronizationCancellation?.Cancel(); ClearWriterResearchReview();
        SelectedResearchComponentPurpose = ResearchComponentPurposeChoices[0];
    }

    private bool WriterResearchContextCurrent(Guid workspace, Guid actor) => _workspaceContext.Current is { } current
        && !_disposed && current.Id == workspace && current.OwnerResearcherId == actor && _currentUser.ResearcherId == actor && !_currentUser.IsLocked;
    private void ClearWriterResearchReview()
    {
        _writerResearchReview = null; _pendingResearchApproval = null; ResearchComponentReviewItems.Clear();
        ResearchComponentImpactReviewed = false; ResearchComponentAmendmentReason = ""; OnPropertyChanged(nameof(HasResearchComponentReview));
    }
    private void ClearWriterResearchContext()
    {
        ClearWriterQuestionnaireEvidence();
        _writerResearchEpoch++; _researchSynchronizationCancellation?.Cancel(); _writerResearch = null; _writerResearchOwner = null;
        ClearWriterResearchReview(); SharedResearchSummary = ""; ResearchSynchronizationStatus = "";
        SelectedResearchComponentPurpose = ResearchComponentPurposeChoices[0]; SelectedResearchComponentIntent = ResearchComponentIntentChoices[0];
    }
    private async Task RefreshWriterSharedResearchAsync()
    {
        if (_researchSynchronization is null || _workspaceContext.Current is not { } active || !WriterResearchContextCurrent(active.Id, active.OwnerResearcherId)) return;
        var epoch = _writerResearchEpoch;
        var structure = await Task.Run(() => _researchSynchronization.GetCanonicalStructureAsync(active.Id));
        if (!WriterResearchContextCurrent(active.Id, active.OwnerResearcherId) || epoch != _writerResearchEpoch
            || structure.Context.WorkspaceId != active.Id || structure.Context.ResearcherId != active.OwnerResearcherId) return;
        _writerResearch = structure; _writerResearchOwner = active.OwnerResearcherId;
        var components = structure.Context.Components.Where(c => c.Kind is AlignmentComponentKind.Aim or AlignmentComponentKind.Objective or AlignmentComponentKind.Question).ToArray();
        SharedResearchSummary = components.Length == 0 ? "No shared research aim, objectives or questions are approved yet. You can propose them here without manually completing Starter first."
            : string.Join("\n", components.Select(c => (c.Kind == AlignmentComponentKind.Question ? "Research question: " : c.Kind == AlignmentComponentKind.Objective ? "Objective: " : "Aim: ") + c.Text));
        if (CurrentAiPreview?.ResearchStructureFingerprint is { } fingerprint && fingerprint != structure.Context.Fingerprint)
            ResearchSynchronizationStatus = "Shared research changed since this preview. Existing manuscript is preserved; review a fresh proposal before acceptance.";
        await LoadProjectContextAsync(active.Id);
        await RefreshWriterQuestionnaireEvidenceAsync();
    }

    private async Task RunResearchSynchronizationAsync(Func<CancellationToken, Task> operation)
    {
        if (_researchSynchronization is null || IsResearchSynchronizationBusy) return;
        using var cancellation = new CancellationTokenSource(); _researchSynchronizationCancellation = cancellation;
        IsResearchSynchronizationBusy = true;
        try { await operation(cancellation.Token); }
        catch (OperationCanceledException) { ResearchSynchronizationStatus = "Synchronization cancelled. Saved manuscript and approved research are preserved."; }
        catch (Exception ex) { ResearchSynchronizationStatus = ex is UnauthorizedAccessException ? "The researcher or workspace changed. Reopen the intended research context."
            : ex is ArgumentException or InvalidOperationException or ResearchStarterConcurrencyException ? ex.Message
            : "Synchronization failed. Your draft and approved research are preserved; refresh the review and retry."; }
        finally { IsResearchSynchronizationBusy = false; if (ReferenceEquals(_researchSynchronizationCancellation, cancellation)) _researchSynchronizationCancellation = null; }
    }
    [RelayCommand] private void CancelResearchSynchronization() => _researchSynchronizationCancellation?.Cancel();

    [RelayCommand] private async Task UseApprovedResearchComponentsAsync()
    {
        if (_workspaceContext.Current is not { } active || SelectedSectionId is not { } section || !WriterResearchContextCurrent(active.Id, active.OwnerResearcherId)) return;
        await RunResearchSynchronizationAsync(async ct =>
        {
            await FlushPendingSaveAsync(); if (HasUnsavedChanges) throw new InvalidOperationException("Save current manuscript edits before preparing approved wording.");
            var structure = await _researchSynchronization!.GetCanonicalStructureAsync(active.Id, ct);
            if (!WriterResearchContextCurrent(active.Id, active.OwnerResearcherId) || SelectedSectionId != section) return;
            var source = await _documentService.GetSectionAsync(active.Id, section, ct) ?? throw new InvalidOperationException("Select an active manuscript section.");
            var scope = SelectedResearchComponentPurpose.Value == ResearchComponentScope.Unconfirmed
                ? ResearchComponentRecognition.Identify(source.Classification, source.Title) : SelectedResearchComponentPurpose.Value;
            if (source.Classification is SkiliteScholar.Domain.Templates.SectionClassification.LiteratureReview or SkiliteScholar.Domain.Templates.SectionClassification.References or SkiliteScholar.Domain.Templates.SectionClassification.Results
                || scope == ResearchComponentScope.Unconfirmed || !structure.Context.Components.Any(c => ResearchComponentRecognition.Allows(scope, c.Kind))
                || scope.HasFlag(ResearchComponentScope.Questions) && !structure.Context.Components.Any(c => c.Kind == AlignmentComponentKind.Question))
                throw new InvalidOperationException("No matching approved components are available for this section. Confirm its purpose or explicitly generate/manual-write missing proposals. No AI request was made.");
            var preview = await _sectionAiDraftService.GenerateDraftPreviewAsync(BuildCurrentAiDraftRequest(SectionDraftAction.GeneratePreview) with
                { ResearchComponentIntent = ResearchComponentGenerationIntent.UseApproved }, ct);
            if (!WriterResearchContextCurrent(active.Id, active.OwnerResearcherId) || SelectedSectionId != section) return;
            DisplayPreview(preview); ResearchSynchronizationStatus = "Approved wording prepared for manuscript review. No AI request is needed when this section has matching approved components.";
        });
    }

    [RelayCommand] private Task SynchroniseResearchComponentsAsync() => ReviewWriterResearchAsync(false);
    [RelayCommand] private Task ReviewGeneratedResearchComponentsAsync() => ReviewWriterResearchAsync(true);
    [RelayCommand] private async Task RecoverResearchComponentDraftAsync()
    {
        if (_workspaceContext.Current is not { } active || SelectedSectionId is not { } section || !WriterResearchContextCurrent(active.Id, active.OwnerResearcherId)) return;
        await RunResearchSynchronizationAsync(async ct =>
        {
            var preview = await _researchSynchronization!.RecoverLatestComponentGenerationAsync(active.Id, section, ct);
            if (!WriterResearchContextCurrent(active.Id, active.OwnerResearcherId) || SelectedSectionId != section) return;
            if (preview is null) { ResearchSynchronizationStatus = "No completed component generation is available for this section. No AI request was made."; return; }
            DisplayPreview(preview);
            ResearchSynchronizationStatus = "Recovered the existing component draft without a new AI request. Review current research context and manuscript changes before acceptance.";
            await RefreshWriterSharedResearchAsync();
        });
    }
    private async Task ReviewWriterResearchAsync(bool generated)
    {
        if (_workspaceContext.Current is not { } active || SelectedSectionId is not { } section || !WriterResearchContextCurrent(active.Id, active.OwnerResearcherId)) return;
        var preview = generated ? CurrentAiPreview : null;
        if (generated && (preview is null || preview.WorkspaceId != active.Id || preview.SectionId != section)) return;
        if (generated && preview!.ResearchStructureFingerprint is null)
        { ResearchSynchronizationStatus = "This preview did not have a confirmed research-component purpose. Save the wording and synchronise it locally, or confirm the section purpose before explicitly generating new proposals."; return; }
        await RunResearchSynchronizationAsync(async ct =>
        {
            await FlushPendingSaveAsync(); if (HasUnsavedChanges) throw new InvalidOperationException("Save the manuscript before reviewing shared components.");
            await RefreshWriterSharedResearchAsync();
            var source = await _documentService.GetSectionAsync(active.Id, section, ct) ?? throw new InvalidOperationException("Select an active manuscript section.");
            if (!WriterResearchContextCurrent(active.Id, active.OwnerResearcherId) || SelectedSectionId != section) return;
            var review = await _researchSynchronization!.ReviewSectionComponentsAsync(new(active.Id, section, preview?.PreviewId ?? Guid.NewGuid(),
                generated ? preview!.SectionConcurrencyVersionAtGeneration : source.ConcurrencyVersion, SelectedResearchComponentPurpose.Value,
                preview?.GeneratedContent, preview?.ResearchComponents, preview?.ResearchStructureFingerprint), ct);
            if (!WriterResearchContextCurrent(active.Id, active.OwnerResearcherId) || SelectedSectionId != section) return;
            ShowResearchComponentReview(review);
        });
    }
    private void ShowResearchComponentReview(ResearchSynchronizationReview review)
    {
        ClearWriterResearchReview(); _writerResearchReview = review;
        var components = _writerResearch?.Context.Components ?? [];
        foreach (var c in review.Candidates)
        {
            var defaultDecision = c.ExactMatchId.HasValue ? ResearchComponentDecision.KeepApproved
                : c.Proposal.ExistingId.HasValue ? ResearchComponentDecision.ReviewLater : ResearchComponentDecision.ApproveNew;
            var item = new WriterResearchComponentReviewItem { Candidate = c, Wording = c.Proposal.Text,
                CanEditWording = review.IsGeneratedPreview, IsSelected = !c.Proposal.ExistingId.HasValue || c.ExactMatchId.HasValue,
                Decision = ResearchComponentDecisionChoices.Single(d => d.Value == defaultDecision),
                RevisionTargets = components.Where(p => p.Kind == c.Proposal.Kind).ToArray(),
                RevisionTarget = components.FirstOrDefault(p => p.Kind == c.Proposal.Kind && p.Id == c.Proposal.ExistingId) };
            foreach (var objective in components.Where(p => p.Kind == AlignmentComponentKind.Objective))
                item.RelatedObjectives.Add(new() { Id = objective.Id, Label = objective.Text, IsSelected = c.Proposal.RelatedObjectiveIds?.Contains(objective.Id) == true });
            ResearchComponentReviewItems.Add(item);
        }
        ResearchSynchronizationStatus = $"{review.Candidates.Count} proposed component(s). Review the selected decisions before approval. " + string.Join(" ", review.Notices);
        OnPropertyChanged(nameof(HasResearchComponentReview));
    }

    [RelayCommand] private async Task AcceptAndSynchroniseResearchAsync()
    {
        if (_writerResearchReview is not { } originalReview || _workspaceContext.Current is not { } active || SelectedSectionId != originalReview.SectionId
            || originalReview.ResearcherId != active.OwnerResearcherId || !WriterResearchContextCurrent(active.Id, active.OwnerResearcherId)) return;
        await RunResearchSynchronizationAsync(async ct =>
        {
            var rows = ResearchComponentReviewItems.ToArray(); var review = originalReview; var preview = CurrentAiPreview;
            if (review.IsGeneratedPreview)
            {
                if (preview is null || preview.SectionId != review.SectionId) throw new InvalidOperationException("Reopen the reviewed generated preview before accepting it.");
                var content = preview.StructuredContent; var edited = false;
                foreach (var row in rows.Where(r => r.IsSelected && r.Wording != r.Candidate.Proposal.Text))
                { content = ResearchComponentTextEditor.Replace(content, row.Candidate.Proposal.Text, row.Wording.Trim()); edited = true; }
                if (edited)
                {
                    var text = StructuredContentTraversal.ExtractPlainText(content.Blocks);
                    var proposals = rows.Select(r => r.Candidate.Proposal with { Text = r.Wording.Trim() }).ToArray();
                    preview = preview with { PreviewId = Guid.NewGuid(), GeneratedContent = text, StructuredContent = content, ResearchComponents = proposals };
                    review = await _researchSynchronization!.ReviewSectionComponentsAsync(new(active.Id, review.SectionId, preview.PreviewId,
                        preview.SectionConcurrencyVersionAtGeneration, review.Scope, text, proposals, preview.ResearchStructureFingerprint), ct);
                    if (!WriterResearchContextCurrent(active.Id, active.OwnerResearcherId)) return;
                    CurrentAiPreview = preview;
                }
            }
            var decisions = rows.Select((row, i) => new ResearchComponentApproval(review.Candidates[i].Id,
                row.IsSelected ? row.Decision?.Value ?? ResearchComponentDecision.ReviewLater : ResearchComponentDecision.ReviewLater,
                row.Wording.Trim(), row.RevisionTarget?.Id, row.IsResearchQuestion ? row.RelatedObjectives.Where(o => o.IsSelected).Select(o => o.Id).ToArray() : null)).ToArray();
            var request = new ApproveResearchComponentsRequest(active.Id, review.Id, review.Version, decisions, ResearchComponentImpactReviewed, ResearchComponentAmendmentReason);
            if (review.IsGeneratedPreview)
            {
                _pendingResearchApproval = request;
                try { await ApplyPreviewCoreAsync(preview!, DraftInsertionMode.ReplaceSection, ct); }
                finally { _pendingResearchApproval = null; }
                if (_loadedSection?.Id == preview!.SectionId && _loadedSection.ConcurrencyVersion > preview.SectionConcurrencyVersionAtGeneration)
                    ClearWriterResearchReview();
            }
            else
            {
                var result = await _researchSynchronization!.ApproveSectionComponentsAsync(request, ct);
                if (!WriterResearchContextCurrent(active.Id, active.OwnerResearcherId)) return;
                ResearchSynchronizationStatus = result.Status == "Applied" ? "Approved research components synchronized. Existing manuscript wording is preserved."
                    : "Manuscript wording is preserved; some proposed components were not approved as shared research. Use Synchronise Research Components to review the remaining differences.";
                ClearWriterResearchReview();
            }
            if (WriterResearchContextCurrent(active.Id, active.OwnerResearcherId)) await RefreshWriterSharedResearchAsync();
        });
    }

    private async Task RecordWriterResearchAcceptanceAsync(SectionAiDraftPreviewDto preview, ApproveResearchComponentsRequest? approval)
    {
        if (preview.ResearchStructureFingerprint is null || _researchSynchronization is null || _currentUser.ResearcherId is not { } actor) return;
        try
        {
            var receipts = await _researchSynchronization.ListComponentReviewsAsync(preview.WorkspaceId, preview.SectionId);
            if (!WriterResearchContextCurrent(preview.WorkspaceId, actor) || SelectedSectionId != preview.SectionId) return;
            var receipt = receipts.FirstOrDefault(r => r.Id == (approval?.ReviewId ?? preview.PreviewId));
            ResearchSynchronizationStatus = receipt?.Status == "Applied"
                ? "Accepted manuscript and approved shared research are synchronized. Objectives and research questions are available throughout this workspace."
                : "Manuscript saved. Unapproved or conflicting shared research components still require review; accepting prose alone does not approve research design.";
        }
        catch { if (WriterResearchContextCurrent(preview.WorkspaceId, actor)) ResearchSynchronizationStatus = "Manuscript saved. Reopen shared research review to verify synchronization status."; }
    }
}
