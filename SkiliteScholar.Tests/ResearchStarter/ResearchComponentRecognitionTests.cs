using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Tests.ResearchStarter;

public sealed class ResearchComponentRecognitionTests
{
    [Theory]
    [InlineData(SectionClassification.Custom, "Aim of the Study", ResearchComponentScope.Aim)]
    [InlineData(SectionClassification.Custom, "Purpose of the Research", ResearchComponentScope.Aim)]
    [InlineData(SectionClassification.Custom, "General Objective", ResearchComponentScope.Aim)]
    [InlineData(SectionClassification.ResearchObjectives, "Specific Objectives", ResearchComponentScope.Objectives)]
    [InlineData(SectionClassification.ResearchObjectives, "Institutional Research Goals", ResearchComponentScope.Objectives)]
    [InlineData(SectionClassification.ResearchQuestions, "Questions Guiding the Study", ResearchComponentScope.Questions)]
    [InlineData(SectionClassification.Custom, "Study Objectives", ResearchComponentScope.Objectives)]
    [InlineData(SectionClassification.ResearchObjectives, "Aim and Objectives", ResearchComponentScope.Aim | ResearchComponentScope.Objectives)]
    [InlineData(SectionClassification.ResearchObjectives, "Objectives and Research Questions", ResearchComponentScope.Objectives | ResearchComponentScope.Questions)]
    [InlineData(SectionClassification.ResearchQuestions, "Research Aim, Objectives and Questions", ResearchComponentScope.Combined)]
    [InlineData(SectionClassification.LiteratureReview, "Other Authors' Research Objectives", ResearchComponentScope.Unconfirmed)]
    [InlineData(SectionClassification.References, "Research Questions", ResearchComponentScope.Unconfirmed)]
    [InlineData(SectionClassification.Custom, "Institutional Expectations", ResearchComponentScope.Unconfirmed)]
    public void D2_SectionMeaningUsesTemplateMetadataAndHeadingsWithoutInstitutionOrNumberingAssumptions(
        SectionClassification classification, string title, ResearchComponentScope expected) =>
        Assert.Equal(expected, ResearchComponentRecognition.Identify(classification, title));

    [Fact]
    public void D2_CombinedManualSectionExtractsTypedAimObjectivesAndQuestionsWithoutTreatingDiscussionAsDesign()
    {
        const string text = "Research Aim\nTo investigate documented attendance recording requirements in universities.\nSpecific Objectives\n1. To examine existing attendance recording practices.\n2. To assess institutional system requirements.\nResearch Questions\n- What attendance recording practices are documented?\nThe literature describes another author's objectives.";
        var proposals = ResearchComponentRecognition.Extract(text, ResearchComponentScope.Combined);
        Assert.Equal(4, proposals.Count); Assert.Equal(AlignmentComponentKind.Aim, proposals[0].Kind);
        Assert.Equal(2, proposals.Count(p => p.Kind == AlignmentComponentKind.Objective)); Assert.Equal(AlignmentComponentKind.Question, proposals[3].Kind);
        Assert.DoesNotContain(proposals, p => p.Text.Contains("another author"));
        Assert.Empty(ResearchComponentRecognition.Extract("The aims and objectives discussed by prior authors are varied.", ResearchComponentScope.Objectives));
    }

    [Fact]
    public void D2_ManualExtractionSupportsBulletsNumberingAndReliableParagraphsWithoutSilentlyTruncating()
    {
        var result = ResearchComponentRecognition.Extract("• To investigate institutional support needs.\n2) To review documented support practices.\nTo assess teacher training requirements.", ResearchComponentScope.Objectives);
        Assert.Equal(3, result.Count); Assert.All(result, p => Assert.StartsWith("To ", p.Text));
        Assert.Equal(ResearchComponentRecognition.Normalize("9. To review support practices."), ResearchComponentRecognition.Normalize("To review support practices"));
        Assert.Throws<ArgumentException>(() => ResearchComponentRecognition.Extract("1. To " + new string('a', 501), ResearchComponentScope.Objectives));
        Assert.Empty(ResearchComponentRecognition.Extract("1. To review documented support practices.", ResearchComponentScope.Unconfirmed));
    }

    [Fact]
    public void D2_ProviderIndependentTypedEnvelopeAndConservativeFallbackRejectMalformedOutput()
    {
        const string content = "```json\n{\"manuscript\":\"1. To examine institutional support needs.\",\"components\":[{\"kind\":\"Objective\",\"text\":\"To examine institutional support needs.\"}]}\n```";
        var parsed = ResearchComponentRecognition.ReadGeneration(content);
        Assert.Equal(AlignmentComponentKind.Objective, Assert.Single(parsed.Components!).Kind);
        Assert.StartsWith("1. To examine", parsed.Manuscript);
        var fallback = ResearchComponentRecognition.ReadGeneration("1. To review documented support practices.");
        Assert.Null(fallback.Components); Assert.Single(ResearchComponentRecognition.Extract(fallback.Manuscript, ResearchComponentScope.Objectives));
        Assert.Throws<InvalidOperationException>(() => ResearchComponentRecognition.ReadGeneration("{\"manuscript\":\"partial\",\"components\":"));
        Assert.Throws<InvalidOperationException>(() => ResearchComponentRecognition.ReadGeneration("{\"manuscript\":\"text\"}"));
    }

    [Fact]
    public void D2_ResearchComponentEditingPreservesUnrelatedRichTextTablesImagesAndCitationAnchors()
    {
        const string original = "To examine documented attendance practices.";
        var anchor = Guid.NewGuid(); var table = Guid.NewGuid(); var figure = Guid.NewGuid();
        var content = new StructuredSectionContent(1,
            [new("paragraph", Runs: [new("To examine ", Bold: true), new("documented attendance practices.")]),
             new("paragraph", Runs: [new("Existing citation", CitationAnchorId: anchor)]),
             new("table", TableAnchorId: table, TableCaption: "Preserved table"),
             new("image", Image: new("figures/synthetic.png", "Preserved figure", FigureAnchorId: figure))]);
        var edited = ResearchComponentTextEditor.Replace(content, original, "To investigate documented institutional needs.");
        Assert.Equal("To investigate documented institutional needs.", string.Concat(edited.Blocks[0].Runs!.Select(r => r.Text)));
        Assert.True(edited.Blocks[0].Runs![0].Bold); Assert.Equal(anchor, edited.Blocks[1].Runs![0].CitationAnchorId);
        Assert.Equal(table, edited.Blocks[2].TableAnchorId); Assert.Equal(figure, edited.Blocks[3].Image!.FigureAnchorId);
        Assert.Equal(original, string.Concat(content.Blocks[0].Runs!.Select(r => r.Text)));
        var duplicate = content with { Blocks = [content.Blocks[0], content.Blocks[0]] };
        Assert.Throws<InvalidOperationException>(() => ResearchComponentTextEditor.Replace(duplicate, original, "Replacement research wording"));
        Assert.Throws<InvalidOperationException>(() => ResearchComponentTextEditor.Replace(content, "Existing citation", "Changed citation"));
    }
}
