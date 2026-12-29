using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Export;

/// <summary>
/// Non-destructive, revision-protected manuscript health assessment and atomic recovery service.
/// Detects and safely repairs deterministic structural/anchor defects (ghost citation anchors,
/// redundant leading structural headings, duplicate sibling orders) while flagging ambiguous
/// scholarly items (raw [E#] markers, broken references, missing figures, hierarchy orphans,
/// incomplete metadata) for explicit researcher review. Never fabricates citations and always
/// creates a protected PreRestoreBackup full-document checkpoint before mutating any row.
/// </summary>
public sealed class ManuscriptRecoveryService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    IDocumentVersionService versionService,
    IDocumentCitationService citationService,
    IUnifiedReferenceLibraryService referenceLibrary,
    TimeProvider timeProvider,
    ILogger<ManuscriptRecoveryService> logger,
    IBibliographicIdentityService? identityService = null,
    IDocumentFigureService? figureService = null,
    SkiliteScholar.Application.Abstractions.Caching.IMemoryCacheService? memoryCache = null) : IManuscriptRecoveryService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task<ManuscriptHealthReportDto> AssessHealthAndPreviewRecoveryAsync(
        Guid workspaceId,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var doc = await db.ResearchDocuments
            .AsNoTracking()
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document has not been initialized yet.");

        var activeSections = DocumentHierarchyHelper.OrderHierarchically(
            doc.Sections.Where(s => !s.IsArchivedByTemplateSync));

        var allAnchors = await db.DocumentCitationAnchors
            .AsNoTracking()
            .Where(a => a.WorkspaceId == workspaceId && a.ResearchDocumentId == doc.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var allRefs = await referenceLibrary.ListForWorkspaceAsync(workspaceId, cancellationToken: ct).ConfigureAwait(false);
        var refById = allRefs.ToDictionary(r => r.Id);

        var figAnchors = await db.DocumentFigureAnchors
            .AsNoTracking()
            .Where(f => f.WorkspaceId == workspaceId && f.ResearchDocumentId == doc.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var tableAnchors = await db.DocumentTableAnchors
            .AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && t.ResearchDocumentId == doc.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var tableCountBySec = tableAnchors.GroupBy(t => t.ResearchDocumentSectionId).ToDictionary(g => g.Key, g => g.Count());
        var figCountBySec = figAnchors.GroupBy(f => f.ResearchDocumentSectionId).ToDictionary(g => g.Key, g => g.Count());
        IReadOnlySet<string>? documentFigureLabels = figureService is null ? null :
            (await figureService.BuildListOfFiguresAsync(workspaceId, ct: ct).ConfigureAwait(false))
                .Entries.Where(f => !f.IsBrokenArtifact).Select(f => f.FigureNumberLabel).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sectionsForRepetition = new List<(Guid SectionId, string SectionHeading, AcademicSectionPurpose Purpose, IReadOnlyList<StructuredBlock> Blocks)>();
        var sectionsForDecisionScan = new List<(string SectionHeading, AcademicSectionPurpose Purpose, string PlainText)>();

        var starter = await db.ResearchStarters.AsNoTracking()
            .Include(s => s.CustomFields)
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId, ct)
            .ConfigureAwait(false);
        IReadOnlyList<ResearchDecisionRecordDto>? persistedDecisions = null;
        var decisionField = starter?.CustomFields.FirstOrDefault(f =>
            string.Equals(f.NormalizedName, ResearchDecisionGovernor.GovernedDecisionsStorageKey, StringComparison.OrdinalIgnoreCase));
        if (decisionField is not null && !string.IsNullOrWhiteSpace(decisionField.SerializedValue))
        {
            try
            {
                persistedDecisions = JsonSerializer.Deserialize<List<ResearchDecisionRecordDto>>(decisionField.SerializedValue, JsonOpts);
            }
            catch
            {
                persistedDecisions = null;
            }
        }

        var starterExt = starter is null ? null : new ResearchStarterExtendedProfileDto(
            TargetPopulation: starter.TargetPopulation,
            ResearchMethodology: starter.ResearchMethodology,
            DataCollectionMethods: starter.DataCollectionMethods,
            SoftwareDevelopmentMethodology: starter.SoftwareDevelopmentMethodology,
            TechnologyStack: starter.TechnologyStack,
            SystemArchitecture: starter.SystemArchitecture,
            ImplementationStatus: starter.ImplementationStatus,
            ProjectInstitution: starter.ProjectInstitution,
            GovernedDecisions: persistedDecisions);
        var governedDecisions = ResearchDecisionGovernor.ExtractEffectiveDecisions(workspaceId, starterExt);
        var implStatus = starter?.ImplementationStatus ?? ProjectImplementationStatus.Proposed;
        var diagById = await db.DiagramArtifacts
            .AsNoTracking()
            .Where(d => d.WorkspaceId == workspaceId)
            .ToDictionaryAsync(d => d.Id, ct)
            .ConfigureAwait(false);

        var findings = new List<ManuscriptRecoveryFindingDto>();
        if (identityService is not null)
        {
            var snapshots = allRefs.ToDictionary(r => r.Id, r => new BibliographicIdentitySnapshot(
                r.Title, r.Authors.Select(a => new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName)).ToArray(),
                r.PublicationYear, r.JournalOrConference, r.Publisher, r.Doi, r.SourceType));
            foreach (var reference in allRefs.Where(r => allAnchors.Any(a => a.ReferenceId == r.Id)))
            {
                var cached = CachedPublicationEvidence.Read(memoryCache, reference, currentUser.ResearcherId, timeProvider.GetUtcNow());
                var evidence = cached?.Candidate;
                var validation = identityService.ValidatePublicationDoiIdentity(snapshots[reference.Id],
                    resolvedDoiRegistryMetadata: evidence is null ? null : new(evidence.Title, evidence.Authors,
                        evidence.PublicationYear, evidence.JournalOrConference, evidence.Publisher, evidence.Doi, evidence.SourceType),
                    otherWorkspaceRecords: snapshots.Where(p => p.Key != reference.Id).Select(p => p.Value).ToArray());
                var quality = identityService.AssessQuality(reference.Title, snapshots[reference.Id].Authors,
                    reference.PublicationYear, reference.JournalOrConference, reference.Publisher, reference.Doi,
                    reference.Url, reference.PageRange, reference.SourceType, new Dictionary<string, MetadataFieldOrigin>());
                var titleIssues = quality.Issues.Where(issue => issue.Field == "title" && issue.Severity == "INVALID").ToArray();
                if (titleIssues.Length > 0)
                    findings.Add(new ManuscriptRecoveryFindingDto(
                        DeterministicFindingId("PUBLICATION_TITLE_QUALITY", reference.Id.ToString("N"), reference.Id),
                        RecoveryActionKind.FlagPublicationMetadataQuality, RecoveryFindingSeverity.Warning,
                        RecoveryConfidence.RequiresResearcherReview, null, "Reference Library", reference.Title,
                        "Review the article title against the original publication in References & Citations. No approved metadata has been changed.",
                        string.Join(" ", titleIssues.Select(issue => issue.Message)), reference.Id,
                        CanAutoApply: false, RequiresConfirmation: true));
                var conflict = validation.IsIdentityConflict;
                if (!conflict && validation.Status is PublicationDoiValidationStatus.NoDoi or PublicationDoiValidationStatus.VerifiedMatch) continue;
                findings.Add(new ManuscriptRecoveryFindingDto(
                    DeterministicFindingId("PUBLICATION_IDENTITY", reference.Id.ToString("N"), reference.Id),
                    conflict ? RecoveryActionKind.FlagPublicationIdentityConflict : RecoveryActionKind.FlagPublicationIdentityUnverified,
                    conflict ? (cached is null ? RecoveryFindingSeverity.Warning : RecoveryFindingSeverity.Critical) : RecoveryFindingSeverity.Info,
                    RecoveryConfidence.RequiresResearcherReview, null, "Reference Library",
                    reference.Title,
                    "Open References & Citations to inspect publication identity and compare metadata; no changes have been applied.",
                    conflict ? string.Join(" ", validation.Issues) : "Publication DOI identity has not been verified against independent registry or front-matter evidence in this scan.",
                    reference.Id, CanAutoApply: false, RequiresConfirmation: true));
            }
        }


        // 1. Hierarchy integrity assessment (orphans, cycles, self-parents, duplicate IDs, duplicate sibling order)
        var hierReport = DocumentHierarchyHelper.ValidateHierarchy(activeSections);
        foreach (var hIssue in hierReport.Issues)
        {
            var isDupOrder = hIssue.Code == "HIER_DUPLICATE_SIBLING_ORDER";
            var sec = activeSections.FirstOrDefault(s => s.Id == hIssue.SectionId);
            var heading = sec is null ? hIssue.SectionTitle : FormatHeading(sec);
            findings.Add(new ManuscriptRecoveryFindingDto(
                FindingId: DeterministicFindingId("HIER", hIssue.Code, hIssue.SectionId),
                ActionKind: isDupOrder ? RecoveryActionKind.NormalizeSiblingDisplayOrder : RecoveryActionKind.FlagHierarchyDefect,
                Severity: hIssue.IsCritical ? RecoveryFindingSeverity.Critical : RecoveryFindingSeverity.Warning,
                Confidence: isDupOrder ? RecoveryConfidence.DeterministicSafe : RecoveryConfidence.RequiresResearcherReview,
                SectionId: hIssue.SectionId,
                SectionHeading: heading,
                ExistingPreview: hIssue.Message,
                ProposedPreview: isDupOrder
                    ? "Reassign sequential sibling DisplayOrder values while preserving current deterministic reading order."
                    : "Preserve orphaned/malformed section content and repair parent assignment manually in Structure Editor.",
                Reason: hIssue.Message,
                TargetEntityId: hIssue.SectionId,
                CanAutoApply: isDupOrder,
                RequiresConfirmation: !isDupOrder));
        }

        // 2. Per-section structured content inspection: duplicate leading headings, raw [E#] markers, and ghost anchors
        var anchorsBySec = allAnchors.GroupBy(a => a.ResearchDocumentSectionId).ToDictionary(g => g.Key, g => g.ToList());
        var linkedReferenceIds = allAnchors.Where(anchor => anchor.ReferenceId.HasValue).Select(anchor => anchor.ReferenceId!.Value).Distinct().ToArray();
        var metadataHistory = linkedReferenceIds.Length == 0 ? [] : await db.ReferenceMetadataRevisions.AsNoTracking()
            .Where(revision => revision.WorkspaceId == workspaceId && linkedReferenceIds.Contains(revision.ReferenceId)).ToListAsync(ct).ConfigureAwait(false);
        var referencesById = allRefs.ToDictionary(reference => reference.Id);
        var citedRefIdsWithIncompleteMeta = new HashSet<Guid>();
        var citedInactiveRefIds = new HashSet<Guid>();

        foreach (var sec in activeSections)
        {
            var heading = FormatHeading(sec);
            var blocks = DeserializeBlocks(sec.StructuredContentJson);

            var sectionReferenceIds = anchorsBySec.GetValueOrDefault(sec.Id, []).Where(anchor => anchor.ReferenceId.HasValue)
                .Select(anchor => anchor.ReferenceId!.Value).ToHashSet();
            foreach (var review in SkiliteScholar.Infrastructure.Citations.ReferenceMetadataNarrativeReview.Detect(blocks,
                metadataHistory.Where(revision => sectionReferenceIds.Contains(revision.ReferenceId)), referencesById))
                findings.Add(new(DeterministicFindingId("NARRATIVE_METADATA_" + review.Field, sec.Id.ToString("N"), review.ReferenceId),
                    RecoveryActionKind.FlagNarrativeMetadataReview, RecoveryFindingSeverity.Warning, RecoveryConfidence.RequiresResearcherReview,
                    sec.Id, heading, review.Message, "Compare the corrected reference and review this passage.", review.PreviousValue,
                    review.ReferenceId, CanAutoApply: false, RequiresConfirmation: true));

            // 2a. Duplicate leading structural heading inside body
            if (blocks.Count > 0)
            {
                var stripped = ManuscriptSanitizationAndCitationResolver.StripDuplicateLeadingHeading(blocks, sec.DisplayNumber, sec.Title);
                if (stripped.Count < blocks.Count)
                {
                    var dupText = blocks[0].Runs is { Count: > 0 } runs0
                        ? string.Concat(runs0.Select(r => r.Text)).Trim()
                        : heading;
                    findings.Add(new ManuscriptRecoveryFindingDto(
                        FindingId: DeterministicFindingId("DUPHEAD", sec.Id.ToString("N"), sec.Id),
                        ActionKind: RecoveryActionKind.StripDuplicateLeadingHeading,
                        Severity: RecoveryFindingSeverity.Warning,
                        Confidence: RecoveryConfidence.DeterministicSafe,
                        SectionId: sec.Id,
                        SectionHeading: heading,
                        ExistingPreview: $"Leading body block duplicates structural heading: \"{dupText}\"",
                        ProposedPreview: "Remove redundant leading heading block while preserving all prose and internal subheadings.",
                        Reason: "Section body starts with a redundant copy of its structural heading, causing duplicated headings in preview and export.",
                        TargetEntityId: sec.Id,
                        CanAutoApply: true,
                        RequiresConfirmation: false));
                }
            }

            // 2b. Raw [E#] / legacy unresolved evidence markers (ALWAYS requires explicit researcher review)
            var rawMarkers = ManuscriptSanitizationAndCitationResolver.FindUnresolvedEvidenceMarkers(blocks);
            foreach (var marker in rawMarkers)
            {
                findings.Add(new ManuscriptRecoveryFindingDto(
                    FindingId: DeterministicFindingId("RAWMARKER", $"{sec.Id:N}:{marker.Marker}", sec.Id),
                    ActionKind: RecoveryActionKind.FlagRawEvidenceMarker,
                    Severity: RecoveryFindingSeverity.Critical,
                    Confidence: RecoveryConfidence.RequiresResearcherReview,
                    SectionId: sec.Id,
                    SectionHeading: heading,
                    ExistingPreview: marker.Excerpt,
                    ProposedPreview: $"Resolve {marker.Marker} via Review & Repair Citations by selecting the verified source.",
                    Reason: $"Unresolved internal evidence marker {marker.Marker} cannot be safely mapped without researcher confirmation.",
                    TargetEntityId: sec.Id,
                    CanAutoApply: false,
                    RequiresConfirmation: true));
            }

            // 2b-ii. Phase 7B.6B: Incomplete / abruptly terminated prose or internal subsection endings (zero AI credits, non-destructive)
            var incompleteFindings = AcademicCompletenessAnalyzer.AssessStructuredBlocks(blocks, heading);
            foreach (var inc in incompleteFindings)
            {
                findings.Add(new ManuscriptRecoveryFindingDto(
                    FindingId: DeterministicFindingId("INCOMPLETE", $"{sec.Id:N}:{inc.Code}:{inc.SectionOrSubheading}", sec.Id),
                    ActionKind: RecoveryActionKind.FlagIncompleteContent,
                    Severity: inc.IsCritical ? RecoveryFindingSeverity.Critical : RecoveryFindingSeverity.Warning,
                    Confidence: RecoveryConfidence.RequiresResearcherReview,
                    SectionId: sec.Id,
                    SectionHeading: inc.SectionOrSubheading,
                    ExistingPreview: inc.Excerpt,
                    ProposedPreview: inc.SuggestedAction,
                    Reason: inc.Reason,
                    TargetEntityId: sec.Id,
                    CanAutoApply: false,
                    RequiresConfirmation: true));
            }

            // 2b-iii. Phase 7B.6C-D: Missing promised tables/figures (UAT-003), placeholder writing (UAT-005), and repetition input (UAT-006)
            var secPurpose = AcademicContentPlanner.ClassifyPurpose(sec.Classification, heading);
            sectionsForRepetition.Add((sec.Id, heading, secPurpose, blocks));
            if (!string.IsNullOrWhiteSpace(sec.PlainTextSnapshot))
            {
                sectionsForDecisionScan.Add((heading, secPurpose, sec.PlainTextSnapshot));

                // 2b-iv. Phase 7B.6E: Unconfirmed / conflicting project decisions & proposal-stage findings guard (0 AI credits, non-destructive)
                var decConflicts = ResearchDecisionGovernor.DetectDecisionConflicts(
                    heading, secPurpose, sec.PlainTextSnapshot, governedDecisions, implStatus, isDiagramSource: false);
                foreach (var dc in decConflicts)
                {
                    findings.Add(new ManuscriptRecoveryFindingDto(
                        FindingId: DeterministicFindingId("DECCONFLICT", $"{sec.Id:N}:{dc.Code}:{dc.ConflictingValue}", sec.Id),
                        ActionKind: RecoveryActionKind.FlagUnconfirmedDecisionConflict,
                        Severity: dc.IsCritical ? RecoveryFindingSeverity.Critical : RecoveryFindingSeverity.Warning,
                        Confidence: RecoveryConfidence.RequiresResearcherReview,
                        SectionId: sec.Id,
                        SectionHeading: heading,
                        ExistingPreview: dc.Excerpt,
                        ProposedPreview: dc.SuggestedAction,
                        Reason: dc.Reason,
                        TargetEntityId: sec.Id,
                        CanAutoApply: false,
                        RequiresConfirmation: true));
                }
            }

            var missingArtefacts = AcademicQualityAnalyzer.DetectMissingArtefacts(
                blocks,
                heading,
                tableCountBySec.GetValueOrDefault(sec.Id, 0),
                figCountBySec.GetValueOrDefault(sec.Id, 0), documentFigureLabels);
            foreach (var ma in missingArtefacts)
            {
                findings.Add(new ManuscriptRecoveryFindingDto(
                    FindingId: DeterministicFindingId("MISSINGART", $"{sec.Id:N}:{ma.ExpectedArtefactType}:{ma.Excerpt}", sec.Id),
                    ActionKind: RecoveryActionKind.FlagMissingArtefact,
                    Severity: RecoveryFindingSeverity.Critical,
                    Confidence: RecoveryConfidence.RequiresResearcherReview,
                    SectionId: sec.Id,
                    SectionHeading: heading,
                    ExistingPreview: ma.Excerpt,
                    ProposedPreview: ma.SuggestedAction,
                    Reason: ma.Reason,
                    TargetEntityId: sec.Id,
                    CanAutoApply: false,
                    RequiresConfirmation: true));
            }

            var placeholder = AcademicQualityAnalyzer.DetectPlaceholderWriting(blocks, heading, secPurpose);
            if (placeholder is not null)
            {
                findings.Add(new ManuscriptRecoveryFindingDto(
                    FindingId: DeterministicFindingId("PLACEHOLDER", sec.Id.ToString("N"), sec.Id),
                    ActionKind: RecoveryActionKind.FlagPlaceholderSection,
                    Severity: RecoveryFindingSeverity.Warning,
                    Confidence: RecoveryConfidence.RequiresResearcherReview,
                    SectionId: sec.Id,
                    SectionHeading: heading,
                    ExistingPreview: $"{placeholder.WordCount} words ({placeholder.PromissoryPhraseCount} promissory placeholder phrase(s))",
                    ProposedPreview: placeholder.SuggestedAction,
                    Reason: placeholder.Reason,
                    TargetEntityId: sec.Id,
                    CanAutoApply: false,
                    RequiresConfirmation: true));
            }

            // 2c. Ghost, broken, inactive, and incomplete-metadata citation anchors
            if (anchorsBySec.TryGetValue(sec.Id, out var secAnchors))
            {
                var visibleIds = CollectVisibleAnchorIds(blocks);
                var visibleGroupKeys = secAnchors
                    .Where(a => visibleIds.Contains(a.Id) && !string.IsNullOrWhiteSpace(a.CitationGroupKey))
                    .Select(a => a.CitationGroupKey)
                    .ToHashSet(StringComparer.Ordinal);

                foreach (var anchor in secAnchors)
                {
                    var isGhost = (blocks.Count > 0 || sec.LastSavedUtc.HasValue) &&
                        !visibleIds.Contains(anchor.Id) &&
                        (string.IsNullOrWhiteSpace(anchor.CitationGroupKey) || !visibleGroupKeys.Contains(anchor.CitationGroupKey));

                    if (isGhost)
                    {
                        var refTitle = anchor.ReferenceId.HasValue && refById.TryGetValue(anchor.ReferenceId.Value, out var r)
                            ? r.Title
                            : "Unknown Reference";
                        findings.Add(new ManuscriptRecoveryFindingDto(
                            FindingId: DeterministicFindingId("GHOST", anchor.Id.ToString("N"), anchor.Id),
                            ActionKind: RecoveryActionKind.PruneGhostCitationAnchor,
                            Severity: RecoveryFindingSeverity.Warning,
                            Confidence: RecoveryConfidence.RequiresResearcherReview,
                            SectionId: sec.Id,
                            SectionHeading: heading,
                            ExistingPreview: $"Orphaned citation anchor for \"{refTitle}\" not present in section prose.",
                            ProposedPreview: "Review disconnected citation against manuscript, table cells and revision history before reconnecting or retiring it.",
                            Reason: "Stored citation anchor is absent from current structured inline runs; this alone does not establish that deletion is safe.",
                            TargetEntityId: anchor.Id,
                            CanAutoApply: false,
                            RequiresConfirmation: true));
                        continue;
                    }

                    if (!anchor.ReferenceId.HasValue || !refById.TryGetValue(anchor.ReferenceId.Value, out var wRef))
                    {
                        findings.Add(new ManuscriptRecoveryFindingDto(
                            FindingId: DeterministicFindingId("BROKENREF", anchor.Id.ToString("N"), anchor.Id),
                            ActionKind: RecoveryActionKind.FlagBrokenReferenceAnchor,
                            Severity: RecoveryFindingSeverity.Critical,
                            Confidence: RecoveryConfidence.RequiresResearcherReview,
                            SectionId: sec.Id,
                            SectionHeading: heading,
                            ExistingPreview: $"Broken citation anchor (ID {anchor.Id:N}) points to a missing or deleted reference.",
                            ProposedPreview: "Re-link to an existing verified reference or remove the broken citation manually.",
                            Reason: "Target reference record does not exist in this workspace.",
                            TargetEntityId: anchor.Id,
                            CanAutoApply: false,
                            RequiresConfirmation: true));
                        continue;
                    }

                    if (!wRef.ActiveInReportCitations && citedInactiveRefIds.Add(wRef.Id))
                    {
                        findings.Add(new ManuscriptRecoveryFindingDto(
                            FindingId: DeterministicFindingId("INACTIVEREF", wRef.Id.ToString("N"), wRef.Id),
                            ActionKind: RecoveryActionKind.FlagInactiveCitedReference,
                            Severity: RecoveryFindingSeverity.Warning,
                            Confidence: RecoveryConfidence.RequiresResearcherReview,
                            SectionId: sec.Id,
                            SectionHeading: heading,
                            ExistingPreview: $"Cited reference \"{wRef.Title}\" is marked inactive/excluded from report citations.",
                            ProposedPreview: "Enable 'Active in Report Citations' in Reference Library or replace the citation.",
                            Reason: "Manuscript cites a reference currently excluded from report citation scope.",
                            TargetEntityId: wRef.Id,
                            CanAutoApply: false,
                            RequiresConfirmation: true));
                    }

                    if (wRef.Completeness.MissingFields.Count > 0 && citedRefIdsWithIncompleteMeta.Add(wRef.Id))
                    {
                        var missing = string.Join(", ", wRef.Completeness.MissingFields);
                        findings.Add(new ManuscriptRecoveryFindingDto(
                            FindingId: DeterministicFindingId("INCOMPLETEMETA", wRef.Id.ToString("N"), wRef.Id),
                            ActionKind: RecoveryActionKind.FlagIncompleteCitedMetadata,
                            Severity: RecoveryFindingSeverity.Warning,
                            Confidence: RecoveryConfidence.RequiresResearcherReview,
                            SectionId: sec.Id,
                            SectionHeading: heading,
                            ExistingPreview: $"Cited reference \"{wRef.Title}\" is missing metadata: {missing}.",
                            ProposedPreview: "Complete or reconcile bibliographic fields in Reference Library.",
                            Reason: "Incomplete bibliographic metadata degrades exported bibliography quality.",
                            TargetEntityId: wRef.Id,
                            CanAutoApply: false,
                            RequiresConfirmation: true));
                    }
                }
            }
        }

        // 2d. Phase 7B.6D + 7E.3: Full repetition scan without silent truncation (zero AI credits; never deletes paragraphs automatically)
        var repetitions = AcademicQualityAnalyzer.AssessCrossSectionRepetition(sectionsForRepetition);
        foreach (var rep in repetitions)
        {
            findings.Add(new ManuscriptRecoveryFindingDto(
                FindingId: DeterministicFindingId("REPETITION", $"{rep.SourceSectionId:N}:{rep.RepeatedSectionId:N}:{rep.Excerpt}", rep.RepeatedSectionId),
                ActionKind: RecoveryActionKind.FlagCrossSectionRepetition,
                Severity: RecoveryFindingSeverity.Warning,
                Confidence: RecoveryConfidence.RequiresResearcherReview,
                SectionId: rep.RepeatedSectionId,
                SectionHeading: rep.RepeatedSectionHeading,
                ExistingPreview: rep.Excerpt,
                ProposedPreview: rep.SuggestedImprovement,
                Reason: rep.Explanation,
                TargetEntityId: rep.RepeatedSectionId,
                CanAutoApply: false,
                RequiresConfirmation: true));
        }

        // 2e. Phase 7B.6E: Cross-section sample-size consistency & citation concentration advisory (0 AI credits)
        foreach (var ssConflict in ResearchDecisionGovernor.DetectCrossSectionSampleSizeConflicts(sectionsForDecisionScan))
        {
            findings.Add(new ManuscriptRecoveryFindingDto(
                FindingId: DeterministicFindingId("SAMPLESIZE", $"{ssConflict.SectionHeading}:{ssConflict.ConflictingValue}", doc.Id),
                ActionKind: RecoveryActionKind.FlagUnconfirmedDecisionConflict,
                Severity: RecoveryFindingSeverity.Critical,
                Confidence: RecoveryConfidence.RequiresResearcherReview,
                SectionId: null,
                SectionHeading: ssConflict.SectionHeading,
                ExistingPreview: ssConflict.Excerpt,
                ProposedPreview: ssConflict.SuggestedAction,
                Reason: ssConflict.Reason,
                TargetEntityId: doc.Id,
                CanAutoApply: false,
                RequiresConfirmation: true));
        }

        // Use the same current-content scope as bibliography and export, never historical DB row totals.
        var bibliography = await citationService.BuildBibliographyReportAsync(workspaceId, ct).ConfigureAwait(false);
        var citeCounts = bibliography.CitedReferences.ToDictionary(r => r.ReferenceId, r => r.CitationCount);
        var concentration = EvidenceSufficiencyAnalyzer.AssessCitationConcentration(citeCounts);
        if (concentration.IsConcentrated)
        {
            findings.Add(new ManuscriptRecoveryFindingDto(
                FindingId: DeterministicFindingId("CITECONC", doc.Id.ToString("N"), doc.Id),
                ActionKind: RecoveryActionKind.FlagEvidenceSufficiencyGap,
                Severity: RecoveryFindingSeverity.Warning,
                Confidence: RecoveryConfidence.RequiresResearcherReview,
                SectionId: null,
                SectionHeading: "Manuscript Evidence Diversity",
                ExistingPreview: $"{concentration.TopTwoSourcesSharePercent:F1}% of {concentration.TotalCitationMentions} citations come from 2 sources.",
                ProposedPreview: "Review whether additional peer-reviewed sources should be incorporated for balanced scholarly coverage.",
                Reason: concentration.Explanation,
                TargetEntityId: doc.Id,
                CanAutoApply: false,
                RequiresConfirmation: true));
        }

        // 3. Missing figure PNG assets on disk
        var secById = activeSections.ToDictionary(s => s.Id);
        foreach (var fig in figAnchors)
        {
            if (!secById.TryGetValue(fig.ResearchDocumentSectionId, out var sec)) continue;
            if (fig.DiagramArtifactId.HasValue && diagById.TryGetValue(fig.DiagramArtifactId.Value, out var diag))
            {
                if (!string.IsNullOrWhiteSpace(diag.RenderedPngRelativePath) && !File.Exists(diag.RenderedPngRelativePath))
                {
                    findings.Add(new ManuscriptRecoveryFindingDto(
                        FindingId: DeterministicFindingId("MISSINGFIG", fig.Id.ToString("N"), fig.Id),
                        ActionKind: RecoveryActionKind.FlagMissingFigureAsset,
                        Severity: RecoveryFindingSeverity.Warning,
                        Confidence: RecoveryConfidence.RequiresResearcherReview,
                        SectionId: sec.Id,
                        SectionHeading: FormatHeading(sec),
                        ExistingPreview: $"Figure \"{fig.Caption}\" asset not found at '{diag.RenderedPngRelativePath}'.",
                        ProposedPreview: "Re-render diagram in Diagram Studio or reattach the figure image.",
                        Reason: "Referenced figure PNG file is missing on disk.",
                        TargetEntityId: fig.Id,
                        CanAutoApply: false,
                        RequiresConfirmation: true));
                }
            }
        }

        // 4. Stale statistical results detection (0 AI credits)
        var analysisRuns = await db.ResearchAnalysisRuns.AsNoTracking()
            .Where(r => r.WorkspaceId == workspaceId)
            .ToDictionaryAsync(r => r.Id, ct)
            .ConfigureAwait(false);
        var questionnaires = await db.ResearchQuestionnaires.AsNoTracking()
            .Where(q => q.WorkspaceId == workspaceId)
            .ToDictionaryAsync(q => q.Id, q => q.DatasetRevision, ct)
            .ConfigureAwait(false);

        foreach (var sec in activeSections)
        {
            var secBlocks = DeserializeBlocks(sec.StructuredContentJson);
            var seenRunIds = new HashSet<Guid>();
            foreach (var blk in secBlocks)
            {
                var runId = blk.AnalysisRunId ?? blk.Image?.AnalysisRunId;
                var revAtRun = blk.DatasetRevisionAtRun ?? blk.Image?.DatasetRevisionAtRun;
                if (!runId.HasValue || !seenRunIds.Add(runId.Value)) continue;

                if (analysisRuns.TryGetValue(runId.Value, out var run)
                    && questionnaires.TryGetValue(run.QuestionnaireId, out var currentRev)
                    && (revAtRun ?? run.DatasetRevisionAtRun) < currentRev)
                {
                    findings.Add(new ManuscriptRecoveryFindingDto(
                        FindingId: DeterministicFindingId("STALESTAT", $"{sec.Id:N}:{run.Id:N}", run.Id),
                        ActionKind: RecoveryActionKind.FlagStaleStatisticalResult,
                        Severity: RecoveryFindingSeverity.Warning,
                        Confidence: RecoveryConfidence.RequiresResearcherReview,
                        SectionId: sec.Id,
                        SectionHeading: FormatHeading(sec),
                        ExistingPreview: $"Statistical result \"{run.Title}\" was computed on dataset revision {revAtRun ?? run.DatasetRevisionAtRun}, but current revision is {currentRev}.",
                        ProposedPreview: "Re-run the statistical analysis on the latest dataset and update the inserted table/chart.",
                        Reason: "Embedded statistical evidence is stale relative to the updated dataset.",
                        TargetEntityId: run.Id,
                        CanAutoApply: false,
                        RequiresConfirmation: true));
                }
            }
        }

        // 5. Pending unconfirmed AI recommendations in governed decisions
        var pendingDecisions = governedDecisions.Where(d => d.State == ResearchDecisionState.ProposedByAi).ToList();
        foreach (var pd in pendingDecisions)
        {
            findings.Add(new ManuscriptRecoveryFindingDto(
                FindingId: DeterministicFindingId("PENDINGDEC", pd.DecisionId.ToString("N"), pd.DecisionId),
                ActionKind: RecoveryActionKind.FlagUnconfirmedDecisionConflict,
                Severity: RecoveryFindingSeverity.Warning,
                Confidence: RecoveryConfidence.RequiresResearcherReview,
                SectionId: null,
                SectionHeading: $"Research Decision ({pd.Category})",
                ExistingPreview: $"Pending AI recommendation: {pd.Label} = {pd.Value}",
                ProposedPreview: "Approve, edit, defer, or reject this decision in the Researcher Decision Manager.",
                Reason: "AI-recommended research decision has not yet been confirmed by the researcher.",
                TargetEntityId: pd.DecisionId,
                CanAutoApply: false,
                RequiresConfirmation: true));
        }

        var criticalCount = findings.Count(f => f.Severity == RecoveryFindingSeverity.Critical);
        var warningCount = findings.Count(f => f.Severity == RecoveryFindingSeverity.Warning);
        var autoFixable = findings.Count(f => f.CanAutoApply);
        var manualReview = findings.Count(f => !f.CanAutoApply);
        var docRev = doc.Sections.Sum(s => s.ConcurrencyVersion);

        var integrityOverview = BuildIntegrityOverview(findings, concentration, pendingDecisions.Count);

        return new ManuscriptHealthReportDto(
            workspaceId, doc.Id, docRev,
            IsHealthy: findings.Count == 0,
            criticalCount, warningCount, autoFixable, manualReview,
            findings,
            timeProvider.GetUtcNow(),
            integrityOverview);
    }

    private static AcademicIntegrityOverviewDto BuildIntegrityOverview(
        IReadOnlyList<ManuscriptRecoveryFindingDto> findings,
        SourceConcentrationAdvisoryDto concentration,
        int pendingDecisionsCount)
    {
        int CountKind(params RecoveryActionKind[] kinds) => findings.Count(f => kinds.Contains(f.ActionKind));
        var missingTables = findings.Count(f => f.ActionKind == RecoveryActionKind.FlagMissingTable
            || (f.ActionKind == RecoveryActionKind.FlagMissingArtefact && f.Reason.Contains("table", StringComparison.OrdinalIgnoreCase)));
        var missingDiagrams = findings.Count(f => f.ActionKind == RecoveryActionKind.FlagMissingDiagram
            || (f.ActionKind == RecoveryActionKind.FlagMissingArtefact && (f.Reason.Contains("diagram", StringComparison.OrdinalIgnoreCase) || f.Reason.Contains("figure", StringComparison.OrdinalIgnoreCase) || f.Reason.Contains("gantt", StringComparison.OrdinalIgnoreCase))));
        var conflictingDecisions = findings.Count(f => f.ActionKind == RecoveryActionKind.FlagUnconfirmedDecisionConflict && !f.SectionHeading.StartsWith("Research Decision (", StringComparison.Ordinal));
        var evidenceGaps = findings.Count(f => f.ActionKind == RecoveryActionKind.FlagEvidenceSufficiencyGap && f.SectionHeading != "Manuscript Evidence Diversity");
        var concentrationCount = concentration.IsConcentrated ? 1 : 0;

        var indicators = new List<AcademicIntegrityIndicatorDto>
        {
            new("evidence_gaps", "Evidence Gaps", evidenceGaps, evidenceGaps > 0, "Add peer-reviewed full-text sources or review retrieved passages."),
            new("unsupported_claims", "Unsupported Claims", CountKind(RecoveryActionKind.FlagUnsupportedClaim, RecoveryActionKind.FlagRawEvidenceMarker), CountKind(RecoveryActionKind.FlagUnsupportedClaim, RecoveryActionKind.FlagRawEvidenceMarker) > 0, "Resolve raw evidence markers and add verified citations."),
            new("citation_concentration", "Citation Concentration", concentrationCount, concentrationCount > 0, concentration.Explanation),
            new("unconfirmed_decisions", "Unconfirmed Decisions", pendingDecisionsCount, pendingDecisionsCount > 0, "Approve, edit, defer, or reject pending AI recommendations."),
            new("conflicting_decisions", "Conflicting Decisions", conflictingDecisions, conflictingDecisions > 0, "Reconcile manuscript sections or diagrams that contradict approved decisions."),
            new("missing_tables", "Missing Tables", missingTables, missingTables > 0, "Insert or approve the promised structured academic table."),
            new("missing_diagrams", "Missing Diagrams", missingDiagrams, missingDiagrams > 0, "Preview, approve, and insert the promised diagram in Diagram Studio."),
            new("incomplete_sections", "Incomplete Sections", CountKind(RecoveryActionKind.FlagIncompleteContent), CountKind(RecoveryActionKind.FlagIncompleteContent) > 0, "Use Continue Writing or complete truncated sentences."),
            new("repetitive_content", "Repetitive Content", CountKind(RecoveryActionKind.FlagCrossSectionRepetition), CountKind(RecoveryActionKind.FlagCrossSectionRepetition) > 0, "Differentiate overlapping cross-section paragraphs."),
            new("placeholder_writing", "Placeholder Writing", CountKind(RecoveryActionKind.FlagPlaceholderSection), CountKind(RecoveryActionKind.FlagPlaceholderSection) > 0, "Replace descriptive meta-placeholder prose with substantive academic writing."),
            new("metadata_conflicts", "Metadata Conflicts", CountKind(RecoveryActionKind.FlagIncompleteCitedMetadata, RecoveryActionKind.FlagInactiveCitedReference, RecoveryActionKind.FlagPublicationIdentityConflict, RecoveryActionKind.FlagPublicationMetadataQuality, RecoveryActionKind.FlagNarrativeMetadataReview), CountKind(RecoveryActionKind.FlagIncompleteCitedMetadata, RecoveryActionKind.FlagInactiveCitedReference, RecoveryActionKind.FlagPublicationIdentityConflict, RecoveryActionKind.FlagPublicationMetadataQuality, RecoveryActionKind.FlagNarrativeMetadataReview) > 0, "Verify cited reference metadata in Reference Library."),
            new("unverified_publications", "Unverified Publication Identity", CountKind(RecoveryActionKind.FlagPublicationIdentityUnverified), CountKind(RecoveryActionKind.FlagPublicationIdentityUnverified) > 0, "Review independent publication identity evidence in References & Citations."),
            new("broken_cross_refs", "Broken Cross-References", CountKind(RecoveryActionKind.FlagBrokenReferenceAnchor, RecoveryActionKind.PruneGhostCitationAnchor, RecoveryActionKind.FlagMissingFigureAsset), CountKind(RecoveryActionKind.FlagBrokenReferenceAnchor, RecoveryActionKind.PruneGhostCitationAnchor, RecoveryActionKind.FlagMissingFigureAsset) > 0, "Repair or prune broken citation and figure anchors."),
            new("stale_statistics", "Stale Statistical Evidence", CountKind(RecoveryActionKind.FlagStaleStatisticalResult), CountKind(RecoveryActionKind.FlagStaleStatisticalResult) > 0, "Re-run statistical analyses against the latest dataset revision.")
        };

        return new AcademicIntegrityOverviewDto(
            indicators,
            "Advisory academic integrity summary (0 AI credits). Clicking any indicator filters findings and navigates to the affected section without automatically altering your manuscript.");
    }

    public async Task<ApplyManuscriptRecoveryResultDto> ApplyRecoveryAsync(
        ApplyManuscriptRecoveryRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, ct).ConfigureAwait(false);

        var health = await AssessHealthAndPreviewRecoveryAsync(request.WorkspaceId, ct).ConfigureAwait(false);
        if (request.ExpectedDocumentRevision.HasValue && request.ExpectedDocumentRevision.Value != health.DocumentRevision)
            throw new DocumentConcurrencyException("The manuscript changed after correction preview. Rescan and review the corrections again.");
        var selectedSet = request.SelectedFindingIds is { Count: > 0 }
            ? request.SelectedFindingIds.ToHashSet()
            : null;

        // STRICT SAFETY GUARD: Only apply deterministic safe fixes; NEVER auto-fabricate or silently alter ambiguous items.
        var toApply = health.Findings
            .Where(f => f.CanAutoApply && f.Confidence == RecoveryConfidence.DeterministicSafe &&
                        (request.ApplyAllSafeFixes || (selectedSet is not null && selectedSet.Contains(f.FindingId))))
            .ToList();

        if (toApply.Count == 0)
        {
            return new ApplyManuscriptRecoveryResultDto(
                Succeeded: true,
                BackupVersionId: null,
                AppliedFixCount: 0,
                RemainingManualReviewCount: health.ManualReviewCount,
                PrunedGhostAnchors: 0,
                StrippedDuplicateHeadings: 0,
                NormalizedSiblingOrders: 0,
                Summary: "No safe automated recovery actions were selected or required.");
        }

        // 1. Always capture a protected full-document PreRestoreBackup checkpoint BEFORE modifying any row!
        var backup = await versionService.CreateCheckpointAsync(new CreateDocumentVersionRequest(
            WorkspaceId: request.WorkspaceId,
            SectionId: null,
            Scope: DocumentVersionScope.FullDocument,
            Reason: DocumentVersionReason.PreRestoreBackup,
            Label: $"Pre-Recovery Backup ({timeProvider.GetUtcNow():yyyy-MM-dd HH:mm})",
            ChangeDescription: $"Automatic immutable safety backup before applying {toApply.Count} manuscript recovery action(s).",
            IsProtected: true), ct).ConfigureAwait(false);

        var prunedGhosts = 0;
        var strippedHeadings = 0;
        var normalizedOrders = 0;
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            var doc = await db.ResearchDocuments
                .Include(d => d.Sections)
                .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId, ct)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException("Research document not found.");

            var secById = doc.Sections.ToDictionary(s => s.Id);
            var currentRevision = doc.Sections.Sum(s => s.ConcurrencyVersion);
            if (currentRevision != health.DocumentRevision)
                throw new DocumentConcurrencyException("The manuscript changed during recovery preparation. Rescan before applying corrections.");

            // A. Strip redundant leading structural headings
            foreach (var f in toApply.Where(x => x.ActionKind == RecoveryActionKind.StripDuplicateLeadingHeading && x.SectionId.HasValue))
            {
                if (!secById.TryGetValue(f.SectionId!.Value, out var sec)) continue;
                var blocks = DeserializeBlocks(sec.StructuredContentJson);
                var stripped = ManuscriptSanitizationAndCitationResolver.StripDuplicateLeadingHeading(blocks, sec.DisplayNumber, sec.Title);
                if (stripped.Count < blocks.Count)
                {
                    var updated = new StructuredSectionContent(1, stripped);
                    sec.StructuredContentJson = JsonSerializer.Serialize(updated, JsonOpts);
                    sec.PlainTextSnapshot = ExtractPlainText(stripped);
                    sec.WordCount = CountWords(sec.PlainTextSnapshot);
                    sec.CharacterCount = sec.PlainTextSnapshot.Length;
                    sec.UpdatedUtc = utcNow;
                    sec.LastSavedUtc = utcNow;
                    sec.ConcurrencyVersion++;
                    strippedHeadings++;
                }
            }

            // B. Prune ghost citation anchors (preserving AcademicSource library records)
            var ghostIds = toApply
                .Where(x => x.ActionKind == RecoveryActionKind.PruneGhostCitationAnchor && x.TargetEntityId.HasValue)
                .Select(x => x.TargetEntityId!.Value)
                .ToHashSet();
            if (ghostIds.Count > 0)
            {
                var ghostAnchors = await db.DocumentCitationAnchors
                    .Where(a => a.WorkspaceId == request.WorkspaceId && a.ResearchDocumentId == doc.Id && ghostIds.Contains(a.Id))
                    .ToListAsync(ct)
                    .ConfigureAwait(false);

                var affectedRefIds = ghostAnchors.Where(a => a.ReferenceId.HasValue).Select(a => a.ReferenceId!.Value).ToHashSet();
                db.DocumentCitationAnchors.RemoveRange(ghostAnchors);
                prunedGhosts = ghostAnchors.Count;

                if (affectedRefIds.Count > 0)
                {
                    var stillCited = await db.DocumentCitationAnchors
                        .AsNoTracking()
                        .Where(a => a.WorkspaceId == request.WorkspaceId
                                    && a.ReferenceId.HasValue
                                    && affectedRefIds.Contains(a.ReferenceId.Value)
                                    && !ghostIds.Contains(a.Id))
                        .Select(a => a.ReferenceId!.Value)
                        .Distinct()
                        .ToListAsync(ct)
                        .ConfigureAwait(false);
                    var stillSet = stillCited.ToHashSet();
                    var uncited = affectedRefIds.Where(id => !stillSet.Contains(id)).ToList();
                    if (uncited.Count > 0)
                    {
                        var sources = await db.AcademicSources
                            .Where(s => s.WorkspaceId == request.WorkspaceId && uncited.Contains(s.Id))
                            .ToListAsync(ct)
                            .ConfigureAwait(false);
                        foreach (var src in sources)
                        {
                            src.IsCitedInDocuments = false;
                            src.UpdatedUtc = utcNow;
                        }
                    }
                }
            }

            // C. Normalize duplicate sibling DisplayOrder deterministically within each parent group
            if (toApply.Any(x => x.ActionKind == RecoveryActionKind.NormalizeSiblingDisplayOrder))
            {
                var activeSections = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).ToList();
                foreach (var parentGroup in activeSections.GroupBy(s => s.ParentSectionId))
                {
                    var siblings = parentGroup
                        .OrderBy(s => s.DisplayOrder)
                        .ThenBy(s => s.DisplayNumber, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(s => s.Id)
                        .ToList();
                    for (var i = 0; i < siblings.Count; i++)
                    {
                        if (siblings[i].DisplayOrder != i)
                        {
                            siblings[i].DisplayOrder = i;
                            siblings[i].UpdatedUtc = utcNow;
                            siblings[i].ConcurrencyVersion++;
                            normalizedOrders++;
                        }
                    }
                }
            }

            doc.TotalWordCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.WordCount);
            doc.TotalCharacterCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.CharacterCount);
            doc.UpdatedUtc = utcNow;
            doc.LastSavedUtc = utcNow;
            doc.ConcurrencyVersion++;

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            logger.LogError(ex, "Atomic manuscript recovery failed for workspace {WorkspaceId}; rolled back cleanly.", request.WorkspaceId);
            return new ApplyManuscriptRecoveryResultDto(
                Succeeded: false,
                BackupVersionId: backup.Id,
                AppliedFixCount: 0,
                RemainingManualReviewCount: health.ManualReviewCount,
                PrunedGhostAnchors: 0,
                StrippedDuplicateHeadings: 0,
                NormalizedSiblingOrders: 0,
                Summary: "Recovery failed and was rolled back with zero partial changes.",
                ErrorMessage: ex.Message);
        }

        // Refresh inline citation labels deterministically (0 AI tokens)
        await citationService.RefreshInlineCitationsAsync(request.WorkspaceId, ct).ConfigureAwait(false);

        var appliedTotal = prunedGhosts + strippedHeadings + normalizedOrders;
        var summary = $"Applied {appliedTotal} safe recovery fix(es) ({prunedGhosts} ghost anchor(s), {strippedHeadings} duplicate heading(s), {normalizedOrders} sibling order fix(es)). Protected backup checkpoint created.";
        logger.LogInformation("Manuscript recovery completed for workspace {WorkspaceId}: {Summary}", request.WorkspaceId, summary);

        return new ApplyManuscriptRecoveryResultDto(
            Succeeded: true,
            BackupVersionId: backup.Id,
            AppliedFixCount: appliedTotal,
            RemainingManualReviewCount: health.ManualReviewCount,
            PrunedGhostAnchors: prunedGhosts,
            StrippedDuplicateHeadings: strippedHeadings,
            NormalizedSiblingOrders: normalizedOrders,
            Summary: summary);
    }

    private async Task AuthorizeWorkspaceAsync(Guid workspaceId, bool requireWritable, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking()
            .FirstOrDefaultAsync(w => w.Id == workspaceId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Workspace not found.");

        if (ws.OwnerResearcherId != currentUser.ResearcherId.Value)
        {
            throw new UnauthorizedAccessException("Access denied: workspace belongs to another researcher.");
        }

        if (requireWritable && ws.Status == WorkspaceStatus.Archived)
        {
            throw new InvalidOperationException("Archived workspaces are read-only. Restore the workspace before running recovery.");
        }
    }

    private static string FormatHeading(ResearchDocumentSection s) =>
        string.IsNullOrWhiteSpace(s.DisplayNumber) ? s.Title : $"{s.DisplayNumber} {s.Title}";

    private static List<StructuredBlock> DeserializeBlocks(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            var parsed = JsonSerializer.Deserialize<StructuredSectionContent>(json, JsonOpts);
            return parsed?.Blocks?.ToList() ?? [];
        }
        catch { return []; }
    }

    private static HashSet<Guid> CollectVisibleAnchorIds(IReadOnlyList<StructuredBlock> blocks)
    {
        return StructuredContentTraversal.EnumerateRuns(blocks)
            .Where(r => r.CitationAnchorId.HasValue).Select(r => r.CitationAnchorId!.Value).ToHashSet();
    }

    private static string ExtractPlainText(IReadOnlyList<StructuredBlock> blocks)
    {
        var sb = new StringBuilder();
        foreach (var b in blocks)
        {
            if (b.Runs is { Count: > 0 })
            {
                var line = string.Concat(b.Runs.Select(r => r.Text));
                if (!string.IsNullOrWhiteSpace(line))
                {
                    if (sb.Length > 0) sb.AppendLine().AppendLine();
                    sb.Append(line);
                }
            }
            else if (b.ListItems is { Count: > 0 })
            {
                foreach (var item in b.ListItems)
                {
                    var line = string.Concat(item.Select(r => r.Text));
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        if (sb.Length > 0) sb.AppendLine();
                        sb.Append(line);
                    }
                }
            }
        }
        return sb.ToString();
    }

    private static int CountWords(string text) =>
        string.IsNullOrWhiteSpace(text)
            ? 0
            : text.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;

    private static Guid DeterministicFindingId(string category, string key, Guid entityId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{category}:{key}:{entityId:N}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}
