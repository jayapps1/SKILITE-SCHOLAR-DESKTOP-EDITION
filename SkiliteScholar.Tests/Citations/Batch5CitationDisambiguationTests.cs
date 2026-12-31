using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Tests.Citations;

public sealed partial class Phase7B5CCitationBibliographyEngineTests
{
    [Theory]
    [InlineData("Why does the method work?", false)]
    [InlineData("Unexpected findings!", false)]
    [InlineData("Why does the method work?", true)]
    public void Batch5_ApaTitlePunctuation_IsRetainedWithoutAnExtraPeriod(string title, bool thesis)
    {
        var reference = MakeRef(title, 2024, [("Ama Mensah", "Mensah", "Ama", false)],
            type: thesis ? SkiliteScholar.Domain.Sources.AcademicSourceType.Dissertation : SkiliteScholar.Domain.Sources.AcademicSourceType.JournalArticle,
            venue: thesis ? null : "Synthetic Journal", institution: thesis ? "Synthetic University" : null);
        var formatted = _engine.FormatBibliographyEntry(CitationStyleOption.APA, reference);
        Assert.Contains(title, formatted);
        Assert.DoesNotContain("?.", formatted);
        Assert.DoesNotContain("!.", formatted);
        if (thesis) Assert.Contains(title + " [Doctoral dissertation, Synthetic University].", formatted);
    }

    [Fact]
    public void Batch5_SameAuthorYearSuffixes_RemainUniqueAfterTwentySixWorks_AndFollowTitleOrder()
    {
        var references = Enumerable.Range(0, 54).Select(i => MakeRef($"Study {i:D2}", 2024,
            [("Ama Mensah", "Mensah", "Ama", false)])).ToArray();
        var suffixes = _engine.ComputeAuthorYearDisambiguationSuffixes(references.Reverse().ToArray());
        Assert.Equal(54, suffixes.Values.Distinct().Count());
        Assert.Equal("z", suffixes[references[25].Id]);
        Assert.Equal("aa", suffixes[references[26].Id]);
        Assert.Equal("bb", suffixes[references[53].Id]);
        Assert.Contains("2024aa", _engine.FormatInTextCitationGroup(CitationStyleOption.APA,
            [(references[26], null, suffixes[references[26].Id], null)]));
    }
}
