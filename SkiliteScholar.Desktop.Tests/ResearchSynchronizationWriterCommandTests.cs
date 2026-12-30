using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Desktop.ViewModels.Pages;
using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Desktop.Tests;

public sealed partial class QuestionnaireManagerWorkflowTests
{
    [Fact]
    public Task D2_CommittedContextRefreshesWriterSummaryAndFlagsAnOlderPreviewWithoutRewritingIt() => OnDispatcher(async () =>
    {
        using var f = new WriterSyncFixture();
        const string objective = "To examine newly approved institutional requirements.";
        var component = new AlignmentComponent(Guid.NewGuid(), AlignmentComponentKind.Objective, objective);
        f.Canonical = f.Canonical with { Context = f.Canonical.Context with { Fingerprint = "newer-research", Components = [component] } };
        f.Changes.Publish(new(f.Workspace, f.Owner, 2));
        await Eventually(() => f.Vm.SharedResearchSummary.Contains(objective));
        Assert.Contains("changed since this preview", f.Vm.ResearchSynchronizationStatus);
        Assert.Same(f.Preview, f.Vm.CurrentAiPreview); Assert.Equal("", f.Source.PlainTextSnapshot);
        Assert.Empty(f.Applied); Assert.Empty(f.Approved); Assert.Equal(0, f.AiCalls);
    });

    [Fact]
    public Task D2_WriterCommandReviewsTypedCandidatesAndIncludesApprovalInTheExistingAcceptanceRequest() => OnDispatcher(async () =>
    {
        using var f = new WriterSyncFixture();
        await f.Vm.ReviewGeneratedResearchComponentsCommand.ExecuteAsync(null);
        var row = Assert.Single(f.Vm.ResearchComponentReviewItems); Assert.Equal("Research objective", row.KindLabel); Assert.True(row.IsSelected);
        Assert.Equal(ResearchComponentDecision.ApproveNew, row.Decision!.Value);
        await f.Vm.AcceptAndSynchroniseResearchCommand.ExecuteAsync(null);
        var request = Assert.Single(f.Applied); Assert.NotNull(request.ResearchComponentApproval);
        Assert.Equal(ResearchComponentDecision.ApproveNew, Assert.Single(request.ResearchComponentApproval!.Decisions).Decision);
        Assert.NotNull(request.CuratedBlocks); Assert.Equal(f.Preview.PreviewId, request.IdempotencyKey);
        Assert.Contains("synchronized", f.Vm.ResearchSynchronizationStatus); Assert.Equal(0, f.AiCalls);
        Assert.Empty(f.Vm.ResearchComponentReviewItems);
    });

    [Fact]
    public Task D2_WriterManualSynchronizationUsesSavedSectionAndPreservesManuscriptInsteadOfReacceptingProse() => OnDispatcher(async () =>
    {
        using var f = new WriterSyncFixture(); f.Source = f.Source with { PlainTextSnapshot = f.Preview.GeneratedContent };
        f.Vm.CurrentAiPreview = null; f.Vm.HasCurrentAiPreview = false;
        await f.Vm.SynchroniseResearchComponentsCommand.ExecuteAsync(null);
        Assert.False(Assert.Single(f.Vm.ResearchComponentReviewItems).CanEditWording);
        await f.Vm.AcceptAndSynchroniseResearchCommand.ExecuteAsync(null);
        Assert.Single(f.Approved); Assert.Empty(f.Applied); Assert.Equal(0, f.AiCalls);
        Assert.Equal(f.Preview.GeneratedContent, f.Source.PlainTextSnapshot);
    });

