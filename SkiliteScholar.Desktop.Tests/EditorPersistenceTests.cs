using System.Reflection;
using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Desktop.ViewModels;
using SkiliteScholar.Desktop.ViewModels.Pages;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Writer;

namespace SkiliteScholar.Desktop.Tests;

public sealed partial class EditorPersistenceTests
{
    [Fact]
    public void FailedPageFlush_PreventsNavigationBeforeCreatingDestination()
    {
        var provider = new RejectingPageProvider();
        var navigation = CreateNavigation(provider, new GuardedPage(Task.FromResult(false)));
        Assert.False(navigation.NavigateTo(AppRoutes.ExportDocuments));
        Assert.Equal(0, provider.Calls);
        Assert.Null(navigation.Current);
    }

    [Fact]
    public async Task PendingPageFlush_PreventsDuplicateNavigationRequests()
    {
        var provider = new RejectingPageProvider();
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var navigation = CreateNavigation(provider, new GuardedPage(completion.Task));
        Assert.False(navigation.NavigateTo(AppRoutes.ExportDocuments));
        Assert.False(navigation.NavigateTo(AppRoutes.ResearchStarter));
        Assert.Equal(0, provider.Calls);
        completion.SetResult(false);
        Assert.False(await completion.Task);
    }

    [Fact]
    public async Task FailedStructureSave_PreservesDirtyStateAndCapturesRecovery()
    {
        var fixture = new Fixture();
        fixture.SaveSection = _ => throw new IOException("Controlled storage failure");
        using var vm = fixture.Create();
        await vm.LoadSelectedStructureSectionIntoEditorAsync(fixture.Workspace.Id, fixture.Section.Id);
        vm.NotifyStructureEditorModified();
        Assert.False(await vm.SaveActiveSectionFromEditorAsync(Content("Manual edits"), "Manual edits"));
        Assert.True(vm.HasUnsavedStructureChanges);
        Assert.Contains("failed", vm.ActiveSectionSaveStatus, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, fixture.RecoveryCalls);
    }

