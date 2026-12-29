using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.ResearchStarter;

/// <summary>
/// Combines existing plans, questionnaire observations, saved analysis and the managed evidence
/// library. Availability is calculated; objective support remains a separate explicit researcher decision.
/// </summary>
public sealed class ResearchEvidenceLifecycleService(IDbContextFactory<ScholarDbContext> factory, ICurrentUserContext user,
    IWorkspaceService workspaces, IResearchAlignmentService alignment, IQuestionnaireWorkbenchService questionnaires,
    IMemoryCacheService cache, TimeProvider clock, IProjectEvidenceService? projectEvidence = null,
    IAcademicSourceService? academicSources = null) : IResearchEvidenceLifecycleService
{
    private static string Hash(object value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, ResearchAlignmentService.Json))));
    private Guid Actor => user.IsAuthenticated && !user.IsLocked && user.ResearcherId.HasValue ? user.ResearcherId.Value : throw new UnauthorizedAccessException("Sign in with an unlocked researcher account.");
    private void CheckActor(Guid actor) { if (Actor != actor) throw new UnauthorizedAccessException("The active researcher changed."); }
    private static IReadOnlyList<Guid> Ids(string json) { try { return JsonSerializer.Deserialize<Guid[]>(json) ?? []; } catch (JsonException) { return []; } }
    private static ObjectiveSupportReview? Support(ResearchAlignmentEntry entry)
    {
        try { return JsonSerializer.Deserialize<AlignmentSuggestion>(entry.DetailsJson, ResearchAlignmentService.Json)?.ObjectiveSupport; }
        catch (JsonException) { return null; }
    }

    /// <summary>Builds source-scoped evidence without reading respondent text into provider context or pooling populations.</summary>
    public async Task<ResearchEvidenceLifecycleSnapshot> ReadAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var actor = Actor;
        await workspaces.EnsureAuthorizedOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var planning = await alignment.ReviewAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entries = await db.ResearchAlignmentEntries.AsNoTracking().Where(e => e.WorkspaceId == workspaceId && e.ResearcherId == actor && e.Kind == AlignmentComponentKind.ObjectiveSupport).ToListAsync(cancellationToken).ConfigureAwait(false);
        var catalog = new List<ResearchEvidenceReference>();
        var instruments = new List<QuestionnaireDetailDto>();
        foreach (var summary in await questionnaires.ListAsync(workspaceId, cancellationToken).ConfigureAwait(false))
        {
            if (summary.Status == QuestionnaireStatus.Archived) continue;
            var instrument = await questionnaires.GetByIdAsync(workspaceId, summary.Id, cancellationToken).ConfigureAwait(false);
            if (instrument is null) continue;
            instruments.Add(instrument);
            foreach (var objective in instrument.Questions.SelectMany(i => i.Mappings).Where(m => m.ResearchObjectiveId.HasValue).Select(m => m.ResearchObjectiveId!.Value).Distinct())
            {
                var items = instrument.Questions.Where(i => i.Mappings.Any(m => m.ResearchObjectiveId == objective)).Select(i => i.Id).ToHashSet();
                var available = instrument.Respondents.Any(r => r.Values.Any(v => items.Contains(v.QuestionId) && v.Disposition == QuestionnaireResponseDisposition.Applicable && !v.IsMissing && !string.IsNullOrWhiteSpace(v.CleanedValue ?? v.RawValue)));
                var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"dataset/{instrument.Id:N}/{objective:N}")).AsSpan(0, 16));
                catalog.Add(new(id, instrument.Id, instrument.Title, "Questionnaire dataset", [objective], available, false, instrument.IsSimulated, false, true,
                    Hash(new { instrument.DatasetRevision, instrument.IsSimulated, Items = items.Order().ToArray(), available })));
            }
        }
        var byId = instruments.ToDictionary(q => q.Id);
        var runs = await db.ResearchAnalysisRuns.AsNoTracking().Where(r => r.WorkspaceId == workspaceId && r.ResearcherId == actor).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var run in runs)
        {
            if (!byId.TryGetValue(run.QuestionnaireId, out var instrument) || run.DatasetRevisionAtRun != instrument.DatasetRevision) continue;
            StatisticalAnalysisResultDto? result;
            try { result = JsonSerializer.Deserialize<StatisticalAnalysisResultDto>(run.ResultsJson, ResearchAlignmentService.Json); } catch (JsonException) { continue; }
            var available = result?.Succeeded == true && result.ValidCount > 0 && instrument.Respondents.Count > 0;
            var approved = run.Status == AnalysisFindingStatus.ApprovedFinding;
            catalog.Add(new(run.Id, instrument.Id, run.Title, approved ? "Approved finding" : "Analysis result", Ids(run.LinkedObjectiveIdsJson), available,
                approved, instrument.IsSimulated || result?.IsSimulated == true, false, true, Hash(new { run.DatasetRevisionAtRun, run.Status, run.UpdatedUtc, run.ResultsJson })));
        }
        if (projectEvidence is not null)
            foreach (var evidence in await projectEvidence.SearchAsync(workspaceId, cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                var available = File.Exists(evidence.ManagedFileFullPath) && evidence.SizeBytes > 0;
                var simulated = evidence.Tags.Any(t => t.Equals("simulated", StringComparison.OrdinalIgnoreCase) || t.Equals("simulated test data", StringComparison.OrdinalIgnoreCase))
                    || evidence.Title.Contains(QuestionnaireClassification.SimulatedLabel, StringComparison.OrdinalIgnoreCase);
                catalog.Add(new(evidence.Id, evidence.Id, evidence.Title, "Project evidence", evidence.LinkedObjectiveId.HasValue ? [evidence.LinkedObjectiveId.Value] : [],
                    available, available && evidence.VerificationStatus == EvidenceVerificationStatus.Verified, simulated, true,
                    evidence.IncludeInAiContext && !evidence.ContainsLikelySecrets, Hash(new { evidence.ConcurrencyVersion, evidence.ContentHash, evidence.VerificationStatus, evidence.Tags, available })));
            }
        if (academicSources is not null)
        {
            var notes = await db.ResearchNotes.AsNoTracking().Where(n => n.WorkspaceId == workspaceId && n.LinkedObjectiveId.HasValue && n.AcademicSourceId.HasValue).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var note in notes)
            {
                var source = await academicSources.GetByIdAsync(workspaceId, note.AcademicSourceId!.Value, cancellationToken).ConfigureAwait(false);
                if (source is null || source.LifecycleStatus != SourceLifecycleStatus.Active) continue;
                var sourceRecord = await db.AcademicSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == source.Id, cancellationToken).ConfigureAwait(false);
                if (sourceRecord is null) continue;
                var sourceScope = ReferenceScopeMetadata.ReadFromSource(sourceRecord);
                if (!sourceScope.GroundsResearchDesign) continue;
                var available = source.ManagedFileFullPath is not null && File.Exists(source.ManagedFileFullPath);
                var verified = sourceRecord.VerificationStatus == EvidenceVerificationStatus.Verified;
                catalog.Add(new(note.Id, source.Id, source.Title, "Literature note", [note.LinkedObjectiveId!.Value], available,
                    available && verified && !string.IsNullOrWhiteSpace(note.Content), false, true, sourceScope.ActiveInReportCitations,
                    Hash(new { source.ConcurrencyVersion, source.CurrentRevisionId, note.UpdatedUtc, note.Content, available, verified, sourceScope })));
            }
        }
        var rows = new List<ObjectiveEvidenceLifecycle>();
        foreach (var objective in planning.Input.Components.Where(c => c.Kind == AlignmentComponentKind.Objective))
        {
            var entry = entries.SingleOrDefault(e => e.SourceId == objective.Id && e.Status != AlignmentReviewStatus.Rejected && e.Status != AlignmentReviewStatus.Superseded);
            var support = entry is null ? null : Support(entry);
            var ids = support?.EvidenceIds ?? [];
            var linked = catalog.Where(e => e.ObjectiveIds.Contains(objective.Id) || ids.Contains(e.Id)).ToArray();
            var stale = entry is not null && (entry.Status != AlignmentReviewStatus.Manual || support is null
                || support.EvidenceFingerprint != Dependency(planning, objective.Id, catalog, ids));
            var accepted = planning.Entries.Where(e => e.Status is AlignmentReviewStatus.Approved or AlignmentReviewStatus.Manual).ToArray();
            var requirement = accepted.Any(e => e.Suggestion.Kind == AlignmentComponentKind.Evidence && (e.Suggestion.SourceId == objective.Id || e.Suggestion.TargetId == objective.Id));
            var planned = requirement || accepted.Any(e => e.Suggestion.Instrument?.ObjectiveIds.Contains(objective.Id) == true);
            var prepared = instruments.Any(q => q.InstrumentApproval is InstrumentApprovalState.Approved or InstrumentApprovalState.ReadyForCollection
                && q.Questions.Any(i => i.MappingStatus is QuestionnaireMappingStatus.Approved or QuestionnaireMappingStatus.Manual && i.Mappings.Any(m => m.ResearchObjectiveId == objective.Id)));
            rows.Add(new(objective.Id, objective.Text, requirement, planned, prepared,
                linked.Any(e => e.Available && !e.IsSimulated), linked.Any(e => e.Available && !e.IsSimulated && e.Kind is "Approved finding" or "Analysis result" or "Literature note"),
                linked.Count(e => e.Available && e.Reviewed && !e.IsSimulated && e.Kind == "Approved finding"), linked.Select(e => e.Id).ToArray(), support,
                stale || linked.Any(e => e.Kind == "Project evidence" && (!e.Available || !e.Reviewed))));
        }
        CheckActor(actor);
        return new(Hash(new { planning.Input.Fingerprint, Evidence = catalog.OrderBy(e => e.Id).ToArray(), Decisions = entries.OrderBy(e => e.Id).Select(e => new { e.Id, e.Version, e.Status, e.DetailsJson }) }), rows, catalog);
    }

    private static string Dependency(AlignmentReview planning, Guid objective, IReadOnlyList<ResearchEvidenceReference> catalog, IReadOnlyList<Guid> selected) =>
        Hash(new { Objective = planning.Input.Components.Single(c => c.Id == objective && c.Kind == AlignmentComponentKind.Objective), planning.Input.Title,
            planning.Input.Scope, planning.Input.DocumentStage, planning.Input.ImplementationStage,
            Context = planning.Input.Components.Where(c => c.Kind is AlignmentComponentKind.Aim or AlignmentComponentKind.Problem or AlignmentComponentKind.Methodology or AlignmentComponentKind.Population).OrderBy(c => c.Kind).ToArray(),
            Selected = selected.Order().ToArray(), Evidence = catalog.Where(e => e.ObjectiveIds.Contains(objective) || selected.Contains(e.Id)).OrderBy(e => e.Id).ToArray() });

    /// <summary>Stores an explicit support decision with current evidence fingerprints and optimistic version/history in one transaction.</summary>
    public async Task<ResearchEvidenceLifecycleSnapshot> RecordSupportAsync(ReviewObjectiveSupportRequest request, CancellationToken cancellationToken = default)
    {
        if (!request.ResearcherReviewedEvidence || string.IsNullOrWhiteSpace(request.Justification) || !Enum.IsDefined(request.Decision))
            throw new ArgumentException("Explicitly review the evidence and record a justification for this objective-support decision.");
        var actor = Actor;
        await workspaces.EnsureAuthorizedOwnerAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (await db.Workspaces.AnyAsync(w => w.Id == request.WorkspaceId && w.Status == WorkspaceStatus.Archived, cancellationToken).ConfigureAwait(false)) throw new InvalidOperationException("Restore the archived workspace before recording support decisions.");
        var snapshot = await ReadAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        if (snapshot.Fingerprint != request.ExpectedFingerprint) throw new InvalidOperationException("The research or evidence changed. Refresh the lifecycle before deciding objective support.");
        var objective = snapshot.Objectives.SingleOrDefault(o => o.ObjectiveId == request.ObjectiveId) ?? throw new UnauthorizedAccessException("Choose an objective in this workspace.");
        if (request.EvidenceIds.Distinct().Count() != request.EvidenceIds.Count || request.EvidenceIds.Any(id => snapshot.Evidence.All(e => e.Id != id))) throw new UnauthorizedAccessException("Choose distinct authorized evidence references.");
        var selected = snapshot.Evidence.Where(e => request.EvidenceIds.Contains(e.Id)).ToArray();
        if (request.Decision is ObjectiveSupportDecisionKind.Supported or ObjectiveSupportDecisionKind.PartiallySupported or ObjectiveSupportDecisionKind.NotSupported or ObjectiveSupportDecisionKind.SimulationOnly)
        {
            if (selected.Length == 0 || selected.Any(e => !e.Available || !e.Reviewed)) throw new InvalidOperationException("A substantive support decision needs available, reviewed evidence; a plan or instrument alone is insufficient.");
            if (request.Decision != ObjectiveSupportDecisionKind.SimulationOnly && selected.Any(e => e.IsSimulated)) throw new InvalidOperationException("Simulated evidence cannot establish genuine empirical objective achievement.");
            if (request.Decision == ObjectiveSupportDecisionKind.SimulationOnly && !selected.Any(e => e.IsSimulated)) throw new InvalidOperationException("Select the explicitly simulated evidence for a simulation-only review.");
            if (request.Decision != ObjectiveSupportDecisionKind.SimulationOnly && Regex.IsMatch(objective.Objective, @"^\s*(to\s+)?(design|develop|implement|construct|build)\b", RegexOptions.IgnoreCase) && selected.All(e => !e.IsNonQuestionnaire))
                throw new InvalidOperationException("Questionnaire opinions alone cannot establish design or implementation completion. Review appropriate artefact or verification evidence.");
            if (request.Decision != ObjectiveSupportDecisionKind.SimulationOnly && LocalResearchAlignmentPlanner.RequiresPostUseEvidence(objective.Objective))
                foreach (var source in selected.Where(e => !e.IsNonQuestionnaire).Select(e => e.SourceId).Distinct())
                {
                    var design = await questionnaires.GetInstrumentDesignAsync(request.WorkspaceId, source, cancellationToken).ConfigureAwait(false);
                    if (!LocalResearchAlignmentPlanner.HasPostUseContext(design.CollectionStage)
                        || design.CollectionStage.Contains("pre-use", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("This objective requires documented post-use evidence. An unknown or pre-use administration stage cannot establish post-use achievement.");
                }
        }
        var planning = await alignment.ReviewAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        var support = new ObjectiveSupportReview(request.Decision, request.EvidenceIds.ToArray(), request.Justification.Trim(), Dependency(planning, request.ObjectiveId, snapshot.Evidence, request.EvidenceIds));
        var key = Hash(new { Kind = "Objective support", request.ObjectiveId });
        var entry = await db.ResearchAlignmentEntries.SingleOrDefaultAsync(e => e.WorkspaceId == request.WorkspaceId && e.ResearcherId == actor && e.DecisionKey == key, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            entry = new() { Id = Guid.NewGuid(), WorkspaceId = request.WorkspaceId, ResearcherId = actor, Kind = AlignmentComponentKind.ObjectiveSupport,
                SourceId = request.ObjectiveId, DecisionKey = key, CreatedUtc = clock.GetUtcNow().UtcDateTime };
            db.ResearchAlignmentEntries.Add(entry);
        }
        else
        {
            db.ResearchAlignmentRevisions.Add(new() { Id = Guid.NewGuid(), WorkspaceId = request.WorkspaceId, ResearcherId = actor, EntryId = entry.Id,
                Reason = "Prior researcher objective-support decision", SnapshotJson = entry.DetailsJson, CreatedUtc = clock.GetUtcNow().UtcDateTime });
            entry.Version++;
        }
        entry.Status = AlignmentReviewStatus.Manual; entry.Text = "Researcher-reviewed objective support"; entry.Method = "Researcher evidence review";
        entry.Explanation = "Availability and achievement are separate; this is an explicit researcher decision, not an automatic conclusion.";
        entry.DetailsJson = JsonSerializer.Serialize(new AlignmentSuggestion(AlignmentComponentKind.ObjectiveSupport, entry.Text, entry.Explanation, SourceId: request.ObjectiveId)
            { ObjectiveSupport = support }, ResearchAlignmentService.Json);
        entry.InputFingerprint = snapshot.Fingerprint; entry.DependencyFingerprint = support.EvidenceFingerprint; entry.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        db.ResearchAlignmentRevisions.Add(new() { Id = Guid.NewGuid(), WorkspaceId = request.WorkspaceId, ResearcherId = actor, EntryId = entry.Id,
            Reason = "Researcher objective-support decision recorded", SnapshotJson = entry.DetailsJson, CreatedUtc = clock.GetUtcNow().UtcDateTime });
        CheckActor(actor);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        cache.InvalidateWorkspace(request.WorkspaceId);
        return await ReadAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Shares only fresh reviewed decisions; local-only evidence, paths, raw answers and justifications stay out of provider context.</summary>
    public async Task<string> ApprovedWriterContextAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var actor = Actor;
        await workspaces.EnsureAuthorizedOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using (var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            // Most Writer requests have no support reviews. Avoid projecting the entire evidence
            // library for those requests, especially the compiler's existing preflight path.
            if (!await db.ResearchAlignmentEntries.AsNoTracking().AnyAsync(e => e.WorkspaceId == workspaceId && e.ResearcherId == actor
                && e.Kind == AlignmentComponentKind.ObjectiveSupport && e.Status == AlignmentReviewStatus.Manual, cancellationToken).ConfigureAwait(false)) return "";
        }
        var snapshot = await ReadAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        return string.Join("\n", snapshot.Objectives.Where(o => !o.RequiresReview && o.SupportReview is not null
            && o.SupportReview.EvidenceIds.All(id => snapshot.Evidence.Any(e => e.Id == id && e.AllowWriterContext)))
            .Select(o => $"Researcher-reviewed objective support: {o.Objective}. {o.SupportLabel}. This is a scoped researcher judgement, not automatic proof, institutional approval or permission to invent sample sizes/results."
                + (o.SupportReview!.Decision == ObjectiveSupportDecisionKind.SimulationOnly ? " " + QuestionnaireClassification.SimulatedLabel : "")));
    }
}
