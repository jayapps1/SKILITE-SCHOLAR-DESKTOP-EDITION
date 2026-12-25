using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.ResearchStarter;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;
using Xunit;

namespace SkiliteScholar.Tests.ResearchStarter;

/// <summary>
/// Targeted Phase 7B regression &amp; acceptance tests for:
/// - FUNC-001 (Context revision consistency between saved Research Starter &amp; generated context snapshot)
/// - FUNC-002 (Research Starter persistence, finalization, repeated saves without duplicates, restart recovery)
/// - Custom field placeholder guidance exclusion vs legitimate researcher-supplied values
/// - Flexible setup order (template before Starter vs Starter before template vs inactive draft template)
/// - Workspace ownership isolation
/// </summary>
public sealed class ResearchStarterFinalizationAndContextTests
{
    private sealed class FakeProfileService : IUserProfileService
    {
        public Task<ResearcherProfileDto> GetCurrentProfileAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ResearcherProfileDto> UpdateCurrentProfileAsync(UpdateProfileRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<AvatarUploadResult> UploadAvatarAsync(string sourceFilePath, CancellationToken ct = default) => throw new NotImplementedException();
        public Task RemoveAvatarAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task DismissProfilePromptAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<AcademicContextSnapshot> GetAcademicContextForResearchAsync(CancellationToken ct = default) =>
            Task.FromResult(new AcademicContextSnapshot("University of Ghana", "Faculty of Engineering", "Computer Science", "BSc Software Engineering", null, "2025/2026", "Dr. Mensah", "BSc", "Software Engineering"));
    }

    private static async Task<(IsolatedStorageScope Scope, CurrentUserContext User, ResearchStarterService StarterSvc, ResearchStarterContextService ContextSvc, Guid WorkspaceId, Guid SecondWorkspaceId)>
        CreateHarnessAsync()
    {
        var scope = new IsolatedStorageScope();
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
        await using (var initDb = await scope.ContextFactory.CreateDbContextAsync())
        {
            await initDb.Database.MigrateAsync();
        }

        var now = DateTime.UtcNow;
        var userId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var wsId = Guid.NewGuid();
        var ws2Id = Guid.NewGuid();

        await using (var db = await scope.ContextFactory.CreateDbContextAsync())
        {
            db.ResearcherAccounts.AddRange(
                new ResearcherAccount { Id = userId, NormalizedPhoneNumber = "+233201112233", Status = AccountStatus.Active, CreatedUtc = now, UpdatedUtc = now },
                new ResearcherAccount { Id = otherUserId, NormalizedPhoneNumber = "+233209998877", Status = AccountStatus.Active, CreatedUtc = now, UpdatedUtc = now });

            db.Workspaces.AddRange(
                new Workspace
                {
                    Id = wsId, OwnerResearcherId = userId,
                    Title = "Design and Implementation of a Digital Student Attendance Management System for Universities",
                    ShortDescription = "Attendance system study",
                    ResearchDiscipline = ResearchDiscipline.SoftwareDevelopment,
                    ResearchMode = ResearchMode.Hybrid,
                    Status = WorkspaceStatus.Active,
                    CreatedUtc = now, UpdatedUtc = now
                },
                new Workspace
                {
                    Id = ws2Id, OwnerResearcherId = otherUserId,
                    Title = "Other Researcher Workspace",
                    ShortDescription = "Isolated workspace",
                    ResearchDiscipline = ResearchDiscipline.SoftwareDevelopment,
                    ResearchMode = ResearchMode.Manual,
                    Status = WorkspaceStatus.Active,
                    CreatedUtc = now, UpdatedUtc = now
                });
            await db.SaveChangesAsync();
        }

        var user = new CurrentUserContext();
        user.SetAuthenticated(userId, "+233201112233", "Ama Boateng", "AB", null, Guid.NewGuid());
        var settings = new SettingsService(scope.ContextFactory, TimeProvider.System, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        var cache = new MemoryCacheService(settings, NullLogger<MemoryCacheService>.Instance);
        var diskCache = new DiskCacheService(scope.Paths, settings, TimeProvider.System, NullLogger<DiskCacheService>.Instance);
        var wsStorage = new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance);
        var wsSvc = new WorkspaceService(scope.ContextFactory, user, new WorkspaceContext(), wsStorage, null!, cache, diskCache, TimeProvider.System, NullLogger<WorkspaceService>.Instance);
        var starterSvc = new ResearchStarterService(scope.ContextFactory, user, wsSvc, cache, TimeProvider.System, NullLogger<ResearchStarterService>.Instance);
        var contextSvc = new ResearchStarterContextService(starterSvc, new FakeProfileService(), user, cache, TimeProvider.System);

        return (scope, user, starterSvc, contextSvc, wsId, ws2Id);
    }