    [Fact]
    public Task D2_WriterResearchAcceptanceFailureRetainsPreviewAndReviewForAnExplicitRetry() => OnDispatcher(async () =>
    {
        using var f = new WriterSyncFixture(); await f.Vm.ReviewGeneratedResearchComponentsCommand.ExecuteAsync(null);
        f.FailApply = true; await f.Vm.AcceptAndSynchroniseResearchCommand.ExecuteAsync(null);
        Assert.Same(f.Preview, f.Vm.CurrentAiPreview); Assert.Single(f.Vm.ResearchComponentReviewItems); Assert.Equal("", f.Source.PlainTextSnapshot);
        f.FailApply = false; await f.Vm.AcceptAndSynchroniseResearchCommand.ExecuteAsync(null);
        Assert.Equal(2, f.Applied.Count); Assert.Null(f.Vm.CurrentAiPreview); Assert.Equal(0, f.AiCalls);
    });

    [Fact]
    public Task D2_ApprovedWordingActionWithNoMatchingCanonicalComponentCannotTriggerPaidGeneration() => OnDispatcher(async () =>
    {
        using var f = new WriterSyncFixture(); f.Vm.CurrentAiPreview = null;
        await f.Vm.UseApprovedResearchComponentsCommand.ExecuteAsync(null);
        Assert.Equal(0, f.AiCalls); Assert.Contains("No matching approved", f.Vm.ResearchSynchronizationStatus);
    });

