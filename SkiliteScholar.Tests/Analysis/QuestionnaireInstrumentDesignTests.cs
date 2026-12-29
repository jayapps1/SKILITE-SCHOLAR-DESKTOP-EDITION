using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    [Fact]
    public async Task PartB_AmendmentPreview_BindsExactContentAndPreservesResponseVersionAndUnrelatedInstrument()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950282", "Synthetic exact amendment impact");
        var objective = await SeedAlignmentPlan(env, workspace.Id);
        var q = await env.Questionnaires.CreateAsync(workspace.Id, new("Practices")); var id = Guid.NewGuid();
        q = await env.Questionnaires.SaveQuestionsAsync(workspace.Id, q.Id,
            [new(id, "Practices", "Q01", "Original practice wording", QuestionnaireQuestionType.OpenEndedText, true, 0, [])]);
        q = await env.Questionnaires.SaveQuestionMappingsAsync(workspace.Id, q.Id, id, new([objective], [], null));
        q = await env.Questionnaires.SaveRespondentAsync(workspace.Id, q.Id, new(null, "SYNTHETIC-IMPACT-ROW", null, [new(id, "Preserved answer")]));
        var other = await env.Questionnaires.CreateAsync(workspace.Id, new("Independent instrument"));
        var request = new AmendQuestionnaireStructureRequest(workspace.Id, q.Id, q.DatasetRevision,
            [new(id, "Practices", "Q01", "Reviewed amended practice wording", QuestionnaireQuestionType.OpenEndedText, true, 0, [])], "Documented corrective amendment", true);
        var preview = await env.Questionnaires.PreviewAmendmentAsync(request);
        Assert.Equal(1, preview.ResponseCount); Assert.Equal(1, preview.AffectedMappings); Assert.Equal(1, preview.ChangedExistingQuestions);
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Questionnaires.AmendStructureAsync(request));
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Questionnaires.AmendStructureAsync(request with
        { ImpactFingerprint = preview.Fingerprint, Questions = [request.Questions[0] with { QuestionText = "Unreviewed different wording" }] }));
        var amended = await env.Questionnaires.AmendStructureAsync(request with { ImpactFingerprint = preview.Fingerprint });
        Assert.Equal(QuestionnaireMappingStatus.RequiresReview, amended.Questions[0].MappingStatus);
        Assert.Equal("Preserved answer", amended.Respondents[0].Values[0].RawValue);
        Assert.Equal(other.DatasetRevision, (await env.Questionnaires.GetByIdAsync(workspace.Id, other.Id))!.DatasetRevision);
        var bulk = new AppendQuestionnaireBulkRequest(workspace.Id, q.Id, amended.DatasetRevision, "Q02. Additional practice question",
            "Practices", QuestionnaireQuestionType.OpenEndedText, "Documented additional item after collection", true);
        var bulkPreview = await env.Questionnaires.PreviewBulkAmendmentAsync(bulk);
        Assert.Equal(1, bulkPreview.AddedQuestions);
        var appended = await env.Questionnaires.AppendReviewedBulkAsync(bulk with { ImpactFingerprint = bulkPreview.Fingerprint });
        Assert.Equal(2, appended.Questions.Count); Assert.Equal(id, appended.Questions[0].Id);
        Assert.Equal("Preserved answer", appended.Respondents[0].Values[0].RawValue);
        await using var db = env.Scope.ContextFactory.CreateDbContext();
        Assert.NotNull(db.QuestionnaireRespondents.Single(r => r.QuestionnaireId == q.Id).InstrumentRevisionId);
    }
    [Fact]
    public async Task PartB_RestoreDraft_PreservesStableIdentityAndHistory_AndRefusesCollectedInstrumentRestoration()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950280", "Synthetic restoration");
        var q = await env.Questionnaires.CreateAsync(workspace.Id, new("Local draft history")); var item = Guid.NewGuid();
        q = await env.Questionnaires.SaveQuestionsAsync(workspace.Id, q.Id,
            [new(item, "Experience", "Q01", "Original question wording", QuestionnaireQuestionType.OpenEndedText, false, 0, [])]);
        var originalRevision = q.DatasetRevision;
        q = await env.Questionnaires.SaveQuestionsAsync(workspace.Id, q.Id,
            [new(item, "Experience", "Q01", "Revised question wording", QuestionnaireQuestionType.OpenEndedText, false, 0, [])]);
        var prior = (await env.Questionnaires.GetInstrumentHistoryAsync(workspace.Id, q.Id)).Single(r => r.RevisionNumber == originalRevision);
        var restored = await env.Questionnaires.RestoreInstrumentRevisionAsync(workspace.Id, q.Id, prior.Id, q.DatasetRevision, "Restore original wording for academic review");
        Assert.Equal(q.Id, restored.Id);
        Assert.Equal(item, Assert.Single(restored.Questions).Id);
        Assert.Equal("Original question wording", restored.Questions[0].QuestionText);
        Assert.Equal(InstrumentApprovalState.Draft, restored.InstrumentApproval);
        Assert.True(restored.DatasetRevision > q.DatasetRevision);
        var history = await env.Questionnaires.GetInstrumentHistoryAsync(workspace.Id, q.Id);
        Assert.Equal(prior.SnapshotJson, history.Single(r => r.Id == prior.Id).SnapshotJson);
        Assert.Contains(history, r => r.SnapshotJson.Contains("Revised question wording"));
        restored = await env.Questionnaires.SaveRespondentAsync(workspace.Id, q.Id, new(null, "SYNTHETIC-RESTORE-ROW", null, [new(item, "Preserved response")]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Questionnaires.RestoreInstrumentRevisionAsync(workspace.Id, q.Id, prior.Id, restored.DatasetRevision, "Unsafe collected-data restoration"));
        Assert.Equal("Preserved response", Assert.Single(Assert.Single((await env.Questionnaires.GetByIdAsync(workspace.Id, q.Id))!.Respondents).Values).RawValue);
    }
    [Fact]
    public async Task PartB_DesignHistoryApprovalAndConsentPreview_AreDurableAndRevisionGuarded()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950273", "Synthetic instrument history");
        var questionnaire = await env.Questionnaires.CreateAsync(workspace.Id, new("Participation survey"));
        var consentId = Guid.NewGuid(); var itemId = Guid.NewGuid();
        questionnaire = await env.Questionnaires.SaveQuestionsAsync(workspace.Id, questionnaire.Id,
        [new(consentId, "Consent", "Q01", "Do you consent to participate?", QuestionnaireQuestionType.YesNo, true, 0, ["Yes", "No"]),
         new(itemId, "Experience", "Q02", "Describe your experience", QuestionnaireQuestionType.OpenEndedText, false, 1, [])]);
        var first = new QuestionnaireDesignSection(Guid.NewGuid(), "Consent", "Read before continuing", 0);
        var second = new QuestionnaireDesignSection(Guid.NewGuid(), "Experience", null, 1);
        var design = QuestionnaireInstrumentDesign.Empty with
        {
            Introduction = "Synthetic study", ConsentWording = "Participation is voluntary", Sections = [first, second],
            Items = [new(consentId, first.Id, QuestionnaireItemOrigin.ResearcherCreated, IsConsent: true), new(itemId, second.Id, QuestionnaireItemOrigin.ResearcherCreated)],
            Branches = [new(consentId, "No", null, true)]
        };
        Assert.Empty(QuestionnaireBranching.Validate(questionnaire, design));
        Assert.Equal(new[] { first.Id }, QuestionnaireBranching.PreviewSections(design, new Dictionary<Guid, string> { [consentId] = "No" }));
        Assert.Equal(new[] { first.Id, second.Id }, QuestionnaireBranching.PreviewSections(design, new Dictionary<Guid, string> { [consentId] = "Yes" }));
        var declined = QuestionnaireBranching.Evaluate(questionnaire, design, new Dictionary<Guid, string> { [consentId] = "No" });
        Assert.Equal(new[] { itemId }, declined.DeliberatelySkippedQuestionIds);
        Assert.Empty(declined.MissingRequiredQuestionIds);
        var pendingConsent = QuestionnaireBranching.Evaluate(questionnaire, design, new Dictionary<Guid, string>());
        Assert.Equal(new[] { consentId }, pendingConsent.MissingRequiredQuestionIds);
        Assert.Empty(pendingConsent.DeliberatelySkippedQuestionIds);
        Assert.Equal(new[] { itemId }, pendingConsent.PendingQuestionIds);
        var saved = await env.Questionnaires.SaveInstrumentDesignAsync(workspace.Id, questionnaire.Id, questionnaire.DatasetRevision, design, "Initial authoring design");
        Assert.Equal(design.Introduction, (await env.Questionnaires.GetInstrumentDesignAsync(workspace.Id, questionnaire.Id)).Introduction);
        var approved = await env.Questionnaires.SetInstrumentApprovalAsync(workspace.Id, questionnaire.Id, saved.DatasetRevision, InstrumentApprovalState.Approved);
        Assert.Equal(InstrumentApprovalState.Approved, approved.InstrumentApproval);
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Questionnaires.SetInstrumentApprovalAsync(workspace.Id, questionnaire.Id, saved.DatasetRevision, InstrumentApprovalState.ReadyForCollection));
        var history = await env.Questionnaires.GetInstrumentHistoryAsync(workspace.Id, questionnaire.Id);
        Assert.Equal(3, history.Count);
        Assert.Contains(history, h => h.SnapshotJson.Contains("Participation is voluntary"));
        var backward = design with { Branches = [new(consentId, "Yes", first.Id)] };
        Assert.Contains(QuestionnaireBranching.Validate(approved, backward), f => f.Reason.Contains("Circular"));
        var closing = new QuestionnaireDesignSection(Guid.NewGuid(), "Closing", null, 2);
        var unreachableBypass = design with { Sections = [first, second, closing],
            Branches = [new(consentId, "No", null, true), new(consentId, "Yes", closing.Id)] };
        Assert.Contains(QuestionnaireBranching.Validate(approved, unreachableBypass), finding =>
            finding.Reason.Contains("unreachable") && finding.Section == second.Title);
        var missing = design with { Branches = [new(consentId, "Maybe", Guid.NewGuid())] };
        var missingIssues = QuestionnaireBranching.Validate(approved, missing);
        Assert.Equal(3, missingIssues.Count);
        Assert.Contains(missingIssues, f => f.Reason.Contains("Consent has no refusal exit"));
        var unreachable = design with { Branches = [new(consentId, "No", null, true), new(consentId, "Yes", null, true)] };
        Assert.Contains(QuestionnaireBranching.Validate(approved, unreachable), f => f.Reason.Contains("unreachable"));
        Assert.Empty(approved.Respondents);
    }

    [Fact]
    public async Task PartB_ResponseHistoryPinsOriginalStructure_AndBlocksDestructiveRemoval()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950274", "Synthetic response preservation");
        var q = await env.Questionnaires.CreateAsync(workspace.Id, new("Existing practices"));
        var id = Guid.NewGuid();
        q = await env.Questionnaires.SaveQuestionsAsync(workspace.Id, q.Id,
            [new(id, "Practices", "Q01", "Describe current practices", QuestionnaireQuestionType.OpenEndedText, true, 0, [])]);
        q = await env.Questionnaires.SaveRespondentAsync(workspace.Id, q.Id, new(null, "SYNTHETIC-ROW", null, [new(id, "Synthetic answer sentinel")]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Questionnaires.SaveQuestionsAsync(workspace.Id, q.Id, []));
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Questionnaires.SaveInstrumentDesignAsync(workspace.Id, q.Id, q.DatasetRevision, QuestionnaireInstrumentDesign.Empty, "Amendment without impact"));
        q = await env.Questionnaires.SaveInstrumentDesignAsync(workspace.Id, q.Id, q.DatasetRevision,
            QuestionnaireInstrumentDesign.Empty with { Introduction = "Amended instructions" }, "Documented instruction amendment", true);
        Assert.Equal("Synthetic answer sentinel", Assert.Single(Assert.Single(q.Respondents).Values).RawValue);
        var history = await env.Questionnaires.GetInstrumentHistoryAsync(workspace.Id, q.Id);
        Assert.All(history, h => Assert.DoesNotContain("Synthetic answer sentinel", h.SnapshotJson));
        Assert.All(history, h => Assert.DoesNotContain("SYNTHETIC-ROW", h.SnapshotJson));
    }
}
