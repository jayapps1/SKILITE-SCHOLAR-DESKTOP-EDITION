using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.ResearchStarter;

namespace SkiliteScholar.Infrastructure.Analysis;

/// <summary>
/// Phase 4 deterministic research intelligence engine providing:
/// 1. Questionnaire-grounded formal Research Question suggestions (requiring researcher approval),
/// 2. End-to-end Research Objective Traceability (supporting both empirical &amp; software-engineering evidence),
/// 3. Granular Citation Verification &amp; Recovery diagnostics, and
/// 4. Verified Statistical Findings summaries for the Research Context Engine (never leaking internal UI jargon).
/// </summary>
public sealed class ResearchIntelligenceService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    TimeProvider timeProvider, IResearchContextChanges? contextChanges = null) : IResearchIntelligenceService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private static readonly string[] SoftwareEngineeringKeywords =
    [
        "design", "architect", "develop", "implement", "build", "prototype", "database",
        "requirement", "api", "interface", "usability", "test", "performance", "security", "deploy"
    ];

    public async Task<IReadOnlyList<QuestionnaireGroundedRqSuggestionDto>> SuggestQuestionnaireGroundedResearchQuestionsAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var starter = await db.ResearchStarters.AsNoTracking()
            .Include(s => s.Objectives)
            .Include(s => s.Questions)
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);

        await CanonicalResearchLifecycle.FilterDetachedGraphAsync(db, starter, workspaceId, cancellationToken).ConfigureAwait(false);
        var collected = await db.QuestionnaireRespondents.AnyAsync(r => db.ResearchQuestionnaires.Any(q => q.Id == r.QuestionnaireId && q.WorkspaceId == workspaceId && q.ResearcherId == researcherId), cancellationToken).ConfigureAwait(false);
        var questionnaires = await db.ResearchQuestionnaires.AsNoTracking()
            .Include(q => q.Questions).ThenInclude(qn => qn.Mappings)
            .AsSplitQuery()
            .Where(q => q.WorkspaceId == workspaceId && q.ResearcherId == researcherId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var suggestions = new List<QuestionnaireGroundedRqSuggestionDto>();
        var existingTexts = starter?.Questions
            .Select(q => q.QuestionText.Trim().ToLowerInvariant())
            .ToHashSet() ?? [];

        foreach (var q in questionnaires)
        {
            // Group analytical (non-demographic/non-PII) questionnaire items by section theme rather than
            // blindly turning every single survey item into a separate formal research question.
            var groupedBySection = q.Questions
                .Where(item => QuestionnaireClassification.Role(item) == QuestionnaireFieldRole.ResearchItem && !item.IsPotentialPiiField && !IsLikelyPiiOrMeta(item.QuestionText))
                .GroupBy(item => string.IsNullOrWhiteSpace(item.SectionTitle) ? "Core Survey Constructs" : item.SectionTitle.Trim())
                .ToList();

            foreach (var group in groupedBySection)
            {
                var items = group.OrderBy(i => i.DisplayOrder).ToList();
                if (items.Count == 0) continue;

                // Find if items in this section already map to a Research Starter objective
                var linkedObjId = items.Where(i => i.MappingStatus is QuestionnaireMappingStatus.Approved or QuestionnaireMappingStatus.Manual)
                    .SelectMany(i => i.Mappings)
                    .Select(m => m.ResearchObjectiveId)
                    .FirstOrDefault(id => id.HasValue);
                var linkedObj = linkedObjId.HasValue
                    ? starter?.Objectives.FirstOrDefault(o => o.Id == linkedObjId.Value)
                    : FindBestMatchingObjective(group.Key, items, starter?.Objectives);

                var proposed = items.Count == 1
                    ? $"What evidence concerning {group.Key.ToLowerInvariant()} is needed to address the documented research purpose of {q.Title}?"
                    : $"What patterns concerning {group.Key.ToLowerInvariant()}—specifically {SummarizeConstructs(items)}—are relevant to the documented research purpose of {q.Title}?";

                if (existingTexts.Contains(proposed.Trim().ToLowerInvariant())) continue;

                suggestions.Add(new QuestionnaireGroundedRqSuggestionDto(
                    ProposedResearchQuestion: proposed,
                    IsExactItemPromotion: false,
                    Rationale: (collected ? "Retrospective exploratory proposal after data collection; not a pre-established question. " : "")
                        + (items.Count == 1
                            ? "Construct-level proposal from instrument structure, not a copied questionnaire item. Review research intent, evidence and originating objectives."
                            : $"Synthesized from {items.Count} related questionnaire items in section \"{group.Key}\". Review originating objectives, study design and evidence; instrument wording alone does not establish causality."),
                    SourceQuestionnaireTitle: q.Title,
                    SectionTheme: group.Key,
                    SupportingQuestionIds: items.Select(i => i.Id).ToList(),
                    SupportingQuestionnaireItems: items.Select(i => $"{i.VariableCode}: {i.QuestionText}").ToList(),
                    RelatedObjectiveId: linkedObj?.Id,
                    RelatedObjectiveStatement: linkedObj?.Statement));
            }
        }

        return suggestions;
    }

    public async Task<int> ApproveResearchQuestionSuggestionsAsync(
        Guid workspaceId,
        IReadOnlyList<string> approvedQuestions,
        bool replaceExisting = false,
        CancellationToken cancellationToken = default)
    {
        var actor = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var grounded = await SuggestQuestionnaireGroundedResearchQuestionsAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var clean = approvedQuestions
            .Where(q => !string.IsNullOrWhiteSpace(q))
            .Select(q => q.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (clean.Count == 0) return 0;
        if (clean.Any(q => q.Length > ResearchQuestion.MaxQuestionLength)) throw new ArgumentException("Edit research questions to the supported length before approval; no wording was truncated.");

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var workspace = await db.Workspaces.SingleOrDefaultAsync(w => w.Id == workspaceId && w.OwnerResearcherId == actor, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException();
        if (workspace.Status != SkiliteScholar.Domain.Workspaces.WorkspaceStatus.Active) throw new InvalidOperationException("Restore this workspace before approving research questions.");
        var starter = await db.ResearchStarters
            .Include(s => s.Objectives)
            .Include(s => s.Questions)
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);
        if (starter is null) { starter = Domain.ResearchStarter.ResearchStarter.SeedFromWorkspace(workspace, timeProvider.GetUtcNow().UtcDateTime); db.ResearchStarters.Add(starter); }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        if (replaceExisting && starter.Questions.Count > 0)
            throw new InvalidOperationException("Use shared research-component review to revise or archive existing research questions after assessing their relationships. Existing identities were preserved.");

        var archived = await CanonicalResearchLifecycle.ArchivedAsync(db, workspaceId, cancellationToken).ConfigureAwait(false);
        var existingLower = starter.Questions.Where(q => !archived.Contains((AlignmentComponentKind.Question, q.Id))).Select(q => ResearchComponentRecognition.Normalize(q.QuestionText)).ToHashSet();
        var activeObjectives = starter.Objectives.Where(o => !archived.Contains((AlignmentComponentKind.Objective, o.Id))).Select(o => o.Id).ToHashSet();
        var collected = await db.QuestionnaireRespondents.AnyAsync(r => db.ResearchQuestionnaires.Any(q => q.Id == r.QuestionnaireId && q.WorkspaceId == workspaceId && q.ResearcherId == actor), cancellationToken).ConfigureAwait(false);
        db.ResearchAlignmentRevisions.Add(new() { Id = Guid.NewGuid(), WorkspaceId = workspaceId, ResearcherId = actor,
            Reason = "Prior canonical questions before explicitly approved analysis proposals", SnapshotJson = JsonSerializer.Serialize(starter.Questions.Select(q => new { q.Id, q.QuestionText, q.RelatedObjectiveIdsCsv, q.DisplayOrder }), JsonOpts), CreatedUtc = utcNow });
        var nextOrder = starter.Questions.Count;
        var added = 0;
        var approvedEntries = new List<ResearchAlignmentEntry>();

        foreach (var text in clean)
        {
            if (starter.Questions.Any(q => archived.Contains((AlignmentComponentKind.Question, q.Id)) && ResearchComponentRecognition.Normalize(q.QuestionText) == ResearchComponentRecognition.Normalize(text)))
                throw new InvalidOperationException("This question is archived. Restore its existing identity through shared research history rather than creating a duplicate.");
            if (!existingLower.Add(ResearchComponentRecognition.Normalize(text))) continue;
            var rq = new ResearchQuestion
            {
                Id = Guid.NewGuid(),
                ResearchStarterId = starter.Id,
                QuestionText = text,
                DisplayOrder = nextOrder++,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow
            };
            var origin = grounded.FirstOrDefault(g => ResearchComponentRecognition.Normalize(g.ProposedResearchQuestion) == ResearchComponentRecognition.Normalize(text));
            Guid? sourceQuestionnaire = null;
            if (origin is not null)
            {
                var supporting = await db.QuestionnaireQuestions.AsNoTracking().Include(i => i.Mappings)
                    .Where(i => origin.SupportingQuestionIds.Contains(i.Id) && db.ResearchQuestionnaires.Any(q => q.Id == i.QuestionnaireId && q.WorkspaceId == workspaceId && q.ResearcherId == actor))
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                sourceQuestionnaire = supporting.FirstOrDefault()?.QuestionnaireId;
                if (origin.RelatedObjectiveId is { } related && activeObjectives.Contains(related)
                    && supporting.Any(i => i.MappingStatus is QuestionnaireMappingStatus.Approved or QuestionnaireMappingStatus.Manual && i.Mappings.Any(m => m.ResearchObjectiveId == related)))
                    rq.SetRelatedObjectiveIds([related]);
            }
            starter.Questions.Add(rq);
            db.ResearchQuestions.Add(rq);
            var reason = collected ? "Researcher approved a retrospective/exploratory question after collection; this is not an original pre-established question."
                : "Researcher explicitly approved an analysis-workspace research-question proposal; relationships require review against shared objectives.";
            var suggestion = new AlignmentSuggestion(AlignmentComponentKind.Question, text, reason, SourceId: sourceQuestionnaire, TargetId: rq.Id, RelatedIds: rq.GetRelatedObjectiveIds());
            var approvedEntry = new ResearchAlignmentEntry { Id = Guid.NewGuid(), WorkspaceId = workspaceId, ResearcherId = actor,
                Kind = AlignmentComponentKind.Question, SourceId = sourceQuestionnaire, TargetId = rq.Id, Text = text, Method = "Reviewed analysis question suggestion", Explanation = reason,
                Status = AlignmentReviewStatus.Approved, DecisionKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("analysis-question:" + rq.Id))),
                DetailsJson = JsonSerializer.Serialize(suggestion, ResearchAlignmentService.Json), CreatedUtc = utcNow, UpdatedUtc = utcNow };
            db.ResearchAlignmentEntries.Add(approvedEntry); approvedEntries.Add(approvedEntry);
            added++;
        }

        if (added == 0) return 0; // Repeated approval must not churn canonical revisions or dependency refreshes.
        starter.UpdatedUtc = utcNow;
        starter.ConcurrencyVersion++; starter.ContextRevision++;
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != actor) throw new UnauthorizedAccessException("The researcher changed before question approval.");
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var currentInput = await ResearchAlignmentService.InputAsync(db, workspaceId, actor, cancellationToken).ConfigureAwait(false);
        foreach (var entry in approvedEntries) ResearchAlignmentService.PinApprovedEntry(entry, currentInput);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (currentUser.ResearcherId != actor || currentUser.IsLocked) throw new UnauthorizedAccessException("The researcher changed before question approval committed.");
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        contextChanges?.Publish(new(workspaceId, actor, starter.ContextRevision));
        return added;
    }

    public async Task<IReadOnlyList<ComprehensiveObjectiveTraceabilityDto>> BuildComprehensiveTraceabilityAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var starter = await db.ResearchStarters.AsNoTracking()
            .Include(s => s.Objectives)
            .Include(s => s.Questions)
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);
        await CanonicalResearchLifecycle.FilterDetachedGraphAsync(db, starter, workspaceId, cancellationToken).ConfigureAwait(false);
        if (starter is null || starter.Objectives.Count == 0) return [];

        var questionnaires = await db.ResearchQuestionnaires.AsNoTracking()
            .Include(q => q.Questions).ThenInclude(qn => qn.Mappings)
            .AsSplitQuery()
            .Where(q => q.WorkspaceId == workspaceId && q.ResearcherId == researcherId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var qRevById = questionnaires.ToDictionary(q => q.Id, q => (q.Title, q.DatasetRevision));

        var savedRuns = await db.ResearchAnalysisRuns.AsNoTracking()
            .Where(r => r.WorkspaceId == workspaceId && r.ResearcherId == researcherId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var qualThemes = await db.QualitativeThemeCodes.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && t.ResearcherId == researcherId && t.IsApproved)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var links = await db.ResearchTraceabilityLinks.AsNoTracking()
            .Where(l => l.WorkspaceId == workspaceId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var projectEvidence = await db.ProjectEvidenceItems.AsNoTracking()
            .Where(e => e.WorkspaceId == workspaceId)
            .ToDictionaryAsync(e => e.Id, e => e.Title, cancellationToken)
            .ConfigureAwait(false);

        var sources = await db.AcademicSources.AsNoTracking()
            .Where(s => s.WorkspaceId == workspaceId)
            .ToDictionaryAsync(s => s.Id, s => s.Title, cancellationToken)
            .ConfigureAwait(false);

        var sections = await db.ResearchDocumentSections.AsNoTracking()
            .Where(s => s.ResearchDocument != null && s.ResearchDocument.WorkspaceId == workspaceId && !s.IsArchivedByTemplateSync)
            .ToDictionaryAsync(s => s.Id, s => string.IsNullOrWhiteSpace(s.DisplayNumber) ? s.Title : $"{s.DisplayNumber} {s.Title}", cancellationToken)
            .ConfigureAwait(false);

        var qTextById = starter.Questions.ToDictionary(q => q.Id, q => q.QuestionText);
        var results = new List<ComprehensiveObjectiveTraceabilityDto>();

        foreach (var obj in starter.Objectives.OrderBy(o => o.DisplayOrder))
        {
            var objLinks = links.Where(l => l.ObjectiveId == obj.Id).ToList();
            var linkedRqs = objLinks
                .Where(l => l.ResearchQuestionId.HasValue && qTextById.ContainsKey(l.ResearchQuestionId.Value))
                .Select(l => qTextById[l.ResearchQuestionId!.Value])
                .Distinct()
                .ToList();

            var mappedSurveyItems = new List<string>();
            var mappedQuestionnaireIds = new HashSet<Guid>();
            foreach (var q in questionnaires)
            {
                foreach (var item in q.Questions.Where(qn => qn.Mappings.Any(m => m.ResearchObjectiveId == obj.Id)))
                {
                    mappedQuestionnaireIds.Add(q.Id);
                    mappedSurveyItems.Add($"{q.Title} · {item.VariableCode}: {item.QuestionText}");
                }
            }

            var matchingRuns = savedRuns.Where(r =>
            {
                var explicitObjIds = TryParseGuids(r.LinkedObjectiveIdsJson);
                return explicitObjIds.Contains(obj.Id) || mappedQuestionnaireIds.Contains(r.QuestionnaireId);
            }).ToList();

            var hasStale = matchingRuns.Any(r =>
                qRevById.TryGetValue(r.QuestionnaireId, out var qMeta) && qMeta.DatasetRevision != r.DatasetRevisionAtRun);

            var runSummaries = matchingRuns.Select(r =>
            {
                var staleTag = qRevById.TryGetValue(r.QuestionnaireId, out var qMeta) && qMeta.DatasetRevision != r.DatasetRevisionAtRun
                    ? " [Outdated — Dataset Updated]"
                    : string.Empty;
                return $"{r.Title} ({r.Status}){staleTag}";
            }).ToList();

            var matchingThemes = qualThemes
                .Where(t => TryParseGuids(t.LinkedObjectiveIdsJson).Contains(obj.Id) || mappedQuestionnaireIds.Contains(t.QuestionnaireId))
                .Select(t => t.ThemeName)
                .Distinct()
                .ToList();

            var linkedSources = objLinks
                .Where(l => l.ReferenceId.HasValue && sources.ContainsKey(l.ReferenceId.Value))
                .Select(l => sources[l.ReferenceId!.Value])
                .Distinct()
                .ToList();

            var linkedEvidence = objLinks
                .Where(l => l.ProjectEvidenceId.HasValue && projectEvidence.ContainsKey(l.ProjectEvidenceId.Value))
                .Select(l => projectEvidence[l.ProjectEvidenceId!.Value])
                .Distinct()
                .ToList();

            var linkedSections = objLinks
                .Where(l => l.SectionId.HasValue && sections.ContainsKey(l.SectionId.Value))
                .Select(l => sections[l.SectionId!.Value])
                .Distinct()
                .ToList();

            var isSoftwareObjective = SoftwareEngineeringKeywords.Any(k => obj.Statement.Contains(k, StringComparison.OrdinalIgnoreCase));
            var hasConfirmedLink = objLinks.Any(l => l.IsConfirmedByResearcher);
            var hasAnyEvidence = mappedSurveyItems.Count > 0 || runSummaries.Count > 0 || matchingThemes.Count > 0 ||
                                 linkedSources.Count > 0 || linkedEvidence.Count > 0;

            var nextActions = new List<string>();
            EvidenceMappingStatus status;
            string explanation;

            if (hasStale)
            {
                status = EvidenceMappingStatus.Outdated;
                explanation = "One or more linked statistical analysis runs were computed on an older dataset revision.";
                nextActions.Add("Re-run affected analyses in Research Analysis before finalizing report findings.");
            }
            else if (!hasAnyEvidence)
            {
                status = EvidenceMappingStatus.Missing;
                explanation = isSoftwareObjective
                    ? "No implementation, architecture, testing, or empirical evidence is linked to this objective yet."
                    : "No questionnaire items, statistical runs, or scholarly sources are mapped to this objective yet.";
                nextActions.Add(isSoftwareObjective
                    ? "Link relevant Project Evidence (architecture, code, test results) or confirm a Traceability link."
                    : "Map questionnaire variables in Questionnaires & Data or link scholarly sources in Research Writer.");
            }
            else if (hasConfirmedLink && (runSummaries.Count > 0 || linkedEvidence.Count > 0 || linkedSources.Count > 0) && linkedSections.Count > 0)
            {
                status = EvidenceMappingStatus.Confirmed;
                explanation = "Researcher-confirmed evidence and report section links are present (researcher review still governs whether the objective is fully achieved).";
            }
            else if (hasConfirmedLink)
            {
                status = EvidenceMappingStatus.Partial;
                explanation = "Some supporting evidence is confirmed, but linked report sections or findings are still incomplete.";
                nextActions.Add("Link this objective to the target manuscript section and insert reviewed findings.");
            }
            else
            {
                status = EvidenceMappingStatus.Suggested;
                explanation = "Supporting evidence was detected automatically and awaits explicit researcher confirmation.";
                nextActions.Add("Review and confirm the evidence mapping before citing it as verified support.");
            }

            results.Add(new ComprehensiveObjectiveTraceabilityDto(
                obj.Id, obj.Statement, status, explanation, hasStale,
                linkedRqs, mappedSurveyItems, runSummaries, matchingThemes,
                linkedSources, linkedEvidence, linkedSections, nextActions));
        }

        return results;
    }

    public async Task<IReadOnlyList<CitationVerificationDiagnosticDto>> VerifyManuscriptCitationsAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var doc = await db.ResearchDocuments.AsNoTracking()
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);
        if (doc is null) return [];

        var secById = doc.Sections.ToDictionary(s => s.Id, s => string.IsNullOrWhiteSpace(s.DisplayNumber) ? s.Title : $"{s.DisplayNumber} {s.Title}");
        var anchors = await db.DocumentCitationAnchors.AsNoTracking()
            .Where(a => a.ResearchDocumentId == doc.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var sources = await db.AcademicSources.AsNoTracking()
            .Include(s => s.Authors)
            .Include(s => s.Attachments)
            .AsSplitQuery()
            .Where(s => s.WorkspaceId == workspaceId)
            .ToDictionaryAsync(s => s.Id, cancellationToken)
            .ConfigureAwait(false);

        var diagnostics = new List<CitationVerificationDiagnosticDto>();
        foreach (var a in anchors)
        {
            var secTitle = secById.GetValueOrDefault(a.ResearchDocumentSectionId, "Manuscript Section");
            var label = string.IsNullOrWhiteSpace(a.Locator) ? $"[{a.CitationGroupKey}]" : $"[{a.CitationGroupKey}, {a.Locator}]";
            if (!a.ReferenceId.HasValue || !sources.TryGetValue(a.ReferenceId.Value, out var src))
            {
                diagnostics.Add(new CitationVerificationDiagnosticDto(
                    a.Id, a.ResearchDocumentSectionId, secTitle, a.ReferenceId, label, null,
                    CitationVerificationStatus.UnresolvedReference,
                    "The cited reference no longer exists in this workspace's Reference Library.",
                    ["Search the Reference Library to re-link the correct source", "Remove the unresolved citation anchor"]));
                continue;
            }

            var missingMeta = src.Authors.Count == 0 || !src.PublicationYear.HasValue || string.IsNullOrWhiteSpace(src.Title);
            var missingFile = src.Attachments.Count == 0;

            if (missingMeta)
            {
                diagnostics.Add(new CitationVerificationDiagnosticDto(
                    a.Id, a.ResearchDocumentSectionId, secTitle, src.Id, label, src.Title,
                    CitationVerificationStatus.MissingMetadata,
                    $"Bibliographic metadata is incomplete for \"{src.Title}\" (missing author, title, or publication year).",
                    ["Open References & Citations to complete missing bibliographic metadata", "Verify DOI/Crossref metadata"]));
            }
            else if (missingFile)
            {
                diagnostics.Add(new CitationVerificationDiagnosticDto(
                    a.Id, a.ResearchDocumentSectionId, secTitle, src.Id, label, src.Title,
                    CitationVerificationStatus.MissingAttachment,
                    $"Bibliographic record exists for \"{src.Title}\", but no full-text paper is attached to verify claim support.",
                    ["Upload the source PDF/DOCX in Sources & Evidence", "Manually verify the cited claim against the original publication"]));
            }
            else
            {
                diagnostics.Add(new CitationVerificationDiagnosticDto(
                    a.Id, a.ResearchDocumentSectionId, secTitle, src.Id, label, src.Title,
                    CitationVerificationStatus.Verified,
                    $"Bibliographic metadata and source attachment verified for \"{src.Title}\".",
                    ["Inspect supporting passages if verifying a specific empirical claim"]));
            }
        }

        return diagnostics;
    }

    public async Task<IReadOnlyList<StatisticalFindingContextSummaryDto>> BuildStatisticalContextSummariesAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // Load the same local graph used by workflow freshness checks. Only aggregate summaries
        // leave this method; respondent identifiers and raw/cleaned answers are never serialized.
        var contextQuestionnaires = await db.ResearchQuestionnaires.AsNoTracking()
            .Include(q => q.Questions).ThenInclude(i => i.Options)
            .Include(q => q.Questions).ThenInclude(i => i.Mappings)
            .Include(q => q.Respondents).ThenInclude(r => r.Values)
            .AsSplitQuery()
            .Where(q => q.WorkspaceId == workspaceId && q.ResearcherId == researcherId && q.Status != QuestionnaireStatus.Archived)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var qMeta = contextQuestionnaires.ToDictionary(q => q.Id, q => (q.Title, q.DatasetRevision, QuestionnaireClassification.IsSimulated(q)));

        var runs = await db.ResearchAnalysisRuns.AsNoTracking()
            .Where(r => r.WorkspaceId == workspaceId && r.ResearcherId == researcherId)
            .OrderByDescending(r => r.Status == AnalysisFindingStatus.ApprovedFinding)
            .ThenByDescending(r => r.UpdatedUtc)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var summaries = new List<StatisticalFindingContextSummaryDto>();
        var instruments = contextQuestionnaires.ToDictionary(q => q.Id);
        var currentGroups = new Dictionary<Guid, bool>();
        foreach (var group in runs.Where(r => QuestionnaireWorkflowRecords.IsAggregate(r.ParametersJson)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            currentGroups[group.Id] = instruments.TryGetValue(group.QuestionnaireId, out var instrument)
                && await QuestionnaireWorkflowService.IsCurrentAsync(db, instrument, group, cancellationToken).ConfigureAwait(false);
        }
        var canonicalRevision = await db.ResearchStarters.AsNoTracking().Where(s => s.WorkspaceId == workspaceId)
            .Select(s => (int?)s.ContextRevision).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        foreach (var r in runs)
        {
            var workflow = QuestionnaireWorkflowRecords.Read(r.ParametersJson);
            if (workflow?.Kind == "WholeQuestionnaireRun" || workflow?.IncludedInReport == false) continue;
            StatisticalAnalysisResultDto? parsed = null;
            try { parsed = JsonSerializer.Deserialize<StatisticalAnalysisResultDto>(r.ResultsJson, JsonOpts); } catch { }
            if (parsed is null || !parsed.Succeeded || parsed.WorkspaceId != workspaceId
                || parsed.QuestionnaireId != r.QuestionnaireId) continue;

            var meta = qMeta.TryGetValue(r.QuestionnaireId, out var m) ? m : (parsed.QuestionnaireTitle, r.DatasetRevisionAtRun, parsed.IsSimulated);
            // A child cannot certify its own parent. Missing or changed aggregate provenance
            // fails closed while the immutable stored calculation remains available for review.
            var stale = meta.Item2 != r.DatasetRevisionAtRun || workflow is not null
                && (workflow.CanonicalRevisionAtRun != canonicalRevision || !currentGroups.GetValueOrDefault(workflow.GroupId));
            if (!qMeta.ContainsKey(r.QuestionnaireId)) continue;
            parsed = parsed with { IsSimulated = parsed.IsSimulated || meta.Item3 };
            var metric = !string.IsNullOrWhiteSpace(parsed.PrimaryStatisticLabel) && parsed.PrimaryStatisticValue.HasValue
                ? $"{parsed.PrimaryStatisticLabel} = {parsed.PrimaryStatisticValue:F3}" +
                  (parsed.PValue.HasValue ? $", p = {parsed.PValue:F4}" : string.Empty)
                : $"Valid n = {parsed.ValidCount} (Missing = {parsed.MissingCount})";

            var excerpt = string.IsNullOrWhiteSpace(r.AcademicInterpretation)
                ? null
                : (r.AcademicInterpretation.Length > 360 ? r.AcademicInterpretation[..360] + "…" : r.AcademicInterpretation);

            summaries.Add(new StatisticalFindingContextSummaryDto(
                r.Id, r.Title, meta.Item1, r.DatasetRevisionAtRun, stale,
                r.Method, r.Status, parsed.ValidCount, parsed.MissingCount, metric, excerpt)
            {
                QuestionnaireId = r.QuestionnaireId, IsSimulated = parsed.IsSimulated,
                Population = parsed.TargetPopulation, Purpose = parsed.ResearchPurpose,
                EvidenceSummary = parsed.ProvenanceSummary + " | " + string.Join(" | ", parsed.Tables.Select(t => t.Title + ": "
                    + string.Join("; ", t.Rows.Select(row => string.Join(", ", t.Headers.Zip(row, (h, v) => h + "=" + v))))))
            });
        }

        return summaries;
    }

    private static bool IsLikelyPiiOrMeta(string text)
    {
        var lower = text.ToLowerInvariant();
        return lower.Contains("email") || lower.Contains("phone") || lower.Contains("full name") ||
               lower.Contains("your name") || lower.Contains("timestamp") || lower.Contains("student id");
    }

    private static string FormatFormalResearchQuestion(string raw)
    {
        var t = raw.Trim();
        return t.EndsWith('?') ? t : $"{t}?";
    }

    private static string SummarizeConstructs(List<QuestionnaireQuestion> items)
    {
        var labels = items.Take(3).Select(i => i.QuestionText.Trim().TrimEnd('?', '.')).ToList();
        return string.Join(", ", labels);
    }

    private static ResearchObjective? FindBestMatchingObjective(
        string sectionName,
        List<QuestionnaireQuestion> items,
        ICollection<ResearchObjective>? objectives)
    {
        if (objectives is null || objectives.Count == 0) return null;
        var corpus = (sectionName + " " + string.Join(" ", items.Select(i => i.QuestionText))).ToLowerInvariant();
        return objectives
            .Select(o => (Obj: o, Score: o.Statement.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Count(w => w.Length > 4 && corpus.Contains(w, StringComparison.Ordinal))))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .Select(x => x.Obj)
            .FirstOrDefault();
    }

    private static HashSet<Guid> TryParseGuids(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return (JsonSerializer.Deserialize<List<Guid>>(json, JsonOpts) ?? []).ToHashSet(); }
        catch { return []; }
    }

    private async Task<Guid> EnsureAuthorizedWorkspaceAsync(Guid workspaceId, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        await workspaceService.EnsureAuthorizedOwnerAsync(workspaceId, ct).ConfigureAwait(false);
        return currentUser.ResearcherId.Value;
    }
}
