using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Writer;

public sealed partial class Phase7B5DAcademicDocumentCompilationTests
{
    [Fact]
    public async Task PartB_ActualWriterPrompt_UsesApprovedStructureAndExcludesUnapprovedDraftsAndRawRows()
    {
        using var scope = new IsolatedStorageScope(); var h = await DsamsHarness.CreateAsync(scope);
        var questionnaires = h.Services.GetRequiredService<IQuestionnaireWorkbenchService>();
        var approved = await questionnaires.CreateAsync(h.WorkspaceId, new("APPROVED INSTRUMENT STRUCTURE SENTINEL"));
        var item = Guid.NewGuid();
        approved = await questionnaires.SaveQuestionsAsync(h.WorkspaceId, approved.Id,
            [new(item, "Experience", "Q01", "Approved current-practice wording", QuestionnaireQuestionType.OpenEndedText, false, 0, [])]);
        approved = await questionnaires.ConfigureStudyAsync(h.WorkspaceId, approved.Id, approved.DatasetRevision, "Synthetic stakeholders", "Baseline practices", true);
        approved = await questionnaires.SaveRespondentAsync(h.WorkspaceId, approved.Id,
            new(null, "PRIVATE SYNTHETIC ROW CODE", null, [new(item, "PRIVATE SYNTHETIC RESPONSE SENTINEL")]));
        await questionnaires.SetInstrumentApprovalAsync(h.WorkspaceId, approved.Id, approved.DatasetRevision, InstrumentApprovalState.Approved);
        var draft = await questionnaires.CreateAsync(h.WorkspaceId, new("UNAPPROVED INSTRUMENT DRAFT SENTINEL"));
        draft = await questionnaires.SaveQuestionsAsync(h.WorkspaceId, draft.Id,
            [new(Guid.NewGuid(), "Draft", "Q01", "UNAPPROVED DRAFT WORDING SENTINEL", QuestionnaireQuestionType.OpenEndedText, false, 0, [])]);
        await questionnaires.SetInstrumentApprovalAsync(h.WorkspaceId, draft.Id, draft.DatasetRevision, InstrumentApprovalState.RevisionRequired);
        var context = await h.Services.GetRequiredService<IResearchContextEngine>().BuildContextAsync(new(h.WorkspaceId,
            "Describe approved research instruments without inventing administration", IncludeAcademicRetrieval: false, IncludeActiveTemplate: false, IncludeResearchNotes: false));
        var prompt = h.Services.GetRequiredService<IResearchPromptBuilder>().BuildPrompt(context);
        var text = prompt.SystemPrompt + prompt.UserPrompt;
        Assert.Contains("APPROVED INSTRUMENT STRUCTURE SENTINEL", text);
        Assert.Contains("Approved current-practice wording", text);
        Assert.Contains("does not establish that this revision was administered", text);
        Assert.Contains(QuestionnaireClassification.SimulatedLabel, text);
        Assert.DoesNotContain("UNAPPROVED INSTRUMENT DRAFT SENTINEL", text);
        Assert.DoesNotContain("UNAPPROVED DRAFT WORDING SENTINEL", text);
        Assert.DoesNotContain("PRIVATE SYNTHETIC ROW CODE", text);
        Assert.DoesNotContain("PRIVATE SYNTHETIC RESPONSE SENTINEL", text);
        await using var db = scope.ContextFactory.CreateDbContext();
        Assert.Equal(0, await db.AiUsageRecords.CountAsync());
    }
    [Fact]
    public async Task PartB_AppendixInsertion_PreventsDuplicatesByStableIdentityAfterInstrumentRename()
    {
        using var scope = new IsolatedStorageScope(); var h = await DsamsHarness.CreateAsync(scope);
        var questionnaires = h.Services.GetRequiredService<IQuestionnaireWorkbenchService>();
        var reports = h.Services.GetRequiredService<IResearchAnalysisReportService>();
        var q = await questionnaires.CreateAsync(h.WorkspaceId, new("Synthetic appendix instrument"));
        q = await questionnaires.SaveQuestionsAsync(h.WorkspaceId, q.Id,
            [new(Guid.NewGuid(), "Practices", "Q01", "Describe current practices", QuestionnaireQuestionType.OpenEndedText, false, 0, [])]);
        q = await questionnaires.SetInstrumentApprovalAsync(h.WorkspaceId, q.Id, q.DatasetRevision, InstrumentApprovalState.Approved);
        var appendixId = Guid.NewGuid();
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var existing = await db.ResearchDocumentSections.SingleAsync(s => s.Id == h.Sec31Id);
            db.ResearchDocumentSections.Add(new ResearchDocumentSection { Id = appendixId, ResearchDocumentId = existing.ResearchDocumentId,
                Title = "Research instruments", DisplayNumber = "A", DisplayOrder = 10, Classification = SectionClassification.Appendix,
                CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        Assert.True((await reports.InsertQuestionnaireAppendixAsync(h.WorkspaceId, q.Id, appendixId)).Succeeded);
        await questionnaires.UpdateMetadataAsync(h.WorkspaceId, q.Id, "Renamed synthetic instrument", null);
        var repeated = await reports.InsertQuestionnaireAppendixAsync(h.WorkspaceId, q.Id, appendixId);
        Assert.False(repeated.Succeeded);
        Assert.Contains("already present", repeated.Message);
        var section = await h.DocSvc.GetSectionAsync(h.WorkspaceId, appendixId);
        Assert.Single(section!.Content!.Blocks, b => b.QuestionnaireInstrumentId == q.Id);
    }
}
