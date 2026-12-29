using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    [Fact]
    public async Task PartB_AuthoredAliasesRetainTheirTypes_AndStructuredItemsCannotEnterScalarAnalysis()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950291", "Synthetic typed authoring");
        var preview = QuestionnaireBulkParser.Parse("Q01. Rate the service\nTYPE: Satisfaction Scale\nQ02. Describe the service\nTYPE: Long Text\nQ03. Rank the services\nTYPE: Ranking\nOPTIONS: Alpha | Beta\nQ04. Rate each service\nTYPE: Multiple Choice Grid\nROWS: Alpha | Beta\nCOLUMNS: Good | Poor");
        Assert.True(preview.CanApply, string.Join("; ", preview.Issues.Select(i => i.Correction)));
        var q = await env.Questionnaires.CreateAuthoredAsync(workspace.Id,
            new("Typed instrument", null, "Synthetic reviewers", "Test response structures", QuestionnaireInstrumentDesign.Empty, preview.Questions.Select(item => QuestionnaireQuestionTypes.IsGrid(item.QuestionType)
                ? item with { Design = item.Design! with { MinimumSelections = 1, MaximumSelections = 1 } } : item).ToArray()));
        Assert.Equal(QuestionnaireQuestionType.SatisfactionScale, q.Questions[0].QuestionType);
        Assert.Equal(5, q.Questions[0].Options.Count);
        var design = await env.Questionnaires.GetInstrumentDesignAsync(workspace.Id, q.Id);
        Assert.Equal(new[] { "Alpha", "Beta" }, design.Items.Single(i => i.QuestionId == q.Questions[3].Id).GridRows);
        var raw = "  Detailed synthetic response.  ";
        q = await env.Questionnaires.BulkSaveRespondentsAsync(workspace.Id, q.Id,
            [new(null, "SYNTHETIC-TYPE", null, [new(q.Questions[0].Id, "Satisfied"), new(q.Questions[1].Id, raw),
                new(q.Questions[2].Id, "Beta; Alpha"), new(q.Questions[3].Id, "{\"Alpha\":\"Good\",\"Beta\":\"Poor\"}")])]);
        Assert.Equal(raw, q.Respondents.Single().Values.Single(v => v.QuestionId == q.Questions[1].Id).RawValue);
        var compatible = await env.Analysis.RunAnalysisAsync(new(workspace.Id, q.Id, AnalysisMethodKind.DescriptiveSummary, [q.Questions[0].Id]));
        Assert.True(compatible.Succeeded, compatible.ErrorMessage);
        Assert.Equal(1, compatible.ValidCount);
        var batch = await env.Analysis.AnalyseQuestionnairesAsync(new(workspace.Id, [q.Id]));
        var batchResults = batch.Questionnaires.Single().Results;
        Assert.True(batchResults.Single(r => r.QuestionIds.Contains(q.Questions[0].Id)).Succeeded);
        foreach (var item in q.Questions.Skip(2))
        {
            var unsupportedBatch = batchResults.Single(r => r.QuestionIds.Contains(item.Id));
            Assert.False(unsupportedBatch.Succeeded);
            Assert.Contains("do not support", unsupportedBatch.ErrorMessage);
            Assert.Empty(unsupportedBatch.Tables);
            var unsupported = await env.Analysis.RunAnalysisAsync(new(workspace.Id, q.Id, AnalysisMethodKind.DescriptiveSummary, [item.Id]));
            Assert.False(unsupported.Succeeded);
            Assert.Contains("do not support", unsupported.ErrorMessage);
        }
    }
}

public sealed class QuestionnaireResponseRuleTests
{
    [Fact]
    public void AuthoredLimitsRejectInvalidBoundsAndMalformedStructuredAnswersWithoutRewritingRawValues()
    {
        var consent = QuestionnaireClassification.Suggest("Do you consent to participate?");
        Assert.Equal(QuestionnaireFieldRole.ScreeningReview, consent.Role);
        Assert.True(consent.Confidence >= 0.9);
        var rules = new QuestionnaireItemDesign(Guid.NewGuid(), null, QuestionnaireItemOrigin.ResearcherCreated,
            MinimumSelections: 1, MaximumSelections: 2, MaximumTextLength: 10)
        { MinimumNumericValue = 0, MaximumNumericValue = 10, MinimumTextLength = 2, GridRows = ["A", "B"], GridColumns = ["Yes", "No"] };
        Assert.True(QuestionnaireResponseRules.IsOtherAnswer("Other: documented alternative", rules with { AllowOtherOption = true }));
        Assert.False(QuestionnaireResponseRules.IsOtherAnswer("Other: ", rules with { AllowOtherOption = true }));
        Assert.False(QuestionnaireResponseRules.IsOtherAnswer("Other: documented alternative", rules));
        Assert.NotNull(QuestionnaireResponseRules.Validate(QuestionnaireQuestionType.Numeric, "11", null, rules, []));
        Assert.NotNull(QuestionnaireResponseRules.Validate(QuestionnaireQuestionType.Numeric, "NaN", null, rules, []));
        Assert.Null(QuestionnaireResponseRules.Validate(QuestionnaireQuestionType.LongText, "Good", null, rules, []));
        Assert.NotNull(QuestionnaireResponseRules.Validate(QuestionnaireQuestionType.ShortText, "X", null, rules, []));
        Assert.NotNull(QuestionnaireResponseRules.Validate(QuestionnaireQuestionType.Checkboxes, "A; A", null, rules, ["A", "B"]));
        Assert.Null(QuestionnaireResponseRules.Validate(QuestionnaireQuestionType.Ranking, "B; A", null, rules, ["A", "B"]));
        Assert.NotNull(QuestionnaireResponseRules.Validate(QuestionnaireQuestionType.Ranking, "B; B", null, rules, ["A", "B"]));
        Assert.Null(QuestionnaireResponseRules.Validate(QuestionnaireQuestionType.MultipleChoiceGrid, "{\"A\":\"Yes\",\"B\":\"No\"}", null, rules, []));
        Assert.Null(QuestionnaireResponseRules.Validate(QuestionnaireQuestionType.CheckboxGrid, "{\"A\":[\"Yes\"],\"B\":[\"No\"]}", null, rules, []));
        Assert.NotNull(QuestionnaireResponseRules.Validate(QuestionnaireQuestionType.CheckboxGrid, "{\"A\":[\"Unknown\"],\"B\":[\"No\"]}", null, rules, []));
        Assert.NotNull(QuestionnaireResponseRules.Validate(QuestionnaireQuestionType.MultipleChoiceGrid, "{\"A\":\"Yes\"}", null, rules, []));
    }
}
