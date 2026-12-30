using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Infrastructure.ResearchStarter;

namespace SkiliteScholar.Tests.ResearchStarter;

public sealed partial class ResearchStarterTests
{
    [Theory]
    [InlineData(ResearchDocumentType.ResearchProposal)]
    [InlineData(ResearchDocumentType.ResearchReport)]
    [InlineData(ResearchDocumentType.Thesis)]
    public void AcademicTemplateProvidesEditableMethodsWithoutMandatorySoftwareOrSurveySections(ResearchDocumentType type)
    {
        var first = BuiltInAcademicTemplateFactory.CreateWorkspaceCopy(Guid.NewGuid(), DateTime.UtcNow, type);
        var second = BuiltInAcademicTemplateFactory.CreateWorkspaceCopy(Guid.NewGuid(), DateTime.UtcNow, type);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Contains(first.Sections, s => s.Classification == SectionClassification.Methodology);
        Assert.DoesNotContain(first.Sections, s => s.Classification is SectionClassification.SystemArchitecture or SectionClassification.DatabaseDesign or SectionClassification.Implementation or SectionClassification.Testing);
        Assert.DoesNotContain(first.Sections, s => s.Title.Contains("survey", StringComparison.OrdinalIgnoreCase));
        Assert.All(first.Sections, s => Assert.DoesNotContain(second.Sections, other => other.Id == s.Id));
        if (ResearchDocumentTypeMetadata.IsProposal(type)) Assert.DoesNotContain(first.Sections, s => s.Classification == SectionClassification.Results);
    }

