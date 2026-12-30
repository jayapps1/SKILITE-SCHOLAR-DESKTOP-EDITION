using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Analysis;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>One source-bound review row; editing prose never changes the calculated statistics.</summary>
public sealed partial class QuestionnaireWorkflowFindingItem : ObservableObject
{
    public required QuestionnaireWorkflowFinding Finding { get; init; }
    public string Title => Finding.Question;
    public string Category => Finding.Category;
    public string SectionGroup => string.IsNullOrWhiteSpace(Finding.SectionTitle) ? Finding.Category : Finding.SectionTitle;
    public bool CanApprove => Finding.CanApprove && IsSourceCurrent;
    public string Counts => $"Valid: {Finding.Result.ValidCount}   Missing: {Finding.Result.MissingCount}   Excluded: {Finding.Result.ExcludedCount}";
    public string Status => !IsSourceCurrent ? "Historical result — current source or relationship review required"
        : !Finding.IncludedInReport ? "Excluded from report evidence" : Finding.IsApproved ? "Approved finding" : "Draft — review before report use";
    public IReadOnlyList<StatisticalTableDto> Tables => Finding.Result.Tables;
    public IReadOnlyList<string> Limitations => Finding.Result.AssumptionsAndLimitations;
    public string? Error => Finding.Result.ErrorMessage;
    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial string Interpretation { get; set; } = "";
    [ObservableProperty] public partial BitmapImage? Chart { get; set; }
    [ObservableProperty] public partial string ChartCaption { get; set; } = "";
    [ObservableProperty] public partial string VisualNotice { get; set; } = "";
    [ObservableProperty] public partial bool IsSourceCurrent { get; set; } = true;
    partial void OnIsSourceCurrentChanged(bool value) { OnPropertyChanged(nameof(CanApprove)); OnPropertyChanged(nameof(Status)); }
}

public sealed partial class QuestionnairesDataViewModel
{
    private readonly IQuestionnaireWorkflowService? _questionnaireWorkflow;
    private readonly IStatisticalChartRenderer? _wholeWorkflowCharts;
    private CancellationTokenSource? _wholeWorkflowCancellation;
    private long _wholeWorkflowEpoch;
    private Guid? _wholeWorkflowOwner;
    private ICollectionView? _wholeWorkflowFindingsView;
    public ObservableCollection<QuestionnaireWorkflowFindingItem> WholeWorkflowFindings { get; } = [];
    public ICollectionView? WholeWorkflowFindingsView => _wholeWorkflowFindingsView;
    [ObservableProperty] public partial QuestionnaireWorkflowSnapshot? CompleteQuestionnaireAnalysis { get; set; }
    [ObservableProperty] public partial string WholeWorkflowStatus { get; set; } = "Select a questionnaire, then choose Analyse Entire Questionnaire. Results are saved automatically.";
    [ObservableProperty] public partial bool WholeWorkflowReviewConfirmed { get; set; }
    public bool HasCompleteQuestionnaireAnalysis => CompleteQuestionnaireAnalysis is not null;
    public bool HasNoCompleteQuestionnaireAnalysis => CompleteQuestionnaireAnalysis is null;
    public bool IsCompleteAnalysisSimulated => CompleteQuestionnaireAnalysis?.IsSimulated == true;
    public bool IsCompleteAnalysisOutdated => CompleteQuestionnaireAnalysis is { IsCurrent: false };
    public bool CanAnalyseWholeQuestionnaire => _questionnaireWorkflow is not null && IsNotBusy && IsEditable && ActiveQuestionnaire is { Respondents.Count: > 0 };
    public bool CanApproveWholeFindings => _questionnaireWorkflow is not null && IsNotBusy && CompleteQuestionnaireAnalysis is { IsCurrent: true }
        && WholeWorkflowReviewConfirmed && WholeWorkflowFindings.Any(r => r.IsSelected && r.CanApprove);
    public string WholeFindingApprovalLabel => $"Approve selected findings ({WholeWorkflowFindings.Count(r => r.IsSelected && r.CanApprove)})";
    public string WholeAnalysisOverview => CompleteQuestionnaireAnalysis is not { } snapshot ? "No complete saved analysis for this instrument yet."
        : $"{snapshot.QuestionnaireTitle} · Imported: {snapshot.Dataset.ImportedResponses} · Eligible: {snapshot.Dataset.EligibleResponses} · Excluded: {snapshot.Dataset.ExcludedResponses} · {snapshot.Findings.Count} item results · {snapshot.Findings.Count(f => f.IsApproved)} approved findings";
    partial void OnWholeWorkflowReviewConfirmedChanged(bool value) => NotifyWholeWorkflowCommands();

