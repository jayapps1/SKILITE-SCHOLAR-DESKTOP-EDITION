using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Tests.Templates;

public sealed class Batch5TemplateNumberingTests
{
    [Fact]
    public void UnknownInstruction_IsRetainedAsGuidance_AndRequiresReviewInsteadOfAnInventedHeading()
    {
        const string instruction = "Provide an account of how the selected dimensions relate to the participants in the chosen setting.";
        var normalized = TemplateHeadingNormalizer.Normalize(instruction);
        Assert.True(normalized.RequiresReview);
        Assert.Equal("Section requires review", normalized.DisplayTitle);
        Assert.Equal(instruction, normalized.ExtractedGuidance);
        Assert.Equal(SectionClassification.Custom, normalized.Classification);
    }
    [Fact]
    public void ReorderedImportedHeading_UsesCanonicalNumber_AndRetainsOriginalTitle()
    {
        var first = new ResearchTemplateSection { Id = Guid.NewGuid(), Title = "CHAPTER TWO: METHODS", Classification = SectionClassification.Chapter };
        var child = new ResearchTemplateSection { Id = Guid.NewGuid(), ParentSectionId = first.Id, Title = "2.3 Research Design" };
        var result = TemplateHierarchyEngine.ComputeDisplayNumbering([first, child], new());
        Assert.Equal("Chapter 1: METHODS", result[first.Id].DisplayTitle);
        Assert.Equal("1.1 Research Design", result[child.Id].DisplayTitle);
        Assert.Equal("2.3 Research Design", child.Title);
        Assert.Equal("1.1 Research Design", TemplateHierarchyEngine.FormatSectionHeading(child.Title, "1.1"));
    }

    [Theory]
    [InlineData("Discuss gaps in the literature and critically evaluate the related work for this study.", "Literature Review", SectionClassification.LiteratureReview)]
    [InlineData("Describe the research methodology and explain challenges in data collection for this study.", "Research Methodology", SectionClassification.Methodology)]
    [InlineData("Describe the problem and explain the gap that motivates this study.", "Statement of the Problem", SectionClassification.ProblemStatement)]
    public void InstructionContext_PrecedesGenericGapWords(string source, string title, SectionClassification classification)
    {
        var heading = TemplateHeadingNormalizer.Normalize(source);
        Assert.Equal(title, heading.DisplayTitle);
        Assert.Equal(classification, heading.Classification);
        Assert.Equal(source, heading.OriginalExtractedText);
        Assert.Equal(source, heading.ExtractedGuidance);
    }

    [Fact]
    public void AppendicesContainer_DoesNotConsumeLetter_AndLabelsRemainUniqueBeyondZ()
    {
        var container = new ResearchTemplateSection
        {
            Id = Guid.NewGuid(), Title = "Appendices", Classification = SectionClassification.Appendix
        };
        var appendices = Enumerable.Range(0, 28).Select(i => new ResearchTemplateSection
        {
            Id = Guid.NewGuid(), ParentSectionId = container.Id, DisplayOrder = i,
            Title = $"Approved instrument {i + 1}", Classification = SectionClassification.Appendix
        }).ToList();
        var displays = TemplateHierarchyEngine.ComputeDisplayNumbering([container, .. appendices], new());

        Assert.Equal("Appendices", displays[container.Id].DisplayTitle);
        Assert.Equal(string.Empty, displays[container.Id].DisplayNumber);
        Assert.Equal("Appendix A Approved instrument 1", displays[appendices[0].Id].DisplayTitle);
        Assert.Equal("Appendix Z", displays[appendices[25].Id].DisplayNumber);
        Assert.Equal("Appendix AA", displays[appendices[26].Id].DisplayNumber);
        Assert.Equal(28, appendices.Select(a => displays[a.Id].DisplayNumber).Distinct().Count());
    }

    [Fact]
    public void AppendixDescendants_UseTheFullAlphabeticPrefix()
    {
        var sections = Enumerable.Range(0, 27).Select(i => new ResearchTemplateSection
        {
            Id = Guid.NewGuid(), DisplayOrder = i, Title = $"Instrument {i}", Classification = SectionClassification.Appendix
        }).ToList();
        var child = new ResearchTemplateSection
        {
            Id = Guid.NewGuid(), ParentSectionId = sections[^1].Id, Title = "Instructions"
        };
        var displays = TemplateHierarchyEngine.ComputeDisplayNumbering([.. sections, child], new());
        Assert.Equal("AA.1", displays[child.Id].DisplayNumber);
    }
}
