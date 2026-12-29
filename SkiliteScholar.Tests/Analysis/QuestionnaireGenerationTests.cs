using System.Text.Json;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Infrastructure.Questionnaires;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    [Fact]
    public async Task PartB_TargetedGeneration_SendsOnlySelectedItemAndRejectsForeignTargetsBeforeProviderUse()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950281", "Synthetic targeted generation");
        var objective = await SeedAlignmentPlan(env, workspace.Id);
        var q = await env.Questionnaires.CreateAsync(workspace.Id, new("Existing local instrument"));
        var selected = Guid.NewGuid(); var unrelated = Guid.NewGuid();
        q = await env.Questionnaires.SaveQuestionsAsync(workspace.Id, q.Id,
            [new(selected, "Practices", "Q01", "Selected wording sentinel", QuestionnaireQuestionType.OpenEndedText, false, 0, []),
             new(unrelated, "Other", "Q02", "UNRELATED WORDING MUST NOT BE TRANSMITTED", QuestionnaireQuestionType.OpenEndedText, false, 1, [])]);
        var alignment = Alignment(env); var review = await alignment.ReviewAsync(workspace.Id);
        var ai = new PlanningAi { Payload = JsonSerializer.Serialize(new GeneratedQuestionnaireDraft("", "", "", "",
            [new("Q01", "Alternative wording for the selected practice item", QuestionnaireQuestionType.OpenEndedText, "Practices", false, [], [objective], [], "practices", "Thematic review", "Draft wording only")])) };
        var service = new QuestionnaireDraftGenerationService(alignment, env.Questionnaires, ai, env.Scope.ContextFactory);
        var request = new QuestionnaireGenerationRequest(workspace.Id, review.Input.Fingerprint, "Existing local instrument", "Stakeholders", "Practices", "Baseline", 1,
            "English", "Improve one item", QuestionnaireGenerationOperation.AlternativeWording, ExistingQuestionnaireId: q.Id, SelectedQuestionId: selected,
            ExternalTransmissionApproved: true) { ExpectedInstrumentRevision = q.DatasetRevision };
        var generated = await service.GenerateAsync(request);
        Assert.Single(generated.Items);
        Assert.Contains("Selected wording sentinel", ai.LastPrompt);
        Assert.DoesNotContain("UNRELATED WORDING MUST NOT BE TRANSMITTED", ai.LastPrompt);
        Assert.Equal("Selected wording sentinel", (await env.Questionnaires.GetByIdAsync(workspace.Id, q.Id))!.Questions.Single(i => i.Id == selected).QuestionText);
        ai.Payload = JsonSerializer.Serialize(new GeneratedQuestionnaireDraft("", "", "", "",
            [new GeneratedQuestionnaireItem("Q03", "Rate each service", QuestionnaireQuestionType.MultipleChoiceGrid, "Practices", true, [],
                [objective], [], "service", "Structured review; scalar analysis unavailable", "Proposed section item")
                { GridRows = ["Availability", "Accessibility"], GridColumns = ["Good", "Poor"] }]));
        var section = await service.GenerateAsync(request with { Operation = QuestionnaireGenerationOperation.Section,
            SelectedQuestionId = null, SectionTitle = "Practices" });
        Assert.Equal(new[] { "Availability", "Accessibility" }, section.Items.Single().GridRows);
        Assert.DoesNotContain("UNRELATED WORDING MUST NOT BE TRANSMITTED", ai.LastPrompt);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GenerateAsync(request with { SelectedQuestionId = Guid.NewGuid() }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GenerateAsync(request with { Operation = QuestionnaireGenerationOperation.ResponseOptions }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GenerateAsync(request with { Operation = QuestionnaireGenerationOperation.Section, SelectedQuestionId = null }));
        Assert.Equal(2, ai.Calls);
    }
    [Fact]
    public async Task PartB_MockedGeneration_ValidatesReferencesDeduplicatesPreviewAndExcludesResponseValues()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950275", "Synthetic generation");
        var objective = await SeedAlignmentPlan(env, workspace.Id);
        var alignment = Alignment(env);
        var current = await alignment.ReviewAsync(workspace.Id);
        var item = new GeneratedQuestionnaireItem("Q01", "Describe existing practice challenges", QuestionnaireQuestionType.OpenEndedText,
            "Practices", false, [], [objective], [], "practices", "Thematic review", "Supports the investigation objective");
        var ai = new PlanningAi { Payload = JsonSerializer.Serialize(new GeneratedQuestionnaireDraft("Introduction", "Instructions", "Voluntary consent", "Thank you", [item])) };
        var service = new QuestionnaireDraftGenerationService(alignment, env.Questionnaires, ai, env.Scope.ContextFactory);
        var request = new QuestionnaireGenerationRequest(workspace.Id, current.Input.Fingerprint, "Stakeholder survey", "Students", "Requirements",
            "Baseline", 1, "English", "Plain language", ExternalTransmissionApproved: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GenerateAsync(request with { ExternalTransmissionApproved = false }));
        Assert.Equal(0, ai.Calls);
        var drafts = await Task.WhenAll(service.GenerateAsync(request), service.GenerateAsync(request));
        Assert.Equal(1, ai.Calls);
        service = new QuestionnaireDraftGenerationService(alignment, env.Questionnaires, ai, env.Scope.ContextFactory);
        await service.GenerateAsync(request);
        Assert.Equal(1, ai.Calls);
        Assert.All(drafts, d => Assert.Equal(objective, Assert.Single(d.Items).ObjectiveIds.Single()));
        Assert.DoesNotContain("ResearcherId", ai.LastPrompt);
        Assert.DoesNotContain("Respondents", ai.LastPrompt);
        Assert.Empty(await env.Questionnaires.ListAsync(workspace.Id));
        ai.Payload = JsonSerializer.Serialize(new GeneratedQuestionnaireDraft("", "", "", "", [item with { ObjectiveIds = [Guid.NewGuid()] }]));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GenerateAsync(request with { Title = "Different instrument" }));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GenerateAsync(request with { Title = "Cancelled instrument" }, cancellation.Token));
    }

    [Fact]
    public async Task PartB_AtomicAuthoredCreation_UsesCanonicalStoreWithoutResponsesAndRejectsMalformedDraft()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950276", "Synthetic authoring");
        var id = Guid.NewGuid();
        var draft = new CreateAuthoredQuestionnaireRequest("Customer experience", null, "Customers", "Baseline assessment",
            QuestionnaireInstrumentDesign.Empty, [new(id, "Experience", "Q01", "Describe your recent service experience", QuestionnaireQuestionType.OpenEndedText, false, 0, [])]);
        var created = await env.Questionnaires.CreateAuthoredAsync(workspace.Id, draft);
        Assert.Equal(id, Assert.Single(created.Questions).Id);
        Assert.Empty(created.Respondents);
        Assert.Equal("Customers", created.TargetPopulation);
        Assert.Equal(InstrumentApprovalState.Draft, created.InstrumentApproval);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => env.Questionnaires.CreateAuthoredAsync(workspace.Id, draft));
        await Assert.ThrowsAsync<ArgumentException>(() => env.Questionnaires.CreateAuthoredAsync(workspace.Id,
            draft with { Questions = [draft.Questions[0] with { Id = Guid.NewGuid(), QuestionType = QuestionnaireQuestionType.SingleChoice }] }));
        Assert.Single(await env.Questionnaires.ListAsync(workspace.Id));
    }
}
