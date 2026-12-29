using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Tests.ResearchStarter;

public sealed class ResearchAlignmentPlannerTests
{
    private static ResearchAlignmentInput Input(params AlignmentComponent[] components) => new(Guid.NewGuid(), Guid.NewGuid(), "test", 1,
        "Customer satisfaction research", "Understand documented stakeholder experiences", "Documented scope", "Business", false, components);

    [Fact]
    public void T01_T07_T24_T42_T44_T45_TopicFirstAndNoQuestionnaires_ProposalsNeverClaimCompletion()
    {
        var input = Input();
        var proposals = LocalResearchAlignmentPlanner.Recommend(input, ResearchPlanningTask.CompletePlan);
        Assert.Contains(proposals, p => p.Kind == AlignmentComponentKind.Aim);
        Assert.Contains(proposals, p => p.Kind == AlignmentComponentKind.Methodology);
        Assert.DoesNotContain(proposals, p => p.Kind == AlignmentComponentKind.Questionnaire);
        Assert.All(LocalResearchAlignmentPlanner.Audit(input), i => Assert.NotEqual("Blocking error", i.Severity));
        Assert.DoesNotContain(proposals, p => p.Text.Contains("participants completed", StringComparison.OrdinalIgnoreCase));
    }
    [Fact]
    public void T02_T03_T08_ObjectiveAndQuestionStartingPoints_PreserveSourceIdentity()
    {
        var objective = new AlignmentComponent(Guid.NewGuid(), AlignmentComponentKind.Objective, "Investigate customer satisfaction");
        var question = Assert.Single(LocalResearchAlignmentPlanner.Recommend(Input(objective), ResearchPlanningTask.Questions));
        Assert.Equal(objective.Id, question.SourceId); Assert.Contains(objective.Id, question.RelatedIds!);
        var q = new AlignmentComponent(Guid.NewGuid(), AlignmentComponentKind.Question, "What factors affect service quality?");
        Assert.Equal(q.Id, Assert.Single(LocalResearchAlignmentPlanner.Recommend(Input(q), ResearchPlanningTask.Objectives)).SourceId);
    }
    [Fact]
    public void T04_T05_T19_T23_T36_QuestionnaireFirst_GroupsConstructsAndLabelsRetrospectiveProposals()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var components = Enumerable.Range(0, 35).Select(i => new AlignmentComponent(Guid.NewGuid(), AlignmentComponentKind.Item,
            i % 2 == 0 ? "Existing practice discrepancies" : "Required features", i < 20 ? a : b)).ToArray();
        var input = Input(components) with { DataCollectionStarted = true };
        var proposals = LocalResearchAlignmentPlanner.Recommend(input, ResearchPlanningTask.Questionnaires);
        Assert.InRange(proposals.Count(p => p.Kind == AlignmentComponentKind.Question), 1, 6);
        Assert.InRange(proposals.Count(p => p.Kind == AlignmentComponentKind.Objective), 1, 6);
        Assert.All(proposals, p => Assert.Contains("Retrospective exploratory", p.Explanation));
    }
    [Fact]
    public void T11_T12_T22_UsabilityAndDiscrepancies_AreRelatedButPreUseEvidenceRequiresReview()
    {
        Assert.True(LocalResearchAlignmentPlanner.Related("Investigate challenges in attendance management", "Discrepancies between actual and recorded attendance"));
        Assert.True(LocalResearchAlignmentPlanner.Related("Evaluate platform usability", "How easy was your first transaction?"));
        var q = Guid.NewGuid(); var o = Guid.NewGuid();
        var input = Input(new(o, AlignmentComponentKind.Objective, "Evaluate platform usability"),
            new(q, AlignmentComponentKind.Questionnaire, "Preferences", Purpose: "Pre-implementation requirements"),
            new(Guid.NewGuid(), AlignmentComponentKind.Item, "How easy was your first transaction?", q));
        var link = Assert.Single(LocalResearchAlignmentPlanner.Recommend(input, ResearchPlanningTask.CheckAlignment), p => p.Kind == AlignmentComponentKind.Relationship);
        Assert.Equal(AlignmentConfidence.ContextRequired, link.Confidence); Assert.Contains("cannot establish", link.Explanation);
    }
    [Theory]
    [InlineData("Design a bridge prototype", "Design specifications")]
    [InlineData("Implement a processing pipeline", "Implementation records")]
    [InlineData("Review literature on soil productivity", "Document analysis")]
    [InlineData("Explore qualitative lived experiences", "Interview guide")]
    [InlineData("Compare experimental treatments", "Experimental protocol")]
    [InlineData("Observe classroom behaviour", "Observation protocol")]
    public void T20_T21_T44_T45_EvidenceUsesResearchPurpose_WithoutForcedSurveys(string objective, string type)
    {
        var input = Input(new AlignmentComponent(Guid.NewGuid(), AlignmentComponentKind.Objective, objective));
        var proposals = LocalResearchAlignmentPlanner.Recommend(input, ResearchPlanningTask.Instruments);
        var instrument = Assert.Single(proposals, p => p.Kind == AlignmentComponentKind.Instrument);
        Assert.Contains(type, instrument.Instrument!.InstrumentType); Assert.Contains("not an approved finding", instrument.Instrument.Limitations);
    }
    [Fact]
    public void T12_T22_UnknownAdministrationStageRequiresReview_ExplicitPreUseIsAConflictForPostUseEvidence()
    {
        var objective = Guid.NewGuid(); var questionnaire = Guid.NewGuid(); var item = Guid.NewGuid();
        var input = Input(new(objective, AlignmentComponentKind.Objective, "Evaluate platform usability"),
            new(questionnaire, AlignmentComponentKind.Questionnaire, "Usability instrument"),
            new(item, AlignmentComponentKind.Item, "How easy was the first transaction?", questionnaire, RelatedIds: [objective]));
        var unknown = LocalResearchAlignmentPlanner.Audit(input);
        Assert.Contains(unknown, i => i.Severity == "Review required" && i.ComponentId == objective);
        Assert.DoesNotContain(unknown, i => i.Severity == "Serious inconsistency");
        var preUse = input with { Components = input.Components.Select(c => c.Id == questionnaire ? c with { Purpose = "Pre-implementation preferences" } : c).ToArray() };
        Assert.Contains(LocalResearchAlignmentPlanner.Audit(preUse), i => i.Severity == "Serious inconsistency" && i.ComponentId == objective);
    }
    [Fact]
    public void T06_T10_T43_AuditDuplicatesAndUnlinkedQuestions_UsesStableIdsWithoutChapterNumbers()
    {
        var a = new AlignmentComponent(Guid.NewGuid(), AlignmentComponentKind.Objective, "Investigate customer needs.");
        var b = a with { Id = Guid.NewGuid(), Text = "Investigate customer needs!" };
        var q = new AlignmentComponent(Guid.NewGuid(), AlignmentComponentKind.Question, "What needs exist?", RelatedIds: []);
        var input = Input(a, b, q, new(Guid.NewGuid(), AlignmentComponentKind.Section, "Custom Field Observations"));
        Assert.Equal(LocalResearchAlignmentPlanner.Audit(input).Count, LocalResearchAlignmentPlanner.Audit(input with { Components = input.Components.Reverse().ToArray() }).Count);
        Assert.Contains(LocalResearchAlignmentPlanner.Audit(input), i => i.ComponentId == q.Id);
        Assert.Contains(LocalResearchAlignmentPlanner.Audit(input), i => i.Message.Contains("Duplicate"));
    }
}