    private void NotifyWholeWorkflowCommands()
    {
        foreach (var name in new[] { nameof(HasCompleteQuestionnaireAnalysis), nameof(HasNoCompleteQuestionnaireAnalysis), nameof(IsCompleteAnalysisSimulated),
            nameof(IsCompleteAnalysisOutdated), nameof(CanAnalyseWholeQuestionnaire), nameof(CanApproveWholeFindings), nameof(WholeFindingApprovalLabel), nameof(WholeAnalysisOverview) }) OnPropertyChanged(name);
        AnalyseWholeActiveQuestionnaireCommand.NotifyCanExecuteChanged(); ApproveWholeFindingsCommand.NotifyCanExecuteChanged();
        AnalyseSimulatedQuestionnaireCommand.NotifyCanExecuteChanged();
    }
    private void ClearWholeWorkflow()
    {
        _wholeWorkflowCancellation?.Cancel(); ++_wholeWorkflowEpoch;
        CompleteQuestionnaireAnalysis = null; WholeWorkflowFindings.Clear(); _wholeWorkflowOwner = null;
        WholeWorkflowReviewConfirmed = false; WholeWorkflowStatus = "Select a questionnaire, then choose Analyse Entire Questionnaire. Results are saved automatically.";
        NotifyWholeWorkflowCommands();
    }
    private bool WholeWorkflowCurrent(Guid workspace, Guid? owner, Guid questionnaire, long epoch) =>
        epoch == _wholeWorkflowEpoch && IsManagerContextCurrent(workspace, owner) && ActiveQuestionnaire?.Id == questionnaire;

    [RelayCommand] private async Task AnalyseEntireManagedQuestionnaireAsync(QuestionnaireManagerCard? card)
    {
        if (_questionnaireWorkflow is null || !OwnsManagerCard(card) || IsBusy) return;
        await RunManagerCardAsync(card, async () => { await LoadQuestionnaireDetailAsync(card!.Item.Id); ManagerArea = 3; });
        if (ActiveQuestionnaire?.Id == card!.Item.Id) await RunWholeQuestionnaireAsync(false);
    }
    [RelayCommand(CanExecute = nameof(CanAnalyseWholeQuestionnaire))]
    private Task AnalyseWholeActiveQuestionnaireAsync() => RunWholeQuestionnaireAsync(false);
    [RelayCommand(CanExecute = nameof(CanAnalyseWholeQuestionnaire))]
    private Task AnalyseSimulatedQuestionnaireAsync() => RunWholeQuestionnaireAsync(true);
    [RelayCommand] private void CancelWholeQuestionnaireAnalysis() => _wholeWorkflowCancellation?.Cancel();

