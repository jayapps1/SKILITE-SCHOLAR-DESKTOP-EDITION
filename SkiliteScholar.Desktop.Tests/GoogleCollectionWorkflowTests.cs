using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.ViewModels.Pages;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Desktop.Tests;

public sealed class GoogleCollectionWorkflowTests
{
    [Fact]
    public async Task PublicationCommandRequiresExactPreviewWarningReviewAndFreshExternalAuthorization()
    {
        var q = Instrument(Guid.NewGuid(), "Synthetic instrument", "Population A");
        PublishGoogleQuestionnaireRequest? sent = null;
        var publication = Publication(q);
        var service = Proxy<IGoogleQuestionnaireCollectionService>((method, args) => method.Name switch
        {
            nameof(IGoogleQuestionnaireCollectionService.AssessPublicationAsync) => Task.FromResult(Plan(q, (GooglePublicationOptions)args[2]!)),
            nameof(IGoogleQuestionnaireCollectionService.PublishAsync) => Capture((PublishGoogleQuestionnaireRequest)args[0]!),
            nameof(IGoogleQuestionnaireCollectionService.ListPublicationsAsync) => Task.FromResult<IReadOnlyList<GooglePublicationDto>>([publication]),
            nameof(IGoogleQuestionnaireCollectionService.GetCollectionHistoryAsync) => Task.FromResult<IReadOnlyList<GooglePublicationHistoryDto>>([]),
            _ => throw new InvalidOperationException("Unexpected collection call: " + method.Name)
        });
        using var vm = ViewModel(service, [q]);
        Assert.False(vm.PublishReviewedGoogleQuestionnaireCommand.CanExecute(null));
        await vm.PreviewGooglePublicationCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage); Assert.Contains("synthetic@example.invalid", vm.GooglePublicationPreview);
        vm.ExternalGoogleActionsAuthorized = true; vm.GooglePublicationJustification = "Reviewed synthetic preview and privacy disclosures.";
        Assert.False(vm.PublishReviewedGoogleQuestionnaireCommand.CanExecute(null));
        foreach (var warning in vm.GooglePublicationWarnings.Where(w => w.RequiresAcknowledgement)) warning.IsAcknowledged = true;
        Assert.True(vm.PublishReviewedGoogleQuestionnaireCommand.CanExecute(null));
        await vm.PublishReviewedGoogleQuestionnaireCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage); Assert.NotNull(sent); Assert.Equal(q.Id, sent.QuestionnaireId); Assert.Equal(q.DatasetRevision, sent.ExpectedRevision);
        Assert.False(vm.ExternalGoogleActionsAuthorized);
        Assert.Equal("Published", vm.SelectedGooglePublication!.PublicationLabel);
        Assert.Equal("Accepting responses", vm.SelectedGooglePublication.CollectionLabel);
        Assert.Equal("Not synchronized", vm.SelectedGooglePublication.SynchronizationLabel);
        Assert.Contains("No collected data", vm.GoogleCollectionAnalysisStage);
        vm.GoogleCollectEmail = true;
        Assert.Empty(vm.GooglePublicationPreview); Assert.False(vm.PublishReviewedGoogleQuestionnaireCommand.CanExecute(null));
        Task<GooglePublicationOutcome> Capture(PublishGoogleQuestionnaireRequest request)
        { sent = request; return Task.FromResult(new GooglePublicationOutcome(true, publication, Guid.NewGuid(), false, "Synthetic publication recorded.")); }
    }

    [Fact]
    public void ResponseActionsUseDataAndSourceStateAndPrivatePayloadIsClearedAcrossInstrumentChanges()
    {
        var q = Instrument(Guid.NewGuid(), "Local instrument", "Population A");
        using var vm = ViewModel(Proxy<IGoogleQuestionnaireCollectionService>((m, _) => throw new InvalidOperationException(m.Name)), [q]);
        vm.SelectQuestionnaireSubModeCommand.Execute("2"); Assert.Equal(2, vm.QuestionnaireSubModeIndex);
        vm.ActiveQuestionnaire = q with { SourceType = DatasetSourceType.GoogleForms };
        vm.PrimarySectionIndex = 0; vm.SelectQuestionnaireSubModeCommand.Execute("2");
        Assert.Equal(1, vm.PrimarySectionIndex); Assert.Equal(2, vm.ActiveTabIndex);
        var local = Summary(q); Assert.Equal("Enter Responses", local.ResponseActionLabel);
        Assert.Equal("View Responses", (local with { RespondentCount = 1 }).ResponseActionLabel);
        Assert.Equal("View Responses", (local with { HasGoogleCollection = true }).ResponseActionLabel);
        vm.GooglePrivateReviewPayload = "PRIVATE fixture payload";
        vm.GoogleNativeSetupScript = "Previously selected instrument script";
        vm.ActiveQuestionnaire = Instrument(q.WorkspaceId, "Different independent instrument", "Population B");
        Assert.Empty(vm.GooglePrivateReviewPayload); Assert.Empty(vm.GoogleNativeSetupScript);
    }

    [Fact]
    public async Task SavedBatchViewModelSelectsOnlyFailedMembersAndSendsReviewedRetryAfterRecreation()
    {
        var workspace = Guid.NewGuid(); var first = Instrument(workspace, "First population", "Population A"); var second = Instrument(workspace, "Second population", "Population B");
        var options = new GooglePublicationOptions(RequireExplicitConsent: false, ConsentExceptionJustification: "Synthetic UI fixture only");
        var requests = new[] { Request(Plan(first, options), options), Request(Plan(second, options), options) };
        var p1 = Publication(first); var p2 = Publication(second); var batchId = Guid.NewGuid();
        var completed = new GooglePublicationOutcome(true, p1, Guid.NewGuid(), false, "Completed form retained.");
        var failed = new GooglePublicationOutcome(false, null, null, false, "Independent item requires renewed preview.");
        var saved = new GooglePublicationBatchDto(batchId, workspace, GoogleCollectionOperationState.Failed, DateTime.UtcNow, DateTime.UtcNow, requests, [completed, failed]);
        IReadOnlyList<PublishGoogleQuestionnaireRequest>? retried = null;
        var service = Proxy<IGoogleQuestionnaireCollectionService>((method, args) => method.Name switch
        {
            nameof(IGoogleQuestionnaireCollectionService.ListPublicationBatchesAsync) => Task.FromResult<IReadOnlyList<GooglePublicationBatchDto>>([saved]),
            nameof(IGoogleQuestionnaireCollectionService.AssessPublicationAsync) => Task.FromResult(Plan((Guid)args[1]! == first.Id ? first : second, (GooglePublicationOptions)args[2]!)),
            nameof(IGoogleQuestionnaireCollectionService.ResumePublicationBatchAsync) => Resume((Guid)args[1]!, (IReadOnlyList<PublishGoogleQuestionnaireRequest>)args[2]!, (bool)args[3]!),
            nameof(IGoogleQuestionnaireCollectionService.ListPublicationsAsync) => Task.FromResult<IReadOnlyList<GooglePublicationDto>>([p1]),
            nameof(IGoogleQuestionnaireCollectionService.GetCollectionHistoryAsync) => Task.FromResult<IReadOnlyList<GooglePublicationHistoryDto>>([]),
            _ => throw new InvalidOperationException("Unexpected batch call: " + method.Name)
        });
        using var vm = ViewModel(service, [first, second]);
        await vm.LoadSavedGooglePublicationBatchesCommand.ExecuteAsync(null); Assert.Null(vm.ErrorMessage);
        Assert.False(vm.GoogleBatchChoices.Single(r => r.Summary.Id == first.Id).IsSelected);
        Assert.True(vm.GoogleBatchChoices.Single(r => r.Summary.Id == second.Id).IsSelected);
        await vm.PreviewSelectedGoogleBatchCommand.ExecuteAsync(null); Assert.Null(vm.ErrorMessage);
        foreach (var warning in vm.GoogleBatchChoices.SelectMany(r => r.Warnings).Where(w => w.RequiresAcknowledgement)) warning.IsAcknowledged = true;
        vm.GooglePublicationJustification = "Reviewed the failed instrument's own population and exact preview."; vm.ExternalGoogleActionsAuthorized = true;
        Assert.True(vm.ResumeFailedGoogleBatchCommand.CanExecute(null)); Assert.False(vm.PublishReviewedGoogleBatchCommand.CanExecute(null));
        await vm.ResumeFailedGoogleBatchCommand.ExecuteAsync(null); Assert.Null(vm.ErrorMessage);
        Assert.Equal(second.Id, Assert.Single(retried!).QuestionnaireId);
        Assert.False(vm.ExternalGoogleActionsAuthorized); Assert.All(vm.GoogleBatchChoices, row => Assert.False(row.IsSelected));
        Task<GooglePublicationBatchOutcome> Resume(Guid id, IReadOnlyList<PublishGoogleQuestionnaireRequest> corrections, bool authorized)
        {
            Assert.Equal(batchId, id); Assert.True(authorized); retried = corrections;
            var outcomes = new[] { completed, new GooglePublicationOutcome(true, p2, Guid.NewGuid(), false, "Failed item completed.") };
            saved = saved with { State = GoogleCollectionOperationState.Completed, Results = outcomes };
            return Task.FromResult(new GooglePublicationBatchOutcome(outcomes) { BatchId = id, Message = "Saved batch completed." });
        }
    }

    private static QuestionnairesDataViewModel ViewModel(IGoogleQuestionnaireCollectionService collection, QuestionnaireDetailDto[] instruments)
    {
        var workbench = Proxy<IQuestionnaireWorkbenchService>((method, _) => method.Name == nameof(IQuestionnaireWorkbenchService.BuildContextSummariesAsync)
            ? Task.FromResult<IReadOnlyList<QuestionnaireContextSummaryDto>>(instruments.Select(q => new QuestionnaireContextSummaryDto(q.Id, q.Title, q.DatasetRevision,
                q.SourceType, q.Questions.Count, 0, []) { InstrumentReviewState = "Approved", VerifiedPublicationCount = 1 }).ToArray())
            : throw new InvalidOperationException("Unexpected workbench call: " + method.Name));
        var vm = new QuestionnairesDataViewModel(workbench, null!, null!, null!, null!, null!, null!, new WorkspaceContext(), null!, null!,
            NullLogger<QuestionnairesDataViewModel>.Instance, googleCollection: collection)
        { ActiveQuestionnaire = instruments[0], GoogleRequireConsent = false, GoogleConsentExceptionReason = "Synthetic UI fixture only" };
        foreach (var q in instruments) vm.Questionnaires.Add(Summary(q));
        return vm;
    }
    private static QuestionnaireDetailDto Instrument(Guid workspace, string title, string population)
        => new(Guid.NewGuid(), workspace, title, null, QuestionnaireStatus.Active, DatasetSourceType.ManualEntry, 1, null, null, null, false,
            [new(Guid.NewGuid(), null, "Q1", "Describe the support available in your setting.", QuestionnaireQuestionType.ShortText, true, 0, null, null, null, null, null, [], [])],
            [], [], new(0, 1, 0, 0, 0, []), DateTime.UtcNow, DateTime.UtcNow)
        { InstrumentApproval = InstrumentApprovalState.Approved, TargetPopulation = population, ResearchPurpose = "Independent study purpose" };
    private static QuestionnaireSummaryDto Summary(QuestionnaireDetailDto q) => new(q.Id, q.WorkspaceId, q.Title, null, q.Status, q.SourceType,
        q.DatasetRevision, q.Questions.Count, q.Respondents.Count, 0, null, q.CreatedUtc, q.UpdatedUtc)
        { TargetPopulation = q.TargetPopulation, ResearchPurpose = q.ResearchPurpose, InstrumentReviewState = "Approved" };
    private static GooglePublicationReadiness Plan(QuestionnaireDetailDto q, GooglePublicationOptions options)
        => GooglePublicationCompiler.Assess(q.WorkspaceId, q, QuestionnaireInstrumentDesign.Empty with { CollectionStage = "Pilot",
            Items = q.Questions.Select(i => new QuestionnaireItemDesign(i.Id, null, QuestionnaireItemOrigin.ResearcherCreated)).ToArray() }, options, "synthetic@example.invalid");
    private static PublishGoogleQuestionnaireRequest Request(GooglePublicationReadiness plan, GooglePublicationOptions options)
        => new(plan.WorkspaceId, plan.QuestionnaireId, plan.LocalRevision, plan.Fingerprint, options, true, false, plan.RequiredAcknowledgements, "Synthetic review");
    private static GooglePublicationDto Publication(QuestionnaireDetailDto q) => new(Guid.NewGuid(), q.Id, q.DatasetRevision, "synthetic_form_123",
        "https://docs.google.com/forms/d/e/synthetic/viewform", "https://docs.google.com/forms/d/synthetic_form_123/edit", "synthetic@example.invalid", false,
        GooglePublicationState.Published, GoogleCollectionState.AcceptingResponses, GoogleSynchronizationState.Never, GoogleSpreadsheetMode.None, null, DateTime.UtcNow, null, 1);
    private static T Proxy<T>(Func<MethodInfo, object?[], object?> handler) where T : class
    { var instance = DispatchProxy.Create<T, WorkflowProxy>(); ((WorkflowProxy)(object)instance).Handler = handler; return instance; }
    public class WorkflowProxy : DispatchProxy
    { public Func<MethodInfo, object?[], object?> Handler { get; set; } = null!; protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args ?? []); }
}
