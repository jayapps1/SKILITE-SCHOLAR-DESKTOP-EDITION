using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    [Fact]
    public async Task PartB_QualityAudit_LocatesWordingScaleAndPrivacyWarningsWithoutEditingData()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950272", "Synthetic quality review");
        var instrument = await env.Questionnaires.CreateAsync(workspace.Id, new("Business satisfaction"));
        instrument = await env.Questionnaires.SaveQuestionsAsync(workspace.Id, instrument.Id,
        [
            new(Guid.NewGuid(), "Experience", "Q01", "Obviously, how satisfied are you with speed and accuracy?", QuestionnaireQuestionType.LikertScale, true, 0, ["Low", "Medium", "High"]),
            new(Guid.NewGuid(), "Contact", "Q02", "What is your email address?", QuestionnaireQuestionType.OpenEndedText, false, 1, [])
        ]);
        var review = QuestionnaireQualityReview.Check(instrument);
        Assert.Contains(review, f => f.QuestionId == instrument.Questions[0].Id && f.Reason.Contains("leading"));
        Assert.Contains(review, f => f.Reason.Contains("two things"));
        Assert.Contains(review, f => f.Reason.Contains("endpoint"));
        Assert.Contains(review, f => f.QuestionId == instrument.Questions[1].Id && f.Reason.Contains("sensitive"));
        Assert.All(review, f => { Assert.Equal(instrument.Id, f.QuestionnaireId); Assert.False(string.IsNullOrWhiteSpace(f.CorrectiveAction)); });
        var unchanged = await env.Questionnaires.GetByIdAsync(workspace.Id, instrument.Id);
        Assert.Equal(instrument.DatasetRevision, unchanged!.DatasetRevision);
        Assert.Equal(instrument.Questions[0].QuestionText, unchanged.Questions[0].QuestionText);
        Assert.Empty(unchanged.Respondents);
        var leading = review.First(f => f.Reason.Contains("leading"));
        var decided = await env.Questionnaires.ReviewQualityFindingAsync(new(workspace.Id, instrument.Id, instrument.DatasetRevision,
            leading.QuestionId, leading.Reason, false, "Researcher will review this wording with the academic supervisor"));
        var stored = await env.Questionnaires.GetInstrumentDesignAsync(workspace.Id, instrument.Id);
        Assert.False(Assert.Single(stored.QualityDecisions).AcceptedForCorrection);
        Assert.Contains(QuestionnaireQualityReview.Check(decided), f => f.Reason == leading.Reason);
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Questionnaires.ReviewQualityFindingAsync(new(workspace.Id, instrument.Id, instrument.DatasetRevision,
            leading.QuestionId, leading.Reason, true, "Stale decision must not overwrite the current review")));
    }
}
