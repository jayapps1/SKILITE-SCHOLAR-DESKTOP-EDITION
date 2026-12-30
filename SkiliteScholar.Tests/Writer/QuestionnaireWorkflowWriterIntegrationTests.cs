using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Writer;

public sealed partial class Phase7B5DAcademicDocumentCompilationTests
{
    [Fact]
    public async Task D2A_RealWriterReceivesOnlyCurrentApprovedValuesAndExplicitExclusionUsesOneOriginalGenerationRequest()
    {
        using var scope = new IsolatedStorageScope(); var h = await DsamsHarness.CreateAsync(scope);
        await SetResearchSection(scope, h.Sec13Id, SectionClassification.Results, "Results of the study");
        var workbench = h.Services.GetRequiredService<IQuestionnaireWorkbenchService>();
        var workflow = h.Services.GetRequiredService<IQuestionnaireWorkflowService>();
        var q = await workbench.CreateAsync(h.WorkspaceId, new("Synthetic support distribution"));
        var item = Guid.NewGuid(); var pendingItem = Guid.NewGuid();
        q = await workbench.SaveQuestionsAsync(h.WorkspaceId, q.Id,
            [new(item, null, "CHANNEL", "Support channel", QuestionnaireQuestionType.SingleChoice, false, 0, ["D2A_APPROVED_CHANNEL", "Alternative"]),
             new(pendingItem, null, "PENDING", "Pending measure", QuestionnaireQuestionType.SingleChoice, false, 1, ["D2A_UNAPPROVED_VALUE", "Other"])]);
        q = await workbench.BulkSaveRespondentsAsync(h.WorkspaceId, q.Id,
            [new(null, "SYN-A", null, [new(item, "D2A_APPROVED_CHANNEL"), new(pendingItem, "D2A_UNAPPROVED_VALUE")]),
             new(null, "SYN-B", null, [new(item, "D2A_APPROVED_CHANNEL"), new(pendingItem, "Other")])]);
        var saved = await workflow.AnalyseEntireQuestionnaireAsync(new(h.WorkspaceId, q.Id));
        var engine = h.Services.GetRequiredService<IResearchContextEngine>();
        var request = new BuildResearchContextRequest(h.WorkspaceId, "Describe actual saved results", IncludeAcademicRetrieval: false,
            IncludeResearchStarter: false, IncludeActiveTemplate: false, IncludeResearchNotes: false, WriterDocumentSectionId: h.Sec13Id);
        Assert.Empty((await engine.BuildContextAsync(request)).StatisticalFindingSummaries!);
        var finding = Assert.Single(saved.Findings, f => f.QuestionId == item);
        await workflow.ReviewFindingsAsync(new(h.WorkspaceId, q.Id, saved.Id, saved.ReviewFingerprint,
            [new(finding.Id, QuestionnaireFindingDecisionKind.Approve)], true));
        var context = await engine.BuildContextAsync(request);
        var included = Assert.Single(context.StatisticalFindingSummaries!);
        Assert.Equal(finding.Id, included.RunId); Assert.Contains("Frequency=2", included.EvidenceSummary);
        Assert.Contains("D2A_APPROVED_CHANNEL", included.EvidenceSummary);
        Assert.DoesNotContain("D2A_UNAPPROVED_VALUE", included.EvidenceSummary);
        var fake = new ComponentGenerationFake("Two responses selected the documented channel. These descriptive counts do not establish causality.");
        var writer = ActivatorUtilities.CreateInstance<SectionAiDraftService>(h.Services, fake);
        var preview = await writer.GenerateDraftPreviewAsync(ComponentGenerationRequest(h, h.Sec13Id));
        Assert.True(preview.Succeeded, preview.ErrorMessage); Assert.Equal(1, fake.Calls);
        Assert.Contains("D2A_APPROVED_CHANNEL", fake.LastPrompt); Assert.DoesNotContain("D2A_UNAPPROVED_VALUE", fake.LastPrompt);
        var excluded = await writer.GenerateDraftPreviewAsync(ComponentGenerationRequest(h, h.Sec13Id) with { IncludeApprovedQuestionnaireFindings = false });
        Assert.True(excluded.Succeeded, excluded.ErrorMessage); Assert.Equal(2, fake.Calls);
        Assert.DoesNotContain("D2A_APPROVED_CHANNEL", fake.LastPrompt);
        var small = await engine.BuildContextAsync(request with { MaxInputTokenBudget = 1 });
        Assert.Empty(small.StatisticalFindingSummaries!); Assert.True(small.WasTrimmedForBudget);
        Assert.Contains(small.ExcludedContextNotes, n => n.Contains("complete approved finding"));
        Assert.Equal(finding.Id, Assert.Single((await workflow.LoadLatestAnalysisAsync(h.WorkspaceId, q.Id))!.Findings, f => f.IsApproved).Id);
        await workbench.SaveRespondentAsync(h.WorkspaceId, q.Id, new(null, "SYN-C", null, [new(item, "Alternative")]));
        Assert.Empty((await engine.BuildContextAsync(request)).StatisticalFindingSummaries!);
        await using var db = scope.ContextFactory.CreateDbContext(); Assert.Empty(await db.AiUsageRecords.ToListAsync());
    }

