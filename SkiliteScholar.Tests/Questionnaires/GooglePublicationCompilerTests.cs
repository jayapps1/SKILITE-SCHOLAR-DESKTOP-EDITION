using System.Text.Json;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Tests.Questionnaires;

public sealed partial class GooglePublicationCompilerTests
{
    private static readonly GooglePublicationOptions Options = new(RequireExplicitConsent: false,
        ConsentExceptionJustification: "Synthetic compatibility fixture only");

    [Theory]
    [InlineData(QuestionnaireQuestionType.Numeric, "NumericValidationUnavailable")]
    [InlineData(QuestionnaireQuestionType.Ranking, "RankingUnavailable")]
    public void UnsupportedMeasurementIsBlockedWithoutSubstitute(QuestionnaireQuestionType type, string code)
    {
        var (questionnaire, design) = Fixture(type);
        var result = Assess(questionnaire, design);
        Assert.False(result.CanPublish);
        Assert.Contains(result.Findings, f => f.Code == code && f.Severity == GoogleCompatibilitySeverity.Blocking);
        Assert.DoesNotContain(result.Items, i => i.QuestionId == questionnaire.Questions[0].Id);
    }

    [Fact]
    public void RequiredShortTextRetainsExactWordingAndType()
    {
        var (questionnaire, design) = Fixture(QuestionnaireQuestionType.ShortText);
        var result = Assess(questionnaire, design);
        Assert.True(result.CanPublish);
        var item = Assert.Single(result.Items);
        Assert.Equal(questionnaire.Questions[0].QuestionText, item.Title);
        using var body = JsonDocument.Parse(item.PayloadJson);
        var question = body.RootElement.GetProperty("questionItem").GetProperty("question");
        Assert.True(question.GetProperty("required").GetBoolean());
        Assert.False(question.GetProperty("textQuestion").GetProperty("paragraph").GetBoolean());
        Assert.Contains(result.Findings, f => f.Code == "GoogleAccess" && f.RequiresAcknowledgement);
    }

    [Fact]
    public void TextValidationCannotBeSilentlyLost()
    {
        var (questionnaire, design) = Fixture(QuestionnaireQuestionType.ShortText);
        design = design with { Items = [design.Items[0] with { MaximumTextLength = 40 }] };
        var result = Assess(questionnaire, design);
        Assert.False(result.CanPublish);
        Assert.Contains(result.Findings, f => f.Code == "ValidationUnavailable");
    }

    [Fact]
    public void ConfirmationBindsAccountRevisionAndExactContent()
    {
        var (questionnaire, design) = Fixture(QuestionnaireQuestionType.ShortText);
        var original = Assess(questionnaire, design);
        Assert.Equal(original.Fingerprint, Assess(questionnaire, design).Fingerprint);
        Assert.NotEqual(original.Fingerprint, GooglePublicationCompiler.Assess(questionnaire.WorkspaceId,
            questionnaire, design, Options, "other@example.invalid").Fingerprint);
        Assert.NotEqual(original.Fingerprint, Assess(questionnaire with { DatasetRevision = 2 }, design).Fingerprint);
        Assert.NotEqual(original.Fingerprint, Assess(questionnaire with
        { Questions = [questionnaire.Questions[0] with { QuestionText = "Amended wording" }] }, design).Fingerprint);
    }

    [Fact]
    public void RespondentAnswersNeverEnterPlanPreviewOrSnapshot()
    {
        var (questionnaire, design) = Fixture(QuestionnaireQuestionType.ShortText);
        const string privateAnswer = "PRIVATE-ANSWER-MUST-NOT-LEAVE-DATASET";
        questionnaire = questionnaire with { Respondents = [new(Guid.NewGuid(), "private-code", null, null,
            false, [new(Guid.NewGuid(), questionnaire.Questions[0].Id, privateAnswer, privateAnswer, false, null)],
            DateTime.UtcNow, DateTime.UtcNow, "external-synthetic-response")] };
        var result = Assess(questionnaire, design);
        var serialized = JsonSerializer.Serialize(result);
        Assert.DoesNotContain(privateAnswer, serialized);
        Assert.DoesNotContain("private-code", serialized);
        Assert.DoesNotContain("external-synthetic-response", serialized);
    }

    [Fact]
    public void ConsentAndSimulationAreExplicitReadinessDecisions()
    {
        var (questionnaire, design) = Fixture(QuestionnaireQuestionType.ShortText);
        var result = GooglePublicationCompiler.Assess(questionnaire.WorkspaceId,
            questionnaire with { IsSimulated = true }, design, new(), "synthetic@example.invalid");
        Assert.False(result.CanPublish);
        Assert.Contains(result.Findings, f => f.Code == "ConsentRequired");
        Assert.Contains(result.Findings, f => f.Code == "Simulation" && f.RequiresAcknowledgement);
    }

    private static GooglePublicationReadiness Assess(QuestionnaireDetailDto questionnaire, QuestionnaireInstrumentDesign design)
        => GooglePublicationCompiler.Assess(questionnaire.WorkspaceId, questionnaire, design, Options, "synthetic@example.invalid");

    [Fact]
    public void DuplicateMetadataIdentityReturnsBlockerWithoutChoosingAnArbitraryDefinition()
    {
        var (questionnaire, design) = Fixture(QuestionnaireQuestionType.ShortText);
        var result = Assess(questionnaire, design with { Items = [design.Items[0], design.Items[0]] });
        Assert.False(result.CanPublish);
        Assert.Empty(result.Items);
        Assert.Contains(result.Findings, f => f.Code == "AmbiguousIdentity");
    }

    [Fact]
    public void ClosingInstructionRequiresExplicitPlacementAcknowledgement()
    {
        var (questionnaire, design) = Fixture(QuestionnaireQuestionType.ShortText);
        design = design with { ClosingStatement = "Thank you for participating." };
        Assert.Contains(Assess(questionnaire, design).Findings, f => f.Code == "ClosingPlacement");
        var accepted = GooglePublicationCompiler.Assess(questionnaire.WorkspaceId, questionnaire, design,
            Options with { ClosingAsFinalInstruction = true }, "synthetic@example.invalid");
        Assert.Contains(accepted.Findings, f => f.Code == "ClosingBeforeSubmit" && f.RequiresAcknowledgement);
        Assert.Equal(design.ClosingStatement, accepted.Items.Last().Title);
    }

    private static (QuestionnaireDetailDto, QuestionnaireInstrumentDesign) Fixture(QuestionnaireQuestionType type)
    {
        var id = Guid.NewGuid();
        QuestionnaireQuestionDto question = new(id, null, "Q1", "Describe your experience with the service.",
            type, true, 0, null, null, null, null, null,
            type == QuestionnaireQuestionType.Ranking
                ? [new(Guid.NewGuid(), "First", null, 0), new(Guid.NewGuid(), "Second", null, 1)] : [], []);
        QuestionnaireDetailDto questionnaire = new(Guid.NewGuid(), Guid.NewGuid(), "Synthetic instrument", null,
            QuestionnaireStatus.Active, DatasetSourceType.ManualEntry, 1, null, null, null, false,
            [question], [], [], new(0, 1, 0, 0, 0, []), DateTime.UtcNow, DateTime.UtcNow)
        { InstrumentApproval = InstrumentApprovalState.Approved, TargetPopulation = "Synthetic population", ResearchPurpose = "Compatibility testing" };
        var design = QuestionnaireInstrumentDesign.Empty with { CollectionStage = "Pilot", Items = [new(id, null, QuestionnaireItemOrigin.ResearcherCreated)] };
        return (questionnaire, design);
    }
}