    private async Task RunWholeQuestionnaireAsync(bool simulation)
    {
        if (_questionnaireWorkflow is null || ActiveQuestionnaire is not { } instrument || !_loadedWorkspaceId.HasValue || IsBusy) return;
        var workspace = _loadedWorkspaceId.Value; var owner = _managerWorkspaceOwner; var epoch = ++_wholeWorkflowEpoch;
        using var cancellation = new CancellationTokenSource(); _wholeWorkflowCancellation = cancellation;
        try
        {
            await RunBusyAsync(async () =>
            {
                var progress = new Progress<QuestionnaireAnalysisProgress>(p =>
                { if (WholeWorkflowCurrent(workspace, owner, instrument.Id, epoch) && !cancellation.IsCancellationRequested) WholeWorkflowStatus = p.Message; });
                var snapshot = await Task.Run(() => _questionnaireWorkflow.AnalyseEntireQuestionnaireAsync(new(workspace, instrument.Id, simulation), progress, cancellation.Token), cancellation.Token);
                if (!WholeWorkflowCurrent(workspace, owner, instrument.Id, epoch) || cancellation.IsCancellationRequested) return;
                await DisplayWholeAnalysisAsync(snapshot, workspace, owner, epoch, cancellation.Token);
                if (!WholeWorkflowCurrent(workspace, owner, instrument.Id, epoch)) return;
                ManagerArea = 3; WholeWorkflowStatus = !snapshot.Findings.Any(f => f.CanApprove) ? "Analysis saved with no approvable findings. Review item types, response eligibility and limitations in Advanced Research Tools."
                    : snapshot.ReusedExistingAnalysis ? "Saved current analysis reopened. No statistical calculations were repeated."
                    : snapshot.ReusedCalculations ? "Unchanged calculated values retained with current research relationships. Review the findings before report use."
                    : "Complete analysis saved. Review the results and approve appropriate findings together.";
                await RefreshManagerCoreAsync();
            }, "Analysing entire questionnaire…", "Analysis could not complete. Previous saved results are preserved; review responses and retry.", _logger);
        }
        finally
        {
            if (cancellation.IsCancellationRequested && WholeWorkflowCurrent(workspace, owner, instrument.Id, epoch)) WholeWorkflowStatus = "Analysis cancelled. Previously saved analysis and raw responses are preserved.";
            if (ReferenceEquals(_wholeWorkflowCancellation, cancellation)) _wholeWorkflowCancellation = null;
        }
    }

    private async Task ReloadWholeAnalysisCoreAsync()
    {
        if (_questionnaireWorkflow is null || ActiveQuestionnaire is not { } instrument || !_loadedWorkspaceId.HasValue) return;
        var workspace = _loadedWorkspaceId.Value; var owner = _managerWorkspaceOwner; var epoch = ++_wholeWorkflowEpoch;
        var snapshot = await Task.Run(() => _questionnaireWorkflow.LoadLatestAnalysisAsync(workspace, instrument.Id, instrument.IsSimulated));
        if (!WholeWorkflowCurrent(workspace, owner, instrument.Id, epoch)) return;
        if (snapshot is null) { CompleteQuestionnaireAnalysis = null; WholeWorkflowFindings.Clear(); NotifyWholeWorkflowCommands(); return; }
        await DisplayWholeAnalysisAsync(snapshot, workspace, owner, epoch, CancellationToken.None);
    }
    [RelayCommand] private async Task ReloadCompleteFindingsAsync()
    {
        if (IsBusy) return;
        await RunBusyAsync(ReloadWholeAnalysisCoreAsync, "Loading saved findings…", "Saved findings could not load. Your source data and saved analysis are preserved.", _logger);
    }