    [Fact]
    public async Task ProtectedDisciplineChangeRequiresImpactApprovalAndRetainsPriorPlan()
    {
        using var h = new StarterHarness(); await h.RegisterAndSignInAsync("0546000083");
        var ws = await h.Workspaces.CreateAsync(new("Synthetic protected plan", null, ResearchMode.Manual));
        var draft = await h.Starters.CreateOrGetDraftAsync(ws.Id);
        var objective = new ResearchObjectiveDto(Guid.NewGuid(), "Understand documented learning experiences", null, 0);
        var request = new SaveResearchStarterRequest(draft.ProjectTitle, "Research description", "Documentary study", null, null,
            "Documented problem description", null, null, null, null, null, "Investigate learning experiences", null, null, null, null,
            1, draft.ConcurrencyVersion, WritingPreferencesDto.Default, [objective], [], []);
        var saved = await h.Starters.SaveDraftAsync(ws.Id, request);
        var relationship = Guid.NewGuid();
        await using (var db = h.Scope.ContextFactory.CreateDbContext())
        {
            db.ResearchAlignmentEntries.Add(new ResearchAlignmentEntry { Id = relationship, WorkspaceId = ws.Id, ResearcherId = ws.OwnerResearcherId,
                Kind = AlignmentComponentKind.Evidence, SourceId = objective.Id, Text = "Documentary evidence requirement", Status = AlignmentReviewStatus.Approved,
                DetailsJson = System.Text.Json.JsonSerializer.Serialize(new AlignmentSuggestion(AlignmentComponentKind.Evidence,
                    "Documentary evidence requirement", "Researcher approved evidence plan", SourceId: objective.Id)), DecisionKey = Guid.NewGuid().ToString() });
            await db.SaveChangesAsync();
        }
        var change = request with { ExpectedConcurrencyVersion = saved.ConcurrencyVersion, WorkspaceDiscipline = ResearchDiscipline.Education };
        await Assert.ThrowsAsync<ResearchStarterConcurrencyException>(() => h.Starters.SaveDraftAsync(ws.Id, change));
        Assert.Equal(ResearchDiscipline.SoftwareDevelopment, (await h.Workspaces.GetByIdAsync(ws.Id))!.ResearchDiscipline);
        var alignment = new ResearchAlignmentService(h.Scope.ContextFactory, h.CurrentUser, h.Workspaces, h.MemoryCache, h.Clock);
        var impact = await alignment.PreviewImpactAsync(ws.Id, saved.Id);
        var amended = await h.Starters.SaveDraftAsync(ws.Id, change with { ApproveAlignmentAmendment = true, AlignmentImpactFingerprint = impact.Fingerprint });
        Assert.Equal(objective.Id, Assert.Single(amended.Objectives).Id);
        await using var reopened = h.Scope.ContextFactory.CreateDbContext();
        Assert.Equal(AlignmentReviewStatus.RequiresReview, (await reopened.ResearchAlignmentEntries.SingleAsync(e => e.Id == relationship)).Status);
        Assert.Contains(await reopened.ResearchAlignmentRevisions.ToListAsync(), r => r.SnapshotJson.Contains("SoftwareDevelopment", StringComparison.Ordinal)
            || r.SnapshotJson.Contains("ResearchDiscipline", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EveryDisciplinePersistsAndReachesLocalResearchContext()
    {
        using var h = new StarterHarness();
        await h.RegisterAndSignInAsync("0546000081");
        foreach (var discipline in Enum.GetValues<ResearchDiscipline>())
        {
            var workspace = await h.Workspaces.CreateAsync(new("Synthetic general research", null, ResearchMode.Manual,
                ResearchDocumentType.ResearchReport, discipline));
            var draft = await h.Starters.CreateOrGetDraftAsync(workspace.Id);
            Assert.Equal(discipline, draft.WorkspaceDiscipline);
            var snapshot = await h.Contexts.BuildSnapshotAsync(workspace.Id);
            Assert.Equal(discipline, snapshot!.WorkspaceDiscipline);
            Assert.Equal(ResearchDisciplineMetadata.GetDisplayName(discipline), snapshot.ResearchDiscipline);
            await using var db = h.Scope.ContextFactory.CreateDbContext();
            Assert.Equal(discipline, (await db.Workspaces.SingleAsync(w => w.Id == workspace.Id)).ResearchDiscipline);
        }
    }

    [Fact]
    public async Task ExplicitDisciplineAmendmentRevisesContextAndPreservesLegacyComponents()
    {
        using var h = new StarterHarness();
        await h.RegisterAndSignInAsync("0546000082");
        var workspace = await h.Workspaces.CreateAsync(new("Synthetic longitudinal research", null, ResearchMode.Manual));
        var draft = await h.Starters.CreateOrGetDraftAsync(workspace.Id);
        Assert.Equal(ResearchDiscipline.SoftwareDevelopment, draft.WorkspaceDiscipline);
        var objective = new ResearchObjectiveDto(Guid.NewGuid(), "Understand the documented learning experience", null, 0);
        var request = new SaveResearchStarterRequest(draft.ProjectTitle, "Researcher supplied description", "Documentary study", null, null,
            "Researcher supplied problem description", null, null, null, null, null, "Understand documented experience",
            null, null, null, null, 1, draft.ConcurrencyVersion, WritingPreferencesDto.Default, [objective], [], []);
        var saved = await h.Starters.SaveDraftAsync(workspace.Id, request);
        var before = await h.Contexts.BuildSnapshotAsync(workspace.Id);
        var amended = await h.Starters.SaveDraftAsync(workspace.Id, request with
        { ExpectedConcurrencyVersion = saved.ConcurrencyVersion, WorkspaceDiscipline = ResearchDiscipline.Education });
        var after = await h.Contexts.BuildSnapshotAsync(workspace.Id);
        Assert.Equal(saved.Id, amended.Id);
        Assert.Equal(objective.Id, Assert.Single(amended.Objectives).Id);
        Assert.Equal(objective.Statement, amended.Objectives[0].Statement);
        Assert.True(after!.ContextRevision > before!.ContextRevision);
        Assert.Equal(ResearchDiscipline.Education, after.WorkspaceDiscipline);
        Assert.DoesNotContain(after.MissingInformationWarnings, warning => warning.Contains("software", StringComparison.OrdinalIgnoreCase));
        var legacyOmission = await h.Starters.SaveDraftAsync(workspace.Id, request with { ExpectedConcurrencyVersion = amended.ConcurrencyVersion });
        Assert.Equal(ResearchDiscipline.Education, legacyOmission.WorkspaceDiscipline);
    }

    [Theory]
    [InlineData(ResearchDiscipline.Education)]
    [InlineData(ResearchDiscipline.Agriculture)]
    [InlineData(ResearchDiscipline.Business)]
    [InlineData(ResearchDiscipline.GeneralAcademicResearch)]
    public void IncidentalTechnicalFieldsDoNotOverrideExplicitNonSoftwareDiscipline(ResearchDiscipline discipline)
    {
        Assert.False(ResearchDecisionGovernor.IsSoftwareEngineeringProject("Qualitative study", "Spreadsheet used for coding",
            discipline: discipline));
        Assert.True(ResearchDecisionGovernor.IsSoftwareEngineeringProject("Desktop application", "WPF",
            discipline: ResearchDiscipline.SoftwareDevelopment));
        Assert.False(ResearchDecisionGovernor.IsSoftwareEngineeringProject("Documentary study",
            discipline: ResearchDiscipline.ComputerScience));
    }
}
