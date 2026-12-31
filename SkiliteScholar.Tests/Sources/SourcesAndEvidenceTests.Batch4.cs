using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Diagrams;
using SkiliteScholar.Infrastructure.Workspaces;

namespace SkiliteScholar.Tests.Sources;

public sealed partial class SourcesAndEvidenceTests
{
    [Theory]
    [InlineData("model.drawio", "<mxfile><diagram>preserved-compressed-payload-not-executed</diagram></mxfile>")]
    [InlineData("model.xml", "<mxGraphModel><root/></mxGraphModel>")]
    [InlineData("model.mmd", "classDiagram\nclass Learner")]
    [InlineData("model.puml", "@startuml\nAlice -> Bob: request\n@enduml")]
    public async Task Batch4_ExternalSourceOriginalIsPreservedDeduplicatedAndNeverInventsPreview(string fileName, string content)
    {
        using var h = new SourcesHarness();
        await h.RegisterAndSignInAsync("0547000981");
        var workspace = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Synthetic education study", null, ResearchMode.Hybrid));
        var storage = new WorkspaceStorageService(h.Scope.Paths, NullLogger<WorkspaceStorageService>.Instance);
        var studio = new DiagramStudioService(h.Scope.ContextFactory, h.CurrentUser, new FeatureAccessPolicy(h.CurrentUser),
            storage, new NativeDiagramRenderingEngine(), null!, null!, null!, h.Clock, NullLogger<DiagramStudioService>.Instance, h.Evidence);
        var path = Path.Combine(h.FixturesDir, fileName);
        await File.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(content));
        var first = await studio.ImportExternalSourceAsync(workspace.Id, path);
        var repeated = await studio.ImportExternalSourceAsync(workspace.Id, path);
        Assert.Equal(first.EvidenceId, repeated.EvidenceId);
        Assert.Equal(await File.ReadAllBytesAsync(path), await File.ReadAllBytesAsync(first.ManagedOriginalPath));
        Assert.Empty(await studio.ListForWorkspaceAsync(workspace.Id));
        Assert.Single(await studio.ListExternalSourcesAsync(workspace.Id));
        Assert.False((await h.Evidence.GetByIdAsync(workspace.Id, first.EvidenceId))!.IncludeInAiContext);
        if (fileName.EndsWith(".mmd", StringComparison.Ordinal))
        { Assert.Equal(content, first.EditableSource); Assert.Equal(DiagramType.UmlClass, first.Classification.Type); }
        else { Assert.Null(first.EditableSource); Assert.Contains("unavailable", first.PreviewStatus); }
    }

    [Theory]
    [InlineData("<!DOCTYPE mxfile [<!ENTITY x SYSTEM 'file:///private'>]><mxfile>&x;</mxfile>")]
    [InlineData("<mxfile><diagram></mxfile>")]
    public async Task Batch4_MaliciousOrMalformedDrawioDoesNotCommitEvidence(string content)
    {
        using var h = new SourcesHarness(); await h.RegisterAndSignInAsync("0547000982");
        var workspace = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Synthetic methods study", null, ResearchMode.Hybrid));
        var studio = new DiagramStudioService(h.Scope.ContextFactory, h.CurrentUser, new FeatureAccessPolicy(h.CurrentUser),
            new WorkspaceStorageService(h.Scope.Paths, NullLogger<WorkspaceStorageService>.Instance), new NativeDiagramRenderingEngine(),
            null!, null!, null!, h.Clock, NullLogger<DiagramStudioService>.Instance, h.Evidence);
        var path = Path.Combine(h.FixturesDir, "malformed.drawio"); await File.WriteAllTextAsync(path, content);
        await Assert.ThrowsAsync<System.Xml.XmlException>(() => studio.ImportExternalSourceAsync(workspace.Id, path));
        Assert.Empty(await h.Evidence.SearchAsync(workspace.Id));
    }
}
