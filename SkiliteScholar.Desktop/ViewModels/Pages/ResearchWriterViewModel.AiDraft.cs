using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Retrieval;
using SkiliteScholar.Domain.Writer;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>
/// Phase 7B AI Draft Assistant integration for ResearchWriterViewModel.
/// Keeps generation, preview review, quick commands, evidence inspection,
/// nested subsection generation, and credit-safe insertion modular inside the existing Research Writer.
/// </summary>
public sealed partial class ResearchWriterViewModel
{
    private CancellationTokenSource? _aiDraftCts;

    public IReadOnlyList<SectionDraftAction> AvailableDraftActions { get; } =
    [
        SectionDraftAction.GeneratePreview,
        SectionDraftAction.GenerateAndSave,
        SectionDraftAction.AppendAndSave,
        SectionDraftAction.Expand,
        SectionDraftAction.Shorten,
        SectionDraftAction.Rewrite,
        SectionDraftAction.ImproveAcademicTone,
        SectionDraftAction.ImproveClarity,
        SectionDraftAction.ImproveParagraphTransitions,
        SectionDraftAction.GenerateIntroduction,
        SectionDraftAction.GenerateSectionSummary,
        SectionDraftAction.GenerateSubsections
    ];

    public IReadOnlyList<AcademicWritingStyle> WritingStyles { get; } =
    [
        AcademicWritingStyle.NaturalAcademic,
        AcademicWritingStyle.FormalAcademic,
        AcademicWritingStyle.TechnicalDocumentation,
        AcademicWritingStyle.CriticalAnalysis,
        AcademicWritingStyle.ConciseAcademic,
        AcademicWritingStyle.ExtendedAcademic,
        AcademicWritingStyle.SimpleAndClear
    ];

    public IReadOnlyList<AcademicWritingDepth> WritingDepths { get; } =
    [
        AcademicWritingDepth.Concise,
        AcademicWritingDepth.Balanced,
        AcademicWritingDepth.Comprehensive,
        AcademicWritingDepth.DeepTechnical
    ];

    public IReadOnlyList<DraftSourceScope> SourceScopes { get; } =
    [
        DraftSourceScope.CurrentSectionRelevant,
        DraftSourceScope.AllEligibleSources,
        DraftSourceScope.SelectedSourcesOnly,
        DraftSourceScope.ProjectEvidenceOnly,
        DraftSourceScope.NoSources
    ];

    public IReadOnlyList<RetrievalMode> RetrievalModes { get; } =
    [
        RetrievalMode.Hybrid,
        RetrievalMode.Semantic,
        RetrievalMode.LocalKeyword
    ];

    public IReadOnlyList<AcademicVisualPreference> VisualPreferences { get; } =
    [
        AcademicVisualPreference.Automatic,
        AcademicVisualPreference.TextOnly,
        AcademicVisualPreference.TextAndTables,
        AcademicVisualPreference.TextAndDiagrams,
        AcademicVisualPreference.TextTablesAndDiagrams,
        AcademicVisualPreference.Custom
    ];

    public ObservableCollection<AcademicQuickCommandDescriptor> AvailableQuickCommands { get; } = [];
    public ObservableCollection<string> SuggestedSectionInstructions { get; } = [];
    public ObservableCollection<string> ReadinessNotes { get; } = [];
    public ObservableCollection<AiProviderProfileDto> ConfiguredProviders { get; } = [];
    public ObservableCollection<EvidenceReferenceDto> PreviewedEvidence { get; } = [];
    public ObservableCollection<SubsectionDraftItemResult> SubsectionResults { get; } = [];

