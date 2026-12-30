using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Application.Writer;

namespace SkiliteScholar.Infrastructure.ResearchStarter;

/// <summary>Writer reconciliation extends the canonical alignment engine, not a separate objective store.</summary>
public sealed partial class ResearchAlignmentService
{
    internal void InvalidateCanonicalContext(Guid workspace, Guid actor, int revision)
    {
        cache.Remove($"research-starter:{workspace:N}", workspaceId: workspace, researcherId: actor);
        contextChanges?.Publish(new(workspace, actor, revision));
    }
    internal static void PinApprovedEntry(ResearchAlignmentEntry entry, ResearchAlignmentInput input)
    { entry.InputFingerprint = input.Fingerprint; entry.DependencyFingerprint = DependencyHash(entry, input); }

    public async Task<CanonicalResearchStructure> GetCanonicalStructureAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var actor = await AuthorizeAsync(workspaceId, false, cancellationToken).ConfigureAwait(false);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var input = await InputAsync(db, workspaceId, actor, cancellationToken).ConfigureAwait(false);
        var archived = await CanonicalResearchLifecycle.ArchivedAsync(db, workspaceId, cancellationToken).ConfigureAwait(false);
        var starter = await db.ResearchStarters.AsNoTracking().Include(s => s.Objectives).Include(s => s.Questions)
            .SingleOrDefaultAsync(s => s.WorkspaceId == workspaceId, cancellationToken).ConfigureAwait(false);
        var history = new List<AlignmentComponent>();
        if (starter is not null)
        {
            history.AddRange(starter.Objectives.Where(o => archived.Contains((AlignmentComponentKind.Objective, o.Id)))
                .Select(o => new AlignmentComponent(o.Id, AlignmentComponentKind.Objective, o.Statement)));
            history.AddRange(starter.Questions.Where(q => archived.Contains((AlignmentComponentKind.Question, q.Id)))
                .Select(q => new AlignmentComponent(q.Id, AlignmentComponentKind.Question, q.QuestionText, RelatedIds: q.GetRelatedObjectiveIds())));
            if (archived.Contains((AlignmentComponentKind.Aim, starter.Id)) && starter.ResearchAim is { } aim)
                history.Add(new(starter.Id, AlignmentComponentKind.Aim, aim));
        }
        CheckActor(actor);
        return new(input, history, LocalResearchAlignmentPlanner.Audit(input));
    }

    public async Task<ResearchSynchronizationReview> ReviewSectionComponentsAsync(ReviewResearchComponentsRequest request, CancellationToken cancellationToken = default)
    {
        if (request.OperationId == Guid.Empty) throw new ArgumentException("A synchronization operation identity is required.");
        var actor = await AuthorizeAsync(request.WorkspaceId, true, cancellationToken).ConfigureAwait(false);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var section = await db.ResearchDocumentSections.AsNoTracking().SingleOrDefaultAsync(s => s.Id == request.SectionId
            && db.ResearchDocuments.Any(d => d.Id == s.ResearchDocumentId && d.WorkspaceId == request.WorkspaceId), cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The manuscript section is unavailable in this workspace.");
        if (section.IsArchivedByTemplateSync || section.ConcurrencyVersion != request.ExpectedSectionVersion)
            throw new ResearchStarterConcurrencyException("The manuscript changed. Save and review its current content.");
        var input = await InputAsync(db, request.WorkspaceId, actor, cancellationToken).ConfigureAwait(false);
        if (request.GeneratedText is not null && request.GenerationResearchFingerprint != input.Fingerprint)
            throw new ResearchStarterConcurrencyException("Research context changed since generation. Review a fresh proposal before synchronization.");
        var scope = ResearchComponentRecognition.Identify(section.Classification, section.Title);
        if (request.ConfirmedScope != ResearchComponentScope.Unconfirmed)
        {
            if (!Enum.IsDefined(request.ConfirmedScope) && ((int)request.ConfirmedScope < 1 || (int)request.ConfirmedScope > 7)) throw new ArgumentException("Choose a valid research-component purpose.");
            scope = request.ConfirmedScope;
        }
        if (scope == ResearchComponentScope.Unconfirmed || section.Classification is SectionClassification.LiteratureReview or SectionClassification.References or SectionClassification.Results)
            throw new InvalidOperationException("Confirm this section's research-component purpose. Literature discussions and reported results cannot be synchronized as this study's objectives.");
        var text = request.GeneratedText ?? section.PlainTextSnapshot;
        if (text.Length > 200_000) throw new ArgumentException("Narrow this review to the research-component section.");
        var contentHash = Hash(text);
        var existing = await db.ResearchSynchronizationReceipts.SingleOrDefaultAsync(r => r.Id == request.OperationId, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            if (existing.OperationPurpose != "ComponentReview" || existing.WorkspaceId != request.WorkspaceId || existing.ResearcherId != actor || existing.SectionId != section.Id || existing.ContentHash != contentHash)
                throw new UnauthorizedAccessException("This operation identity belongs to a different source or review.");
            CheckActor(actor); return ReadReceipt(existing);
        }
        var proposals = request.StructuredCandidates ?? ResearchComponentRecognition.Extract(text, scope);
        if (proposals.Count is 0 or > 100) throw new InvalidOperationException("No reliable research components were identified. Use explicit lists/subheadings or edit the draft, then review again.");
        var archived = await CanonicalResearchLifecycle.ArchivedAsync(db, request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        var archivedWording = await db.ResearchAlignmentEntries.AsNoTracking().Where(e => e.WorkspaceId == request.WorkspaceId && e.ResearcherId == actor
            && e.Method == CanonicalResearchLifecycle.Method && e.Status == AlignmentReviewStatus.Superseded).ToListAsync(cancellationToken).ConfigureAwait(false);
        var notices = new List<string>();
        var unrepresented = input.Components.Count(c => ResearchComponentRecognition.Allows(scope, c.Kind)
            && proposals.All(p => p.ExistingId != c.Id && !(p.Kind == c.Kind && ResearchComponentRecognition.Normalize(p.Text) == ResearchComponentRecognition.Normalize(c.Text))));
        if (unrepresented > 0) notices.Add($"{unrepresented} approved component(s) are not represented by this section's proposals. They will be retained unchanged; this review does not imply deletion or equal component counts.");
        if (input.DataCollectionStarted) notices.Add("Data collection has started. New components are retrospective/exploratory unless a prospective or corrective amendment is documented.");
        if (HasUnsupportedOneToOneClaim(text, input)) notices.Add("The manuscript claims one-to-one correspondence, but the approved relationship graph does not establish it. Review the claim; unequal counts alone do not require changing the design.");
        var candidates = new List<ResearchComponentCandidate>();
        foreach (var proposal in proposals)
        {
            ValidateComponentProposal(proposal, scope, input);
            if (archivedWording.Any(e => e.Kind == proposal.Kind && ResearchComponentRecognition.Normalize(e.Text) == ResearchComponentRecognition.Normalize(proposal.Text)))
                throw new InvalidOperationException("This wording matches an archived component. Review its history and explicitly restore it instead of creating a duplicate.");
            if (!ResearchComponentRecognition.Normalize(text).Contains(ResearchComponentRecognition.Normalize(proposal.Text), StringComparison.Ordinal))
                throw new ArgumentException("A proposed component is absent from the manuscript being reviewed.");
            if (proposal.ExistingId.HasValue && archived.Contains((proposal.Kind, proposal.ExistingId.Value)))
                throw new InvalidOperationException("An archived component needs explicit restoration; synchronization cannot reactivate it.");
            var exact = input.Components.FirstOrDefault(c => c.Kind == proposal.Kind && ResearchComponentRecognition.Normalize(c.Text) == ResearchComponentRecognition.Normalize(proposal.Text));
            var target = proposal.ExistingId.HasValue ? input.Components.Single(c => c.Id == proposal.ExistingId && c.Kind == proposal.Kind) : exact;
            var message = exact is not null ? "Matches an approved component; reuse its existing identity."
                : target is not null ? "Different wording for an approved component. Review impact before approving a revision."
                : input.Components.Any(c => c.Kind == proposal.Kind && LocalResearchAlignmentPlanner.Related(c.Text, proposal.Text))
                    ? "Potential overlap with approved research. Keep separate only if it expresses a distinct intended purpose."
                    : "New research component; requires explicit approval.";
            var impact = target is not null && exact is null
                ? await PreviewImpactAsync(request.WorkspaceId, target.Id, cancellationToken).ConfigureAwait(false) : null;
            candidates.Add(new(Guid.NewGuid(), proposal, exact?.Id, target?.Text, message, impact));
        }
        var now = clock.GetUtcNow().UtcDateTime;
        var review = new ResearchSynchronizationReview(request.OperationId, request.WorkspaceId, actor, section.Id, section.ConcurrencyVersion,
            1, input.Fingerprint, contentHash, request.GeneratedText is not null, scope, candidates, notices) { SourceText = text };
        db.ResearchSynchronizationReceipts.Add(new() { Id = review.Id, WorkspaceId = review.WorkspaceId, ResearcherId = actor,
            SectionId = section.Id, SectionVersion = section.ConcurrencyVersion, InputFingerprint = input.Fingerprint,
            ContentHash = contentHash, PayloadJson = JsonSerializer.Serialize(review, Json), CreatedUtc = now, UpdatedUtc = now });
        CheckActor(actor); await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); CheckActor(actor); await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return review;
    }

    public async Task<IReadOnlyList<ResearchSynchronizationReview>> ListComponentReviewsAsync(Guid workspaceId, Guid? sectionId = null, CancellationToken cancellationToken = default)
    {
        var actor = await AuthorizeAsync(workspaceId, false, cancellationToken).ConfigureAwait(false);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await db.ResearchSynchronizationReceipts.AsNoTracking().Where(r => r.WorkspaceId == workspaceId && r.ResearcherId == actor && r.OperationPurpose == "ComponentReview"
            && (!sectionId.HasValue || r.SectionId == sectionId)).OrderByDescending(r => r.CreatedUtc).Take(100).ToListAsync(cancellationToken).ConfigureAwait(false);
        CheckActor(actor); return rows.Select(ReadReceipt).ToArray();
    }

    private static ResearchSynchronizationReview ReadReceipt(ResearchSynchronizationReceipt receipt) =>
        JsonSerializer.Deserialize<ResearchSynchronizationReview>(receipt.PayloadJson, Json) ?? throw new InvalidOperationException("The synchronization receipt needs recovery review.");

    /// <summary>Records manuscript links or unresolved prose-only research without approving any new canonical component.</summary>
    internal async Task StageManuscriptResearchProvenanceAsync(ScholarDbContext db, SectionAiDraftPreviewDto preview, Guid actor,
        int acceptedSectionVersion, string acceptedText, CancellationToken ct)
    {
        var input = await InputAsync(db, preview.WorkspaceId, actor, ct).ConfigureAwait(false);
        var section = await db.ResearchDocumentSections.SingleAsync(s => s.Id == preview.SectionId, ct).ConfigureAwait(false);
        var scope = ResearchComponentRecognition.Identify(section.Classification, section.Title);
        var proposals = preview.ResearchComponents ?? ResearchComponentRecognition.Extract(acceptedText, scope);
        if (proposals.Count == 0) return;
        var candidates = proposals.Where(p => ResearchComponentRecognition.Normalize(acceptedText).Contains(ResearchComponentRecognition.Normalize(p.Text), StringComparison.Ordinal))
            .Select(p =>
            {
                var approved = input.Components.FirstOrDefault(c => c.Kind == p.Kind && ResearchComponentRecognition.Normalize(c.Text) == ResearchComponentRecognition.Normalize(p.Text));
                return new ResearchComponentCandidate(Guid.NewGuid(), p, approved?.Id, approved?.Text,
                    approved is null ? "Manuscript accepted; shared research design still requires review." : "Existing approved component referenced by accepted manuscript.");
            }).ToArray();
        var references = candidates.Where(c => c.ExactMatchId.HasValue).Select(c => c.ExactMatchId!.Value).Distinct().ToArray();
        var allApproved = candidates.Length > 0 && candidates.All(c => c.ExactMatchId.HasValue);
        var existing = await db.ResearchSynchronizationReceipts.SingleOrDefaultAsync(r => r.Id == preview.PreviewId, ct).ConfigureAwait(false);
        if (existing is not null && (existing.OperationPurpose != "ComponentReview" || existing.WorkspaceId != preview.WorkspaceId || existing.ResearcherId != actor || existing.SectionId != preview.SectionId))
            throw new UnauthorizedAccessException("The research review identity belongs to a different source.");
        var now = clock.GetUtcNow().UtcDateTime;
        var review = new ResearchSynchronizationReview(preview.PreviewId, preview.WorkspaceId, actor, preview.SectionId, acceptedSectionVersion,
            existing is null ? 1 : existing.Version + 1, input.Fingerprint, Hash(acceptedText), false, scope, candidates,
            allApproved ? [] : ["Accepting prose did not approve new shared research components."], allApproved ? "Applied" : "Review required", references)
            { SourceText = acceptedText, Decisions = candidates.Where(c => c.ExactMatchId.HasValue).Select(c => new ResearchComponentApproval(c.Id, ResearchComponentDecision.KeepApproved)).ToArray() };
        if (existing is null)
        {
            existing = new() { Id = review.Id, WorkspaceId = preview.WorkspaceId, ResearcherId = actor, SectionId = preview.SectionId, CreatedUtc = now };
            db.ResearchSynchronizationReceipts.Add(existing);
        }
        existing.SectionVersion = acceptedSectionVersion; existing.Version = review.Version; existing.InputFingerprint = input.Fingerprint;
        existing.ContentHash = review.ContentHash; existing.Status = allApproved ? "Applied" : "Pending review";
        existing.DecisionHash = allApproved ? Hash(review.Decisions.OrderBy(d => d.CandidateId).ToArray()) : "";
        existing.PayloadJson = JsonSerializer.Serialize(review, Json); existing.UpdatedUtc = now;
    }

    internal static bool HasUnsupportedOneToOneClaim(string manuscript, ResearchAlignmentInput input)
    {
        if (!manuscript.Contains("one-to-one", StringComparison.OrdinalIgnoreCase) && !manuscript.Contains("one to one", StringComparison.OrdinalIgnoreCase)) return false;
        var objectives = input.Components.Where(c => c.Kind == AlignmentComponentKind.Objective).ToArray();
        var questions = input.Components.Where(c => c.Kind == AlignmentComponentKind.Question).ToArray();
        return objectives.Length == 0 || objectives.Length != questions.Length || questions.Any(q => q.RelatedIds?.Count != 1)
            || objectives.Any(o => questions.Count(q => q.RelatedIds?.Contains(o.Id) == true) != 1);
    }

    private static void ValidateComponentProposal(ResearchComponentProposal p, ResearchComponentScope scope, ResearchAlignmentInput input)
    {
        if (!ResearchComponentRecognition.Allows(scope, p.Kind) || string.IsNullOrWhiteSpace(p.Text) || p.Text.Trim().Length < 8
            || p.Text.Length > (p.Kind == AlignmentComponentKind.Aim ? 2000 : 500)) throw new ArgumentException("A research component has an invalid type or wording length.");
        if (p.ExistingId.HasValue && !input.Components.Any(c => c.Id == p.ExistingId && c.Kind == p.Kind)) throw new UnauthorizedAccessException("The proposed revision target is unavailable in the approved research structure.");
        if ((p.RelatedObjectiveIds ?? []).Any(id => !input.Components.Any(c => c.Id == id && c.Kind == AlignmentComponentKind.Objective)))
            throw new UnauthorizedAccessException("A proposed objective relationship is unavailable in this workspace.");
        if (p.OriginatingQuestionId.HasValue && (p.Kind != AlignmentComponentKind.Objective || !input.Components.Any(c => c.Id == p.OriginatingQuestionId && c.Kind == AlignmentComponentKind.Question)))
            throw new UnauthorizedAccessException("The originating research question is unavailable in this workspace.");
    }

    internal static void ValidateWriterComponentProposals(IReadOnlyList<ResearchComponentProposal> proposals, ResearchComponentScope scope, ResearchAlignmentInput input)
    {
        if (proposals.Count > 100) throw new ArgumentException("Narrow the generated research component list.");
        foreach (var proposal in proposals)
        { ArgumentNullException.ThrowIfNull(proposal); ValidateComponentProposal(proposal, scope, input); }
    }

    public async Task<ResearchSynchronizationReview> ApproveSectionComponentsAsync(ApproveResearchComponentsRequest request, CancellationToken cancellationToken = default)
    {
        var actor = await AuthorizeAsync(request.WorkspaceId, true, cancellationToken).ConfigureAwait(false);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var review = await StageComponentApprovalAsync(db, request, actor, null, cancellationToken).ConfigureAwait(false);
        CheckActor(actor); var writes = await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); CheckActor(actor); await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        if (writes > 0) InvalidateCanonicalContext(request.WorkspaceId, actor, (await InputAsync(db, request.WorkspaceId, actor, cancellationToken).ConfigureAwait(false)).StarterVersion);
        return review;
    }

    /// <summary>Called inside the existing Writer acceptance transaction. It never commits independently.</summary>
    internal async Task<ResearchSynchronizationReview> StageComponentApprovalAsync(ScholarDbContext db, ApproveResearchComponentsRequest request,
        Guid actor, string? acceptedWriterText, CancellationToken ct, Guid? writerSectionId = null, int? writerOriginalVersion = null)
    {
        var receipt = await db.ResearchSynchronizationReceipts.SingleOrDefaultAsync(r => r.Id == request.ReviewId && r.WorkspaceId == request.WorkspaceId && r.ResearcherId == actor && r.OperationPurpose == "ComponentReview", ct).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The synchronization review is unavailable.");
        var review = ReadReceipt(receipt);
        if (acceptedWriterText is not null && (writerSectionId != review.SectionId || writerOriginalVersion != review.SectionVersion))
            throw new ResearchStarterConcurrencyException("The component review belongs to another manuscript section or source version.");
        var decisionHash = Hash(request.Decisions.OrderBy(d => d.CandidateId).ToArray());
        if (receipt.Status == "Applied")
        {
            if (receipt.DecisionHash != decisionHash) throw new InvalidOperationException("This review was already applied with different decisions. Start a new reviewed operation.");
            return review;
        }
        if (review.Version != request.ExpectedReviewVersion) throw new ResearchStarterConcurrencyException("This review changed. Reload it before approval.");
        if (review.IsGeneratedPreview && acceptedWriterText is null) throw new InvalidOperationException("Accept generated manuscript and research components together through Writer.");
        var section = await db.ResearchDocumentSections.SingleAsync(s => s.Id == review.SectionId, ct).ConfigureAwait(false);
        if (section.IsArchivedByTemplateSync || !await db.ResearchDocuments.AnyAsync(d => d.Id == section.ResearchDocumentId && d.WorkspaceId == request.WorkspaceId, ct).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The source manuscript is no longer active in this workspace.");
        if (acceptedWriterText is null && (section.ConcurrencyVersion != review.SectionVersion || Hash(section.PlainTextSnapshot) != review.ContentHash))
            throw new ResearchStarterConcurrencyException("The manuscript changed after review. Save and review its current content.");
        var input = await InputAsync(db, request.WorkspaceId, actor, ct).ConfigureAwait(false);
        if (input.Fingerprint != review.InputFingerprint) throw new ResearchStarterConcurrencyException("Approved research changed after review. No components were synchronized; refresh the review.");
        if (request.Decisions.Select(d => d.CandidateId).Distinct().Count() != request.Decisions.Count
            || request.Decisions.Any(d => review.Candidates.All(c => c.Id != d.CandidateId))) throw new ArgumentException("Review decisions must reference distinct candidates from this operation.");
        var ids = new List<Guid>(); var createdEntries = new List<ResearchAlignmentEntry>(); var now = clock.GetUtcNow().UtcDateTime;
        foreach (var decision in request.Decisions)
        {
            if (!Enum.IsDefined(decision.Decision)) throw new ArgumentException("Invalid research review decision.");
            if (decision.Decision is ResearchComponentDecision.ReviewLater or ResearchComponentDecision.Reject or ResearchComponentDecision.KeepApproved) continue;
            var candidate = review.Candidates.Single(c => c.Id == decision.CandidateId);
            var proposal = candidate.Proposal with { Text = decision.EditedText?.Trim() ?? candidate.Proposal.Text.Trim(),
                RelatedObjectiveIds = decision.RelatedObjectiveIds ?? candidate.Proposal.RelatedObjectiveIds };
            var target = decision.Decision == ResearchComponentDecision.ApproveRevision ? decision.RevisionTargetId ?? proposal.ExistingId
                : candidate.ExactMatchId;
            if (decision.Decision == ResearchComponentDecision.ApproveRevision && !target.HasValue) throw new ArgumentException("Choose the approved component whose wording is being revised.");
            proposal = proposal with { ExistingId = target };
            ValidateComponentProposal(proposal, review.Scope, input);
            var manuscript = acceptedWriterText ?? section.PlainTextSnapshot;
            if (!ResearchComponentRecognition.Normalize(manuscript).Contains(ResearchComponentRecognition.Normalize(proposal.Text), StringComparison.Ordinal))
                throw new InvalidOperationException("Approved wording is absent from the accepted manuscript. Edit the manuscript or regenerate its reviewed proposal.");
            var current = target.HasValue ? input.Components.Single(c => c.Id == target && c.Kind == proposal.Kind) : null;
            var unchanged = current is not null && current.Text == proposal.Text && (proposal.RelatedObjectiveIds is null || current.RelatedIds?.Order().SequenceEqual(proposal.RelatedObjectiveIds.Order()) == true);
            if (unchanged) { ids.Add(current!.Id); continue; }
            if (current is not null && !request.ImpactReviewed) throw new InvalidOperationException("Review affected relationships before revising approved research.");
            if (input.DataCollectionStarted && (!request.ImpactReviewed || string.IsNullOrWhiteSpace(request.AmendmentReason)))
                throw new InvalidOperationException("Review the collected-data impact and describe the prospective, corrective or exploratory amendment.");
            var entry = new ResearchAlignmentEntry { Id = Guid.NewGuid(), WorkspaceId = request.WorkspaceId, ResearcherId = actor,
                Kind = proposal.Kind, TargetId = target, SourceId = proposal.OriginatingQuestionId, Text = proposal.Text,
                Method = "Reviewed Writer synchronization", Explanation = proposal.Rationale ?? "Researcher-approved manuscript component",
                DecisionKey = Hash(new { Receipt = receipt.Id, Candidate = candidate.Id }), InputFingerprint = input.Fingerprint,
                Status = AlignmentReviewStatus.Approved, CreatedUtc = now, UpdatedUtc = now };
            var suggestion = new AlignmentSuggestion(proposal.Kind, proposal.Text, entry.Explanation, SourceId: proposal.OriginatingQuestionId,
                TargetId: target, RelatedIds: proposal.RelatedObjectiveIds);
            db.ResearchAlignmentEntries.Add(entry);
            createdEntries.Add(entry);
            await ApplyCanonicalAsync(db, input, entry, suggestion, ct).ConfigureAwait(false);
            entry.DetailsJson = JsonSerializer.Serialize(suggestion with { TargetId = entry.TargetId }, Json);
            History(db, entry, "Approved Writer research component; " + request.AmendmentReason);
            CheckActor(actor); await db.SaveChangesAsync(ct).ConfigureAwait(false); // Still inside caller transaction, including for a previously empty Starter.
            ids.Add(entry.TargetId!.Value);
        }
        var unresolved = review.Candidates.Any(c => request.Decisions.All(d => d.CandidateId != c.Id)
            || request.Decisions.Any(d => d.CandidateId == c.Id && (d.Decision is ResearchComponentDecision.ReviewLater or ResearchComponentDecision.Reject
                || d.Decision == ResearchComponentDecision.KeepApproved && !c.ExactMatchId.HasValue)));
        var latest = await InputAsync(db, request.WorkspaceId, actor, ct).ConfigureAwait(false);
        foreach (var entry in createdEntries) { entry.InputFingerprint = latest.Fingerprint; entry.DependencyFingerprint = DependencyHash(entry, latest); }
        review = review with { Version = receipt.Version + 1, Status = unresolved ? "Review required" : "Applied", ApprovedComponentIds = ids, Decisions = request.Decisions.ToArray() };
        // This decision set is terminal/idempotent even if some candidates were deferred.
        // A subsequent review of the remaining manuscript gets a new, current-source receipt.
        receipt.Version++; receipt.Status = "Applied"; receipt.DecisionHash = decisionHash; receipt.UpdatedUtc = now;
        receipt.PayloadJson = JsonSerializer.Serialize(review, Json);
        return review;
    }

    public async Task SetComponentArchivedAsync(ResearchComponentLifecycleRequest request, bool archived, CancellationToken cancellationToken = default)
    {
        var actor = await AuthorizeAsync(request.WorkspaceId, true, cancellationToken).ConfigureAwait(false);
        if (!request.ImpactReviewed || string.IsNullOrWhiteSpace(request.Reason)) throw new InvalidOperationException("Review affected relationships and explain this archive or restoration decision.");
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var input = await InputAsync(db, request.WorkspaceId, actor, cancellationToken).ConfigureAwait(false);
        if (input.Fingerprint != request.ExpectedFingerprint) throw new ResearchStarterConcurrencyException("The research structure changed. Refresh the lifecycle review.");
        var starter = await db.ResearchStarters.Include(s => s.Objectives).Include(s => s.Questions).SingleAsync(s => s.WorkspaceId == request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        var text = request.Kind switch
        {
            AlignmentComponentKind.Objective => starter.Objectives.SingleOrDefault(o => o.Id == request.ComponentId)?.Statement,
            AlignmentComponentKind.Question => starter.Questions.SingleOrDefault(q => q.Id == request.ComponentId)?.QuestionText,
            AlignmentComponentKind.Aim when request.ComponentId == starter.Id => starter.ResearchAim, _ => null
        } ?? throw new UnauthorizedAccessException("The component is unavailable in this workspace.");
        await db.ResearchAlignmentEntries.Where(e => e.WorkspaceId == request.WorkspaceId && e.Method == CanonicalResearchLifecycle.Method).LoadAsync(cancellationToken).ConfigureAwait(false);
        if (CanonicalResearchLifecycle.IsArchivedTracked(db, request.Kind, request.ComponentId) == archived) return;
        var now = clock.GetUtcNow().UtcDateTime;
        CanonicalResearchLifecycle.SetTracked(db, request.WorkspaceId, actor, request.Kind, request.ComponentId, text, archived, now, request.Reason);
        if (archived && (request.Kind == AlignmentComponentKind.Aim || request.Kind == AlignmentComponentKind.Objective
            && starter.Objectives.All(o => CanonicalResearchLifecycle.IsArchivedTracked(db, AlignmentComponentKind.Objective, o.Id))))
            starter.Status = ResearchStarterStatus.Draft;
        await AlignmentPlanChangeTracker.InvalidateAsync(db, request.WorkspaceId, actor, [request.ComponentId], now, cancellationToken).ConfigureAwait(false);
        starter.ContextRevision++; starter.ConcurrencyVersion++; starter.UpdatedUtc = now;
        CheckActor(actor); await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); CheckActor(actor); await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        InvalidateCanonicalContext(request.WorkspaceId, actor, starter.ContextRevision);
    }

    public async Task<SectionAiDraftPreviewDto?> RecoverLatestComponentGenerationAsync(Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default)
    {
        var actor = await AuthorizeAsync(workspaceId, false, cancellationToken).ConfigureAwait(false);
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var receipt = await db.ResearchSynchronizationReceipts.AsNoTracking().Where(r => r.WorkspaceId == workspaceId && r.ResearcherId == actor
            && r.SectionId == sectionId && r.OperationPurpose == "ComponentGeneration" && r.Status == "Completed")
            .OrderByDescending(r => r.UpdatedUtc).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        CheckActor(actor);
        return receipt is null ? null : JsonSerializer.Deserialize<SectionAiDraftPreviewDto>(receipt.PayloadJson, Json) is { } preview
            ? preview with { ReusedGenerationReceipt = true, CostLabel = "Recovered existing generation; no new AI request. Original usage is retained." } : null;
    }
}