    private sealed class WriterSyncFixture : IDisposable
    {
        internal Guid Owner = Guid.NewGuid(), Workspace = Guid.NewGuid(), Section = Guid.NewGuid();
        internal WorkspaceContext Context = new(); internal CurrentUserContext User = new();
        internal ResearchContextChanges Changes = new(); internal ResearchWriterViewModel Vm;
        internal ResearchDocumentSectionDetailDto Source; internal SectionAiDraftPreviewDto Preview;
        internal ResearchSynchronizationReview? Review; internal CanonicalResearchStructure Canonical;
        internal List<ApplyDraftPreviewRequest> Applied = []; internal List<ApproveResearchComponentsRequest> Approved = [];
        internal bool FailApply; internal int AiCalls;
        internal List<SectionAiDraftRequest> GenerationRequests = [];
        internal WriterSyncFixture(IQuestionnaireWorkflowService? workflow = null, IResearchAnalysisNavigationContext? analysisNavigation = null,
            IStatisticalAnalysisService? statistics = null, INavigationService? navigation = null)
        {
            Context.SetAvailableForResearcher(Owner, [new(Workspace, "Synthetic Writer workspace", Owner)]); Context.Select(Workspace);
            User.SetAuthenticated(Owner, "Synthetic Researcher", "SR", "+233209990123", null, Guid.NewGuid());
            const string wording = "To examine documented institutional requirements for attendance recording.";
            Source = Dto<ResearchDocumentSectionDetailDto>(new { Id = Section, WorkspaceId = Workspace, Title = "Study Objectives", Classification = 5,
                PlainTextSnapshot = "", Content = new StructuredSectionContent(1, []), ConcurrencyVersion = 1 });
            Preview = Dto<SectionAiDraftPreviewDto>(new { PreviewId = Guid.NewGuid(), WorkspaceId = Workspace, SectionId = Section, SectionHeading = "Study Objectives",
                Succeeded = true, GeneratedContent = "1. " + wording, StructuredContent = new StructuredSectionContent(1, [new("paragraph", Runs: [new(wording)])]),
                SectionConcurrencyVersionAtGeneration = 1, ResearchStructureFingerprint = "original-research", ResearchComponents = new[] { new ResearchComponentProposal(AlignmentComponentKind.Objective, wording) },
                RetrievedEvidence = Array.Empty<object>(), MissingInformationWarnings = Array.Empty<string>(), UnsupportedClaimWarnings = Array.Empty<string>() });
            Canonical = new(new(Workspace, Owner, "original-research", 0, "Synthetic research", null, null, null, false, []), [], []);
            var document = Proxy<IResearchDocumentService>((method, _) => method.Name == nameof(IResearchDocumentService.GetSectionAsync) ? Task.FromResult<ResearchDocumentSectionDetailDto?>(Source) : EmptyReturn(method));
            var sync = Proxy<IResearchComponentSynchronizationService>((method, args) => method.Name switch
            {
                nameof(IResearchComponentSynchronizationService.GetCanonicalStructureAsync) => Task.FromResult(Canonical),
                nameof(IResearchComponentSynchronizationService.ReviewSectionComponentsAsync) => MakeReview((ReviewResearchComponentsRequest)args[0]!),
                nameof(IResearchComponentSynchronizationService.ListComponentReviewsAsync) => Task.FromResult<IReadOnlyList<ResearchSynchronizationReview>>(Review is null ? [] : [Review]),
                nameof(IResearchComponentSynchronizationService.ApproveSectionComponentsAsync) => Approve((ApproveResearchComponentsRequest)args[0]!),
                _ => EmptyReturn(method)
            });
            var drafts = Proxy<ISectionAiDraftService>((method, args) => method.Name switch
            {
                nameof(ISectionAiDraftService.ApplyPreviewToSectionAsync) => Apply((ApplyDraftPreviewRequest)args[0]!),
                nameof(ISectionAiDraftService.GenerateDraftPreviewAsync) => Generate((SectionAiDraftRequest)args[0]!), _ => EmptyReturn(method)
            });
            Vm = new(Context, Proxy<IWorkspaceStorageService>(), document, Proxy<IResearchTemplateService>(), Proxy<IResearchStarterContextService>(),
                Proxy<ISavedResearchDraftService>(), drafts, Proxy<IVisualAttachmentService>(), new SkiliteScholar.Infrastructure.Writer.AcademicQuickCommandRegistry(), Proxy<IAiProviderProfileService>(),
                Proxy<IUnifiedReferenceLibraryService>(), Proxy<IDocumentCitationService>(), Proxy<IDocumentVersionService>(), Proxy<IManuscriptReviewService>(),
                Proxy<IResearchTraceabilityService>(), Proxy<IDiagramStudioService>(), Proxy<IDocumentFigureService>(), Proxy<IDocumentTableService>(), User,
                new FeatureAccessPolicy(User), navigation ?? Proxy<INavigationService>(), Proxy<IDialogService>(), Proxy<INotificationService>(), NullLogger<ResearchWriterViewModel>.Instance,
                researchSynchronization: sync, researchContextChanges: Changes, statisticalAnalysisService: statistics,
                questionnaireWorkflow: workflow, analysisNavigation: analysisNavigation)
                { HasActiveWorkspace = true, SelectedSectionId = Section, CurrentAiPreview = Preview, HasCurrentAiPreview = true };
        }
        private Task<ResearchSynchronizationReview> MakeReview(ReviewResearchComponentsRequest request)
        {
            Review = new(request.OperationId, Workspace, Owner, Section, Source.ConcurrencyVersion, 1, Canonical.Context.Fingerprint, "synthetic-source-hash",
                request.GeneratedText is not null, ResearchComponentScope.Objectives, [new(Guid.NewGuid(), Preview.ResearchComponents![0], null, null, "Review proposed objective")], []);
            return Task.FromResult(Review);
        }
        private Task<ResearchSynchronizationReview> Approve(ApproveResearchComponentsRequest request)
        { Approved.Add(request); Review = Review! with { Status = "Applied", Version = 2 }; return Task.FromResult(Review); }
        private Task<ResearchDocumentSectionDetailDto> Apply(ApplyDraftPreviewRequest request)
        {
            Applied.Add(request); if (FailApply) throw new InvalidOperationException("Synthetic acceptance failure");
            Source = Source with { PlainTextSnapshot = request.Preview.GeneratedContent, ConcurrencyVersion = 2 };
            Review = Review! with { Status = "Applied", Version = 2 }; return Task.FromResult(Source);
        }
        private Task<SectionAiDraftPreviewDto> Generate(SectionAiDraftRequest request)
        { AiCalls++; GenerationRequests.Add(request); return Task.FromResult(Preview); }
        public void Dispose() => Vm.Dispose();
    }
}