    private async Task DisplayWholeAnalysisAsync(QuestionnaireWorkflowSnapshot snapshot, Guid workspace, Guid? owner, long epoch, CancellationToken ct)
    {
        var rows = new List<QuestionnaireWorkflowFindingItem>();
        foreach (var finding in snapshot.Findings)
        {
            ct.ThrowIfCancellationRequested();
            var row = new QuestionnaireWorkflowFindingItem { Finding = finding, Interpretation = finding.Interpretation, IsSourceCurrent = snapshot.IsCurrent,
                IsSelected = finding.CanApprove && finding.IncludedInReport };
            if (_wholeWorkflowCharts is not null && finding.Result.Succeeded && (finding.Result.ChartSeries.Count > 0 || finding.Result.MatrixData is not null))
            {
                try
                {
                    var rendered = await Task.Run(() => _wholeWorkflowCharts.RenderChart(finding.Result, new(finding.Result.RecommendedChartType,
                        AcademicCaption: finding.Result.IsSimulated ? QuestionnaireWorkflowLabels.SimulationWarning + " " + finding.Question : null)), ct);
                    if (!WholeWorkflowCurrent(workspace, owner, snapshot.QuestionnaireId, epoch)) return;
                    if (rendered.PngBytes.Length > 0)
                    {
                        using var bytes = new MemoryStream(rendered.PngBytes); var image = new BitmapImage();
                        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = bytes; image.EndInit(); image.Freeze();
                        row.Chart = image; row.ChartCaption = rendered.Caption;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { row.VisualNotice = "Chart preview is unavailable. The complete saved tables and calculated values remain available."; }
            }
            row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(QuestionnaireWorkflowFindingItem.IsSelected)) NotifyWholeWorkflowCommands(); };
            rows.Add(row);
        }
        if (!WholeWorkflowCurrent(workspace, owner, snapshot.QuestionnaireId, epoch)) return;
        CompleteQuestionnaireAnalysis = snapshot; _wholeWorkflowOwner = owner; WholeWorkflowReviewConfirmed = false;
        WholeWorkflowStatus = snapshot.IsCurrent ? "Complete saved analysis loaded. Review findings before approving report evidence."
            : "Saved calculated values are retained. Refresh the current responses and research relationships before approval.";
        WholeWorkflowFindings.Clear(); foreach (var row in rows) WholeWorkflowFindings.Add(row);
        _wholeWorkflowFindingsView = CollectionViewSource.GetDefaultView(WholeWorkflowFindings);
        _wholeWorkflowFindingsView.GroupDescriptions.Clear(); _wholeWorkflowFindingsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(QuestionnaireWorkflowFindingItem.SectionGroup)));
        OnPropertyChanged(nameof(WholeWorkflowFindingsView)); NotifyWholeWorkflowCommands();
    }

    private void MarkWholeWorkflowOutdated(int revision)
    {
        if (CompleteQuestionnaireAnalysis is not { } snapshot) return;
        CompleteQuestionnaireAnalysis = snapshot with { CurrentDatasetRevision = revision, IsCurrent = false };
        foreach (var row in WholeWorkflowFindings) row.IsSourceCurrent = false;
        WholeWorkflowReviewConfirmed = false;
        WholeWorkflowStatus = "The source data or research relationships changed. Saved statistics and draft edits are preserved; refresh before current approval.";
        NotifyWholeWorkflowCommands();
    }

    private async Task RefreshWholeWorkflowFreshnessAsync()
    {
        if (_questionnaireWorkflow is null || CompleteQuestionnaireAnalysis is not { } snapshot) return;
        var owner = _wholeWorkflowOwner; var epoch = _wholeWorkflowEpoch;
        var current = await Task.Run(() => _questionnaireWorkflow.LoadLatestAnalysisAsync(snapshot.WorkspaceId, snapshot.QuestionnaireId, snapshot.IsSimulated));
        if (!WholeWorkflowCurrent(snapshot.WorkspaceId, owner, snapshot.QuestionnaireId, epoch)) return;
        if (current is null || !current.IsCurrent || current.Id != snapshot.Id)
            MarkWholeWorkflowOutdated(current?.CurrentDatasetRevision ?? snapshot.CurrentDatasetRevision);
    }

    [RelayCommand(CanExecute = nameof(CanApproveWholeFindings))]
    private async Task ApproveWholeFindingsAsync()
    {
        if (_questionnaireWorkflow is null || CompleteQuestionnaireAnalysis is not { } snapshot || !CanApproveWholeFindings) return;
        var workspace = snapshot.WorkspaceId; var owner = _wholeWorkflowOwner; var epoch = _wholeWorkflowEpoch;
        var decisions = WholeWorkflowFindings.Select(r => new QuestionnaireFindingDecision(r.Finding.Id,
            r.IsSelected && r.CanApprove ? QuestionnaireFindingDecisionKind.Approve : QuestionnaireFindingDecisionKind.Exclude, r.Interpretation)).ToArray();
        await RunBusyAsync(async () =>
        {
            var request = new ReviewQuestionnaireWorkflowRequest(workspace, snapshot.QuestionnaireId, snapshot.Id, snapshot.ReviewFingerprint, decisions, WholeWorkflowReviewConfirmed);
            var reviewed = await Task.Run(() => _questionnaireWorkflow.ReviewFindingsAsync(request));
            if (!WholeWorkflowCurrent(workspace, owner, snapshot.QuestionnaireId, epoch)) return;
            await DisplayWholeAnalysisAsync(reviewed, workspace, owner, epoch, CancellationToken.None);
            WholeWorkflowStatus = reviewed.IsSimulated ? "Test findings reviewed. SIMULATED TEST DATA — NOT FOR EMPIRICAL SUBMISSION."
                : "Selected findings approved; excluded findings remain outside report evidence. Writer can retrieve appropriate current approved findings.";
            await RefreshManagerCoreAsync();
        }, "Saving findings review…", "Review was not saved. Source data or research relationships may have changed; reload current findings and review again.", _logger);
    }

    [RelayCommand] private void ReviewWholeWorkflowFinding(QuestionnaireWorkflowFindingItem? row)
    {
        if (row is null || CompleteQuestionnaireAnalysis is not { } snapshot
            || !IsManagerContextCurrent(snapshot.WorkspaceId, _wholeWorkflowOwner)) return;
        NavigateManagerAnalysis(row.Finding.Id, row.Finding.Result);
    }

    private async Task ConsumeWriterQuestionnaireHandoffAsync()
    {
        if (_analysisNavContext is null || _workspaceContext.Current is not { } active || !IsManagerContextCurrent(active.Id, active.OwnerResearcherId)) return;
        var ticket = _analysisNavContext.ConsumeQuestionnaireHandoff(active.Id, active.OwnerResearcherId);
        if (ticket is null) return;
        var card = ManagerCards.FirstOrDefault(c => c.Item.Id == ticket.QuestionnaireId);
        if (card is null) { WholeWorkflowStatus = "Choose the relevant questionnaire. Your original Writer section is preserved for return."; ManagerArea = 3; return; }
        await RunManagerCardAsync(card, async () =>
        {
            await LoadQuestionnaireDetailAsync(card.Item.Id); ManagerArea = 3;
            if (!ticket.Analyse) await ReloadWholeAnalysisCoreAsync();
        });
        if (ticket.Analyse && IsManagerContextCurrent(active.Id, active.OwnerResearcherId) && ActiveQuestionnaire?.Id == ticket.QuestionnaireId)
            await RunWholeQuestionnaireAsync(ticket.IncludeSimulated);
    }

    [RelayCommand] private void ReturnToWriterFromFindings()
    {
        if (_workspaceContext.Current is not { } active || !IsManagerContextCurrent(active.Id, active.OwnerResearcherId)) return;
        var target = _analysisNavContext?.GetWriterReturnTarget(active.Id, active.OwnerResearcherId);
        if (target is not null) _analysisNavContext!.PrepareWriterReturn(target);
        _navigationService.NavigateTo(AppRoutes.ResearchWriter);
    }

    [RelayCommand] private async Task SaveWholeDraftInterpretationsAsync()
    {
        if (_questionnaireWorkflow is null || CompleteQuestionnaireAnalysis is not { } snapshot || IsBusy) return;
        var workspace = snapshot.WorkspaceId; var owner = _wholeWorkflowOwner; var epoch = _wholeWorkflowEpoch;
        var changes = WholeWorkflowFindings.Where(r => r.Interpretation != r.Finding.Interpretation)
            .Select(r => new QuestionnaireFindingDecision(r.Finding.Id, QuestionnaireFindingDecisionKind.KeepDraft, r.Interpretation)).ToArray();
        if (changes.Length == 0) { WholeWorkflowStatus = "No draft interpretation edits need saving."; return; }
        await RunBusyAsync(async () =>
        {
            var request = new ReviewQuestionnaireWorkflowRequest(workspace, snapshot.QuestionnaireId, snapshot.Id, snapshot.ReviewFingerprint, changes, false);
            var saved = await Task.Run(() => _questionnaireWorkflow.ReviewFindingsAsync(request));
            if (!WholeWorkflowCurrent(workspace, owner, snapshot.QuestionnaireId, epoch)) return;
            await DisplayWholeAnalysisAsync(saved, workspace, owner, epoch, CancellationToken.None);
            WholeWorkflowStatus = "Edited interpretations saved as drafts. Approval still requires explicit review.";
        }, "Saving draft interpretations…", "Draft edits were not saved. They remain on screen; review source freshness before retrying.", _logger);
    }
}
