using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Retrieval;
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
    [ObservableProperty] public partial bool IncludeProjectEvidenceInDraft { get; set; } = true;
    [ObservableProperty] public partial bool IncludeRelatedSectionsInDraft { get; set; } = true;
    [ObservableProperty] public partial bool RequireCitationsInDraft { get; set; } = true;
    [ObservableProperty] public partial bool AuthorizeExternalTransmission { get; set; } = true;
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
        try
        {
            AiDraftStatusMessage = "Retrieving supporting evidence…";
            var req = BuildCurrentAiDraftRequest(SectionDraftAction.GeneratePreview);
            var evidence = await _sectionAiDraftService.PreviewRetrievedEvidenceAsync(req);
            PreviewedEvidence.Clear();
            foreach (var e in evidence) PreviewedEvidence.Add(e);
            AiDraftStatusMessage = evidence.Count > 0
                ? $"Retrieved {evidence.Count} supporting passage(s). Review before generating."
                : "No academic passages matched the current source scope.";
        }
        catch (Exception ex)
        {
            AiDraftStatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task RunAiDraftActionAsync()
    {
        if (!CanUseSavedAiDrafts || IsReadOnly || _workspaceContext.Current is null || !SelectedSectionId.HasValue) return;

        await FlushPendingSaveAsync();
        CancelPendingAiDraft();
        _aiDraftCts = new CancellationTokenSource();
        var ct = _aiDraftCts.Token;

        IsGeneratingAiDraft = true;
        ShowCreditTopUpCta = false;
        AiDraftStatusMessage = SelectedDraftAction == SectionDraftAction.GenerateSubsections
            ? "Generating nested subsection drafts…"
            : $"Generating {SelectedDraftAction} preview…";

        try
        {
            var req = BuildCurrentAiDraftRequest(SelectedDraftAction);
            if (SelectedDraftAction == SectionDraftAction.GenerateSubsections)
            {
                SubsectionResults.Clear();
                var progress = new Progress<SubsectionDraftItemResult>(item =>
                {
                    SubsectionResults.Add(item);
                    AiDraftStatusMessage = $"Completed {SubsectionResults.Count}: {item.SectionHeading} ({(item.Succeeded ? "Ready" : "Failed")})";
                });
                var outcome = await _sectionAiDraftService.GenerateSubsectionsAsync(_workspaceContext.Current.Id, SelectedSectionId.Value, req, progress, ct);
                AiDraftStatusMessage = outcome.WasCancelled
                    ? $"Cancelled — preserved {outcome.SucceededCount} completed subsection draft(s)."
                    : $"Generated {outcome.SucceededCount} subsection draft(s) ({outcome.FailedCount} failed).";
                return;
            }

            var preview = await _sectionAiDraftService.GenerateDraftPreviewAsync(req, ct);
            DisplayPreview(preview);

            if (preview.Succeeded && SelectedDraftAction is SectionDraftAction.GenerateAndSave or SectionDraftAction.AppendAndSave)
            {
                var mode = SelectedDraftAction == SectionDraftAction.AppendAndSave
                    ? DraftInsertionMode.AppendToSection
                    : DraftInsertionMode.ReplaceSection;
                await ApplyPreviewCoreAsync(preview, mode);
            }
        }
        catch (OperationCanceledException)
        {
            AiDraftStatusMessage = "AI draft generation cancelled.";
        }
        catch (Exception ex)
        {
            AiDraftStatusMessage = ex.Message;
            _notifications.ShowWarning("AI Draft failed", ex.Message);
        }
        finally
        {
            IsGeneratingAiDraft = false;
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
    private void DiscardCurrentPreview()
    {
        CurrentAiPreview = null;
        HasCurrentAiPreview = false;
        ShowCreditTopUpCta = false;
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
            VisualAttachments: BuildVisualAttachmentDtos());
    }

    private void DisplayPreview(SectionAiDraftPreviewDto preview)
    {
        CurrentAiPreview = preview;
        HasCurrentAiPreview = preview.Succeeded;
        ShowCreditTopUpCta = preview.RequiresCreditTopUp;

        PreviewedEvidence.Clear();
        foreach (var e in preview.RetrievedEvidence) PreviewedEvidence.Add(e);

        if (!preview.Succeeded)
        {
            AiDraftStatusMessage = preview.ErrorMessage ?? "Could not generate preview.";
            return;
        }

        var creditsPart = preview.ManagedCreditsConsumed.HasValue ? $" · Credits: {preview.ManagedCreditsConsumed.Value:N0}" : string.Empty;
        AiPreviewMetadataSummary = $"{preview.ModelUsed ?? "Model"} · {preview.WordCount:N0} words · {preview.InputTokens:N0}/{preview.OutputTokens:N0} tok · {preview.CostLabel}{creditsPart}";

        var allWarnings = preview.MissingInformationWarnings.Concat(preview.UnsupportedClaimWarnings).Distinct().ToList();
        HasAiPreviewWarnings = allWarnings.Count > 0;
        AiPreviewWarningsSummary = string.Join("\n• ", allWarnings);
        if (HasAiPreviewWarnings) AiPreviewWarningsSummary = "• " + AiPreviewWarningsSummary;
        AiDraftStatusMessage = "Preview ready — saving consumes 0 additional credits.";
    }

    private async Task ApplyPreviewCoreAsync(SectionAiDraftPreviewDto preview, DraftInsertionMode mode)
    {
        if (IsReadOnly || _workspaceContext.Current is null) return;

        var confirmedReplace = false;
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

        try
        {
            // Consumes ZERO additional AI generation credits!
            var updated = await _sectionAiDraftService.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
                preview.WorkspaceId,
                preview.SectionId,
                preview,
                mode,
                ConfirmedReplaceOverwrite: confirmedReplace,
                AlsoSaveToSavedDrafts: true));

            if (SelectedSectionId == updated.Id)
            {
                _loadedSection = updated;
                SectionWordCount = updated.WordCount;
                SectionCharacterCount = updated.CharacterCount;
                SelectedSectionStatus = updated.CompletionStatus;
                HasUnsavedChanges = false;
                SaveStatusText = "AI draft applied & saved";
                LastSavedDisplay = $"Last saved {DateTime.Now:HH:mm:ss}";
                SectionContentLoaded?.Invoke(this, updated);
            }

            UpdateOutlineNodeMetrics(updated.Id, updated.WordCount, updated.CompletionStatus);
            await LoadSavedDraftsAsync(preview.WorkspaceId);
            _notifications.ShowSuccess("Draft applied", $"Applied AI draft to \"{preview.SectionHeading}\" (0 extra credits used).");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not apply preview", ex.Message);
        }
    }
}
