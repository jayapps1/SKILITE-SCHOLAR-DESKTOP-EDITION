using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Diagrams;

public sealed partial class Phase8ReferenceUploadAndDiagramStudioTests
{
    [Theory]
    [InlineData("classDiagram\nclass Learner", "architecture", DiagramType.UmlClass)]
    [InlineData("sequenceDiagram\nA->>B: request", "architecture", DiagramType.UmlSequence)]
    [InlineData("stateDiagram-v2\nA --> B", "architecture", DiagramType.UmlState)]
    [InlineData("erDiagram\nA ||--o{ B : owns", "architecture", DiagramType.EntityRelationshipDiagram)]
    [InlineData("flowchart TD\nA-->B", "", DiagramType.Flowchart)]
    [InlineData("", "Agricultural conceptual framework", DiagramType.ConceptualFramework)]
    [InlineData("", "Learner_Activity_Diagram", DiagramType.UmlActivity)]
    public void Batch4_ClassificationUsesSyntaxAndResearchPurpose(string source, string title, DiagramType expected) =>
        Assert.Equal(expected, DiagramClassification.Suggest(source, title).Type);

    [Fact]
    public void Batch4_ApprovedClassificationAndAmbiguityArePreserved()
    {
        Assert.Equal(DiagramType.ConceptualFramework,
            DiagramClassification.Suggest("flowchart TD", "system architecture", DiagramType.ConceptualFramework).Type);
        Assert.Null(DiagramClassification.Suggest(null, "sequence diagram and class diagram").Type);
        Assert.Null(DiagramClassification.Suggest(null, "Connected boxes").Type);
    }

    [Fact]
    public async Task Batch4_InvalidProviderOutputCannotBecomeSuccessfulStarterDiagram()
    {
        using var scope = new IsolatedStorageScope(); var h = CreateHarness(scope);
        var (_, workspace, _) = await SeedChapter3WorkspaceAsync(h);
        h.FakeAi.ResponseOverride = "not a diagram or JSON";
        var preview = await h.DiagramSvc.GenerateAiDiagramPreviewAsync(new AiDiagramGenerationRequest(workspace,
            DiagramType.ConceptualFramework, UserAuthorizedExternalTransmission: true));
        Assert.False(preview.Succeeded); Assert.Empty(preview.Definition.Nodes);
        Assert.Contains("No starter", preview.ErrorMessage);
        Assert.True(preview.OutputTokens > 0);
        Assert.Empty(await h.DiagramSvc.ListForWorkspaceAsync(workspace));
    }