    [Fact]
    public async Task D2A_ApprovedWholeWorkflowFindingInsertionUsesStoredTablesChartsAndProvenanceWithoutReplacingManuscript()
    {
        using var scope = new IsolatedStorageScope(); var h = await DsamsHarness.CreateAsync(scope);
        var workbench = h.Services.GetRequiredService<IQuestionnaireWorkbenchService>();
        var workflow = h.Services.GetRequiredService<IQuestionnaireWorkflowService>();
        var q = await workbench.CreateAsync(h.WorkspaceId, new("Synthetic independent instrument")); var item = Guid.NewGuid();
        q = await workbench.SaveQuestionsAsync(h.WorkspaceId, q.Id,
            [new(item, null, "CHANNEL", "Preferred support channel", QuestionnaireQuestionType.SingleChoice, false, 0, ["Library", "Training"])]);
        await workbench.BulkSaveRespondentsAsync(h.WorkspaceId, q.Id,
            [new(null, "SYN-A", null, [new(item, "Library")]), new(null, "SYN-B", null, [new(item, "Training")])]);
        var saved = await workflow.AnalyseEntireQuestionnaireAsync(new(h.WorkspaceId, q.Id)); var finding = Assert.Single(saved.Findings);
        await workflow.ReviewFindingsAsync(new(h.WorkspaceId, q.Id, saved.Id, saved.ReviewFingerprint,
            [new(finding.Id, QuestionnaireFindingDecisionKind.Approve, "Reviewed descriptive distribution only.")], true));
        var original = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec31Id))!.PlainTextSnapshot;
        var report = h.Services.GetRequiredService<IResearchAnalysisReportService>();
        Assert.False((await report.InsertSavedAnalysisRunIntoReportAsync(h.WorkspaceId, Guid.NewGuid(), finding.Id, true, true, true)).Succeeded);
        var inserted = await report.InsertSavedAnalysisRunIntoReportAsync(h.WorkspaceId, h.Sec31Id, finding.Id, true, true, true);
        Assert.True(inserted.Succeeded, inserted.Message);
        var section = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec31Id))!;
        Assert.Contains(original, section.PlainTextSnapshot); Assert.Contains("Library", section.PlainTextSnapshot);
        Assert.Contains(section.Content!.Blocks, b => b.AnalysisRunId == finding.Id);
        Assert.Contains("Reviewed descriptive distribution only.", section.PlainTextSnapshot);
        Assert.Equal(finding.Result.Tables[0].Rows, (await workflow.LoadLatestAnalysisAsync(h.WorkspaceId, q.Id))!.Findings[0].Result.Tables[0].Rows);
        await using var db = scope.ContextFactory.CreateDbContext(); Assert.Empty(await db.AiUsageRecords.ToListAsync());
    }
}
