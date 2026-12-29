using System.Text.Json.Nodes;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Infrastructure.Questionnaires;

namespace SkiliteScholar.Tests.Questionnaires;

public sealed partial class GooglePublicationCompilerTests
{
    [Theory]
    [InlineData(QuestionnaireQuestionType.SingleChoice, "RADIO")]
    [InlineData(QuestionnaireQuestionType.Checkboxes, "CHECKBOX")]
    [InlineData(QuestionnaireQuestionType.Dropdown, "DROP_DOWN")]
    [InlineData(QuestionnaireQuestionType.AgreementScale, "RADIO")]
    public void ChoiceKindsPreserveExactOrderingAndRequiredStatus(QuestionnaireQuestionType type, string externalType)
    {
        var (q, design) = Fixture(type);
        var labels = new[] { "Strongly agree", "Undecided", "Strongly disagree" };
        q = q with { Questions = [q.Questions[0] with { Options = labels.Select((label, i) => new QuestionnaireQuestionOptionDto(Guid.NewGuid(), label, i + 1, i)).ToArray(), ScaleMin = 1, ScaleMax = 3 }] };
        var plan = Assess(q, design);
        Assert.True(plan.CanPublish);
        var item = JsonNode.Parse(Assert.Single(plan.Items).PayloadJson)!;
        var question = item["questionItem"]!["question"]!;
        Assert.True(question["required"]!.GetValue<bool>());
        Assert.Equal(externalType, question["choiceQuestion"]!["type"]!.GetValue<string>());
        Assert.Equal(labels, question["choiceQuestion"]!["options"]!.AsArray().Select(o => o!["value"]!.GetValue<string>()));
        if (QuestionnaireQuestionTypes.AnalysisType(type) == QuestionnaireQuestionType.LikertScale)
            Assert.Contains(plan.Findings, f => f.Code.StartsWith("OrderedScale:", StringComparison.Ordinal) && f.RequiresAcknowledgement);
    }

    [Theory]
    [InlineData(QuestionnaireQuestionType.ShortText, false)]
    [InlineData(QuestionnaireQuestionType.LongText, true)]
    public void TextLengthPresentationIsFaithful(QuestionnaireQuestionType type, bool paragraph)
    {
        var (q, design) = Fixture(type);
        var node = JsonNode.Parse(Assert.Single(Assess(q, design).Items).PayloadJson)!;
        Assert.Equal(paragraph, node["questionItem"]!["question"]!["textQuestion"]!["paragraph"]!.GetValue<bool>());
    }

