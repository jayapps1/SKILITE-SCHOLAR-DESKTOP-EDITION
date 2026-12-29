using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Tests.Questionnaires;

public sealed partial class GoogleFormsSheetsAndTeamMergeTests
{
    [Fact]
    public async Task CompetingDifferentPublicationIntentsPassingPreflightStillProduceOnlyOneExternalForm()
    {
        using var h = new Phase2Harness(); var (q, options) = await CreatePublishableAsync(h, "0549900081");
        // Retain a genuine saved instrument snapshot from a rejected independent intent.
        // This removes the instrument-history unique key as an accidental race guard;
        // competing external claims must be arbitrated by the publication claim itself.
        var google = new PublicationGoogle { DenyFormCreate = true };
        var seedService = PublishingService(h, google); var seedOptions = options with { CollectRespondentEmail = true };
        Assert.False((await seedService.PublishAsync(PublishRequest(await seedService.AssessPublicationAsync(q.WorkspaceId, q.Id, seedOptions), seedOptions))).Succeeded);
        google.DenyFormCreate = false;
        var barrier = new PublicationClaimBarrier();
        var dbOptions = new DbContextOptionsBuilder<ScholarDbContext>(ScholarDatabase.CreateOptions(h.Scope.Paths.DatabaseFilePath)).AddInterceptors(barrier).Options;
        var factory = new PublicationClaimFactory(dbOptions); var service = PublishingService(h, google, factory);
        var alternate = options with { AcceptResponses = false };
        var first = PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options), options);
        var second = PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, alternate), alternate);
        var results = await Task.WhenAll(Capture(first), Capture(second));
        Assert.Equal(2, barrier.Claims);
        Assert.Single(results, r => r?.Succeeded == true); Assert.Equal(1, google.Creates);
        await using var db = await h.Scope.ContextFactory.CreateDbContextAsync();
        Assert.Equal(1, await db.GoogleQuestionnairePublications.CountAsync(p => p.PublicationState == GooglePublicationState.Published));
        Assert.Equal(2, await db.GoogleQuestionnairePublications.CountAsync()); // The rejected intent remains auditable.
        async Task<GooglePublicationOutcome?> Capture(PublishGoogleQuestionnaireRequest request)
        {
            try { return await service.PublishAsync(request); }
            catch (InvalidOperationException) { return null; }
        }
    }

    [Fact]
    public async Task SeparateFormResolutionRetainsHistoricalRowsWithoutPoolingThemIntoCurrentCollection()
    {
        using var h = new Phase2Harness(); var (q, options) = await CreatePublishableAsync(h, "0549900082");
        var google = new PublicationGoogle(); var service = PublishingService(h, google);
        var original = await service.PublishAsync(PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options), options));
        Assert.True(original.Succeeded);
        google.Responses.Add(google.Response("response-one", "Original historical answer"));
        Assert.True((await service.SynchronizeAsync(new(q.WorkspaceId, original.Publication!.Id, Guid.NewGuid(), true))).Succeeded);
        google.ChangeExternalQuestion("Unreviewed external meaning change");
        Assert.False((await service.SynchronizeAsync(new(q.WorkspaceId, original.Publication.Id, Guid.NewGuid(), true))).Succeeded);
        var separate = await service.PublishAsync(PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options), options));
        Assert.True(separate.Succeeded, separate.Message); Assert.NotEqual(original.Publication.FormId, separate.Publication!.FormId);
        var context = Assert.Single(await h.Questionnaires.BuildContextSummariesAsync(q.WorkspaceId));
        Assert.Equal(0, context.CurrentPublicationResponseCount); Assert.Equal(1, context.OtherOrLocalSourceResponseCount);
        var old = (await service.ListPublicationsAsync(q.WorkspaceId, q.Id)).Single(p => p.Id == original.Publication.Id);
        var closed = await service.SetCollectionOpenAsync(q.WorkspaceId, old.Id, old.Version, false, true);
        Assert.True(closed.Succeeded, closed.Message);
        var comparison = Assert.Single(await service.ListCollectionConflictsAsync(q.WorkspaceId, old.Id));
        var resolved = await service.ResolveCollectionConflictAsync(new(q.WorkspaceId, comparison.Id, comparison.PublicationVersion, comparison.LocalRevision,
            GoogleConflictResolution.RetainHistoryAndUseSeparatePublication, true, "Retain the closed original source and use the independently reviewed form without automatic respondent pooling.", separate.Publication.Id));
        Assert.True(resolved.Succeeded, resolved.Message); Assert.Equal(GooglePublicationState.Disconnected, resolved.Publication!.Publication);
        google.Responses.Clear(); google.Responses.Add(google.Response("response-one", "New collection answer", "2026-12-29T14:00:00Z"));
        var synced = await service.SynchronizeAsync(new(q.WorkspaceId, separate.Publication.Id, Guid.NewGuid(), true));
        Assert.True(synced.Succeeded, synced.Message); Assert.Equal(1, synced.Reconciliation.AvailableForAnalysis);
        await using var db = await h.Scope.ContextFactory.CreateDbContextAsync();
        var rows = await db.QuestionnaireRespondents.Include(r => r.Values).ToListAsync();
        Assert.Equal(2, rows.Count);
        var historical = rows.Single(r => r.ExternalSourceResourceId == original.Publication.FormId);
        Assert.Equal(QuestionnaireParticipationState.HistoricalCollectionReviewRequired, historical.ParticipationState);
        Assert.Equal("Original historical answer", historical.Values.Single().RawValue);
        Assert.False(QuestionnaireClassification.Eligible(await db.ResearchQuestionnaires.Include(i => i.Questions).SingleAsync(), historical, true));
    }

    private sealed class PublicationClaimFactory(DbContextOptions<ScholarDbContext> options) : IDbContextFactory<ScholarDbContext>
    { public ScholarDbContext CreateDbContext() => new(options); }

    private sealed class PublicationClaimBarrier : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _bothReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _claims;
        public int Claims => _claims;
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<GoogleQuestionnairePublication>().Any(e => e.State == EntityState.Added))
            {
                if (Interlocked.Increment(ref _claims) == 2) _bothReady.TrySetResult();
                await _bothReady.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
            }
            return result;
        }
    }
}