    [Fact]
    public async Task OlderStructureSave_DoesNotMarkNewerTypingSaved()
    {
        var fixture = new Fixture();
        var completion = new TaskCompletionSource<SaveSectionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.SaveSection = _ => completion.Task;
        using var vm = fixture.Create();
        await vm.LoadSelectedStructureSectionIntoEditorAsync(fixture.Workspace.Id, fixture.Section.Id);
        vm.NotifyStructureEditorModified();
        var saving = vm.SaveActiveSectionFromEditorAsync(Content("Earlier"), "Earlier");
        vm.NotifyStructureEditorModified();
        completion.SetResult(new(true, 1, 1, 7, 1, 7, DateTime.UtcNow));
        Assert.False(await saving);
        Assert.True(vm.HasUnsavedStructureChanges);
        Assert.Contains("newer", vm.ActiveSectionSaveStatus, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FailedFlush_BlocksPreviewAndExportBeforeCallingOrchestrator()
    {
        var fixture = new Fixture();
        using var vm = fixture.Create();
        vm.NotifyFinalEditorModified();
        vm.RegisterEditorFlushProvider(() => Task.FromResult(false));
        await vm.CompilePreviewCommand.ExecuteAsync(null);
        await vm.ExportDocumentCommand.ExecuteAsync(null);
        Assert.Equal(0, fixture.OrchestratorCalls);
        Assert.True(vm.HasUnsavedFinalDocumentChanges);
        Assert.Contains("paused", vm.PreviewPageStatusBarText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ConcurrentFlushes_ShareOnePersistenceOperation()
    {
        var fixture = new Fixture();
        using var vm = fixture.Create();
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        vm.NotifyFinalEditorModified();
        vm.RegisterEditorFlushProvider(() => { calls++; return completion.Task; });
        var first = vm.FlushPendingEditorChangesAsync();
        var second = vm.PrepareToLeaveAsync();
        Assert.Equal(1, calls);
        vm.HasUnsavedFinalDocumentChanges = false;
        completion.SetResult(true);
        Assert.True(await first);
        Assert.True(await second);
    }

    [Fact]
    public async Task OlderFinalSave_PreservesNewerFinalEditorEdits()
    {
        var fixture = new Fixture();
        var completion = new TaskCompletionSource<SaveMultipleSectionsResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.SaveBatch = _ => completion.Task;
        using var vm = fixture.Create();
        await vm.UpdateFinalDocumentCommand.ExecuteAsync(null);
        vm.NotifyFinalEditorModified();
        var saving = vm.SaveFinalDocumentFromEditorAsync(new() { [fixture.Section.Id] = (Content("Accepted edits"), "Accepted edits") });
        vm.NotifyFinalEditorModified();
        completion.SetResult(new(true, 1, new Dictionary<Guid, int> { [fixture.Section.Id] = 1 }, 2, 14, 0, DateTime.UtcNow));
        Assert.False(await saving);
        Assert.True(vm.HasUnsavedFinalDocumentChanges);
        Assert.Contains("newer", vm.FinalEditorSaveStatusText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task QueuedFinalSave_UsesThePreviousDurableVersionAndPreservesLatestText()
    {
        var fixture = new Fixture();
        var firstCompletion = new TaskCompletionSource<SaveMultipleSectionsResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new List<SaveMultipleSectionsRequest>();
        fixture.SaveBatch = request =>
        {
            requests.Add(request);
            return requests.Count == 1 ? firstCompletion.Task : Task.FromResult(new SaveMultipleSectionsResult(
                true, 1, new Dictionary<Guid, int> { [fixture.Section.Id] = 2 }, 1, 5, 0, DateTime.UtcNow));
        };
        using var vm = fixture.Create();
        await vm.UpdateFinalDocumentCommand.ExecuteAsync(null);
        vm.NotifyFinalEditorModified();
        var first = vm.SaveFinalDocumentFromEditorAsync(new() { [fixture.Section.Id] = (Content("Earlier"), "Earlier") });
        vm.NotifyFinalEditorModified();
        var second = vm.SaveFinalDocumentFromEditorAsync(new() { [fixture.Section.Id] = (Content("Latest"), "Latest") });
        firstCompletion.SetResult(new(true, 1, new Dictionary<Guid, int> { [fixture.Section.Id] = 1 }, 1, 7, 0, DateTime.UtcNow));
        Assert.False(await first);
        Assert.True(await second);
        Assert.Equal(2, requests.Count);
        Assert.Equal(1, Assert.Single(requests[1].Sections).ExpectedConcurrencyVersion);
        Assert.Equal("Latest", Assert.Single(requests[1].Sections).PlainTextSnapshot);
        Assert.False(vm.HasUnsavedFinalDocumentChanges);
    }

    [Fact]
    public async Task SuccessfulFinalSave_UsesAtomicBatchAndAllowsLeaving()
    {
        var fixture = new Fixture();
        SaveMultipleSectionsRequest? persisted = null;
        fixture.SaveBatch = request =>
        {
            persisted = request;
            return Task.FromResult(new SaveMultipleSectionsResult(true, 1,
                new Dictionary<Guid, int> { [fixture.Section.Id] = 1 }, 2, 14, 0, DateTime.UtcNow));
        };
        using var vm = fixture.Create();
        await vm.UpdateFinalDocumentCommand.ExecuteAsync(null);
        vm.NotifyFinalEditorModified();
        Assert.True(await vm.SaveFinalDocumentFromEditorAsync(new() { [fixture.Section.Id] = (Content("Accepted edits"), "Accepted edits") }));
        Assert.NotNull(persisted);
        Assert.Equal("Accepted edits", Assert.Single(persisted.Sections).PlainTextSnapshot);
        Assert.False(vm.HasUnsavedFinalDocumentChanges);
        Assert.True(await vm.PrepareToLeaveAsync());
    }

    private static StructuredSectionContent Content(string text) => new(1, [new("paragraph", Runs: [new(text)])]);

    private static NavigationService CreateNavigation(RejectingPageProvider provider, PageViewModel current)
    {
        var registrations = NavigationCatalog.AllNavigable.Select(d =>
            new PageRegistration(d.Key, typeof(System.Windows.FrameworkElement), typeof(GuardedPage)));
        var service = new NavigationService(provider, registrations, NullLogger<NavigationService>.Instance);
        typeof(NavigationService).GetProperty(nameof(NavigationService.CurrentViewModel))!.SetValue(service, current);
        return service;
    }

    private sealed class GuardedPage(Task<bool> readiness) : PageViewModel(AppRoutes.ResearchWriter)
    {
        public override Task<bool> PrepareToLeaveAsync() => readiness;
    }

    private sealed class RejectingPageProvider : IServiceProvider
    {
        public int Calls { get; private set; }
        public object? GetService(Type serviceType) { Calls++; throw new InvalidOperationException("Destination should not be created"); }
    }

    private sealed class Fixture
    {
        public WorkspaceReference Workspace { get; } = new(Guid.NewGuid(), "Isolated editor fixture", Guid.NewGuid());
        public ResearchDocumentSectionDetailDto Section { get; } = new(Guid.NewGuid(), Guid.NewGuid(), null, null,
            "Section", "1", SectionClassification.Custom, 0, 0, StructuredSectionContent.Empty, "", 0, 0,
            SectionCompletionStatus.InProgress, false, [], DateTime.UtcNow, DateTime.UtcNow, null, 0);
        public Func<SaveSectionContentRequest, Task<SaveSectionResult>> SaveSection { get; set; } =
            _ => Task.FromResult(new SaveSectionResult(true, 1, 1, 1, 1, 1, DateTime.UtcNow));
        public Func<SaveMultipleSectionsRequest, Task<SaveMultipleSectionsResult>> SaveBatch { get; set; } =
            _ => throw new InvalidOperationException("No batch transport configured");
        public int RecoveryCalls { get; private set; }
        public int OrchestratorCalls { get; private set; }

        public ExportDocumentsViewModel Create(ReferenceMetadataChanges? metadataChanges = null,
            IDocumentCitationService? citations = null, IUnifiedReferenceLibraryService? references = null)
        {
            var summary = new ResearchDocumentSectionSummaryDto(Section.Id, null, null, "Section", "1",
                SectionClassification.Custom, 0, 0, 0, 0, SectionCompletionStatus.InProgress, false, DateTime.UtcNow, null, 0);
            var document = new ResearchDocumentDto(Section.ResearchDocumentId, Workspace.Id, "Fixture", null, null, 0,
                false, false, DocumentFormattingSettingsDto.Default, 0, 0, DateTime.UtcNow, DateTime.UtcNow, null, 0, [summary]);
            var documents = Stub<IResearchDocumentService>((method, args) => method.Name switch
            {
                nameof(IResearchDocumentService.GetSectionAsync) => Task.FromResult<ResearchDocumentSectionDetailDto?>(Section),
                nameof(IResearchDocumentService.GetOrInitializeForWorkspaceAsync) => Task.FromResult(document),
                nameof(IResearchDocumentService.SaveSectionContentAsync) => SaveSection((SaveSectionContentRequest)args[0]!),
                nameof(IResearchDocumentService.SaveMultipleSectionsAtomicallyAsync) => SaveBatch((SaveMultipleSectionsRequest)args[0]!),
                nameof(IResearchDocumentService.SaveRecoverySnapshotAsync) => CaptureRecovery(),
                _ => Default(method)
            });
            return new ExportDocumentsViewModel(
                Stub<IWorkspaceContext>((m, _) => m.Name == "get_Current" ? Workspace : Default(m)),
                Stub<IDocumentExportProfileService>((m, _) => m.Name == "GetInstitutionalPresets" ? Array.Empty<InstitutionalFormattingPresetDto>() : Default(m)),
                Stub<IDocumentExportOrchestrator>((m, _) => { OrchestratorCalls++; throw new InvalidOperationException("Unexpected export transport"); }),
                Stub<IDocxRoundTripService>(), Stub<IDocumentComparisonService>(), documents, Stub<ICurrentUserContext>((method, _) => method.Name == "get_ResearcherId" ? Workspace.OwnerResearcherId : Default(method)),
                Stub<INavigationService>(), Stub<IDialogService>(), Stub<INotificationService>(), NullLogger<ExportDocumentsViewModel>.Instance,
                referenceLibrary: references, citationService: citations, metadataChanges: metadataChanges);
        }

        private Task CaptureRecovery() { RecoveryCalls++; return Task.CompletedTask; }
    }

    private static T Stub<T>(Func<MethodInfo, object?[], object?>? handler = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, InterfaceStub>();
        ((InterfaceStub)(object)proxy).Handler = handler ?? ((method, _) => Default(method));
        return proxy;
    }

    private static object? Default(MethodInfo method) => method.ReturnType == typeof(void) ? null : method.ReturnType == typeof(Task) ? Task.CompletedTask :
        method.ReturnType.IsValueType ? Activator.CreateInstance(method.ReturnType) : null;

    public class InterfaceStub : DispatchProxy
    {
        public Func<MethodInfo, object?[], object?> Handler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args ?? []);
    }
}