    [Fact]
    public void DateRetainsYearWithoutInventingTimeCollection()
    {
        var (q, design) = Fixture(QuestionnaireQuestionType.Date);
        var node = JsonNode.Parse(Assert.Single(Assess(q, design).Items).PayloadJson)!;
        var date = node["questionItem"]!["question"]!["dateQuestion"]!;
        Assert.True(date["includeYear"]!.GetValue<bool>());
        Assert.False(date["includeTime"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData(QuestionnaireQuestionType.MultipleChoiceGrid, "RADIO")]
    [InlineData(QuestionnaireQuestionType.CheckboxGrid, "CHECKBOX")]
    public void GridRetainsRowsColumnsAndPerRowRequiredFlags(QuestionnaireQuestionType type, string externalType)
    {
        var (q, design) = Fixture(type);
        design = design with { Items = [design.Items[0] with { GridRows = ["Accessibility", "Clarity"], GridColumns = ["Good", "Needs improvement"] }] };
        var plan = Assess(q, design);
        Assert.True(plan.CanPublish, string.Join("; ", plan.Findings.Select(f => f.Message)));
        var group = JsonNode.Parse(Assert.Single(plan.Items).PayloadJson)!["questionGroupItem"]!;
        Assert.Equal(new[] { "Accessibility", "Clarity" }, group["questions"]!.AsArray().Select(row => row!["rowQuestion"]!["title"]!.GetValue<string>()));
        Assert.All(group["questions"]!.AsArray(), row => Assert.True(row!["required"]!.GetValue<bool>()));
        Assert.Equal(externalType, group["grid"]!["columns"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void DuplicateOptionsDraftApprovalAndUnreviewedConsentAreBlocking()
    {
        var (q, design) = Fixture(QuestionnaireQuestionType.SingleChoice);
        q = q with { InstrumentApproval = InstrumentApprovalState.Draft,
            Questions = [q.Questions[0] with { Options = [new(Guid.NewGuid(), "Same", null, 0), new(Guid.NewGuid(), "Same", null, 1)] }] };
        var plan = Assess(q, design);
        Assert.False(plan.CanPublish);
        Assert.Contains(plan.Findings, f => f.Code == "ApprovalRequired");
        Assert.Contains(plan.Findings, f => f.Code == "ChoiceOptions");
    }

    [Fact]
    public void ConsentRoutesUseVerifiedGoogleSectionIdsAndRefusalSubmitsWithoutResearchAnswers()
    {
        var (q, design) = Fixture(QuestionnaireQuestionType.ShortText);
        var consentId = Guid.NewGuid(); var gateSection = Guid.NewGuid(); var researchSection = Guid.NewGuid();
        var consent = q.Questions[0] with { Id = consentId, VariableCode = "Consent", QuestionText = "Do you consent to participate?",
            QuestionType = QuestionnaireQuestionType.YesNo, FieldRole = QuestionnaireFieldRole.ScreeningReview,
            Options = [new(Guid.NewGuid(), "Yes", null, 0), new(Guid.NewGuid(), "No", null, 1)] };
        q = q with { Questions = [consent, q.Questions[0] with { DisplayOrder = 1 }] };
        design = design with { Sections = [new(gateSection, "Participation decision", null, 0), new(researchSection, "Service experience", "Answer only if you agree to participate.", 1)],
            Items = [new(consentId, gateSection, QuestionnaireItemOrigin.ResearcherCreated, IsConsent: true), design.Items[0] with { SectionId = researchSection }],
            Branches = [new(consentId, "Yes", researchSection), new(consentId, "No", null, true)] };
        var plan = GooglePublicationCompiler.Assess(q.WorkspaceId, q, design, new(), "synthetic@example.invalid");
        Assert.True(plan.CanPublish, string.Join("; ", plan.Findings.Select(f => f.Message)));
        var invalidRouting = design with { Branches = [new(consentId, "Yes", gateSection), new(consentId, "No", null, true)] };
        var blocked = GooglePublicationCompiler.Assess(q.WorkspaceId, q, invalidRouting, new(), "synthetic@example.invalid");
        Assert.False(blocked.CanPublish);
        Assert.Contains(blocked.Findings, f => f.Severity == GoogleCompatibilitySeverity.Blocking && f.Code.StartsWith("LocalValidation:", StringComparison.Ordinal));
        var form = FakeReadback(plan);
        var routes = GooglePublicationDocument.RoutingBatch(plan, form);
        foreach (var request in routes["requests"]!.AsArray())
        {
            var update = request!["updateItem"]!;
            form["items"]![update["location"]!["index"]!.GetValue<int>()] = update["item"]!.DeepClone();
        }
        var mapping = GooglePublicationDocument.Verify(plan, form, true, new());
        Assert.Equal(2, mapping.Count);
        var choice = form["items"]![1]!["questionItem"]!["question"]!["choiceQuestion"]!;
        Assert.Equal("assigned-item-2", choice["options"]![0]!["goToSectionId"]!.GetValue<string>());
        Assert.Equal("SUBMIT_FORM", choice["options"]![1]!["goToAction"]!.GetValue<string>());
        Assert.DoesNotContain(researchSection.ToString(), choice.ToJsonString());
        form["items"]![3]!["title"] = "Externally changed wording";
        Assert.Throws<InvalidOperationException>(() => GooglePublicationDocument.Verify(plan, form, true));
    }

    private static JsonObject FakeReadback(GooglePublicationReadiness plan)
    {
        var items = new JsonArray();
        foreach (var (entry, index) in plan.Items.Select((item, i) => (item, i)))
        {
            var item = JsonNode.Parse(entry.PayloadJson)!.AsObject(); item["title"] = entry.Title;
            if (entry.Description is not null) item["description"] = entry.Description;
            item["itemId"] = "assigned-item-" + index;
            if (item["questionItem"]?["question"] is JsonObject question) question["questionId"] = "assigned-question-" + index;
            items.Add(item);
        }
        return new() { ["info"] = new JsonObject { ["title"] = GooglePublicationDocument.Title(plan), ["description"] = GooglePublicationDocument.Description(plan) },
            ["settings"] = new JsonObject { ["emailCollectionType"] = "DO_NOT_COLLECT" }, ["revisionId"] = "opaque-revision", ["items"] = items };
    }
}
