using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Tests.Analysis;

public sealed class QuestionnaireBulkParserTests
{
    [Fact]
    public void SectionMetadata_CannotAccidentallyModifyThePreviousSectionQuestion()
    {
        var result = QuestionnaireBulkParser.Parse("SECTION: First\nQ01. Original wording\nSECTION: Second\nTYPE: Numeric");
        Assert.False(result.CanApply);
        Assert.Equal(QuestionnaireQuestionType.OpenEndedText, Assert.Single(result.Questions).QuestionType);
        Assert.Contains(result.Issues, i => i.LineNumber == 4 && i.OriginalLine == "TYPE: Numeric");
    }

    [Fact]
    public void SpreadsheetOptionalCells_AllowBlanksAndRejectMissingFirstColumn()
    {
        Assert.True(QuestionnaireBulkParser.Parse("Q01\tDescribe experience\t\t").CanApply);
        var malformed = QuestionnaireBulkParser.Parse("\tDescribe experience\tNumeric");
        Assert.False(malformed.CanApply);
        Assert.Single(malformed.Issues);
        Assert.Empty(malformed.Questions);
    }

    [Fact]
    public void RepeatedMetadata_IsReportedInsteadOfSilentlyOverwritingTheFirstType()
    {
        var result = QuestionnaireBulkParser.Parse("Q01. How many?\nTYPE: Numeric\nTYPE: Date");
        Assert.False(result.CanApply);
        Assert.Equal(QuestionnaireQuestionType.Numeric, Assert.Single(result.Questions).QuestionType);
        Assert.Contains(result.Issues, i => i.LineNumber == 3);
    }
    [Fact]
    public void StructuredBlocks_PreserveSectionsTypesOptionsRequiredAndSeparateIdentities()
    {
        var result = QuestionnaireBulkParser.Parse("SECTION: Stakeholder experience\nQ01. What is your role?\nTYPE: Single Choice\nOPTIONS: Student | Lecturer | Administrator\nREQUIRED: true\nQ02. Describe your experience\nTYPE: Long Text");
        Assert.True(result.CanApply);
        Assert.Equal(2, result.Questions.Count);
        Assert.Equal("Q01", result.Questions[0].VariableCode);
        Assert.Equal("Stakeholder experience", result.Questions[0].SectionTitle);
        Assert.Equal(QuestionnaireQuestionType.SingleChoice, result.Questions[0].QuestionType);
        Assert.Equal(new[] { "Student", "Lecturer", "Administrator" }, result.Questions[0].OptionLabels);
        Assert.True(result.Questions[0].IsRequired);
        Assert.NotEqual(result.Questions[0].Id, result.Questions[1].Id);
    }

    [Fact]
    public void MalformedInput_RetainsOriginalLineNumbersAndBlocksAppend()
    {
        var result = QuestionnaireBulkParser.Parse("\nTYPE: Numeric\nQ01. How often?\nTYPE: Unsupported invention\nOPTIONS: Often | Often\nREQUIRED: maybe\nUNKNOWN: value");
        Assert.False(result.CanApply);
        Assert.Contains(result.Issues, i => i.LineNumber == 2 && i.OriginalLine == "TYPE: Numeric");
        Assert.Contains(result.Issues, i => i.LineNumber == 4);
        Assert.Contains(result.Issues, i => i.LineNumber == 5);
        Assert.Contains(result.Issues, i => i.LineNumber == 6);
        Assert.Contains(result.Issues, i => i.LineNumber == 7);
        Assert.Single(result.Questions);
    }

    [Fact]
    public void SpreadsheetRows_ValidateTypesAndChoiceOptions()
    {
        var valid = QuestionnaireBulkParser.Parse("Q01\tHow frequently?\tSingle Choice\tOften | Rarely\nQ02\tHow many?\tNumeric");
        Assert.True(valid.CanApply);
        Assert.Equal(QuestionnaireQuestionType.Numeric, valid.Questions[1].QuestionType);
        Assert.False(QuestionnaireBulkParser.Parse("Q01\tChoose one\tSingle Choice\tOnly one").CanApply);
        Assert.False(QuestionnaireBulkParser.Parse("Q01\tGrid\tCheckbox Grid\tA | B").CanApply);
    }

    [Fact]
    public void DuplicateWording_IsRetainedButDuplicateIdentifiersAreReported()
    {
        var repeated = QuestionnaireBulkParser.Parse("Describe your experience\nDescribe your experience");
        Assert.True(repeated.CanApply);
        Assert.Equal(2, repeated.Questions.Count);
        var bad = QuestionnaireBulkParser.Parse("Q01. First question\n\nQ01. Second question");
        Assert.False(bad.CanApply);
        Assert.Equal(new[] { 1, 3 }, bad.Issues.Select(i => i.LineNumber));
    }
}

public sealed partial class ResearchAnalysisAndChartsTests
{
    [Fact]
    public async Task PartB_BulkAppend_IsOfflineAtomicOnInvalidInputAndPreservesExistingIdentities()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950271", "Synthetic bulk authoring");
        var original = await env.Questionnaires.CreateAsync(workspace.Id, new("Stakeholder survey"));
        var created = await env.Questionnaires.BulkAddQuestionsAsync(workspace.Id, original.Id,
            "SECTION: Practices\nQ01. What is your role?\nTYPE: Single Choice\nOPTIONS: Student | Lecturer");
        var id = Assert.Single(created.Questions).Id;
        Assert.Empty(created.Respondents);
        await Assert.ThrowsAsync<ArgumentException>(() => env.Questionnaires.BulkAddQuestionsAsync(workspace.Id, original.Id,
            "Q02. Valid question\nTYPE: Unsupported"));
        await Assert.ThrowsAsync<ArgumentException>(() => env.Questionnaires.BulkAddQuestionsAsync(workspace.Id, original.Id, "Q01. Conflicting identifier"));
        var unchanged = await env.Questionnaires.GetByIdAsync(workspace.Id, original.Id);
        Assert.Equal(created.DatasetRevision, unchanged!.DatasetRevision);
        Assert.Equal(id, Assert.Single(unchanged.Questions).Id);
        var appended = await env.Questionnaires.BulkAddQuestionsAsync(workspace.Id, original.Id, "Describe your experience");
        Assert.Equal(2, appended.Questions.Count);
        Assert.Contains(appended.Questions, q => q.Id == id && q.Options.Count == 2);
        Assert.Equal(2, appended.Questions.Select(q => q.VariableCode).Distinct().Count());
    }
}
