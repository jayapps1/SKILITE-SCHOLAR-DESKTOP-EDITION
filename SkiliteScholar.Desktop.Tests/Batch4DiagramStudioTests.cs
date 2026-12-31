using System.Windows.Media;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Desktop.Controls;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Desktop.ViewModels.Pages;
using SkiliteScholar.Infrastructure.Diagrams;

namespace SkiliteScholar.Desktop.Tests;

public sealed partial class QuestionnaireManagerWorkflowTests
{
    [Fact]
    public Task Batch4_CreateManuallyDoesNotRenameOrOverwriteSelectedUploadedOriginal() => OnDispatcher(() =>
    {
        using var vm = Studio(new WorkspaceContext(), new CurrentUserContext(), Proxy<IDiagramStudioService>());
        vm.SelectedVisualEvidence = new(Guid.NewGuid(), Guid.NewGuid(), "Uploaded original", "original.png", "image/png", 100,
            "synthetic-hash", "synthetic-original.png", "Evidence/Visuals/original.png", DateTime.UtcNow);
        vm.ShowManualToolsCommand.Execute(null);
        Assert.Null(vm.SelectedVisualEvidence); Assert.Null(vm.SelectedDiagram); Assert.Null(vm.EditDiagramId);
        Assert.NotEmpty(vm.EditSourceSyntax); Assert.True(vm.IsSourceExpanded);
        return Task.CompletedTask;
    });
    [Fact]
    public Task Batch4_StudioStartsWithExplicitConsentAndOptionalSourceAndFunctionalZoom() => OnDispatcher(() =>
    {
        var user = new CurrentUserContext(); var context = new WorkspaceContext();
        using var vm = Studio(context, user, Proxy<IDiagramStudioService>());
        Assert.False(vm.AuthorizeExternalTransmission); Assert.False(vm.IsSourceExpanded);
        vm.ZoomInCommand.Execute(null); Assert.True(vm.CanvasZoomFactor > 1);
        vm.ResetZoomCommand.Execute(null); Assert.Equal(1, vm.CanvasZoomFactor);
        vm.ShowAiToolsCommand.Execute(null); Assert.True(vm.IsRightPanelExpanded); Assert.False(vm.IsSourceExpanded);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Batch4_LateStudioLibraryCannotRepopulateAnotherWorkspaceOrLockedSession(bool lockSession) => OnDispatcher(async () =>
    {
        var owner = Guid.NewGuid(); var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var context = new WorkspaceContext(); context.SetAvailableForResearcher(owner, [new(first, "First", owner), new(second, "Second", owner)]); context.Select(first);
        var user = new CurrentUserContext(); user.SetAuthenticated(owner, "+233200000000", "Synthetic", "SY", null, Guid.NewGuid());
        var pending = new TaskCompletionSource<IReadOnlyList<DiagramArtifactDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var diagrams = Proxy<IDiagramStudioService>((method, args) => method.Name == nameof(IDiagramStudioService.ListForWorkspaceAsync)
            && (Guid)args[0]! == first ? pending.Task : EmptyReturn(method));
        using var vm = Studio(context, user, diagrams);
        var loading = vm.ActivateAsync(); await Eventually(() => vm.HasActiveWorkspace);
        vm.EditTitle = "PRIVATE ORIGINAL VISUAL"; vm.AiInstructions = "PRIVATE REFINEMENT"; vm.AuthorizeExternalTransmission = true;
        _ = System.Windows.Data.CollectionViewSource.GetDefaultView(vm.Diagrams);
        if (lockSession) await Task.Run(() => user.SetLocked(true)); else context.Select(second);
        pending.SetResult([Dto<DiagramArtifactDto>(new { Id = Guid.NewGuid(), WorkspaceId = first, Title = "PRIVATE LATE VISUAL" })]);
        await loading;
        await Eventually(() => !vm.AuthorizeExternalTransmission);
        Assert.Empty(vm.Diagrams); Assert.Empty(vm.Revisions); Assert.Empty(vm.VisualEvidence);
        Assert.DoesNotContain("PRIVATE", vm.EditTitle); Assert.Empty(vm.AiInstructions);
    });

    [Fact]
    public Task Batch4_FigureReferenceIdentitySurvivesRichEditorCaptureAndRenumbering() => OnDispatcher(() =>
    {
        var figure = Guid.NewGuid(); var citation = Guid.NewGuid();
        var content = new StructuredSectionContent(1, [new("paragraph", Runs:
            [new("See "), new("Figure 3.1", FigureAnchorId: figure), new(" and "), new("[1]", CitationAnchorId: citation)])]);
        var document = FlowDocumentStructuredSerializer.ToFlowDocument(content, DocumentFormattingSettingsDto.Default, null, Brushes.Black);
        FlowDocumentStructuredSerializer.RefreshFigureReferenceLabels(document, new Dictionary<Guid, string> { [figure] = "Figure 4.2" });
        var captured = FlowDocumentStructuredSerializer.FromFlowDocument(document).Content;
        var runs = StructuredContentTraversal.EnumerateRuns(captured.Blocks).ToArray();
        Assert.Equal("Figure 4.2", Assert.Single(runs, r => r.FigureAnchorId == figure).Text);
        Assert.Equal("[1]", Assert.Single(runs, r => r.CitationAnchorId == citation).Text);
        return Task.CompletedTask;
    });

    private static DiagramStudioViewModel Studio(WorkspaceContext context, CurrentUserContext user, IDiagramStudioService diagrams) =>
        new(context, diagrams, new NativeDiagramRenderingEngine(), Proxy<IDocumentFigureService>(),
            Proxy<IResearchDocumentService>((method, _) => method.Name == nameof(IResearchDocumentService.GetOrInitializeForWorkspaceAsync)
                ? Task.FromResult(Dto<ResearchDocumentDto>(new { Sections = Array.Empty<ResearchDocumentSectionSummaryDto>() })) : EmptyReturn(method)),
            Proxy<IUnifiedReferenceLibraryService>(), Proxy<IAiProviderProfileService>(), user, new FeatureAccessPolicy(user),
            Proxy<INavigationService>(), Proxy<IDialogService>(), Proxy<INotificationService>(), NullLogger<DiagramStudioViewModel>.Instance,
            Proxy<IVisualAttachmentService>());
}
