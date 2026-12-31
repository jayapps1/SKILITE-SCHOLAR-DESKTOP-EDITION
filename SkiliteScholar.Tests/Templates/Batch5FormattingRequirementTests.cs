using SkiliteScholar.Application.Templates;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Infrastructure.Templates;

namespace SkiliteScholar.Tests.Templates;

public sealed class Batch5FormattingRequirementTests
{
    [Fact]
    public void ExplicitInstructions_OverrideSampleTypography_WithLocationsAndNoAutomaticApproval()
    {
        var warnings = new List<string>();
        var result = InstitutionalFormattingExtractor.Extract(TemplateFormattingDto.Default with { FontFamily = "Calibri", BodyFontSizePt = 11 },
            [("Use Times New Roman, 12 point font with double line spacing.", "PDF page 2"),
             ("Left margin: 1.5 inches; right margin: 1 inch.", "PDF page 3"),
             ("Use APA 7th edition citation style.", "PDF page 4")], warnings,
            new HashSet<string> { nameof(TemplateFormattingDto.FontFamily), nameof(TemplateFormattingDto.BodyFontSizePt) });
        Assert.Equal("Times New Roman", result.FontFamily);
        Assert.Equal(12, result.BodyFontSizePt);
        Assert.Equal(2, result.LineSpacing);
        Assert.Equal(3.81, result.MarginLeftCm, 2);
        Assert.Equal(2.54, result.MarginRightCm, 2);
        Assert.Equal(CitationStyleOption.APA, result.CitationStyle);
        Assert.Contains(result.Requirements, r => r.Field == nameof(result.CitationStyle) && r.SourceLocation == "PDF page 4" &&
            r.Origin == FormattingRequirementOrigin.ExplicitInstruction && r.SourceText.Contains("7th"));
        Assert.All(result.Requirements, r => Assert.False(r.ResearcherApproved));
    }

    [Theory]
    [InlineData("Use APA referencing style.")]
    [InlineData("Use Harvard referencing style.")]
    [InlineData("Use Chicago citation style.")]
    public void UnspecifiedEditionOrVariant_RemainsAmbiguous(string instruction)
    {
        var warnings = new List<string>();
        var result = InstitutionalFormattingExtractor.Extract(TemplateFormattingDto.Default, [(instruction, "DOCX paragraph 9")], warnings);
        Assert.Equal(TemplateFormattingDto.Default.CitationStyle, result.CitationStyle);
        Assert.Contains(result.Requirements, r => r.Field == nameof(result.CitationStyle) && r.Origin == FormattingRequirementOrigin.Ambiguous);
        Assert.NotEmpty(warnings);
    }

    [Fact]
    public void ConflictingInstructions_RetainBothSources_AndSampleLayoutStaysDistinctFromDefaults()
    {
        var warnings = new List<string>();
        var result = InstitutionalFormattingExtractor.Extract(TemplateFormattingDto.Default with { FontFamily = "Cambria" },
            [("Use 12 point font.", "PDF page 1"), ("Use 14 point font.", "PDF page 8")], warnings,
            new HashSet<string> { nameof(TemplateFormattingDto.FontFamily) });
        Assert.Equal(2, result.Requirements.Count(r => r.Field == nameof(result.BodyFontSizePt) && r.Origin == FormattingRequirementOrigin.Ambiguous));
        Assert.Contains(result.Requirements, r => r.Field == nameof(result.FontFamily) && r.Origin == FormattingRequirementOrigin.InferredFromLayout);
        Assert.Contains(result.Requirements, r => r.Field == nameof(result.MarginTopCm) && r.Origin == FormattingRequirementOrigin.ApplicationDefault);
        Assert.NotEmpty(warnings);
    }
}
