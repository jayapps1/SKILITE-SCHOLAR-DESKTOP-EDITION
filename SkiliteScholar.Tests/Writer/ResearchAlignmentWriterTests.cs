using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Writer;

public sealed partial class Phase7B5DAcademicDocumentCompilationTests
{
    [Fact]
    public async Task Alignment_T17_T24_T33_T34_T41_ApprovedPlansReachWriterAndIntegrityWithoutPaidCallsOrManuscriptChanges()
    {
        using var scope = new IsolatedStorageScope(); var h = await DsamsHarness.CreateAsync(scope);
        var service = h.Services.GetRequiredService<IResearchAlignmentService>();
        var engine = h.Services.GetRequiredService<IResearchContextEngine>();
        var request = new BuildResearchContextRequest(h.WorkspaceId, "Review research planning", IncludeAcademicRetrieval: false, IncludeActiveTemplate: false, IncludeResearchNotes: false);
        var initial = await service.ReviewAsync(h.WorkspaceId);
        var plan = new InstrumentPlan("Interview guide", "Documented stakeholder group", "Explore experiences", "Before data analysis", [], [], ["Experiences"], "Proposed interview protocol, not completed work.");
        var proposal = await service.ProposeInstrumentAsync(h.WorkspaceId, initial.Input.Fingerprint, plan);
        var pending = await engine.BuildContextAsync(request);
        Assert.Empty(pending.ApprovedAlignmentContext!);
        await service.DecideAsync(new(h.WorkspaceId, proposal.Id, proposal.Version, initial.Input.Fingerprint, AlignmentReviewStatus.Approved));
        var accepted = await engine.BuildContextAsync(request);
        Assert.Contains("Interview guide", accepted.ApprovedAlignmentContext);
        var prompt = h.Services.GetRequiredService<IResearchPromptBuilder>().BuildPrompt(accepted);
        Assert.Contains("not completed", prompt.UserPrompt + prompt.SystemPrompt);
        var second = await service.ProposeInstrumentAsync(h.WorkspaceId, initial.Input.Fingerprint, plan with { InstrumentType = "REJECTED SENTINEL" });
        await service.DecideAsync(new(h.WorkspaceId, second.Id, second.Version, initial.Input.Fingerprint, AlignmentReviewStatus.Rejected));
        Assert.DoesNotContain("REJECTED SENTINEL", (await engine.BuildContextAsync(request)).ApprovedAlignmentContext);
        var review = await h.Services.GetRequiredService<IManuscriptReviewService>().RunOfflineReviewAsync(h.WorkspaceId);
        Assert.Contains(review.Findings, f => f.Category == "Research Alignment");
        await using var db = scope.ContextFactory.CreateDbContext(); Assert.Equal(0, await db.AiUsageRecords.CountAsync());
        Assert.All(await db.ResearchDocumentSections.Where(s => s.ResearchDocumentId == (db.ResearchDocuments.Single(d => d.WorkspaceId == h.WorkspaceId).Id)).ToListAsync(), s => Assert.True(string.IsNullOrEmpty(s.PlainTextSnapshot)));
    }
}