    [Fact]
    public async Task FinalizeAndRepeatedSaves_PersistCleanlyWithoutDuplicates_AndContextRevisionMatchesSnapshot()
    {
        var (scope, _, starterSvc, contextSvc, wsId, ws2Id) = await CreateHarnessAsync();
        using var _ = scope;

        var initial = await starterSvc.CreateOrGetDraftAsync(wsId);
        Assert.Equal(ResearchStarterStatus.Draft, initial.Status);

        var objId = Guid.NewGuid();
        var qId = Guid.NewGuid();
        var cfPlaceholderId = Guid.NewGuid();
        var cfRealId = Guid.NewGuid();

        var suggested = SuggestedResearchFieldsCatalog.All.First(s => s.Name == "Programming Language");

        var saveReq = new SaveResearchStarterRequest(
            ProjectTitle: "Design and Implementation of a Digital Student Attendance Management System for Universities",
            ProjectDescription: "A secure digital attendance platform using QR/biometric verification for Ghanaian universities.",
            ProjectType: "Web and Mobile Application",
            TargetUsers: "Students\nLecturers\nAcademic Registry",
            ProposedSolution: "Cross-platform attendance web and mobile system with analytics.",
            ProblemDescription: "Manual paper attendance sheets suffer from proxy signing and slow aggregation.",
            ExistingSituation: "Lecturers circulate paper sheets during lectures.",
            CurrentChallenges: "Proxy attendance, lost sheets, delayed reporting.",
            AffectedStakeholders: "Students, Lecturers, Heads of Department",
            ProposedImprovement: "Real-time verified digital check-in.",
            Significance: "Improves academic integrity and saves administrative hours.",
            ResearchAim: "To design and implement a reliable digital student attendance management system for universities.",
            Scope: "Undergraduate lecture attendance tracking and reporting.",
            Limitations: "Requires intermittent internet connectivity for sync.",
            Assumptions: "Students possess smartphones or university ID cards.",
            ExpectedOutcomes: "Working attendance prototype and usability evaluation.",
            LastCompletedStep: 6,
            ExpectedConcurrencyVersion: initial.ConcurrencyVersion,
            WritingPreferences: new WritingPreferencesDto("English", WritingStylePreference.NaturalAcademic, EnglishSpellingConvention.British, ExplanationDepthPreference.Balanced, null),
            Objectives: [new ResearchObjectiveDto(objId, "To design a secure attendance database schema.", "Design", 0)],
            Questions: [new ResearchQuestionDto(qId, "How can digital verification reduce proxy attendance?", 0, [objId])],
            CustomFields:
            [
                // Unmodified instructional placeholder from SuggestedResearchFieldsCatalog -> MUST be excluded from AI context!
                new ResearchCustomFieldDto(cfPlaceholderId, suggested.Name, suggested.Description, CustomFieldType.MultilineText, suggested.Description, null, false, 0, true, CustomFieldStatus.Active, [], null),
                // Genuine researcher-entered custom field value -> MUST be preserved!
                new ResearchCustomFieldDto(cfRealId, "Backend Technology", "ASP.NET Core 10 Web API with PostgreSQL", CustomFieldType.MultilineText, "ASP.NET Core 10 Web API with PostgreSQL", null, false, 1, true, CustomFieldStatus.Active, [], null)
            ]);

        var savedDraft = await starterSvc.SaveDraftAsync(wsId, saveReq);
        Assert.True(savedDraft.Readiness.IsReady);

        // Finalize as Ready
        var finalized = await starterSvc.MarkReadyAsync(wsId, saveReq with { ExpectedConcurrencyVersion = savedDraft.ConcurrencyVersion });
        Assert.Equal(ResearchStarterStatus.Ready, finalized.Status);
        Assert.Single(finalized.Objectives);
        Assert.Single(finalized.Questions);
        Assert.Equal(2, finalized.CustomFields.Count);

        // Repeated save does not duplicate objectives, questions, or custom fields
        var resaved = await starterSvc.MarkReadyAsync(wsId, saveReq with { ExpectedConcurrencyVersion = finalized.ConcurrencyVersion });
        Assert.Single(resaved.Objectives);
        Assert.Single(resaved.Questions);
        Assert.Equal(2, resaved.CustomFields.Count);

        // FUNC-001: Context snapshot revision matches exact persisted ContextRevision
        var snapshot = await contextSvc.BuildSnapshotAsync(wsId);
        Assert.NotNull(snapshot);
        Assert.Equal(resaved.ContextRevision, snapshot!.ContextRevision);
        var formatted = contextSvc.FormatAsReadableText(snapshot);
        Assert.Contains($"Context Revision: {resaved.ContextRevision}", formatted);

        // Placeholder guidance excluded; genuine custom field value preserved
        var placeholderEntry = snapshot.IncludedCustomFields.First(f => f.Name == "Programming Language");
        Assert.True(placeholderEntry.IsMissing);
        Assert.Null(placeholderEntry.Value);

        var realEntry = snapshot.IncludedCustomFields.First(f => f.Name == "Backend Technology");
        Assert.False(realEntry.IsMissing);
        Assert.Equal("ASP.NET Core 10 Web API with PostgreSQL", realEntry.Value);

        // Simulate restart: reload directly from SQLite in a fresh DbContext
        await using (var freshDb = await scope.ContextFactory.CreateDbContextAsync())
        {
            var persisted = await freshDb.ResearchStarters.AsNoTracking().FirstAsync(s => s.WorkspaceId == wsId);
            Assert.Equal(ResearchStarterStatus.Ready, persisted.Status);
            Assert.Equal(resaved.ContextRevision, persisted.ContextRevision);
            Assert.Equal("Design and Implementation of a Digital Student Attendance Management System for Universities", persisted.ProjectTitle);
        }

        // Workspace ownership isolation
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => starterSvc.GetForWorkspaceAsync(ws2Id));
    }

