using System.Text.Json;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Diagrams;

namespace SkiliteScholar.Tests.Writer;

public sealed class Batch4VisualContractTests
{
    [Fact]
    public void Batch4_OnlyKnownVisualIdentitiesBecomeCaptionAndLocationProposals()
    {
        var proposal = new ProposedFigureInsertionDto("img_known", Guid.NewGuid(), "original.png", "Initial caption", "Researcher",
            "Evidence/Visuals/original.png", "synthetic", VisualEvidenceClassification.ConceptualFramework, VisualEvidenceStatus.ConceptualDesign);
        var content = new StructuredSectionContent(1,
            [new("paragraph", Runs: [new("Introduction")]), new("paragraph", Runs: [new("[[FIG:img_known|Conceptual framework of the study]]")]),
             new("paragraph", Runs: [new("Explanation")]), new("paragraph", Runs: [new("[[FIG:invented|Invented asset]]")])]);
        var result = FigurePlacementReview.Extract(content, [proposal]);
        Assert.Equal(2, result.Content.Blocks.Count); Assert.Single(result.Warnings);
        var reviewed = Assert.Single(result.Proposals); Assert.Equal("img_known", reviewed.AttachmentId);
        Assert.Equal("Evidence/Visuals/original.png", reviewed.RelativeWorkspacePath);
        Assert.Equal("Conceptual framework of the study", reviewed.ProposedCaption); Assert.Equal(1, reviewed.ProposedBlockIndex);
    }

    [Fact]
    public void Batch4_ReferenceRenumberingUsesOccurrenceIdentityAndDoesNotTouchCitationIdentity()
    {
        var figure = Guid.NewGuid(); var citation = Guid.NewGuid();
        var blocks = new StructuredBlock[] { new("paragraph", Runs: [new("Figure 1", FigureAnchorId: figure), new("[1]", CitationAnchorId: citation)]) };
        var result = FigureCrossReferences.Resolve(blocks, new Dictionary<Guid, string> { [figure] = "Figure 7.3" });
        Assert.Equal("Figure 7.3", result[0].Runs![0].Text); Assert.Equal(figure, result[0].Runs![0].FigureAnchorId);
        Assert.Equal(citation, result[0].Runs![1].CitationAnchorId);
        Assert.Equal("[Missing figure]", FigureCrossReferences.Resolve(blocks, new Dictionary<Guid, string>())[0].Runs![0].Text);
    }

    [Fact]
    public void Batch4_RewriteRestoresExactFigureReferencesAndRejectsLossOrDuplication()
    {
        var figure = Guid.NewGuid();
        StructuredInlineRun[] original = [new("Figure 3.1", FigureAnchorId: figure)];
        var revised = VisualFigurePreservation.RestoreReferenceIdentities(original, [new("As shown in Figure 3.1, the model is proposed.")]);
        Assert.Equal(figure, Assert.Single(revised, r => r.Text == "Figure 3.1").FigureAnchorId);
        Assert.Throws<InvalidOperationException>(() => VisualFigurePreservation.RestoreReferenceIdentities(original, [new("No figure is retained.")]));
        Assert.Throws<InvalidOperationException>(() => VisualFigurePreservation.RestoreReferenceIdentities(original, [new("Figure 3.1 and Figure 3.1.")]));
    }

    [Fact]
    public void Batch4_DestinationRecommendationsUseActualHeadingsAndLeaveTiesUnselected()
    {
        static ResearchDocumentSectionSummaryDto Section(string title) => JsonSerializer.Deserialize<ResearchDocumentSectionSummaryDto>(
            JsonSerializer.Serialize(new { Id = Guid.NewGuid(), Title = title, DisplayNumber = "8.7", IsArchivedByTemplateSync = false }))!;
        var introduction = Section("Introduction"); var framework = Section("Conceptual Framework");
        Assert.Equal(framework.Id, VisualSectionRecommendations.Suggest([introduction, framework], DiagramType.ConceptualFramework, "Learning model")!.Id);
        Assert.Null(VisualSectionRecommendations.Suggest([framework, Section("Conceptual Framework")], DiagramType.ConceptualFramework, "Learning model"));
        Assert.Null(VisualSectionRecommendations.Suggest([introduction], DiagramType.EntityRelationshipDiagram, "Database diagram"));
    }
}