    [ObservableProperty] public partial int RightPanelSelectedTabIndex { get; set; }
    [ObservableProperty] public partial SectionDraftAction SelectedDraftAction { get; set; } = SectionDraftAction.GeneratePreview;
    [ObservableProperty] public partial AcademicWritingStyle SelectedWritingStyle { get; set; } = AcademicWritingStyle.NaturalAcademic;
    [ObservableProperty] public partial AcademicWritingDepth SelectedWritingDepth { get; set; } = AcademicWritingDepth.Balanced;
    [ObservableProperty] public partial string TargetWordCountInput { get; set; } = string.Empty;
    [ObservableProperty] public partial DraftSourceScope SelectedSourceScope { get; set; } = DraftSourceScope.CurrentSectionRelevant;
    [ObservableProperty] public partial RetrievalMode SelectedRetrievalMode { get; set; } = RetrievalMode.Hybrid;
    [ObservableProperty] public partial AcademicVisualPreference SelectedVisualPreference { get; set; } = AcademicVisualPreference.Automatic;
    [ObservableProperty] public partial bool IncludeProjectEvidenceInDraft { get; set; } = true;
    [ObservableProperty] public partial bool IncludeRelatedSectionsInDraft { get; set; } = true;
    [ObservableProperty] public partial bool RequireCitationsInDraft { get; set; } = true;
    [ObservableProperty] public partial bool AuthorizeExternalTransmission { get; set; } = true;
    [ObservableProperty] public partial bool AutoContinueOnOutputLimit { get; set; }
    [ObservableProperty] public partial int MaxAutomaticContinuations { get; set; } = 2;
    [ObservableProperty] public partial int CumulativeOutputTokenBudget { get; set; } = 12000;
    private Guid? _writingDefaultsWorkspace;
    partial void OnMaxAutomaticContinuationsChanged(int value)
    {
        if (value is < 0 or > 3) MaxAutomaticContinuations = Math.Clamp(value, 0, 3);
    }
    [ObservableProperty] public partial string TemporaryDraftInstructions { get; set; } = string.Empty;
    [ObservableProperty] public partial string? SelectedQuickCommand { get; set; }
    [ObservableProperty] public partial AiProviderProfileDto? SelectedProviderProfile { get; set; }
    [ObservableProperty] public partial string ModelOverrideInput { get; set; } = string.Empty;