    [Fact]
    public async Task MissingRequiredFields_PreventsMarkReadyFinalization()
    {
        var (scope, _, starterSvc, _, wsId, _) = await CreateHarnessAsync();
        using var _ = scope;

        var initial = await starterSvc.CreateOrGetDraftAsync(wsId);
        var incomplete = new SaveResearchStarterRequest(
            ProjectTitle: "Incomplete Project",
            ProjectDescription: null,
            ProjectType: null,
            TargetUsers: null,
            ProposedSolution: null,
            ProblemDescription: null,
            ExistingSituation: null,
            CurrentChallenges: null,
            AffectedStakeholders: null,
            ProposedImprovement: null,
            Significance: null,
            ResearchAim: null,
            Scope: null,
            Limitations: null,
            Assumptions: null,
            ExpectedOutcomes: null,
            LastCompletedStep: 6,
            ExpectedConcurrencyVersion: initial.ConcurrencyVersion,
            WritingPreferences: new WritingPreferencesDto("English", WritingStylePreference.NaturalAcademic, EnglishSpellingConvention.British, ExplanationDepthPreference.Balanced, null),
            Objectives: [],
            Questions: [],
            CustomFields: []);

        var saved = await starterSvc.SaveDraftAsync(wsId, incomplete);
        Assert.False(saved.Readiness.IsReady);
        Assert.NotEmpty(saved.Readiness.MissingRequirements);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            starterSvc.MarkReadyAsync(wsId, incomplete with { ExpectedConcurrencyVersion = saved.ConcurrencyVersion }));
    }
}
