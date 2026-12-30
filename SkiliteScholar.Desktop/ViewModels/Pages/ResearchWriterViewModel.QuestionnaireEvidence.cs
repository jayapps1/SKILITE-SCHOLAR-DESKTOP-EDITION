using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Writer;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class ResearchWriterViewModel
{
    private readonly IQuestionnaireWorkflowService? _writerQuestionnaireWorkflow;
    private readonly IResearchAnalysisNavigationContext? _writerAnalysisNavigation;
    private long _writerEvidenceEpoch;
    private (Guid Workspace, Guid Owner, Guid Section, bool IncludeApproved)? _writerEvidenceOverride;
    public ObservableCollection<QuestionnaireEvidenceInstrument> WriterEvidenceInstruments { get; } = [];
    public ObservableCollection<SavedAnalysisRunDto> WriterApprovedQuestionnaireFindings { get; } = [];
    [ObservableProperty] public partial QuestionnaireEvidenceReadiness? WriterQuestionnaireReadiness { get; set; }
    [ObservableProperty] public partial QuestionnaireEvidenceInstrument? SelectedWriterEvidenceInstrument { get; set; }
    [ObservableProperty] public partial SavedAnalysisRunDto? SelectedWriterApprovedFinding { get; set; }
    [ObservableProperty] public partial bool IsQuestionnaireEvidencePromptVisible { get; set; }
    [ObservableProperty] public partial string WriterQuestionnaireEvidenceStatus { get; set; } = "";
    public bool HasWriterQuestionnaireEvidence => WriterQuestionnaireReadiness is { State: not QuestionnaireEvidenceReadinessState.Unnecessary };
    public bool HasMultipleWriterEvidenceInstruments => WriterEvidenceInstruments.Count > 1;
    public bool HasApprovedWriterQuestionnaireFindings => WriterApprovedQuestionnaireFindings.Count > 0;
    public string WriterEvidenceReviewLabel => WriterQuestionnaireReadiness?.State switch
    {
        QuestionnaireEvidenceReadinessState.Outdated => "Refresh Analysis",
        QuestionnaireEvidenceReadinessState.NeedsReview => "Review Findings",
        QuestionnaireEvidenceReadinessState.Simulated => "Review test findings",
        _ => "Analyse and Review"
    };

    private void ClearWriterQuestionnaireEvidence()
    {
        ++_writerEvidenceEpoch; _writerEvidenceOverride = null; WriterQuestionnaireReadiness = null;
        WriterEvidenceInstruments.Clear(); WriterApprovedQuestionnaireFindings.Clear();
        SelectedWriterEvidenceInstrument = null; SelectedWriterApprovedFinding = null; IsQuestionnaireEvidencePromptVisible = false;
        WriterQuestionnaireEvidenceStatus = ""; NotifyWriterEvidence();
    }
    private void NotifyWriterEvidence()
    {
        foreach (var name in new[] { nameof(HasWriterQuestionnaireEvidence), nameof(HasMultipleWriterEvidenceInstruments), nameof(HasApprovedWriterQuestionnaireFindings), nameof(WriterEvidenceReviewLabel) }) OnPropertyChanged(name);
    }
    private async Task RefreshWriterQuestionnaireEvidenceAsync(bool throwOnFailure = false)
    {
        if (_writerQuestionnaireWorkflow is null || _workspaceContext.Current is not { } active || SelectedSectionId is not { } section
            || !WriterResearchContextCurrent(active.Id, active.OwnerResearcherId)) return;
        var epoch = ++_writerEvidenceEpoch;
        try
        {
            var readiness = await Task.Run(() => _writerQuestionnaireWorkflow.GetEvidenceReadinessAsync(active.Id, section));
            if (epoch != _writerEvidenceEpoch || !WriterResearchContextCurrent(active.Id, active.OwnerResearcherId) || SelectedSectionId != section) return;
            IReadOnlyList<SavedAnalysisRunDto> runs = _statisticalAnalysisService is null ? [] : await _statisticalAnalysisService.ListSavedRunsAsync(active.Id);
            if (epoch != _writerEvidenceEpoch || !WriterResearchContextCurrent(active.Id, active.OwnerResearcherId) || SelectedSectionId != section) return;
            var selected = SelectedWriterEvidenceInstrument?.Id;
            WriterQuestionnaireReadiness = readiness; WriterQuestionnaireEvidenceStatus = readiness.Message;
            WriterEvidenceInstruments.Clear(); foreach (var instrument in readiness.Instruments) WriterEvidenceInstruments.Add(instrument);
            SelectedWriterEvidenceInstrument = WriterEvidenceInstruments.FirstOrDefault(i => i.Id == selected)
                ?? (WriterEvidenceInstruments.Count == 1 ? WriterEvidenceInstruments[0] : null);
            WriterApprovedQuestionnaireFindings.Clear();
            foreach (var run in runs.Where(r => readiness.ApprovedRunIds.Contains(r.Id) && r.Status == SkiliteScholar.Domain.Analysis.AnalysisFindingStatus.ApprovedFinding
                && !r.IsPotentiallyStale && r.Result is { Succeeded: true, IsSimulated: false })) WriterApprovedQuestionnaireFindings.Add(run);
            SelectedWriterApprovedFinding = WriterApprovedQuestionnaireFindings.Count == 1 ? WriterApprovedQuestionnaireFindings[0] : null;
            NotifyWriterEvidence();
        }
        catch
        {
            if (epoch == _writerEvidenceEpoch && WriterResearchContextCurrent(active.Id, active.OwnerResearcherId) && SelectedSectionId == section)
                WriterQuestionnaireEvidenceStatus = "Questionnaire evidence could not be checked. Refresh before using empirical findings; saved manuscript is preserved.";
            if (throwOnFailure) throw;
        }
    }

    /// <summary>One user action authorizes one generation attempt; navigation never resumes a paid request.</summary>
    private async Task<bool?> ResolveWriterQuestionnairePolicyAsync(SectionAiDraftRequest request)
    {
        if (_writerQuestionnaireWorkflow is null) return true;
        var actor = _currentUser.ResearcherId;
        if (actor is null || !WriterResearchContextCurrent(request.WorkspaceId, actor.Value) || SelectedSectionId != request.SectionId) return null;
        if (_writerEvidenceOverride is { } permission && permission.Workspace == request.WorkspaceId && permission.Owner == actor && permission.Section == request.SectionId)
        { _writerEvidenceOverride = null; IsQuestionnaireEvidencePromptVisible = false; return permission.IncludeApproved; }
        await RefreshWriterQuestionnaireEvidenceAsync(true);
        if (!WriterResearchContextCurrent(request.WorkspaceId, actor.Value) || SelectedSectionId != request.SectionId) return null;
        if (WriterQuestionnaireReadiness is { State: QuestionnaireEvidenceReadinessState.Unnecessary or QuestionnaireEvidenceReadinessState.ApprovedCurrent }) return true;
        IsQuestionnaireEvidencePromptVisible = true;
        AiDraftStatusMessage = WriterQuestionnaireEvidenceStatus + " Choose a review or evidence option below; no writing request has been sent.";
        return null;
    }

    private async Task RunWriterEvidenceOperationAsync(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { WriterQuestionnaireEvidenceStatus = "Evidence operation cancelled. Saved manuscript and findings are preserved."; }
        catch { WriterQuestionnaireEvidenceStatus = "Evidence operation could not complete. Keep your manuscript edits and refresh the current findings before retrying."; }
    }
    [RelayCommand] private Task ReviewWriterQuestionnaireEvidenceAsync() => RunWriterEvidenceOperationAsync(OpenWriterQuestionnaireEvidenceCoreAsync);
    private async Task OpenWriterQuestionnaireEvidenceCoreAsync()
    {
        if (_writerAnalysisNavigation is null || _workspaceContext.Current is not { } active || SelectedSectionId is not { } section
            || !WriterResearchContextCurrent(active.Id, active.OwnerResearcherId)) return;
        var instrument = SelectedWriterEvidenceInstrument ?? (WriterEvidenceInstruments.Count == 1 ? WriterEvidenceInstruments[0] : null);
        if (instrument is null) { WriterQuestionnaireEvidenceStatus = "Choose the relevant independent questionnaire to analyse or review."; return; }
        await FlushPendingSaveAsync();
        if (HasUnsavedChanges) { WriterQuestionnaireEvidenceStatus = "Save current manuscript edits before leaving this section; your edits remain preserved."; return; }
        var source = await _documentService.GetSectionAsync(active.Id, section);
        if (source is null || !WriterResearchContextCurrent(active.Id, active.OwnerResearcherId) || SelectedSectionId != section) return;
        var analyse = instrument.ImportedSubmissions > 0 && !instrument.IsSimulated
            && WriterQuestionnaireReadiness?.State is QuestionnaireEvidenceReadinessState.NotAnalysed or QuestionnaireEvidenceReadinessState.Outdated;
        _writerAnalysisNavigation.PrepareWriterQuestionnaireHandoff(new(Guid.NewGuid(), active.Id, active.OwnerResearcherId, section,
            source.ConcurrencyVersion, instrument.Id, analyse));
        IsQuestionnaireEvidencePromptVisible = false;
        _navigationService.NavigateTo(AppRoutes.QuestionnairesData);
    }

    private async Task ContinueWriterWithEvidencePolicyAsync(bool includeApproved)
    {
        if (_workspaceContext.Current is not { } active || SelectedSectionId is not { } section || !WriterResearchContextCurrent(active.Id, active.OwnerResearcherId)) return;
        _writerEvidenceOverride = (active.Id, active.OwnerResearcherId, section, includeApproved);
        IsQuestionnaireEvidencePromptVisible = false; await RunAiDraftActionAsync();
    }
    [RelayCommand] private Task ContinueWithoutQuestionnaireFindingsAsync() => ContinueWriterWithEvidencePolicyAsync(false);
    [RelayCommand] private Task UseOtherApprovedWriterEvidenceAsync() => ContinueWriterWithEvidencePolicyAsync(false);
    [RelayCommand] private Task UseCurrentApprovedQuestionnaireFindingsAsync() => ContinueWriterWithEvidencePolicyAsync(true);
    [RelayCommand] private void CancelQuestionnaireEvidencePrompt()
    { _writerEvidenceOverride = null; IsQuestionnaireEvidencePromptVisible = false; AiDraftStatusMessage = "Writing cancelled. Saved manuscript and research findings are preserved."; }

    private async Task RestoreQuestionnaireWriterReturnAsync()
    {
        if (_workspaceContext.Current is not { } active || !WriterResearchContextCurrent(active.Id, active.OwnerResearcherId)) return;
        var target = _writerAnalysisNavigation?.ConsumeWriterReturn(active.Id, active.OwnerResearcherId);
        if (target is null) return;
        var section = await _documentService.GetSectionAsync(active.Id, target.WriterSectionId);
        if (section is null || !WriterResearchContextCurrent(active.Id, active.OwnerResearcherId)) return;
        if (HasUnsavedChanges) { WriterQuestionnaireEvidenceStatus = "Return target preserved. Save local manuscript edits before reloading the original section."; return; }
        await LoadSectionInternalAsync(active.Id, target.WriterSectionId);
        await RefreshWriterQuestionnaireEvidenceAsync();
        AiDraftStatusMessage = "Returned to your original Writer section. Review available approved evidence, then choose a writing action when ready. No paid request was resumed.";
    }

    [RelayCommand] private Task InsertApprovedQuestionnaireFindingAsync() => RunWriterEvidenceOperationAsync(InsertApprovedQuestionnaireFindingCoreAsync);
    private async Task InsertApprovedQuestionnaireFindingCoreAsync()
    {
        if (_analysisReportService is null || _workspaceContext.Current is not { } active || SelectedSectionId is not { } section
            || SelectedWriterApprovedFinding is not { } selected || !WriterResearchContextCurrent(active.Id, active.OwnerResearcherId)) return;
        await FlushPendingSaveAsync(); if (HasUnsavedChanges) return;
        var readiness = await _writerQuestionnaireWorkflow!.GetEvidenceReadinessAsync(active.Id, section);
        if (!WriterResearchContextCurrent(active.Id, active.OwnerResearcherId) || SelectedSectionId != section) return;
        if (!readiness.ApprovedRunIds.Contains(selected.Id)) { WriterQuestionnaireEvidenceStatus = "This evidence is no longer approved and current for this section. Refresh and review it."; return; }
        var detail = await _documentService.GetSectionAsync(active.Id, section);
        if (detail is null || !WriterResearchContextCurrent(active.Id, active.OwnerResearcherId)) return;
        if (detail.Content.Blocks.Any(b => b.AnalysisRunId == selected.Id))
        { WriterQuestionnaireEvidenceStatus = "This finding is already present in the section. Review the existing table, chart or interpretation instead of inserting a duplicate."; return; }
        var result = selected.Result!;
        var (ok, message) = await _analysisReportService.InsertSavedAnalysisRunIntoReportAsync(active.Id, section, selected.Id,
            result.ChartSeries.Count > 0 || result.MatrixData is not null, result.Tables.Count > 0, true);
        if (!WriterResearchContextCurrent(active.Id, active.OwnerResearcherId) || SelectedSectionId != section) return;
        WriterQuestionnaireEvidenceStatus = message;
        if (ok) await LoadSectionInternalAsync(active.Id, section);
    }
}