    [Fact]
    public async Task Batch4_RefinementReceivesActualSourceAndDoesNotMutateApprovedDiagram()
    {
        using var scope = new IsolatedStorageScope(); var h = CreateHarness(scope);
        var (_, workspace, _) = await SeedChapter3WorkspaceAsync(h);
        var definition = new DiagramDefinitionModel(1, DiagramType.ConceptualFramework, DiagramLayoutDirection.LeftToRight,
            [new("unique_concept", "Specific approved learning construct")], []);
        var original = await h.DiagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(workspace, null, "Study model",
            definition.DiagramType, DiagramOrigin.Manual, definition.LayoutDirection, "Study conceptual model", definition));
        var preview = await h.DiagramSvc.GenerateAiDiagramPreviewAsync(new AiDiagramGenerationRequest(workspace,
            definition.DiagramType, AiDiagramAction.ModifyRelationships, ExistingDiagramId: original.Id,
            Instructions: "Add a documented moderator", UserAuthorizedExternalTransmission: true));
        Assert.True(preview.Succeeded);
        Assert.Contains("Specific approved learning construct", h.FakeAi.CapturedUserPrompt);
        Assert.Contains("revision 1", h.FakeAi.CapturedUserPrompt);
        var retained = await h.DiagramSvc.GetByIdAsync(workspace, original.Id);
        Assert.Equal(1, retained!.CurrentRevisionNumber);
        Assert.Equal("Specific approved learning construct", Assert.Single(retained.Definition.Nodes).Label);
    }

    [Fact]
    public async Task Batch4_LegacyForeignImageIsReportedBrokenWithoutReadingOrReplacingIt()
    {
        using var scope = new IsolatedStorageScope(); var h = CreateHarness(scope);
        var (_, workspace, document) = await SeedChapter3WorkspaceAsync(h);
        var definition = h.Renderer.CreateStarterTemplate(DiagramType.ConceptualFramework);
        var original = await h.DiagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(workspace, null, "Approved model",
            definition.DiagramType, DiagramOrigin.Manual, definition.LayoutDirection, "Approved caption", definition));
        var figure = await h.FigureSvc.InsertDiagramIntoSectionAsync(new(workspace, document.Sections[0].Id, original.Id));
        var foreign = Path.Combine(scope.RootDirectory, "foreign-existing.png");
        var bytes = await File.ReadAllBytesAsync(figure.RenderedPngFullPath!);
        await File.WriteAllBytesAsync(foreign, bytes);
        await using (var db = await h.DbFactory.CreateDbContextAsync())
        {
            var artifact = await db.DiagramArtifacts.SingleAsync(d => d.Id == original.Id);
            artifact.RenderedPngRelativePath = foreign; artifact.RenderedSvgRelativePath = null;
            var section = await db.ResearchDocumentSections.SingleAsync(s => s.Id == document.Sections[0].Id);
            section.StructuredContentJson = JsonSerializer.Serialize(StructuredSectionContent.Empty);
            await db.SaveChangesAsync();
        }
        var broken = Assert.Single((await h.FigureSvc.BuildListOfFiguresAsync(workspace)).Entries);
        Assert.True(broken.IsBrokenArtifact); Assert.Null(broken.RenderedPngFullPath); Assert.Null(broken.RenderedSvgFullPath);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(foreign));
        Assert.Equal(figure.Id, broken.Id);
    }

    [Fact]
    public async Task Batch4_NewRevisionDoesNotChangePinnedFigureImageOrOccurrence()
    {
        using var scope = new IsolatedStorageScope(); var h = CreateHarness(scope);
        var (_, workspace, document) = await SeedChapter3WorkspaceAsync(h);
        var definition = h.Renderer.CreateStarterTemplate(DiagramType.UmlClass);
        var original = await h.DiagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(workspace, null, "Original",
            definition.DiagramType, DiagramOrigin.Manual, definition.LayoutDirection, "Approved caption", definition));
        var figure = await h.FigureSvc.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(workspace, document.Sections[0].Id, original.Id,
            AcademicExplanation: "The approved diagram presents researcher-defined classes."));
        var bytes = await File.ReadAllBytesAsync(figure.RenderedPngFullPath!);
        var changed = definition with { Nodes = definition.Nodes.Select(n => n with { Label = n.Label + " revised" }).ToArray() };
        await h.DiagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(workspace, original.Id, "Changed", definition.DiagramType,
            DiagramOrigin.Manual, definition.LayoutDirection, "New caption", changed));
        var pinned = Assert.Single((await h.FigureSvc.BuildListOfFiguresAsync(workspace)).Entries);
        Assert.True(pinned.IsOutdatedRevision); Assert.Equal(figure.Id, pinned.Id);
        Assert.Equal(figure.RenderedPngFullPath, pinned.RenderedPngFullPath);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(pinned.RenderedPngFullPath!));
        Assert.Equal("Approved caption", pinned.Caption);
        await h.FigureSvc.UpdateFigureCaptionOrSyncAsync(workspace, figure.Id, syncToLatestRevision: true);
        var updated = Assert.Single((await h.FigureSvc.BuildListOfFiguresAsync(workspace)).Entries);
        Assert.Equal(figure.Id, updated.Id); Assert.False(updated.IsOutdatedRevision);
        Assert.NotEqual(figure.RenderedPngFullPath, updated.RenderedPngFullPath);
        Assert.True(updated.RequiresExplanationReview);
        await h.FigureSvc.UpdateFigureCaptionOrSyncAsync(workspace, figure.Id,
            newExplanation: "The revised diagram presents the reviewed classes.", syncToLatestRevision: false,
            expectedSyncedRevision: updated.SyncedDiagramRevision, expectedLatestDiagramRevision: updated.LatestDiagramRevision);
        Assert.False(Assert.Single((await h.FigureSvc.BuildListOfFiguresAsync(workspace)).Entries).RequiresExplanationReview);
    }
}
