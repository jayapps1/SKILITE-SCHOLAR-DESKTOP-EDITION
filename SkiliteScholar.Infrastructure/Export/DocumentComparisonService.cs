using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Export;

/// <summary>
/// Phase 6 Deterministic Document Comparison, Three-Way Merging, Conflict Resolution,
/// Supervisor Feedback Management, and Auditable Merge History Service.
///
/// Architectural decisions:
/// - Baseline Recovery: Reconstructs the common ancestor strictly from immutable
///   DocumentExportSnapshot.BaselineFullContentJson stored locally in SQLite. Never fabricates
///   a baseline; older Phase 5 snapshots without full baseline text safely fall back to Two-Way.
/// - Difference Algorithm: Deterministic Longest Common Subsequence (LCS) at both paragraph
///   and word granularity (zero external diff dependencies, 100% offline, reproducible).
/// - Statistical Protection: Never overwrites ResearchAnalysisRuns; blocks bulk-accept on
///   conflicting or statistically discrepant changes.
/// - Transactional Persistence: Verifies optimistic concurrency version before committing,
///   wraps all manuscript mutations in a database transaction, and creates restorable
///   pre-merge and post-merge checkpoints via IDocumentVersionService.
/// - Security Boundaries: Enforces workspace ownership and treats all imported DOCX content,
///   comments, and tracked changes as untrusted data.
/// </summary>
public sealed class DocumentComparisonService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    IFeatureAccessPolicy featureAccess,
    IDocxRoundTripService roundTripService,
    IDocumentVersionService versionService,
    IAiGenerationService aiGenerationService,
    TimeProvider timeProvider,
    ILogger<DocumentComparisonService> logger) : IDocumentComparisonService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task<DocumentComparisonResultDto> CompareWithExternalDocxAsync(
        CompareExternalDocxRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: false, ct).ConfigureAwait(false);

        // Reuse Phase 5 secure validation & structured recovery
        var preview = await roundTripService.AnalyzeForImportAsync(
            request.WorkspaceId, request.ExternalFilePath, request.TrackedChangeMode, ct).ConfigureAwait(false);

        if (!preview.Validation.IsValid)
        {
            return new DocumentComparisonResultDto(
                Succeeded: false,
                EffectiveMode: DocumentComparisonMode.TwoWay,
                ModeExplanation: "External Word package failed security validation.",
                WorkspaceId: request.WorkspaceId,
                ResearchDocumentId: Guid.Empty,
                CurrentDocumentConcurrencyVersion: 0,
                BaselineExportSnapshotId: null,
                BaselineDocumentRevision: null,
                ExternalSourceLabel: preview.SourceFileName,
                ExternalFileSha256: preview.SourceFileSha256,
                HasCrossWorkspaceMetadata: preview.HasCrossWorkspaceMetadata,
                TotalChanges: 0, SubstantiveChangeCount: 0, FormattingOnlyChangeCount: 0,
                ConflictCount: 0, StatisticalDiscrepancyCount: 0, CitationWarningCount: 0,
                StructuralChanges: [], Sections: [], TableChanges: [], FigureChanges: [],
                CitationChanges: [], SupervisorComments: [], TrackedChanges: [],
                Warnings: preview.Validation.Errors,
                ErrorMessage: preview.Validation.Errors.FirstOrDefault() ?? "Invalid .docx package.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var doc = await db.ResearchDocuments
            .AsNoTracking()
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document has not been initialized yet.");

        var activeSections = doc.Sections
            .Where(s => !s.IsArchivedByTemplateSync)
            .OrderBy(s => s.DisplayOrder)
            .ToList();

        // Attempt genuine three-way baseline recovery from immutable Export Snapshot
        DocumentExportSnapshot? baselineSnap = null;
        List<ExportBaselineSectionRecord>? baselineSections = null;
        var candidateSnapId = request.ExplicitBaselineSnapshotId ?? preview.MatchedExportSnapshotId;

        if (!preview.HasCrossWorkspaceMetadata && candidateSnapId.HasValue)
        {
            baselineSnap = await db.DocumentExportSnapshots
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.WorkspaceId == request.WorkspaceId && s.Id == candidateSnapId.Value, ct)
                .ConfigureAwait(false);

            if (baselineSnap is not null && !string.IsNullOrWhiteSpace(baselineSnap.BaselineFullContentJson))
            {
                try
                {
                    var parsedBase = JsonSerializer.Deserialize<List<ExportBaselineSectionRecord>>(baselineSnap.BaselineFullContentJson, JsonOpts);
                    if (parsedBase is { Count: > 0 })
                    {
                        baselineSections = parsedBase;
                    }
                }
                catch
                {
                    baselineSections = null;
                }
            }
        }

        var effectiveMode = baselineSections is not null
            ? DocumentComparisonMode.ThreeWay
            : DocumentComparisonMode.TwoWay;

        var modeExplanation = effectiveMode == DocumentComparisonMode.ThreeWay
            ? $"Three-Way Comparison active using immutable Export Snapshot (Document Rev {baselineSnap!.DocumentRevision}, exported {baselineSnap.CreatedUtc:yyyy-MM-dd HH:mm} UTC)."
            : baselineSnap is not null
                ? "Two-Way Comparison active: matched export snapshot predates full baseline text capture (Phase 5 hash-only snapshot). Comparing current manuscript directly against external Word document."
                : preview.HasCrossWorkspaceMetadata
                    ? "Two-Way Comparison active: external file contains foreign workspace metadata and is treated as an external document without a local baseline."
                    : "Two-Way Comparison active: no matching export baseline snapshot was found. Comparing current manuscript directly against external Word document.";

        var warnings = new List<string>(preview.Warnings);
        if (effectiveMode == DocumentComparisonMode.TwoWay && baselineSnap is not null)
        {
            warnings.Add(modeExplanation);
        }

        // Compare structure & sections
        var baseBySecId = baselineSections?.ToDictionary(b => b.SectionId) ?? new Dictionary<Guid, ExportBaselineSectionRecord>();
        var curBySecId = activeSections.ToDictionary(s => s.Id);
        var curOrderMap = activeSections.Select((s, i) => (s.Id, i)).ToDictionary(x => x.Id, x => x.i);

        var structuralChanges = new List<StructuralChangeItemDto>();
        var sectionComparisons = new List<SectionComparisonDto>();
        var seenCurrentIds = new HashSet<Guid>();
        var trackedHeadings = preview.TrackedChanges.Select(tc => tc.TargetSectionHeading).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var orderIdx = 0;
        var prevMatchedOrder = -1;

        foreach (var extSec in preview.RecoveredSections)
        {
            var targetId = extSec.TargetSectionId;
            ResearchDocumentSection? curSec = targetId.HasValue && curBySecId.TryGetValue(targetId.Value, out var cs) ? cs : null;
            ExportBaselineSectionRecord? baseSec = targetId.HasValue && baseBySecId.TryGetValue(targetId.Value, out var bs) ? bs : null;

            if (curSec is not null) seenCurrentIds.Add(curSec.Id);

            var curHeading = curSec is not null ? BuildFullHeading(curSec) : null;
            var baseHeading = baseSec?.FullHeading;
            var extHeading = extSec.ImportedHeading;

            var isNew = curSec is null;
            var isRenamed = curSec is not null && !NormalizeHeading(curHeading!).Equals(NormalizeHeading(extHeading), StringComparison.Ordinal);
            var isReordered = false;

            if (curSec is not null && curOrderMap.TryGetValue(curSec.Id, out var curPos))
            {
                if (curPos < prevMatchedOrder)
                {
                    isReordered = true;
                    structuralChanges.Add(new StructuralChangeItemDto(
                        $"struct_reorder_{curSec.Id:N}",
                        "ReorderedSection",
                        curSec.Id,
                        baseHeading,
                        curHeading,
                        extHeading,
                        extSec.Confidence,
                        $"Section '{curHeading}' appears out of its original chapter order in the external document."));
                }
                prevMatchedOrder = Math.Max(prevMatchedOrder, curPos);
            }

            if (isNew)
            {
                structuralChanges.Add(new StructuralChangeItemDto(
                    $"struct_add_{orderIdx}",
                    "AddedSection",
                    null,
                    null,
                    null,
                    extHeading,
                    extSec.Confidence,
                    $"New section '{extHeading}' added in external document."));
            }
            else if (isRenamed)
            {
                structuralChanges.Add(new StructuralChangeItemDto(
                    $"struct_rename_{curSec!.Id:N}",
                    "RenamedSection",
                    curSec.Id,
                    baseHeading,
                    curHeading,
                    extHeading,
                    extSec.Confidence,
                    $"Section heading changed from '{curHeading}' to '{extHeading}' while retaining stable identity."));
            }

            var baseParas = baseSec?.Paragraphs.ToList();
            var curParas = curSec is not null ? ExtractParagraphs(curSec) : [];
            var extParas = ExtractParagraphsFromBlocks(extSec.Blocks, extSec.PlainText);
            var hasTrackedInSection = trackedHeadings.Contains(extHeading);

            var paraItems = CompareSectionParagraphs(
                targetId,
                curHeading ?? extHeading,
                orderIdx,
                effectiveMode,
                baseParas,
                curParas,
                extParas,
                hasTrackedInSection);

            var overallKind = DetermineSectionOverallKind(paraItems, isNew, isMissing: false, isReordered, isRenamed);

            sectionComparisons.Add(new SectionComparisonDto(
                orderIdx++,
                targetId,
                baseHeading,
                curHeading,
                extHeading,
                extSec.Confidence,
                overallKind,
                IsNewInExternal: isNew,
                IsMissingInExternal: false,
                IsReordered: isReordered,
                IsRenamed: isRenamed,
                Paragraphs: paraItems));
        }

        // Sections present in Current manuscript but missing in External document
        foreach (var curSec in activeSections.Where(s => !seenCurrentIds.Contains(s.Id)))
        {
            var curHeading = BuildFullHeading(curSec);
            baseBySecId.TryGetValue(curSec.Id, out var baseSec);
            structuralChanges.Add(new StructuralChangeItemDto(
                $"struct_remove_{curSec.Id:N}",
                "RemovedSection",
                curSec.Id,
                baseSec?.FullHeading,
                curHeading,
                null,
                ImportConfidenceLevel.ExactIdentityMatch,
                $"Section '{curHeading}' is present in Skilite Scholar but absent in the external Word document."));

            var curParas = ExtractParagraphs(curSec);
            var baseParas = baseSec?.Paragraphs.ToList();
            var paraItems = CompareSectionParagraphs(
                curSec.Id, curHeading, orderIdx, effectiveMode, baseParas, curParas, [], isWordTrackedSection: false);

            sectionComparisons.Add(new SectionComparisonDto(
                orderIdx++,
                curSec.Id,
                baseSec?.FullHeading,
                curHeading,
                null,
                ImportConfidenceLevel.ExactIdentityMatch,
                paraItems.Any(p => p.ChangeKind == ThreeWayChangeKind.DeleteVsModifyConflict)
                    ? ThreeWayChangeKind.DeleteVsModifyConflict
                    : ThreeWayChangeKind.DeletedInExternal,
                IsNewInExternal: false,
                IsMissingInExternal: true,
                IsReordered: false,
                IsRenamed: false,
                Paragraphs: paraItems));
        }

        // Native table comparison (added/removed rows, modified cells, statistical discrepancies)
        var tableChanges = await CompareTablesAsync(
            db, request.WorkspaceId, doc.Id, request.ExternalFilePath, preview.StatisticalDiscrepancies, ct).ConfigureAwait(false);

        // Figure comparison
        var figureChanges = preview.FigureChanges.Select((f, idx) => new FigureComparisonItemDto(
            $"fig_{idx}_{(f.FigureAnchorId?.ToString("N") ?? "new")}",
            f.FigureAnchorId,
            f.SectionHeading,
            f.Caption,
            f.Status,
            f.Status switch
            {
                "ReplacedImage" => "Embedded image binary changed in Word; original editable diagram source is preserved.",
                "AddedImage" => "New embedded image detected in external Word document.",
                "MissingImage" => "Exported figure is absent in the external Word document.",
                _ => "Embedded figure matches the exported snapshot."
            })).ToList();

        // Citation comparison
        var citationChanges = preview.DetectedCitations.Select((c, idx) => new CitationComparisonItemDto(
            $"cit_{idx}_{(c.AnchorId?.ToString("N") ?? "ext")}",
            c.AnchorId,
            c.ReferenceId,
            c.SectionHeading,
            c.RawDisplayText,
            c.Kind,
            c.Status,
            c.WarningMessage)).ToList();

        var allParas = sectionComparisons.SelectMany(s => s.Paragraphs).ToList();
        var changedParas = allParas.Where(p => p.ChangeKind != ThreeWayChangeKind.Unchanged).ToList();
        var formattingOnly = changedParas.Count(p => p.IsFormattingOnly);
        var substantive = changedParas.Count - formattingOnly;
        var conflicts = changedParas.Count(p => IsConflictKind(p.ChangeKind));
        var citWarnings = citationChanges.Count(c => c.ChangeStatus is "Removed" or "ExternalUnlinked" or "Unresolved" or "Conflict");

        return new DocumentComparisonResultDto(
            Succeeded: true,
            EffectiveMode: effectiveMode,
            ModeExplanation: modeExplanation,
            WorkspaceId: request.WorkspaceId,
            ResearchDocumentId: doc.Id,
            CurrentDocumentConcurrencyVersion: doc.ConcurrencyVersion,
            BaselineExportSnapshotId: baselineSnap?.Id,
            BaselineDocumentRevision: baselineSnap?.DocumentRevision,
            ExternalSourceLabel: preview.SourceFileName,
            ExternalFileSha256: preview.SourceFileSha256,
            HasCrossWorkspaceMetadata: preview.HasCrossWorkspaceMetadata,
            TotalChanges: changedParas.Count + structuralChanges.Count + tableChanges.Count + figureChanges.Count(f => f.Status != "Unchanged"),
            SubstantiveChangeCount: substantive,
            FormattingOnlyChangeCount: formattingOnly,
            ConflictCount: conflicts,
            StatisticalDiscrepancyCount: preview.StatisticalDiscrepancies.Count,
            CitationWarningCount: citWarnings,
            StructuralChanges: structuralChanges,
            Sections: sectionComparisons,
            TableChanges: tableChanges,
            FigureChanges: figureChanges,
            CitationChanges: citationChanges,
            SupervisorComments: preview.Comments,
            TrackedChanges: preview.TrackedChanges,
            Warnings: warnings);
    }

    public async Task<DocumentComparisonResultDto> CompareRevisionsAsync(
        CompareRevisionsRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: false, ct).ConfigureAwait(false);

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var doc = await db.ResearchDocuments
            .AsNoTracking()
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document was not found.");

        var leftVer = await db.ResearchDocumentVersions.AsNoTracking()
            .FirstOrDefaultAsync(v => v.WorkspaceId == request.WorkspaceId && v.Id == request.LeftVersionId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Left revision checkpoint was not found.");

        var leftText = leftVer.PlainTextSnapshot ?? string.Empty;
        string rightText;
        string rightLabel;

        if (request.RightVersionId.HasValue)
        {
            var rightVer = await db.ResearchDocumentVersions.AsNoTracking()
                .FirstOrDefaultAsync(v => v.WorkspaceId == request.WorkspaceId && v.Id == request.RightVersionId.Value, ct)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException("Right revision checkpoint was not found.");
            rightText = rightVer.PlainTextSnapshot ?? string.Empty;
            rightLabel = rightVer.Label;
        }
        else
        {
            rightText = string.Join("\n\n", doc.Sections.Where(s => !s.IsArchivedByTemplateSync)
                .OrderBy(s => s.DisplayOrder)
                .Where(s => !string.IsNullOrWhiteSpace(s.PlainTextSnapshot))
                .Select(s => $"## {BuildFullHeading(s)}\n{s.PlainTextSnapshot}"));
            rightLabel = $"Current Manuscript (Rev {doc.ConcurrencyVersion})";
        }

        var leftParas = SplitLinesToParagraphs(leftText);
        var rightParas = SplitLinesToParagraphs(rightText);
        var paraItems = CompareSectionParagraphs(
            null, $"{leftVer.Label} vs {rightLabel}", 0,
            DocumentComparisonMode.TwoWay, null, leftParas, rightParas, isWordTrackedSection: false);

        var changed = paraItems.Where(p => p.ChangeKind != ThreeWayChangeKind.Unchanged).ToList();
        var sec = new SectionComparisonDto(
            0, null, null, leftVer.Label, rightLabel,
            ImportConfidenceLevel.ExactIdentityMatch,
            changed.Count > 0 ? ThreeWayChangeKind.ExternalChanged : ThreeWayChangeKind.Unchanged,
            false, false, false, false, paraItems);

        return new DocumentComparisonResultDto(
            Succeeded: true,
            EffectiveMode: DocumentComparisonMode.TwoWay,
            ModeExplanation: $"Two-Way Revision Comparison: '{leftVer.Label}' vs '{rightLabel}'.",
            WorkspaceId: request.WorkspaceId,
            ResearchDocumentId: doc.Id,
            CurrentDocumentConcurrencyVersion: doc.ConcurrencyVersion,
            BaselineExportSnapshotId: null,
            BaselineDocumentRevision: null,
            ExternalSourceLabel: rightLabel,
            ExternalFileSha256: string.Empty,
            HasCrossWorkspaceMetadata: false,
            TotalChanges: changed.Count,
            SubstantiveChangeCount: changed.Count(c => !c.IsFormattingOnly),
            FormattingOnlyChangeCount: changed.Count(c => c.IsFormattingOnly),
            ConflictCount: 0,
            StatisticalDiscrepancyCount: 0,
            CitationWarningCount: 0,
            StructuralChanges: [],
            Sections: [sec],
            TableChanges: [],
            FigureChanges: [],
            CitationChanges: [],
            SupervisorComments: [],
            TrackedChanges: [],
            Warnings: []);
    }

    public IReadOnlyList<WordDiffTokenDto> ComputeWordDiff(string leftText, string rightText)
    {
        var a = TokenizeWords(leftText);
        var b = TokenizeWords(rightText);
        var n = a.Count;
        var m = b.Count;

        // Guard against quadratic blowup on massive paragraphs
        if ((long)n * m > 250_000)
        {
            var fallback = new List<WordDiffTokenDto>();
            if (!string.IsNullOrEmpty(leftText)) fallback.Add(new WordDiffTokenDto("Removed", leftText));
            if (!string.IsNullOrEmpty(rightText)) fallback.Add(new WordDiffTokenDto("Added", rightText));
            return fallback;
        }

        var dp = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
        {
            for (var j = m - 1; j >= 0; j--)
            {
                dp[i, j] = string.Equals(a[i], b[j], StringComparison.Ordinal)
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }

        var tokens = new List<WordDiffTokenDto>();
        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (string.Equals(a[x], b[y], StringComparison.Ordinal))
            {
                tokens.Add(new WordDiffTokenDto("Unchanged", a[x]));
                x++; y++;
            }
            else if (dp[x + 1, y] >= dp[x, y + 1])
            {
                tokens.Add(new WordDiffTokenDto("Removed", a[x]));
                x++;
            }
            else
            {
                tokens.Add(new WordDiffTokenDto("Added", b[y]));
                y++;
            }
        }
        while (x < n) tokens.Add(new WordDiffTokenDto("Removed", a[x++]));
        while (y < m) tokens.Add(new WordDiffTokenDto("Added", b[y++]));

        return CoalesceTokens(tokens);
    }

    public async Task<MergePreviewDto> BuildMergePreviewAsync(
        MergePreviewRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var cmp = await CompareWithExternalDocxAsync(new CompareExternalDocxRequest(
            request.WorkspaceId, request.ExternalFilePath, request.TrackedChangeMode), ct).ConfigureAwait(false);

        if (!cmp.Succeeded)
        {
            return new MergePreviewDto(
                false, cmp.EffectiveMode, cmp.CurrentDocumentConcurrencyVersion, cmp.BaselineExportSnapshotId,
                cmp.ExternalSourceLabel, 0, 0, 0, 0, 0, 0, 0, 0,
                cmp.Warnings, [], []);
        }

        var decisionMap = request.Decisions.ToDictionary(d => d.ChangeKey, StringComparer.Ordinal);
        int accepted = 0, rejected = 0, combined = 0, manual = 0, deferred = 0, unresolvedConflicts = 0;
        var blockingErrors = new List<string>();
        var consistencyWarnings = new List<string>(cmp.Warnings);
        var summaries = new List<string>();

        foreach (var sec in cmp.Sections)
        {
            var secChanges = 0;
            foreach (var p in sec.Paragraphs.Where(x => x.ChangeKind != ThreeWayChangeKind.Unchanged))
            {
                var dec = ResolveEffectiveDecision(p, decisionMap, request.BulkAcceptSafeNonConflicting, cmp.StatisticalDiscrepancyCount > 0);
                switch (dec.Decision)
                {
                    case MergeDecisionKind.AcceptExternal: accepted++; secChanges++; break;
                    case MergeDecisionKind.KeepCurrent: rejected++; break;
                    case MergeDecisionKind.CombineCompatible: combined++; secChanges++; break;
                    case MergeDecisionKind.ManualResolution:
                        if (string.IsNullOrWhiteSpace(dec.ManualResolvedText))
                        {
                            blockingErrors.Add($"Manual resolution for '{p.SectionHeading}' paragraph {p.ParagraphIndex + 1} is empty.");
                        }
                        else { manual++; secChanges++; }
                        break;
                    case MergeDecisionKind.Defer: deferred++; break;
                    case MergeDecisionKind.Pending:
                        if (IsConflictKind(p.ChangeKind)) unresolvedConflicts++;
                        else deferred++;
                        break;
                }
            }
            summaries.Add($"{sec.CurrentHeading ?? sec.ExternalHeading}: {secChanges} change(s) slated to apply ({sec.OverallChangeKind}).");
        }

        if (unresolvedConflicts > 0)
        {
            blockingErrors.Add($"{unresolvedConflicts} conflicting change(s) remain unresolved. Resolve manually or explicitly select Keep Current / Accept External before committing.");
        }

        if (cmp.StatisticalDiscrepancyCount > 0)
        {
            consistencyWarnings.Add($"STATISTICAL INTEGRITY: {cmp.StatisticalDiscrepancyCount} calculated metric discrepancy(ies) detected. Saved ResearchAnalysisRuns will remain authoritative and will NOT be overwritten.");
        }

        if (cmp.CitationWarningCount > 0)
        {
            consistencyWarnings.Add($"CITATIONS: {cmp.CitationWarningCount} citation warning(s) detected (external/unlinked or removed citations). Source library records will be preserved.");
        }

        return new MergePreviewDto(
            CanCommit: blockingErrors.Count == 0,
            EffectiveMode: cmp.EffectiveMode,
            CurrentDocumentConcurrencyVersion: cmp.CurrentDocumentConcurrencyVersion,
            BaselineExportSnapshotId: cmp.BaselineExportSnapshotId,
            ExternalSourceLabel: cmp.ExternalSourceLabel,
            AcceptedCount: accepted,
            RejectedCount: rejected,
            CombinedCount: combined,
            ManualResolutionCount: manual,
            DeferredCount: deferred,
            UnresolvedConflictCount: unresolvedConflicts,
            StatisticalWarningCount: cmp.StatisticalDiscrepancyCount,
            CitationWarningCount: cmp.CitationWarningCount,
            BlockingErrors: blockingErrors,
            AcademicConsistencyWarnings: consistencyWarnings,
            ProposedSectionSummaries: summaries);
    }

    public async Task<CommitDocumentMergeResultDto> CommitMergeAsync(
        CommitDocumentMergeRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, ct).ConfigureAwait(false);

        var cmp = await CompareWithExternalDocxAsync(new CompareExternalDocxRequest(
            request.WorkspaceId, request.ExternalFilePath, request.TrackedChangeMode), ct).ConfigureAwait(false);

        if (!cmp.Succeeded)
        {
            return new CommitDocumentMergeResultDto(
                false, null, null, null, 0, 0, 0, 0, 0, 0, 0, cmp.Warnings, cmp.ErrorMessage);
        }

        // Optimistic concurrency guard: prevent stale merge if manuscript changed after comparison started!
        if (cmp.CurrentDocumentConcurrencyVersion != request.ExpectedDocumentConcurrencyVersion)
        {
            return new CommitDocumentMergeResultDto(
                false, null, null, null, 0, 0, 0, 0, 0, 0, 0, cmp.Warnings,
                $"Manuscript was modified since comparison started (expected revision {request.ExpectedDocumentConcurrencyVersion}, current is {cmp.CurrentDocumentConcurrencyVersion}). Refresh the comparison before committing.");
        }

        var preview = await BuildMergePreviewAsync(new MergePreviewRequest(
            request.WorkspaceId, request.ExternalFilePath, request.TrackedChangeMode,
            request.Decisions, request.BulkAcceptSafeNonConflicting), ct).ConfigureAwait(false);

        if (!preview.CanCommit)
        {
            return new CommitDocumentMergeResultDto(
                false, null, null, null, 0, 0, 0, 0, 0, 0, 0,
                preview.BlockingErrors,
                preview.BlockingErrors.FirstOrDefault() ?? "Unresolved merge conflicts prevent committing.");
        }

        // Step 1: Always capture a protected pre-merge backup checkpoint BEFORE mutating the manuscript
        var preVersion = await versionService.CreateCheckpointAsync(new CreateDocumentVersionRequest(
            request.WorkspaceId,
            null,
            DocumentVersionScope.FullDocument,
            DocumentVersionReason.PreRestoreBackup,
            $"Pre-merge backup ({cmp.ExternalSourceLabel})",
            $"Automatic backup before {cmp.EffectiveMode} merge with {cmp.ExternalSourceLabel}",
            IsProtected: true), ct).ConfigureAwait(false);

        var decisionMap = request.Decisions.ToDictionary(d => d.ChangeKey, StringComparer.Ordinal);
        var now = timeProvider.GetUtcNow();
        var utcNow = now.UtcDateTime;

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        int updatedSecCount = 0, addedSecCount = 0, flaggedTraceCount = 0;
        var updatedSecIds = new HashSet<Guid>();
        int preDocRev;
        int postDocRev;

        try
        {
            var doc = await db.ResearchDocuments
                .Include(d => d.Sections)
                .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId, ct)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException("Research document was not found.");

            // Re-check concurrency inside transaction
            if (doc.ConcurrencyVersion != request.ExpectedDocumentConcurrencyVersion)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return new CommitDocumentMergeResultDto(
                    false, null, preVersion.Id, null, 0, 0, 0, 0, 0, 0, 0, cmp.Warnings,
                    "Concurrent manuscript update detected during merge transaction. Transaction rolled back cleanly.");
            }

            preDocRev = doc.ConcurrencyVersion;
            var maxOrder = doc.Sections.Count > 0 ? doc.Sections.Max(s => s.DisplayOrder) : 0;

            foreach (var secCmp in cmp.Sections)
            {
                var mergedParas = new List<string>();
                var anyApplied = false;

                foreach (var p in secCmp.Paragraphs)
                {
                    if (p.ChangeKind == ThreeWayChangeKind.Unchanged)
                    {
                        if (!string.IsNullOrWhiteSpace(p.CurrentText)) mergedParas.Add(p.CurrentText);
                        continue;
                    }

                    var eff = ResolveEffectiveDecision(p, decisionMap, request.BulkAcceptSafeNonConflicting, cmp.StatisticalDiscrepancyCount > 0);
                    string? chosen = eff.Decision switch
                    {
                        MergeDecisionKind.AcceptExternal => p.ExternalText,
                        MergeDecisionKind.CombineCompatible => p.ProposedMergedText ?? p.ExternalText ?? p.CurrentText,
                        MergeDecisionKind.ManualResolution => eff.ManualResolvedText,
                        _ => p.CurrentText // KeepCurrent or Defer preserves current text safely
                    };

                    if (eff.Decision is MergeDecisionKind.AcceptExternal or MergeDecisionKind.CombineCompatible or MergeDecisionKind.ManualResolution)
                    {
                        anyApplied = true;
                    }

                    if (!string.IsNullOrWhiteSpace(chosen))
                    {
                        mergedParas.Add(chosen.Trim());
                    }
                }

                if (!anyApplied) continue;

                var plain = string.Join("\n\n", mergedParas);
                var blocks = mergedParas.Select(t => new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun(t)])).ToList();
                var structJson = JsonSerializer.Serialize(new StructuredSectionContent(1, blocks), JsonOpts);
                var wc = CountWords(plain);

                if (secCmp.TargetSectionId.HasValue)
                {
                    var target = doc.Sections.FirstOrDefault(s => s.Id == secCmp.TargetSectionId.Value && !s.IsArchivedByTemplateSync);
                    if (target is null) continue;

                    target.StructuredContentJson = structJson;
                    target.PlainTextSnapshot = plain;
                    target.WordCount = wc;
                    target.CharacterCount = plain.Length;
                    target.UpdatedUtc = utcNow;
                    target.LastSavedUtc = utcNow;
                    target.ConcurrencyVersion++;

                    updatedSecIds.Add(target.Id);
                    updatedSecCount++;
                }
                else if (secCmp.IsNewInExternal && mergedParas.Count > 0)
                {
                    var heading = secCmp.ExternalHeading ?? "Merged Section";
                    var newSec = new ResearchDocumentSection
                    {
                        Id = Guid.NewGuid(),
                        ResearchDocumentId = doc.Id,
                        Title = heading,
                        DisplayNumber = string.Empty,
                        Classification = SectionClassification.Custom,
                        DisplayOrder = ++maxOrder,
                        NestingLevel = 0,
                        ContentFormatVersion = 1,
                        StructuredContentJson = structJson,
                        PlainTextSnapshot = plain,
                        WordCount = wc,
                        CharacterCount = plain.Length,
                        CompletionStatus = SectionCompletionStatus.InProgress,
                        CreatedUtc = utcNow,
                        UpdatedUtc = utcNow,
                        LastSavedUtc = utcNow,
                        ConcurrencyVersion = 1
                    };
                    db.ResearchDocumentSections.Add(newSec);
                    doc.Sections.Add(newSec);
                    addedSecCount++;
                }
            }

            // Flag affected traceability links for researcher verification (never auto-mark externally edited claims as verified)
            if (updatedSecIds.Count > 0)
            {
                var links = await db.ResearchTraceabilityLinks
                    .Where(t => t.WorkspaceId == request.WorkspaceId && t.SectionId.HasValue && updatedSecIds.Contains(t.SectionId.Value))
                    .ToListAsync(ct)
                    .ConfigureAwait(false);

                foreach (var l in links)
                {
                    const string tag = "[Needs review after document merge]";
                    if (string.IsNullOrWhiteSpace(l.Notes) || !l.Notes.Contains(tag, StringComparison.OrdinalIgnoreCase))
                    {
                        l.Notes = string.IsNullOrWhiteSpace(l.Notes) ? tag : $"{l.Notes}\n{tag}";
                        l.UpdatedUtc = utcNow;
                        flaggedTraceCount++;
                    }
                }
            }

            doc.TotalWordCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.WordCount);
            doc.TotalCharacterCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.CharacterCount);
            doc.UpdatedUtc = utcNow;
            doc.LastSavedUtc = utcNow;
            doc.ConcurrencyVersion++;
            postDocRev = doc.ConcurrencyVersion;

            if (request.ComparisonSessionId.HasValue)
            {
                var sess = await db.DocumentComparisonSessions
                    .FirstOrDefaultAsync(s => s.WorkspaceId == request.WorkspaceId && s.Id == request.ComparisonSessionId.Value, ct)
                    .ConfigureAwait(false);
                if (sess is not null)
                {
                    sess.Status = ComparisonSessionStatus.Committed;
                    sess.UpdatedUtc = now;
                }
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            logger.LogWarning(ex, "Document merge transaction failed and was rolled back for workspace {WorkspaceId}.", request.WorkspaceId);
            return new CommitDocumentMergeResultDto(
                false, null, preVersion.Id, null, 0, 0, 0, 0, 0, 0, 0, cmp.Warnings,
                $"Merge failed and was rolled back cleanly: {ex.Message}");
        }

        // Step 2: Capture post-merge ThreeWayMerge checkpoint & auditable MergeHistoryRecord
        var revLabel = string.IsNullOrWhiteSpace(request.RevisionLabel)
            ? $"{cmp.EffectiveMode} merge — {cmp.ExternalSourceLabel}"
            : request.RevisionLabel.Trim();

        var postVersion = await versionService.CreateCheckpointAsync(new CreateDocumentVersionRequest(
            request.WorkspaceId,
            null,
            DocumentVersionScope.FullDocument,
            DocumentVersionReason.ThreeWayMerge,
            revLabel,
            $"Accepted {preview.AcceptedCount + preview.CombinedCount}, rejected {preview.RejectedCount}, manual {preview.ManualResolutionCount}, deferred {preview.DeferredCount}",
            IsProtected: true), ct).ConfigureAwait(false);

        var historyRecord = new DocumentMergeHistoryRecord
        {
            Id = Guid.NewGuid(),
            WorkspaceId = request.WorkspaceId,
            ResearcherId = currentUser.ResearcherId!.Value,
            ResearchDocumentId = cmp.ResearchDocumentId,
            ComparisonSessionId = request.ComparisonSessionId,
            BaselineExportSnapshotId = cmp.BaselineExportSnapshotId,
            ComparisonMode = cmp.EffectiveMode,
            ExternalFileName = cmp.ExternalSourceLabel,
            ExternalFileSha256 = cmp.ExternalFileSha256,
            PreMergeDocumentRevision = preDocRev,
            PostMergeDocumentRevision = postDocRev,
            PreMergeVersionId = preVersion.Id,
            PostMergeVersionId = postVersion.Id,
            AcceptedCount = preview.AcceptedCount + preview.CombinedCount,
            RejectedCount = preview.RejectedCount,
            ManualResolutionCount = preview.ManualResolutionCount,
            DeferredCount = preview.DeferredCount,
            StatisticalWarningCount = preview.StatisticalWarningCount,
            CitationWarningCount = preview.CitationWarningCount,
            AuditSummaryJson = JsonSerializer.Serialize(new { preview.ProposedSectionSummaries, preview.AcademicConsistencyWarnings }, JsonOpts),
            MergedUtc = now
        };

        await using (var hdb = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            hdb.DocumentMergeHistoryRecords.Add(historyRecord);
            await hdb.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return new CommitDocumentMergeResultDto(
            true, historyRecord.Id, preVersion.Id, postVersion.Id,
            updatedSecCount, addedSecCount,
            preview.AcceptedCount + preview.CombinedCount,
            preview.RejectedCount,
            preview.ManualResolutionCount,
            preview.DeferredCount,
            flaggedTraceCount,
            preview.AcademicConsistencyWarnings);
    }

    public async Task<ComparisonSessionSummaryDto> SaveComparisonSessionAsync(
        SaveComparisonSessionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, ct).ConfigureAwait(false);

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var doc = await db.ResearchDocuments.AsNoTracking()
            .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document was not found.");

        var now = timeProvider.GetUtcNow();
        DocumentComparisonSession? entity = null;
        if (request.ExistingSessionId.HasValue)
        {
            entity = await db.DocumentComparisonSessions
                .FirstOrDefaultAsync(s => s.WorkspaceId == request.WorkspaceId && s.Id == request.ExistingSessionId.Value, ct)
                .ConfigureAwait(false);
        }

        if (entity is null)
        {
            entity = new DocumentComparisonSession
            {
                Id = Guid.NewGuid(),
                WorkspaceId = request.WorkspaceId,
                ResearcherId = currentUser.ResearcherId!.Value,
                ResearchDocumentId = doc.Id,
                CreatedUtc = now
            };
            db.DocumentComparisonSessions.Add(entity);
        }

        entity.SessionTitle = string.IsNullOrWhiteSpace(request.SessionTitle) ? $"Comparison — {request.ExternalFileName}" : request.SessionTitle.Trim();
        entity.ComparisonMode = request.ComparisonMode;
        entity.BaselineExportSnapshotId = request.BaselineExportSnapshotId;
        entity.ExternalFilePath = request.ExternalFilePath;
        entity.ExternalFileName = request.ExternalFileName;
        entity.ExternalFileSha256 = request.ExternalFileSha256;
        entity.DocumentConcurrencyVersionAtComparison = request.DocumentConcurrencyVersionAtComparison;
        entity.DecisionsJson = JsonSerializer.Serialize(request.Decisions, JsonOpts);
        entity.Status = ComparisonSessionStatus.InProgress;
        entity.UpdatedUtc = now;

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        return new ComparisonSessionSummaryDto(
            entity.Id, entity.WorkspaceId, entity.SessionTitle, entity.ComparisonMode, entity.ExternalFileName,
            entity.DocumentConcurrencyVersionAtComparison,
            IsStaleAgainstCurrentManuscript: doc.ConcurrencyVersion != entity.DocumentConcurrencyVersionAtComparison,
            entity.Status, request.Decisions.Count, entity.UpdatedUtc);
    }

    public async Task<IReadOnlyList<ComparisonSessionSummaryDto>> ListComparisonSessionsAsync(
        Guid workspaceId,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var curRev = (await db.ResearchDocuments.AsNoTracking()
            .Where(d => d.WorkspaceId == workspaceId)
            .Select(d => (int?)d.ConcurrencyVersion)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false)) ?? 0;

        var rows = await db.DocumentComparisonSessions
            .AsNoTracking()
            .Where(s => s.WorkspaceId == workspaceId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return rows
            .OrderByDescending(s => s.UpdatedUtc)
            .Select(s =>
            {
                var decCount = (JsonSerializer.Deserialize<List<MergeChangeDecisionDto>>(s.DecisionsJson, JsonOpts) ?? []).Count;
                return new ComparisonSessionSummaryDto(
                    s.Id, s.WorkspaceId, s.SessionTitle, s.ComparisonMode, s.ExternalFileName,
                    s.DocumentConcurrencyVersionAtComparison,
                    IsStaleAgainstCurrentManuscript: curRev != s.DocumentConcurrencyVersionAtComparison,
                    s.Status, decCount, s.UpdatedUtc);
            }).ToList();
    }

    public async Task<LoadedComparisonSessionDto?> LoadComparisonSessionAsync(
        Guid workspaceId,
        Guid sessionId,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var s = await db.DocumentComparisonSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == sessionId, ct)
            .ConfigureAwait(false);
        if (s is null) return null;

        var curRev = (await db.ResearchDocuments.AsNoTracking()
            .Where(d => d.WorkspaceId == workspaceId)
            .Select(d => (int?)d.ConcurrencyVersion)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false)) ?? 0;

        var decisions = JsonSerializer.Deserialize<List<MergeChangeDecisionDto>>(s.DecisionsJson, JsonOpts) ?? [];
        var summary = new ComparisonSessionSummaryDto(
            s.Id, s.WorkspaceId, s.SessionTitle, s.ComparisonMode, s.ExternalFileName,
            s.DocumentConcurrencyVersionAtComparison,
            IsStaleAgainstCurrentManuscript: curRev != s.DocumentConcurrencyVersionAtComparison,
            s.Status, decisions.Count, s.UpdatedUtc);

        return new LoadedComparisonSessionDto(summary, s.ExternalFilePath, s.BaselineExportSnapshotId, decisions);
    }

    public async Task<IReadOnlyList<SupervisorFeedbackDto>> SyncAndListSupervisorFeedbackAsync(
        Guid workspaceId,
        IReadOnlyList<WordCommentSummaryDto>? importedComments = null,
        Guid? comparisonSessionId = null,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var docId = (await db.ResearchDocuments.AsNoTracking()
            .Where(d => d.WorkspaceId == workspaceId)
            .Select(d => d.Id)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false));

        var existing = await db.SupervisorFeedbackRecords
            .Where(f => f.WorkspaceId == workspaceId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        if (importedComments is { Count: > 0 } && docId != Guid.Empty)
        {
            var now = timeProvider.GetUtcNow();
            foreach (var c in importedComments)
            {
                var alreadyExists = existing.Any(e =>
                    e.IsImportedSupervisorComment
                    && string.Equals(e.ExternalCommentId, c.CommentId, StringComparison.Ordinal)
                    && string.Equals(e.CommentText, c.Text, StringComparison.Ordinal));
                if (alreadyExists) continue;

                var rec = new SupervisorFeedbackRecord
                {
                    Id = Guid.NewGuid(),
                    WorkspaceId = workspaceId,
                    ResearchDocumentId = docId,
                    ComparisonSessionId = comparisonSessionId,
                    ExternalCommentId = c.CommentId,
                    Author = c.Author,
                    CommentDateUtc = c.DateUtc,
                    SectionHeading = c.TargetSectionHeading,
                    ParagraphExcerpt = c.ParagraphExcerpt,
                    CommentText = c.Text,
                    IsImportedSupervisorComment = true,
                    Status = SupervisorFeedbackStatus.Pending,
                    CreatedUtc = now,
                    UpdatedUtc = now
                };
                db.SupervisorFeedbackRecords.Add(rec);
                existing.Add(rec);
            }
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return existing
            .OrderByDescending(f => f.UpdatedUtc)
            .Select(MapFeedback)
            .ToList();
    }

    public async Task<SupervisorFeedbackDto> UpdateSupervisorFeedbackAsync(
        UpdateSupervisorFeedbackRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var rec = await db.SupervisorFeedbackRecords
            .FirstOrDefaultAsync(f => f.WorkspaceId == request.WorkspaceId && f.Id == request.FeedbackId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Supervisor feedback record was not found.");

        rec.Status = request.Status;
        rec.ResolutionNotes = request.ResolutionNotes?.Trim() ?? string.Empty;
        if (request.LinkedObjectiveId.HasValue) rec.LinkedObjectiveId = request.LinkedObjectiveId;
        if (!string.IsNullOrWhiteSpace(request.LinkedChangeKey)) rec.LinkedChangeKey = request.LinkedChangeKey;
        rec.UpdatedUtc = timeProvider.GetUtcNow();

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return MapFeedback(rec);
    }

    public async Task<string> GenerateSupervisorCorrectionSummaryAsync(
        Guid workspaceId,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var wsTitle = (await db.Workspaces.AsNoTracking()
            .Where(w => w.Id == workspaceId)
            .Select(w => w.Title)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false)) ?? "Research Project";

        var items = (await db.SupervisorFeedbackRecords
            .AsNoTracking()
            .Where(f => f.WorkspaceId == workspaceId)
            .ToListAsync(ct)
            .ConfigureAwait(false))
            .OrderBy(f => f.SectionHeading)
            .ThenBy(f => f.CreatedUtc)
            .ToList();

        // Excludes all internal GUIDs, file paths, and sensitive researcher credentials
        var sb = new StringBuilder();
        sb.AppendLine($"SUPERVISOR CORRECTION SUMMARY — {wsTitle}");
        sb.AppendLine($"Generated: {timeProvider.GetUtcNow():yyyy-MM-dd}");
        sb.AppendLine(new string('=', 60));
        sb.AppendLine();

        if (items.Count == 0)
        {
            sb.AppendLine("No supervisor feedback items recorded for this manuscript.");
            return sb.ToString();
        }

        var idx = 1;
        foreach (var item in items)
        {
            var dateStr = item.CommentDateUtc.HasValue ? $" ({item.CommentDateUtc.Value:yyyy-MM-dd})" : string.Empty;
            var authorStr = string.IsNullOrWhiteSpace(item.Author) ? "Reviewer" : item.Author;
            sb.AppendLine($"{idx++}. Section: {item.SectionHeading}");
            sb.AppendLine($"   Reviewer: {authorStr}{dateStr}");
            sb.AppendLine($"   Feedback: {item.CommentText}");
            sb.AppendLine($"   Status: {item.Status}");
            if (!string.IsNullOrWhiteSpace(item.ResolutionNotes))
            {
                sb.AppendLine($"   Response / Action Taken: {item.ResolutionNotes}");
            }
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    public async Task<IReadOnlyList<DocumentMergeHistorySummaryDto>> ListMergeHistoryAsync(
        Guid workspaceId,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var items = await db.DocumentMergeHistoryRecords
            .AsNoTracking()
            .Where(h => h.WorkspaceId == workspaceId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return items
            .OrderByDescending(h => h.MergedUtc)
            .Select(h => new DocumentMergeHistorySummaryDto(
                h.Id, h.WorkspaceId, h.ComparisonMode, h.ExternalFileName,
                h.PreMergeDocumentRevision, h.PostMergeDocumentRevision,
                h.PreMergeVersionId, h.PostMergeVersionId,
                h.AcceptedCount, h.RejectedCount, h.ManualResolutionCount, h.DeferredCount,
                h.StatisticalWarningCount, h.CitationWarningCount, h.MergedUtc))
            .ToList();
    }

    public async Task<AiReconciliationSuggestionResult> SuggestAiReconciliationAsync(
        AiReconciliationSuggestionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: false, ct).ConfigureAwait(false);

        var access = featureAccess.Evaluate(AppFeature.AiResearchAssistant);
        if (!access.IsAllowed)
        {
            return new AiReconciliationSuggestionResult(false, null, null, null, access.DenialReason);
        }

        const string systemPrompt =
            "You are an academic manuscript reconciliation assistant. Propose a single clean academic paragraph that reconciles " +
            "the current manuscript wording and the external supervisor edit while preserving exact academic terminology, existing citations, " +
            "and validated statistical values. NEVER invent new citations, NEVER alter statistical numbers, and NEVER claim supervisor approval. " +
            "Return ONLY the proposed reconciled paragraph text.";

        var userPrompt = new StringBuilder();
        userPrompt.AppendLine($"Section: {request.SectionHeading}");
        if (!string.IsNullOrWhiteSpace(request.BaselineText))
        {
            userPrompt.AppendLine($"Original Baseline:\n{request.BaselineText}");
        }
        userPrompt.AppendLine($"Current Manuscript:\n{request.CurrentText}");
        userPrompt.AppendLine($"External Revision:\n{request.ExternalText}");
        if (!string.IsNullOrWhiteSpace(request.SupervisorComment))
        {
            userPrompt.AppendLine($"Supervisor Comment:\n{request.SupervisorComment}");
        }

        var response = await aiGenerationService.GenerateTextAsync(
            systemPrompt, userPrompt.ToString(), request.WorkspaceId,
            maxOutputTokens: 600, temperature: 0.2f, cancellationToken: ct).ConfigureAwait(false);

        if (!response.Succeeded || string.IsNullOrWhiteSpace(response.Content))
        {
            return new AiReconciliationSuggestionResult(
                false, null, null, response.ReturnedModelId,
                response.ErrorMessage ?? "AI reconciliation suggestion could not be generated.");
        }

        return new AiReconciliationSuggestionResult(
            true, response.Content.Trim(),
            "Reviewable AI reconciliation suggestion (not committed until you explicitly apply it).",
            response.ReturnedModelId);
    }

    // =========================================================================
    // Deterministic Paragraph & Three-Way Alignment Engine
    // =========================================================================

    private List<ParagraphComparisonItemDto> CompareSectionParagraphs(
        Guid? targetSectionId,
        string sectionHeading,
        int sectionOrder,
        DocumentComparisonMode mode,
        List<string>? baseParas,
        List<string> curParas,
        List<string> extParas,
        bool isWordTrackedSection)
    {
        var items = new List<ParagraphComparisonItemDto>();

        // Detect moved paragraphs across current vs external
        var curSet = curParas.Select(NormalizeForSubstantiveCompare).ToHashSet(StringComparer.Ordinal);
        var extSet = extParas.Select(NormalizeForSubstantiveCompare).ToHashSet(StringComparer.Ordinal);

        if (mode == DocumentComparisonMode.ThreeWay && baseParas is not null)
        {
            var maxCount = Math.Max(baseParas.Count, Math.Max(curParas.Count, extParas.Count));
            for (var i = 0; i < maxCount; i++)
            {
                var b = i < baseParas.Count ? baseParas[i] : null;
                var c = i < curParas.Count ? curParas[i] : null;
                var e = i < extParas.Count ? extParas[i] : null;

                var bNorm = NormalizeForSubstantiveCompare(b);
                var cNorm = NormalizeForSubstantiveCompare(c);
                var eNorm = NormalizeForSubstantiveCompare(e);

                ThreeWayChangeKind kind;
                MergeDecisionKind proposedDecision;
                string? proposedMerged;
                var formattingOnly = false;
                var isMoved = false;

                if (string.Equals(b, c, StringComparison.Ordinal) && string.Equals(b, e, StringComparison.Ordinal))
                {
                    kind = ThreeWayChangeKind.Unchanged;
                    proposedDecision = MergeDecisionKind.KeepCurrent;
                    proposedMerged = c;
                }
                else if (string.Equals(c, e, StringComparison.Ordinal))
                {
                    // Both sides made the exact same edit -> no conflict, no duplication!
                    kind = ThreeWayChangeKind.BothChangedIdentically;
                    proposedDecision = MergeDecisionKind.KeepCurrent;
                    proposedMerged = c;
                }
                else if (string.Equals(b, e, StringComparison.Ordinal))
                {
                    // External unchanged; only Current changed
                    kind = c is null ? ThreeWayChangeKind.DeletedInCurrent : ThreeWayChangeKind.CurrentChanged;
                    proposedDecision = MergeDecisionKind.KeepCurrent;
                    proposedMerged = c;
                    formattingOnly = b is not null && c is not null && bNorm == cNorm;
                }
                else if (string.Equals(b, c, StringComparison.Ordinal))
                {
                    // Current unchanged; only External changed
                    kind = e is null ? ThreeWayChangeKind.DeletedInExternal : ThreeWayChangeKind.ExternalChanged;
                    proposedDecision = MergeDecisionKind.AcceptExternal;
                    proposedMerged = e;
                    formattingOnly = b is not null && e is not null && bNorm == eNorm;
                }
                else if (b is not null && (c is null || e is null))
                {
                    // One side deleted while the other modified -> DeleteVsModifyConflict
                    kind = ThreeWayChangeKind.DeleteVsModifyConflict;
                    proposedDecision = MergeDecisionKind.Pending;
                    proposedMerged = null;
                }
                else if (b is not null && c is not null && e is not null && TryCombineIndependentSentenceEdits(b, c, e, out var combined))
                {
                    kind = ThreeWayChangeKind.BothChangedIndependently;
                    proposedDecision = MergeDecisionKind.CombineCompatible;
                    proposedMerged = combined;
                }
                else
                {
                    kind = ThreeWayChangeKind.ConflictingModification;
                    proposedDecision = MergeDecisionKind.Pending;
                    proposedMerged = null;
                }

                if (c is not null && e is not null && cNorm != eNorm && (extSet.Contains(cNorm) || curSet.Contains(eNorm)))
                {
                    isMoved = true;
                }

                var isBlocked = IsConflictKind(kind);
                var diffTokens = kind == ThreeWayChangeKind.Unchanged
                    ? []
                    : ComputeWordDiff(c ?? b ?? string.Empty, e ?? string.Empty);

                items.Add(new ParagraphComparisonItemDto(
                    ChangeKey: $"sec_{sectionOrder}_{(targetSectionId?.ToString("N")[..8] ?? "new")}_p{i}",
                    TargetSectionId: targetSectionId,
                    SectionHeading: sectionHeading,
                    ParagraphIndex: i,
                    ChangeKind: kind,
                    IsFormattingOnly: formattingOnly,
                    IsMovedParagraph: isMoved,
                    IsWordTrackedRevision: isWordTrackedSection && kind != ThreeWayChangeKind.Unchanged,
                    BaselineText: b,
                    CurrentText: c,
                    ExternalText: e,
                    ProposedMergedText: proposedMerged,
                    ProposedDecision: proposedDecision,
                    IsBlockedFromBulkAccept: isBlocked,
                    BlockReason: isBlocked ? $"Requires explicit researcher resolution ({kind})." : null,
                    WordDiffTokens: diffTokens));
            }
        }
        else
        {
            // Two-Way LCS alignment between Current and External paragraphs
            var aligned = AlignTwoWayParagraphs(curParas, extParas);
            for (var i = 0; i < aligned.Count; i++)
            {
                var (c, e) = aligned[i];
                var cNorm = NormalizeForSubstantiveCompare(c);
                var eNorm = NormalizeForSubstantiveCompare(e);

                ThreeWayChangeKind kind;
                MergeDecisionKind proposedDecision;
                var formattingOnly = false;
                var isMoved = false;

                if (string.Equals(c, e, StringComparison.Ordinal))
                {
                    kind = ThreeWayChangeKind.Unchanged;
                    proposedDecision = MergeDecisionKind.KeepCurrent;
                }
                else if (c is not null && e is not null && cNorm == eNorm)
                {
                    kind = ThreeWayChangeKind.ExternalChanged;
                    proposedDecision = MergeDecisionKind.AcceptExternal;
                    formattingOnly = true;
                }
                else if (c is null && e is not null)
                {
                    kind = ThreeWayChangeKind.ExternalChanged;
                    proposedDecision = MergeDecisionKind.AcceptExternal;
                    isMoved = curSet.Contains(eNorm);
                }
                else if (c is not null && e is null)
                {
                    kind = ThreeWayChangeKind.DeletedInExternal;
                    proposedDecision = MergeDecisionKind.KeepCurrent;
                    isMoved = extSet.Contains(cNorm);
                }
                else
                {
                    kind = ThreeWayChangeKind.ExternalChanged;
                    proposedDecision = MergeDecisionKind.AcceptExternal;
                }

                var diffTokens = kind == ThreeWayChangeKind.Unchanged
                    ? []
                    : ComputeWordDiff(c ?? string.Empty, e ?? string.Empty);

                items.Add(new ParagraphComparisonItemDto(
                    ChangeKey: $"sec_{sectionOrder}_{(targetSectionId?.ToString("N")[..8] ?? "new")}_p{i}",
                    TargetSectionId: targetSectionId,
                    SectionHeading: sectionHeading,
                    ParagraphIndex: i,
                    ChangeKind: kind,
                    IsFormattingOnly: formattingOnly,
                    IsMovedParagraph: isMoved,
                    IsWordTrackedRevision: isWordTrackedSection && kind != ThreeWayChangeKind.Unchanged,
                    BaselineText: null,
                    CurrentText: c,
                    ExternalText: e,
                    ProposedMergedText: e ?? c,
                    ProposedDecision: proposedDecision,
                    IsBlockedFromBulkAccept: false,
                    BlockReason: null,
                    WordDiffTokens: diffTokens));
            }
        }

        return items;
    }

    private static List<(string? Current, string? External)> AlignTwoWayParagraphs(List<string> cur, List<string> ext)
    {
        var n = cur.Count;
        var m = ext.Count;
        var dp = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
        {
            for (var j = m - 1; j >= 0; j--)
            {
                dp[i, j] = NormalizeForSubstantiveCompare(cur[i]) == NormalizeForSubstantiveCompare(ext[j])
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }

        var result = new List<(string?, string?)>();
        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (NormalizeForSubstantiveCompare(cur[x]) == NormalizeForSubstantiveCompare(ext[y]))
            {
                result.Add((cur[x], ext[y]));
                x++; y++;
            }
            else if (dp[x + 1, y] == dp[x, y + 1] && ComputeWordSimilarity(cur[x], ext[y]) >= 0.35)
            {
                // Pair modified paragraph in place rather than separate delete + add
                result.Add((cur[x], ext[y]));
                x++; y++;
            }
            else if (dp[x + 1, y] >= dp[x, y + 1])
            {
                result.Add((cur[x], null));
                x++;
            }
            else
            {
                result.Add((null, ext[y]));
                y++;
            }
        }
        while (x < n) result.Add((cur[x++], null));
        while (y < m) result.Add((null, ext[y++]));
        return result;
    }

    private static bool TryCombineIndependentSentenceEdits(string baseline, string current, string external, out string combined)
    {
        var bSents = SplitSentences(baseline);
        var cSents = SplitSentences(current);
        var eSents = SplitSentences(external);

        if (bSents.Count < 2 || cSents.Count != bSents.Count || eSents.Count != bSents.Count)
        {
            combined = string.Empty;
            return false;
        }

        var merged = new List<string>(bSents.Count);
        for (var i = 0; i < bSents.Count; i++)
        {
            var cChanged = !string.Equals(bSents[i], cSents[i], StringComparison.Ordinal);
            var eChanged = !string.Equals(bSents[i], eSents[i], StringComparison.Ordinal);

            if (cChanged && eChanged && !string.Equals(cSents[i], eSents[i], StringComparison.Ordinal))
            {
                // Same sentence modified differently on both sides -> genuine conflict!
                combined = string.Empty;
                return false;
            }
            merged.Add(eChanged ? eSents[i] : cSents[i]);
        }

        combined = string.Join(" ", merged);
        return true;
    }

    private static async Task<List<TableComparisonItemDto>> CompareTablesAsync(
        ScholarDbContext db,
        Guid workspaceId,
        Guid docId,
        string externalFilePath,
        IReadOnlyList<StatisticalDiscrepancyDto> statDiscrepancies,
        CancellationToken ct)
    {
        var existingTables = await db.DocumentTableAnchors
            .AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && t.ResearchDocumentId == docId)
            .OrderBy(t => t.PositionOrder)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var importedTables = await Task.Run(() => ExtractExternalTables(externalFilePath), ct).ConfigureAwait(false);
        var results = new List<TableComparisonItemDto>();

        for (var i = 0; i < Math.Max(existingTables.Count, importedTables.Count); i++)
        {
            var curTbl = i < existingTables.Count ? existingTables[i] : null;
            (List<string> Headers, List<List<string>> Rows)? extTbl = i < importedTables.Count ? importedTables[i] : null;

            if (curTbl is not null && extTbl is null)
            {
                results.Add(new TableComparisonItemDto(
                    $"tbl_rem_{curTbl.Id:N}", curTbl.Id, "Manuscript", curTbl.Caption,
                    IsStatisticalTableCaption(curTbl.Caption),
                    "Table present in Skilite Scholar was removed in the external Word document.",
                    0, 0, 0, false, []));
                continue;
            }
            if (curTbl is null && extTbl is not null)
            {
                results.Add(new TableComparisonItemDto(
                    $"tbl_add_{i}", null, "External Word", $"External Table {i + 1}",
                    false,
                    $"New table detected in external Word document ({extTbl.Value.Rows.Count} data rows).",
                    extTbl.Value.Rows.Count, 0, 0, false, []));
                continue;
            }

            var extVal = extTbl!.Value;
            var curHeaders = JsonSerializer.Deserialize<List<string>>(curTbl!.HeadersJson, JsonOpts) ?? [];
            var curRows = JsonSerializer.Deserialize<List<List<string>>>(curTbl.RowsJson, JsonOpts) ?? [];
            var addedRows = Math.Max(0, extVal.Rows.Count - curRows.Count);
            var removedRows = Math.Max(0, curRows.Count - extVal.Rows.Count);
            var headerChanged = !curHeaders.SequenceEqual(extVal.Headers, StringComparer.Ordinal);
            var modCells = 0;

            var minRows = Math.Min(curRows.Count, extVal.Rows.Count);
            for (var r = 0; r < minRows; r++)
            {
                var minCols = Math.Min(curRows[r].Count, extVal.Rows[r].Count);
                for (var c = 0; c < minCols; c++)
                {
                    if (!string.Equals(curRows[r][c]?.Trim(), extVal.Rows[r][c]?.Trim(), StringComparison.Ordinal))
                        modCells++;
                }
            }

            var tblDiscrepancies = statDiscrepancies.Where(d => d.TableAnchorId == curTbl.Id).ToList();
            if (addedRows > 0 || removedRows > 0 || modCells > 0 || headerChanged || tblDiscrepancies.Count > 0)
            {
                results.Add(new TableComparisonItemDto(
                    $"tbl_mod_{curTbl.Id:N}", curTbl.Id, "Manuscript", curTbl.Caption,
                    tblDiscrepancies.Count > 0 || IsStatisticalTableCaption(curTbl.Caption),
                    $"Added rows: {addedRows}, Removed rows: {removedRows}, Modified cells: {modCells}" + (headerChanged ? ", Headers modified" : string.Empty),
                    addedRows, removedRows, modCells, headerChanged, tblDiscrepancies));
            }
        }

        return results;
    }

    private static List<(List<string> Headers, List<List<string>> Rows)> ExtractExternalTables(string filePath)
    {
        var list = new List<(List<string>, List<List<string>>)>();
        using var doc = WordprocessingDocument.Open(filePath, false);
        var body = doc.MainDocumentPart?.Document?.Body;
        if (body is null) return list;

        foreach (var tbl in body.Elements<Table>())
        {
            var rows = tbl.Elements<TableRow>()
                .Select(tr => tr.Elements<TableCell>().Select(tc => tc.InnerText.Trim()).ToList())
                .ToList();
            if (rows.Count == 0) continue;
            list.Add((rows[0], rows.Skip(1).ToList()));
        }
        return list;
    }

    private static MergeChangeDecisionDto ResolveEffectiveDecision(
        ParagraphComparisonItemDto p,
        Dictionary<string, MergeChangeDecisionDto> explicitMap,
        bool bulkAcceptSafe,
        bool hasStatDiscrepancies)
    {
        if (explicitMap.TryGetValue(p.ChangeKey, out var explicitDec))
        {
            return explicitDec;
        }
        if (bulkAcceptSafe && !p.IsBlockedFromBulkAccept && !IsConflictKind(p.ChangeKind))
        {
            // Never allow bulk acceptance to silently accept statistical discrepancies!
            if (hasStatDiscrepancies && p.ChangeKind == ThreeWayChangeKind.StatisticalDiscrepancy)
            {
                return new MergeChangeDecisionDto(p.ChangeKey, MergeDecisionKind.Pending);
            }
            return new MergeChangeDecisionDto(p.ChangeKey, p.ProposedDecision);
        }
        return new MergeChangeDecisionDto(p.ChangeKey, MergeDecisionKind.Pending);
    }

    private static bool IsConflictKind(ThreeWayChangeKind kind) =>
        kind is ThreeWayChangeKind.ConflictingModification
            or ThreeWayChangeKind.DeleteVsModifyConflict
            or ThreeWayChangeKind.StructuralConflict
            or ThreeWayChangeKind.AmbiguousIdentityMatch
            or ThreeWayChangeKind.CitationConflict
            or ThreeWayChangeKind.StatisticalDiscrepancy;

    private static ThreeWayChangeKind DetermineSectionOverallKind(
        List<ParagraphComparisonItemDto> paras, bool isNew, bool isMissing, bool isReordered, bool isRenamed)
    {
        if (paras.Any(p => p.ChangeKind == ThreeWayChangeKind.DeleteVsModifyConflict)) return ThreeWayChangeKind.DeleteVsModifyConflict;
        if (paras.Any(p => p.ChangeKind == ThreeWayChangeKind.ConflictingModification)) return ThreeWayChangeKind.ConflictingModification;
        if (paras.Any(p => p.ChangeKind == ThreeWayChangeKind.BothChangedIndependently)) return ThreeWayChangeKind.BothChangedIndependently;
        if (isNew) return ThreeWayChangeKind.ExternalChanged;
        if (isMissing) return ThreeWayChangeKind.DeletedInExternal;
        if (isReordered || isRenamed) return ThreeWayChangeKind.StructuralConflict;
        var firstChanged = paras.FirstOrDefault(p => p.ChangeKind != ThreeWayChangeKind.Unchanged);
        return firstChanged?.ChangeKind ?? ThreeWayChangeKind.Unchanged;
    }

    private static List<string> ExtractParagraphs(ResearchDocumentSection sec)
    {
        try
        {
            var structured = JsonSerializer.Deserialize<StructuredSectionContent>(sec.StructuredContentJson, JsonOpts);
            if (structured?.Blocks is { Count: > 0 })
            {
                var fromBlocks = ExtractParagraphsFromBlocks(structured.Blocks, sec.PlainTextSnapshot);
                if (fromBlocks.Count > 0) return fromBlocks;
            }
        }
        catch { }
        return SplitLinesToParagraphs(sec.PlainTextSnapshot);
    }

    private static List<string> ExtractParagraphsFromBlocks(IReadOnlyList<StructuredBlock> blocks, string fallbackPlain)
    {
        var list = new List<string>();
        foreach (var b in blocks)
        {
            if (b.BlockType is "image" or "table") continue;
            if (b.Runs is { Count: > 0 })
            {
                var txt = string.Concat(b.Runs.Select(r => r.Text)).Trim();
                if (!string.IsNullOrWhiteSpace(txt)) list.Add(txt);
            }
        }
        return list.Count > 0 ? list : SplitLinesToParagraphs(fallbackPlain);
    }

    private static List<string> SplitLinesToParagraphs(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : text.Replace("\r\n", "\n")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

    private static List<string> SplitSentences(string text)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            sb.Append(ch);
            if (ch is '.' or '!' or '?' && (i == text.Length - 1 || char.IsWhiteSpace(text[i + 1])))
            {
                var s = sb.ToString().Trim();
                if (s.Length > 0) result.Add(s);
                sb.Clear();
            }
        }
        var rem = sb.ToString().Trim();
        if (rem.Length > 0) result.Add(rem);
        return result;
    }

    private static List<string> TokenizeWords(string text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();

    private static List<WordDiffTokenDto> CoalesceTokens(List<WordDiffTokenDto> raw)
    {
        var result = new List<WordDiffTokenDto>();
        foreach (var t in raw)
        {
            if (result.Count > 0 && result[^1].Kind == t.Kind)
            {
                result[^1] = result[^1] with { Text = $"{result[^1].Text} {t.Text}" };
            }
            else
            {
                result.Add(t);
            }
        }
        return result;
    }

    private static double ComputeWordSimilarity(string a, string b)
    {
        var sa = NormalizeForSubstantiveCompare(a).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var sb = NormalizeForSubstantiveCompare(b).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        if (sa.Count == 0 || sb.Count == 0) return 0;
        return (double)sa.Intersect(sb).Count() / Math.Max(sa.Count, sb.Count);
    }

    private static string NormalizeForSubstantiveCompare(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string NormalizeHeading(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            else if (char.IsWhiteSpace(ch) && sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return sb.ToString().Trim();
    }

    private static bool IsStatisticalTableCaption(string caption) =>
        caption.Contains("statist", StringComparison.OrdinalIgnoreCase)
        || caption.Contains("descriptive", StringComparison.OrdinalIgnoreCase)
        || caption.Contains("correlation", StringComparison.OrdinalIgnoreCase)
        || caption.Contains("anova", StringComparison.OrdinalIgnoreCase)
        || caption.Contains("t-test", StringComparison.OrdinalIgnoreCase)
        || caption.Contains("chi-square", StringComparison.OrdinalIgnoreCase);

    private static string BuildFullHeading(ResearchDocumentSection s) =>
        string.IsNullOrWhiteSpace(s.DisplayNumber) ? s.Title : $"{s.DisplayNumber} {s.Title}";

    private static int CountWords(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? 0
            : text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    private static SupervisorFeedbackDto MapFeedback(SupervisorFeedbackRecord r) =>
        new(r.Id, r.WorkspaceId, r.TargetSectionId, r.LinkedObjectiveId, r.ExternalCommentId,
            r.Author, r.CommentDateUtc, r.SectionHeading, r.ParagraphExcerpt, r.CommentText,
            r.IsImportedSupervisorComment, r.Status, r.ResolutionNotes, r.LinkedChangeKey, r.UpdatedUtc);

    private async Task AuthorizeWorkspaceAsync(Guid workspaceId, bool requireWritable, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.ResearcherId is null || currentUser.IsLocked)
            throw new UnauthorizedAccessException("An active unlocked session is required.");

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Workspace was not found.");

        if (ws.OwnerResearcherId != currentUser.ResearcherId.Value)
            throw new UnauthorizedAccessException("You do not have permission to access this workspace.");
        if (requireWritable && ws.Status == WorkspaceStatus.Archived)
            throw new InvalidOperationException("Archived workspaces are read-only.");
    }
}
