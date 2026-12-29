using System.Text.Json;
using System.Windows.Documents;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Desktop.Controls;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Desktop.Tests;

public sealed partial class EditorPersistenceTests
{
    [Fact]
    public async Task ApprovedMetadataRefreshesTheActualWriterReferencePickerAndBibliography()
    {
        var fixture = new Fixture();
        var changes = new ReferenceMetadataChanges();
        var id = Guid.NewGuid();
        var reference = JsonSerializer.Deserialize<WorkspaceReferenceDto>(JsonSerializer.Serialize(new
        { Id = id, WorkspaceId = fixture.Workspace.Id, Title = "Approved publication", Doi = "10.1000/correct", Authors = Array.Empty<ReferenceAuthorDto>() }))! with { MetadataRevision = 2 };
        var bibliography = new DocumentBibliographyReportDto(fixture.Workspace.Id, fixture.Section.ResearchDocumentId,
            CitationStyleOption.IEEE, [new(id, 1, null, "Approved publication. doi: 10.1000/correct", "[1]", 1, true, false,
            EvidenceVerificationStatus.Verified)], [], [], [], [], [], [], [], "Approved publication. doi: 10.1000/correct");
        object? Transport(System.Reflection.MethodInfo method, object?[] args)
        {
            if (method.Name == "get_Current") return fixture.Workspace;
            if (method.Name == "get_ResearcherId") return fixture.Workspace.OwnerResearcherId;
            if (method.Name == "get_IsAuthenticated") return true;
            if (method.Name == nameof(IUnifiedReferenceLibraryService.GetByIdAsync)) return Task.FromResult<WorkspaceReferenceDto?>(reference);
            if (method.Name == nameof(IDocumentCitationService.BuildRefreshSnapshotAsync)) return Task.FromResult(new CitationRefreshSnapshotDto(bibliography, []));
            if (method.ReturnType.IsGenericType && method.ReturnType.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
                return Array.CreateInstance(method.ReturnType.GetGenericArguments()[0], 0);
            return Default(method);
        }
        var constructor = typeof(SkiliteScholar.Desktop.ViewModels.Pages.ResearchWriterViewModel).GetConstructors().Single();
        var stub = typeof(EditorPersistenceTests).GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            .Single(method => method.Name == "Stub" && method.IsGenericMethodDefinition);
        var arguments = constructor.GetParameters().Select(parameter => parameter.ParameterType == typeof(ReferenceMetadataChanges)
            ? changes : parameter.HasDefaultValue ? parameter.DefaultValue
                : stub.MakeGenericMethod(parameter.ParameterType).Invoke(null, [(Func<System.Reflection.MethodInfo, object?[], object?>)Transport])).ToArray();
        using var writer = (SkiliteScholar.Desktop.ViewModels.Pages.ResearchWriterViewModel)constructor.Invoke(arguments);
        writer.CitationPickerReferences.Add(new(reference with { Doi = "10.1000/old" }));
        var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        writer.RefreshLiveCitationRunsRequested += (_, _) => refreshed.TrySetResult();
        changes.Publish(new(fixture.Workspace.OwnerResearcherId, fixture.Workspace.Id, id, 2, ["doi"]));
        await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("10.1000/correct", Assert.Single(writer.CitationPickerReferences).Reference.Doi);
        Assert.Contains("10.1000/correct", writer.BibliographyPreviewText);
    }

    [Fact]
    public async Task MetadataCorrectionRefreshesFinalEditorWithoutDiscardingDirtyBuffers()
    {
        var fixture = new Fixture();
        var changes = new ReferenceMetadataChanges();
        var id = Guid.NewGuid();
        var reference = JsonSerializer.Deserialize<WorkspaceReferenceDto>(JsonSerializer.Serialize(new
        { Id = id, WorkspaceId = fixture.Workspace.Id, Title = "Approved publication", Doi = "10.1000/correct", Authors = Array.Empty<ReferenceAuthorDto>() }))! with { MetadataRevision = 2 };
        var bibliography = new DocumentBibliographyReportDto(fixture.Workspace.Id, fixture.Section.ResearchDocumentId,
            CitationStyleOption.IEEE, [new(id, 1, null, "Approved publication. doi: 10.1000/correct", "[1]", 1, true, false,
            EvidenceVerificationStatus.Verified)], [], [], [], [], [], [], [], "Approved bibliography");
        var referenceService = Stub<IUnifiedReferenceLibraryService>((method, _) =>
            method.Name == nameof(IUnifiedReferenceLibraryService.GetByIdAsync) ? Task.FromResult<WorkspaceReferenceDto?>(reference) : Default(method));
        var citationService = Stub<IDocumentCitationService>((method, _) => method.Name == nameof(IDocumentCitationService.BuildRefreshSnapshotAsync)
            ? Task.FromResult(new CitationRefreshSnapshotDto(bibliography, [])) : Default(method));
        using var vm = fixture.Create(changes, citationService, referenceService);
        vm.WorkspaceReferences.Add(reference with { Doi = "10.1000/old" });
        vm.NotifyStructureEditorModified();
        vm.NotifyFinalEditorModified();
        var refreshed = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.EditorBibliographyRefreshed += (_, values) => refreshed.TrySetResult(values);
        changes.Publish(new(fixture.Workspace.OwnerResearcherId, fixture.Workspace.Id, id, 2, ["doi"]));
        Assert.Contains("10.1000/correct", Assert.Single(await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(10))));
        Assert.Equal("10.1000/correct", Assert.Single(vm.WorkspaceReferences).Doi);
        Assert.True(vm.HasUnsavedStructureChanges);
        Assert.True(vm.HasUnsavedFinalDocumentChanges);
        Assert.Equal(0, fixture.OrchestratorCalls);
    }
}

public sealed class BibliographySynchronizationTests
{
    [Fact]
    public async Task BibliographyRefreshPreservesLiveBodyObjectsAndSectionIdentity()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var document = new FlowDocument();
                var sectionId = Guid.NewGuid();
                var heading = new Paragraph(new Run("Custom discussion"))
                    { Tag = new FlowDocumentStructuredSerializer.SectionBoundaryTag(sectionId, "Custom discussion") };
                var body = new Paragraph(new Run("Pending accepted prose with researcher edits."));
                document.Blocks.Add(heading);
                document.Blocks.Add(body);
                document.Blocks.Add(new Paragraph(new Run("Old bibliography")) { Tag = "bibliography_meta" });
                FlowDocumentStructuredSerializer.RefreshBibliographyMetadata(document, ["Corrected publication. doi: 10.1000/correct"]);
                Assert.Contains(body, document.Blocks);
                Assert.Equal("Pending accepted prose with researcher edits.", new TextRange(body.ContentStart, body.ContentEnd).Text.Trim());
                var split = FlowDocumentStructuredSerializer.SplitAssembledFinalFlowDocumentBySection(document);
                Assert.Contains(sectionId, split.Keys);
                Assert.DoesNotContain("Corrected publication", split[sectionId].PlainText);
                Assert.Contains("10.1000/correct", new TextRange(document.ContentStart, document.ContentEnd).Text);
                completion.SetResult();
            }
            catch (Exception exception) { completion.SetException(exception); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