    [ObservableProperty] public partial string ReadinessSummaryText { get; set; } = "Select a section to inspect AI context readiness.";
    [ObservableProperty] public partial bool HasChildSections { get; set; }
    [ObservableProperty] public partial bool IsGeneratingAiDraft { get; set; }
    [ObservableProperty] public partial string AiDraftStatusMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial SectionAiDraftPreviewDto? CurrentAiPreview { get; set; }
    [ObservableProperty] public partial bool HasCurrentAiPreview { get; set; }
    [ObservableProperty] public partial bool ShowCreditTopUpCta { get; set; }
    [ObservableProperty] public partial string AiPreviewMetadataSummary { get; set; } = string.Empty;
    [ObservableProperty] public partial string AiPreviewWarningsSummary { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasAiPreviewWarnings { get; set; }
    [ObservableProperty] public partial bool ShowContinueWritingAction { get; set; }
    [ObservableProperty] public partial string AiDraftCompletenessBanner { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasIncompleteDraftBanner { get; set; }
    private SectionAiDraftRequest? _lastAiDraftRequest;

    private void InitializeAiDraftCommands()
    {
        AvailableQuickCommands.Clear();
        foreach (var cmd in _quickCommandRegistry.GetAvailableCommands())
        {
            AvailableQuickCommands.Add(cmd);
        }
    }

    private void CancelPendingAiDraft()
    {
        try { _aiDraftCts?.Cancel(); } catch { }
        _aiDraftCts?.Dispose();
        _aiDraftCts = null;
        IsGeneratingAiDraft = false;
    }

    private async Task LoadAiDraftContextForSectionAsync(Guid workspaceId, Guid sectionId)
    {
        if (!CanUseSavedAiDrafts) return;

        try
        {
            var readiness = await _sectionAiDraftService.InspectSectionReadinessAsync(workspaceId, sectionId);
            HasChildSections = readiness.ChildSectionsCount > 0;
            ReadinessSummaryText = $"Starter: {(readiness.HasResearchStarter ? "Ready" : "Incomplete")} · Sources: {readiness.AvailableAcademicSourcesCount} · Evidence: {readiness.AvailableProjectEvidenceCount} · Subsections: {readiness.ChildSectionsCount}";

            SuggestedSectionInstructions.Clear();
            foreach (var s in readiness.SuggestedInstructions) SuggestedSectionInstructions.Add(s);

            ReadinessNotes.Clear();
            foreach (var n in readiness.ReadinessNotes) ReadinessNotes.Add(n);
        }
        catch
        {
            ReadinessSummaryText = "Context readiness unavailable.";
        }

        if (ConfiguredProviders.Count == 0)
        {
            try
            {
                var profiles = await _providerProfileService.ListForCurrentResearcherAsync();
                foreach (var p in profiles.Where(x => x.IsEnabled)) ConfiguredProviders.Add(p);
                SelectedProviderProfile = ConfiguredProviders.FirstOrDefault(p => p.IsDefaultGeneration) ?? ConfiguredProviders.FirstOrDefault();
            }
            catch { }
        }
    }

    [RelayCommand]
    private void OpenAiDraftPanel()
    {
        IsRightPanelExpanded = true;
        RightPanelSelectedTabIndex = 0;
    }

    [RelayCommand]
    private void SelectQuickCommand(string? command)
    {
        SelectedQuickCommand = string.Equals(SelectedQuickCommand, command, StringComparison.OrdinalIgnoreCase)
            ? null
            : command;
    }

    [RelayCommand]
    private void UseSuggestedInstruction(string? suggestion)
    {
        if (string.IsNullOrWhiteSpace(suggestion)) return;
        TemporaryDraftInstructions = string.IsNullOrWhiteSpace(TemporaryDraftInstructions)
            ? suggestion
            : $"{TemporaryDraftInstructions.TrimEnd()}\n{suggestion}";
    }

    [RelayCommand]
    private async Task PreviewEvidenceBeforeSendAsync()
    {
        if (!CanUseSavedAiDrafts || _workspaceContext.Current is null || !SelectedSectionId.HasValue) return;
        var owner = _currentUser.ResearcherId; var session = _currentUser.ActiveSessionId;
        var workspace = _workspaceContext.Current.Id; var section = SelectedSectionId;
        bool IsCurrent() => _workspaceContext.Current?.Id == workspace && SelectedSectionId == section
            && _currentUser.ResearcherId == owner && _currentUser.ActiveSessionId == session && !_currentUser.IsLocked;
        try
        {
            AiDraftStatusMessage = "Retrieving supporting evidence…";
            var req = BuildCurrentAiDraftRequest(SectionDraftAction.GeneratePreview);
            var evidence = await _sectionAiDraftService.PreviewRetrievedEvidenceAsync(req);
            if (!IsCurrent()) return;
            PreviewedEvidence.Clear();
            foreach (var e in evidence) PreviewedEvidence.Add(e);
            AiDraftStatusMessage = evidence.Count > 0
                ? $"Retrieved {evidence.Count} supporting passage(s). Review before generating."
                : "No academic passages matched the current source scope.";
        }
        catch (Exception ex)
        {
            if (IsCurrent()) AiDraftStatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task RunAiDraftActionAsync()
    {
        if (!CanUseSavedAiDrafts || IsReadOnly || _workspaceContext.Current is null || !SelectedSectionId.HasValue) return;
        var owner = _currentUser.ResearcherId; var session = _currentUser.ActiveSessionId;
        var workspace = _workspaceContext.Current.Id; var section = SelectedSectionId;
        bool IsCurrent() => _workspaceContext.Current?.Id == workspace && SelectedSectionId == section
            && _currentUser.ResearcherId == owner && _currentUser.ActiveSessionId == session && !_currentUser.IsLocked;

        await FlushPendingSaveAsync();
        if (!IsCurrent() || HasUnsavedChanges) return;
        CancelPendingAiDraft();
        _aiDraftCts = new CancellationTokenSource();
        var ct = _aiDraftCts.Token;

        IsGeneratingAiDraft = true;
        ShowCreditTopUpCta = false;
        AiDraftStatusMessage = SelectedDraftAction == SectionDraftAction.GenerateSubsections
            ? "Generating nested subsection drafts…"
            : "Preparing research context and writing your section…";

        try
        {
            var req = BuildCurrentAiDraftRequest(SelectedDraftAction);
            var questionnairePolicy = await ResolveWriterQuestionnairePolicyAsync(req);
            if (questionnairePolicy is null || !IsCurrent()) return;
            req = req with { IncludeApprovedQuestionnaireFindings = questionnairePolicy.Value };
            _lastAiDraftRequest = req;
            if (SelectedDraftAction == SectionDraftAction.GenerateSubsections)
            {
                SubsectionResults.Clear();
                var progress = new Progress<SubsectionDraftItemResult>(item =>
                {
                    if (!IsCurrent()) return;
                    SubsectionResults.Add(item);
                    AiDraftStatusMessage = $"Completed {SubsectionResults.Count}: {item.SectionHeading} ({(item.Succeeded ? "Ready" : "Failed")})";
                });
                var outcome = await _sectionAiDraftService.GenerateSubsectionsAsync(_workspaceContext.Current.Id, SelectedSectionId.Value, req, progress, ct);
                if (!IsCurrent()) return;
                AiDraftStatusMessage = outcome.WasCancelled
                    ? $"Cancelled — preserved {outcome.SucceededCount} completed subsection draft(s)."
                    : $"Generated {outcome.SucceededCount} subsection draft(s) ({outcome.FailedCount} failed).";
                return;
            }

            var preview = await _sectionAiDraftService.GenerateDraftPreviewAsync(req, ct);
            // Guard against stale AI responses arriving after the researcher switched sections or workspaces
            if (!IsCurrent())
            {
                return;
            }
            DisplayPreview(preview);

            if (preview.Succeeded && SelectedDraftAction is SectionDraftAction.GenerateAndSave or SectionDraftAction.AppendAndSave)
            {
                // Phase 7B.6B: Never silently auto-save a technically truncated or critically incomplete AI draft.
                if (preview.IsIncompleteOrTruncated)
                {
                    AiDraftStatusMessage = "Generation ended before this section was completed. Your existing draft has been preserved — click Continue Writing or review before saving.";
                    _notifications.ShowWarning("Incomplete AI response preserved", "Generation stopped before completing the section. Use Continue Writing to finish cleanly.");
                }
                else
                {
                    var mode = SelectedDraftAction == SectionDraftAction.AppendAndSave
                        ? DraftInsertionMode.AppendToSection
                        : DraftInsertionMode.ReplaceSection;
                    await ApplyPreviewCoreAsync(preview, mode);
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (IsCurrent()) AiDraftStatusMessage = "AI draft generation cancelled.";
        }
        catch (Exception ex)
        {
            if (!IsCurrent()) return;
            AiDraftStatusMessage = ex.Message;
            _notifications.ShowWarning("AI Draft failed", ex.Message);
        }
        finally
        {
            if (IsCurrent()) IsGeneratingAiDraft = false;
        }
    }

    [RelayCommand]
    private void CancelAiDraftGeneration()
    {
        CancelPendingAiDraft();
        AiDraftStatusMessage = "Generation cancelled.";
    }

    [RelayCommand]
    private async Task RegenerateCurrentPreviewAsync()
    {
        SelectedDraftAction = SectionDraftAction.Regenerate;
        await RunAiDraftActionAsync();
    }

    [RelayCommand]
    private async Task SavePreviewToSectionAsync()
    {
        if (CurrentAiPreview is null) return;
        await ApplyPreviewCoreAsync(CurrentAiPreview, DraftInsertionMode.ReplaceSection);
    }

    [RelayCommand]
    private async Task AppendPreviewToSectionAsync()
    {
        if (CurrentAiPreview is null) return;
        await ApplyPreviewCoreAsync(CurrentAiPreview, DraftInsertionMode.AppendToSection);
    }

    [RelayCommand]
    private void CopyPreviewToClipboard()
    {
        if (CurrentAiPreview is null || string.IsNullOrWhiteSpace(CurrentAiPreview.GeneratedContent)) return;
        try
        {
            Clipboard.SetText(CurrentAiPreview.GeneratedContent);
            _notifications.ShowSuccess("Copied", "Draft preview copied to clipboard.");
        }
        catch { }
    }

    [RelayCommand]
    private async Task ContinueAiDraftAsync()
    {
        if (!CanUseSavedAiDrafts || IsReadOnly || _workspaceContext.Current is null || !SelectedSectionId.HasValue || CurrentAiPreview is null) return;
        var owner = _currentUser.ResearcherId; var session = _currentUser.ActiveSessionId;
        var workspace = _workspaceContext.Current.Id; var section = SelectedSectionId;
        bool IsCurrent() => _workspaceContext.Current?.Id == workspace && SelectedSectionId == section
            && _currentUser.ResearcherId == owner && _currentUser.ActiveSessionId == session && !_currentUser.IsLocked;

        CancelPendingAiDraft();
        _aiDraftCts = new CancellationTokenSource();
        var ct = _aiDraftCts.Token;

        IsGeneratingAiDraft = true;
        AiDraftStatusMessage = "Continuing incomplete draft from last sentence…";

        try
        {
            var baseReq = CurrentAiPreview.GenerationRequest ?? _lastAiDraftRequest ?? BuildCurrentAiDraftRequest(SectionDraftAction.GeneratePreview);
            var continued = await _sectionAiDraftService.ContinueDraftPreviewAsync(
                new ContinueSectionDraftRequest(
                    _workspaceContext.Current.Id,
                    SelectedSectionId.Value,
                    CurrentAiPreview,
                    baseReq,
                    string.IsNullOrWhiteSpace(TemporaryDraftInstructions) ? null : TemporaryDraftInstructions.Trim()),
                ct);

            if (!IsCurrent() || _workspaceContext.Current?.Id != continued.WorkspaceId || SelectedSectionId != continued.SectionId
                || continued.OriginatingResearcherId != Guid.Empty && _currentUser.ResearcherId != continued.OriginatingResearcherId) return;
            DisplayPreview(continued);
            if (continued.LastContinuationMerge is { OverlapDetected: true } merge)
            {
                AiDraftStatusMessage = $"Continuation merged ({merge.OverlapSummary}) — review before saving.";
            }
        }
        catch (OperationCanceledException)
        {
            if (IsCurrent()) AiDraftStatusMessage = "Continuation cancelled. Your previous partial draft has been preserved.";
        }
        catch (Exception ex)
        {
            if (!IsCurrent()) return;
            AiDraftStatusMessage = ex.Message;
            _notifications.ShowWarning("Continuation failed", ex.Message);
        }
        finally
        {
            if (IsCurrent()) IsGeneratingAiDraft = false;
        }
    }

    [RelayCommand]
    private void DiscardCurrentPreview()
    {
        CurrentAiPreview = null;
        HasCurrentAiPreview = false;
        ShowCreditTopUpCta = false;
        ShowContinueWritingAction = false;
        HasIncompleteDraftBanner = false;
        AiDraftCompletenessBanner = string.Empty;
        AiPreviewMetadataSummary = string.Empty;
        AiPreviewWarningsSummary = string.Empty;
        HasAiPreviewWarnings = false;
        AiDraftStatusMessage = "Preview discarded.";
    }

    [RelayCommand]
    private async Task AcceptSubsectionAppendAsync(SubsectionDraftItemResult? item)
    {
        if (item?.Preview is null || _workspaceContext.Current is null) return;
        await ApplyPreviewCoreAsync(item.Preview, DraftInsertionMode.AppendToSection);
    }

    [RelayCommand]
    private async Task AcceptSubsectionReplaceAsync(SubsectionDraftItemResult? item)
    {
        if (item?.Preview is null || _workspaceContext.Current is null) return;
        await ApplyPreviewCoreAsync(item.Preview, DraftInsertionMode.ReplaceSection);
    }

    [RelayCommand]
    private void OpenPlansBilling() => _navigationService.NavigateTo(AppRoutes.PlansBilling);

    [RelayCommand]
    private void OpenAccountAuth() => _navigationService.NavigateTo(AppRoutes.AccountSecurity);

    private SectionAiDraftRequest BuildCurrentAiDraftRequest(SectionDraftAction action)
    {
        int? targetWords = int.TryParse(TargetWordCountInput?.Trim(), out var parsed) && parsed > 0 ? parsed : null;
        var selectedIds = SelectedSourceScope == DraftSourceScope.SelectedSourcesOnly
            ? SelectableSources.Where(s => s.IsSelected && s.IsEligibleForRag).Select(s => s.ReferenceId).ToList()
            : null;
        return new SectionAiDraftRequest(
            WorkspaceId: _workspaceContext.Current!.Id,
            SectionId: SelectedSectionId!.Value,
            Action: action,
            WritingStyle: SelectedWritingStyle,
            WritingDepth: SelectedWritingDepth,
            TargetWordCount: targetWords,
            SourceScope: SelectedSourceScope,
            RetrievalMode: SelectedRetrievalMode,
            SelectedSourceIds: selectedIds,
            IncludeProjectEvidence: IncludeProjectEvidenceInDraft,
            IncludeRelatedSections: IncludeRelatedSectionsInDraft,
            RequireCitations: RequireCitationsInDraft,
            TemporaryInstructions: TemporaryDraftInstructions,
            QuickCommand: SelectedQuickCommand,
            PreferredProviderProfileId: SelectedProviderProfile?.Id,
            ModelOverride: string.IsNullOrWhiteSpace(ModelOverrideInput) ? null : ModelOverrideInput.Trim(),
            UserAuthorizedExternalTransmission: AuthorizeExternalTransmission,
            SelectedTextExcerpt: HasCapturedSelectedText ? CapturedSelectedText : null,
            VisualAttachments: BuildVisualAttachmentDtos(),
            AutoContinueOnOutputLimit: AutoContinueOnOutputLimit,
            MaxAutoContinuationAttempts: Math.Clamp(MaxAutomaticContinuations, 0, 3),
            VisualPreference: SelectedVisualPreference,
            ResearchComponentIntent: SelectedResearchComponentIntent.Value,
            ResearchComponentPurpose: SelectedResearchComponentPurpose.Value == ResearchComponentScope.Unconfirmed ? null : SelectedResearchComponentPurpose.Value,
            ResearchGenerationOperationId: Guid.NewGuid(),
            MaxCumulativeOutputTokens: CumulativeOutputTokenBudget,
            ExcludedVisualEvidenceIds: _excludedVisualEvidenceIds.ToArray());
    }

    private void DisplayPreview(SectionAiDraftPreviewDto preview)
    {
        if (preview.OriginatingResearcherId != Guid.Empty && (_currentUser.ResearcherId != preview.OriginatingResearcherId || _currentUser.IsLocked)) return;
        ClearWriterResearchReview();
        CurrentAiPreview = preview;
        ShowVisualPlacementProposals(preview);
        HasCurrentAiPreview = preview.Succeeded;
        ShowCreditTopUpCta = preview.RequiresCreditTopUp;

        PreviewedEvidence.Clear();
        foreach (var e in preview.RetrievedEvidence) PreviewedEvidence.Add(e);

        if (!preview.Succeeded)
        {
            AiDraftStatusMessage = preview.ErrorMessage ?? "Could not generate preview.";
            return;
        }

        var creditsPart = preview.ManagedCreditsConsumed.HasValue ? $" · Estimated credits: {preview.ManagedCreditsConsumed.Value:N0}" : string.Empty;
        var contPart = $" · This operation: {preview.CurrentOperationContinuationAttempts} continuation(s); total history: {preview.ContinuationAttemptsUsed}; automatic cap: {preview.GenerationRequest?.MaxAutoContinuationAttempts ?? 0}";
        var statusPart = $" · {AcademicWritingPolicy.CompletionLabel(preview.CompletionStatus)}";
        var measurement = preview.UsageMeasurementKind switch { SkiliteScholar.Domain.AI.AiUsageMeasurementKind.Measured => "provider-reported", SkiliteScholar.Domain.AI.AiUsageMeasurementKind.Estimated => "estimated", _ => "unavailable/partial history" };
        AiPreviewMetadataSummary = $"{preview.ModelUsed ?? "Model"} · {preview.WordCount:N0} actual words · Input {preview.InputTokens:N0} / output {preview.OutputTokens:N0} tokens ({measurement}) · {preview.CostLabel}{creditsPart}{contPart}{statusPart}";

        ShowContinueWritingAction = preview.CanContinueWriting;
        HasIncompleteDraftBanner = preview.IsIncompleteOrTruncated;
        AiDraftCompletenessBanner = preview.IsIncompleteOrTruncated
            ? (preview.CompletenessAssessment?.Summary ?? "Generation ended before this section was completed. Your existing draft has been preserved.")
            : string.Empty;

        var completenessIssues = preview.CompletenessAssessment?.Findings.Select(f => f.Reason) ?? [];
        var qualityIssues = preview.QualityReport?.Findings.Select(f => f.Message) ?? [];
        var decisionIssues = preview.DecisionConflicts?.Select(c => c.Reason) ?? [];
        var evidenceIssues = preview.EvidenceSufficiency is { Status: not EvidenceSufficiencyStatus.SufficientForRequestedScope }
            ? new[] { $"{preview.EvidenceSufficiency.StatusLabel}: {preview.EvidenceSufficiency.Explanation}" }
            : [];
        var allWarnings = preview.MissingInformationWarnings
            .Concat(preview.UnsupportedClaimWarnings)
            .Concat(completenessIssues)
            .Concat(qualityIssues)
            .Concat(decisionIssues)
            .Concat(evidenceIssues)
            .Distinct()
            .ToList();
        if (!string.IsNullOrWhiteSpace(preview.CompletenessAssessment?.WordCountAdvisoryNote))
        {
            allWarnings.Add(preview.CompletenessAssessment.WordCountAdvisoryNote);
        }
        HasAiPreviewWarnings = allWarnings.Count > 0;
        AiPreviewWarningsSummary = string.Join("\n• ", allWarnings);
        if (HasAiPreviewWarnings) AiPreviewWarningsSummary = "• " + AiPreviewWarningsSummary;
        AiDraftStatusMessage = preview.RecoveryDraftSaved == false
            ? "Recovery save failed. Keep this preview open and save or copy it before closing."
            : preview.ErrorMessage ?? (preview.IsIncompleteOrTruncated
            ? "Generation ended before this section was completed. Your existing draft has been preserved."
            : "Preview ready — review before applying. Saving consumes no additional AI credits.");
        PopulateStructuredDraftReviewFromPreview(preview);
    }

    private bool _isApplyingPreview;

    private async Task ApplyPreviewCoreAsync(SectionAiDraftPreviewDto preview, DraftInsertionMode mode, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsReadOnly || _workspaceContext.Current is null || _isApplyingPreview) return;
        var owner = _currentUser.ResearcherId; var session = _currentUser.ActiveSessionId;
        var section = SelectedSectionId;
        bool IsCurrent() => _workspaceContext.Current?.Id == preview.WorkspaceId && SelectedSectionId == section
            && _currentUser.ResearcherId == owner && _currentUser.ActiveSessionId == session && !_currentUser.IsLocked
            && (preview.OriginatingResearcherId == Guid.Empty || preview.OriginatingResearcherId == owner);
        if (!IsCurrent()) return;
        _isApplyingPreview = true;
        try
        {
        await FlushPendingSaveAsync();
        if (!IsCurrent()) return;

        var confirmedReplace = false;
        if (HasUnsavedChanges)
        {
            _notifications.ShowWarning("Save required", "Retry saving your existing edits before applying this preview. The preview remains available.");
            return;
        }
        if (mode == DraftInsertionMode.ReplaceSection)
        {
            var existing = await _documentService.GetSectionAsync(preview.WorkspaceId, preview.SectionId);
            if (existing is not null && !string.IsNullOrWhiteSpace(existing.PlainTextSnapshot))
            {
                var ok = await _dialogService.ConfirmAsync(
                    "Replace existing section content?",
                    $"Replace existing text in \"{preview.SectionHeading}\" with this AI draft? A recovery snapshot of your previous text will be saved automatically.",
                    "Replace & Backup Previous",
                    "Cancel",
                    isDestructive: true);
                if (!ok) return;
            }
            confirmedReplace = true;
        }

        var explicitAcceptIncomplete = false;
        if (preview.IsIncompleteOrTruncated)
        {
            var acceptWip = await _dialogService.ConfirmAsync(
                "Accept incomplete AI draft as work in progress?",
                $"This AI draft appears incomplete ({preview.CompletionStatus}). Use Continue Writing to complete it cleanly, or confirm if you want to save this partial draft as work in progress.",
                "Accept as Work in Progress",
                "Cancel & Continue Writing",
                isDestructive: false);
            if (!acceptWip) return;
            explicitAcceptIncomplete = true;
        }

        try
        {
            // Consumes ZERO additional AI generation credits!
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsCurrent()) return;
            var priorVisualContent = _loadedSection?.Content;
            var updated = await _sectionAiDraftService.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
                preview.WorkspaceId,
                preview.SectionId,
                preview,
                mode,
                ConfirmedReplaceOverwrite: confirmedReplace,
                AlsoSaveToSavedDrafts: true,
                ExplicitAcceptIncompleteDraft: explicitAcceptIncomplete,
                OriginalSelectedTextToReplace: preview.GenerationRequest?.SelectedTextExcerpt,
                CuratedBlocks: _pendingResearchApproval is null ? null : preview.StructuredContent.Blocks,
                IdempotencyKey: preview.PreviewId,
                ResearchComponentApproval: _pendingResearchApproval), cancellationToken);
            if (!IsCurrent()) return;
            AdjustAcceptedFigureSuggestions(preview, mode, priorVisualContent);
            UpdateFigurePlacementLocations(updated);
            await RecordWriterResearchAcceptanceAsync(preview, _pendingResearchApproval);

            if (SelectedSectionId == updated.Id)
            {
                _loadedSection = updated;
                SectionWordCount = updated.WordCount;
                SectionCharacterCount = updated.CharacterCount;
                SelectedSectionStatus = updated.CompletionStatus;
                HasUnsavedChanges = false;
                SaveStatusText = "AI draft applied & saved";
                LastSavedDisplay = $"Last saved {DateTime.Now:HH:mm:ss}";
                UpdateMainChapterToggleState(updated);
                SectionContentLoaded?.Invoke(this, updated);
            }

            UpdateOutlineNodeMetrics(updated.Id, updated.WordCount, updated.CompletionStatus);
            await RefreshSectionCitationsAndBibliographyAsync(preview.WorkspaceId);
            await LoadSavedDraftsAsync(preview.WorkspaceId);
            await RefreshIntegrityDashboardAsync();
            // Clear applied prose preview while keeping any unapproved diagram proposals visible for review
            DraftBlockReviewItems.Clear();
            OnPropertyChanged(nameof(HasDraftBlockReviewItems));
            if (ProposedDiagramReviewItems.All(d => d.IsInserted || d.IsRejected))
            {
                CurrentAiPreview = null;
                HasCurrentAiPreview = false;
            }
            _notifications.ShowSuccess("Draft applied", $"Applied AI draft to \"{preview.SectionHeading}\" (0 extra credits used).");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not apply preview", ex.Message);
        }
        }
        finally
        {
            _isApplyingPreview = false;
        }
    }
}
