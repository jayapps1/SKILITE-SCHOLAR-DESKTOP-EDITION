using SkiliteScholar.Application.ResearchStarter;

namespace SkiliteScholar.Tests.ResearchStarter;

public sealed class ResearchAlignmentMatrixViewTests
{
    [Theory]
    [InlineData(ResearchAlignmentMatrixView.Objective, 1)]
    [InlineData(ResearchAlignmentMatrixView.ResearchQuestion, 2)]
    [InlineData(ResearchAlignmentMatrixView.Questionnaire, 2)]
    [InlineData(ResearchAlignmentMatrixView.Instrument, 3)]
    [InlineData(ResearchAlignmentMatrixView.Population, 3)]
    [InlineData(ResearchAlignmentMatrixView.MissingEvidence, 1)]
    [InlineData(ResearchAlignmentMatrixView.UnresolvedIssues, 1)]
    public void SevenViews_GroupActualLinksWithoutMergingRepeatedInstrumentTitles(ResearchAlignmentMatrixView view, int expectedGroups)
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var plan = Guid.NewGuid(); var rqA = Guid.NewGuid(); var rqB = Guid.NewGuid();
        ResearchAlignmentMatrixRow Row(string title, string population, bool data, bool review) => new(Guid.NewGuid(), title, [], [], [population], [], [], [], [], true, data, review);
        var rows = new[] { Row("Investigate practices", "Students", true, false) with { QuestionnaireIds = [a], InstrumentIds = [a], ResearchQuestionIds = [rqA] },
            Row("Assess reporting", "Lecturers", true, true) with { QuestionnaireIds = [b], InstrumentIds = [b], ResearchQuestionIds = [rqB] },
            Row("Verify design", "Evidence corpus", false, false) with { InstrumentIds = [plan] } };
        var questionnaires = new Dictionary<Guid, string> { [a] = "Repeated survey title", [b] = "Repeated survey title" };
        var instruments = new Dictionary<Guid, string>(questionnaires) { [plan] = "Design verification plan" };
        var groups = ResearchAlignmentMatrixViews.Group(rows, view, new Dictionary<Guid, string> { [rqA] = "Question A", [rqB] = "Question B" },
            questionnaires, instruments, new Dictionary<Guid, Guid?> { [a] = a, [b] = b, [plan] = null });
        Assert.Equal(expectedGroups, groups.Count);
        Assert.All(groups, g => Assert.Equal(g.Rows.Select(r => r.ObjectiveId).Distinct().Count(), g.ObjectiveCount));
        if (view == ResearchAlignmentMatrixView.Questionnaire)
        {
            Assert.Equal(2, groups.Select(g => g.QuestionnaireId).Distinct().Count());
            Assert.All(groups, g => { Assert.Single(g.Rows); Assert.True(g.CanOpenQuestionnaire); });
        }
        if (view == ResearchAlignmentMatrixView.MissingEvidence) Assert.Equal("Verify design", Assert.Single(Assert.Single(groups).Rows).Objective);
        if (view == ResearchAlignmentMatrixView.UnresolvedIssues) Assert.Equal("Assess reporting", Assert.Single(Assert.Single(groups).Rows).Objective);
    }
}
