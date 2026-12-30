using System.Text;
using System.Text.RegularExpressions;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Sources;

namespace SkiliteScholar.Application.Writer;

public enum EvidenceSufficiencyStatus
{
    SufficientForRequestedScope = 0,
    LimitedEvidence = 1,
    WeaklySupported = 2,
    MissingRelevantEvidence = 3,
    ConflictingEvidence = 4,
    ResearcherInputRequired = 5
}

public enum ResearchDecisionCategory
{
    ResearchMethodology = 0,
    SoftwareDevelopmentMethodology = 1,
    TechnologyStack = 2,
    ProgrammingLanguage = 3,
    Database = 4,
    ApplicationPlatform = 5,
    SystemArchitecture = 6,
    SamplingTechnique = 7,
    SampleSize = 8,
    TargetPopulation = 9,
    ResearchInstitution = 10,
    ResearchDuration = 11,
    ProjectTimeline = 12,
    DeploymentApproach = 13,
    AuthenticationMethod = 14,
    DataCollectionMethod = 15,
    StatisticalAnalysisMethod = 16,
    ResearchVariables = 17,
    Custom = 18
}

public enum ResearchDecisionState
{
    ResearcherApproved = 0,
    ResearcherSupplied = 1,
    ProposedByAi = 2,
    AwaitingConfirmation = 3,
    Rejected = 4,
    Deferred = 5,
    Superseded = 6,
    Undetermined = 7
}

public enum ImplementationEvidenceClass
{
    ProposedSystemDiagram = 0,
    AiGeneratedIllustration = 1,
    FigmaPrototype = 2,
    ActualImplementationScreenshot = 3,
    VerifiedTestingEvidence = 4,
    ResearcherUploadedDocument = 5,
    VerifiedStatisticalResult = 6,
    ExternalLiteratureFigure = 7
}

public sealed record ResearchEvidenceInventoryDto(
    int TotalWorkspaceReferences,
    int ActiveInResearchDesignCount,
    int ActiveInReportCitationsCount,
    int FullTextAvailableCount,
    int MetadataOnlyCount,
    int IndexedCount,
    int ExtractionFailedCount,
    int ExcludedCount,
    int NeedsMetadataReviewCount,
    int ActuallyCitedCount,
    int UncitedLibraryCount,
    string LibraryVsBibliographyExplanation);

public sealed record SourceConcentrationAdvisoryDto(
    bool IsConcentrated,
    int TotalCitationMentions,
    int DistinctCitedSources,
    double TopTwoSourcesSharePercent,
    string Explanation);

public sealed record SectionEvidenceSufficiencyDto(
    AcademicSectionPurpose SectionPurpose,
    EvidenceSufficiencyStatus Status,
    string StatusLabel,
    int RelevantRetrievedPassagesCount,
    int DistinctSupportingSourcesCount,
    int FullTextSupportingSourcesCount,
    int MetadataOnlySourcesInLibraryCount,
    string Explanation,
    IReadOnlyList<string> EvidenceGaps,
    IReadOnlyList<string> RecommendedResearcherActions,
    SourceConcentrationAdvisoryDto? ConcentrationAdvisory = null);

public sealed record ResearchDecisionRecordDto(
    Guid DecisionId,
    Guid WorkspaceId,
    ResearchDecisionCategory Category,
    string Label,
    string Value,
    ResearchDecisionState State,
    string ProvenanceSource,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    string? SupportingReasoning = null,
    string? PreviousValue = null,
    int RevisionNumber = 1,
    IReadOnlyList<string>? AffectedSections = null);

public sealed record DecisionConflictFindingDto(
    string Code,
    ResearchDecisionCategory Category,
    string SectionHeading,
    string ConflictingValue,
    string? ApprovedValue,
    string Excerpt,
    string Reason,
    string SuggestedAction,
    bool IsCritical);

public sealed record DecisionImpactAssessmentDto(
    ResearchDecisionRecordDto UpdatedDecision,
    string PreviousValue,
    IReadOnlyList<string> AffectedSectionHeadings,
    IReadOnlyList<string> AffectedDiagramTitles,
    IReadOnlyList<string> AffectedTableCaptions,
    string Summary);

public sealed record CitationConcentrationThresholds(
    int MinManuscriptMentions = 12,
    double TopTwoSharePercent = 55.0,
    double SingleSourceDominancePercent = 40.0,
    int MinSectionMentions = 8)
{
    public static CitationConcentrationThresholds Default { get; } = new();
}

public enum ClaimSupportClassification
{
    SupportedWithEvidence = 0,
    RelevantReferenceMetadataOnly = 1,
    ValidReferenceUnverifiedSupport = 2,
    UnsupportedClaim = 3,
    ContradictedByEvidence = 4
}

public sealed record ClaimEvidenceFindingDto(
    string SectionHeading,
    int SentenceIndex,
    string ClaimText,
    ClaimSupportClassification Classification,
    Guid? SourceId,
    Guid? ChunkId,
    int? PageNumber,
    string? SupportingPassage,
    string Explanation,
    string RecommendedAction);

public sealed record ClaimEvidenceCoverageReportDto(
    string SectionHeading,
    int TotalSubstantiveClaims,
    int SupportedCount,
    int MetadataOnlyCount,
    int UnverifiedReferenceCount,
    int UnsupportedCount,
    int ContradictedCount,
    double CoveragePercent,
    IReadOnlyList<ClaimEvidenceFindingDto> Findings);

public sealed record AcademicIntegrityIndicatorDto(
    string Key,
    string Label,
    int Count,
    bool IsWarning,
    string ActionHint);

public sealed record AcademicIntegrityOverviewDto(
    IReadOnlyList<AcademicIntegrityIndicatorDto> Indicators,
    string DisclaimerNote);

/// <summary>
/// Deterministic, zero-AI-credit evidence inventory, section-specific evidence sufficiency,
/// and source diversity/concentration analyzer (Phase 7B.6E — UAT-008).
/// </summary>
public static class EvidenceSufficiencyAnalyzer
{
    public static ResearchEvidenceInventoryDto BuildInventory(
        IReadOnlyList<WorkspaceReferenceDto> references)
    {
        var total = references.Count;
        var activeDesign = references.Count(r => r.GroundsResearchDesign);
        var activeReport = references.Count(r => r.ActiveInReportCitations);
        var fullText = references.Count(r => r.HasAttachedDocument && r.IsEligibleForRagEvidence);
        var metadataOnly = references.Count(r => !r.HasAttachedDocument);
        var indexed = references.Count(r => r.SemanticIndexingStatus == SemanticIndexingStatus.Indexed);
        var failed = references.Count(r => r.ProcessingStatus is DocumentProcessingStatus.ProcessingFailed or DocumentProcessingStatus.TextUnavailable);
        var excluded = references.Count(r => !r.ActiveInReportCitations || r.ProjectRelevance == ReferenceRelevanceStatus.Irrelevant);
        var needsReview = references.Count(r => r.RequiresMetadataReview);
        var cited = references.Count(r => r.CitationUsageCount > 0);
        var uncited = Math.Max(0, total - cited);

        var explanation = total == 0
            ? "No references are stored in this workspace yet."
            : cited == total
                ? $"All {total} workspace reference(s) are currently cited in the manuscript."
                : $"{cited} of {total} workspace reference(s) are cited in the manuscript ({uncited} uncited, {excluded} excluded from report citations). A bibliography legitimately includes only references actually cited unless uncited works are explicitly requested.";

        return new ResearchEvidenceInventoryDto(
            total, activeDesign, activeReport, fullText, metadataOnly, indexed, failed,
            excluded, needsReview, cited, uncited, explanation);
    }

    public static SectionEvidenceSufficiencyDto AssessSectionSufficiency(
        AcademicSectionPurpose purpose,
        IReadOnlyList<WorkspaceReferenceDto> workspaceReferences,
        IReadOnlyList<EvidenceReferenceDto> retrievedPassages,
        int? targetWordCount = null,
        IReadOnlyDictionary<Guid, int>? sectionCitationCounts = null,
        CitationConcentrationThresholds? concentrationThresholds = null)
    {
        var inventory = BuildInventory(workspaceReferences);
        var distinctSources = retrievedPassages.Select(p => p.SourceId).Distinct().Count();
        var fullTextSupporting = retrievedPassages
            .Select(p => p.SourceId)
            .Distinct()
            .Count(id => workspaceReferences.Any(r => r.Id == id && r.HasAttachedDocument && r.IsEligibleForRagEvidence));

        var gaps = new List<string>();
        var actions = new List<string>();

        // Sections that do not inherently require dense external scholarly literature
        var isLowLiteraturePurpose = purpose is
            AcademicSectionPurpose.ResearchObjectives
            or AcademicSectionPurpose.ResearchQuestions
            or AcademicSectionPurpose.ProjectScheduleTimeline
            or AcademicSectionPurpose.RequirementsSpecification
            or AcademicSectionPurpose.SystemDesignArchitecture;

        var isHighLiteraturePurpose = purpose is
            AcademicSectionPurpose.LiteratureReviewConcepts
            or AcademicSectionPurpose.ExistingSystemsComparison
            or AcademicSectionPurpose.ConceptualFramework
            or AcademicSectionPurpose.Discussion;

        if (purpose == AcademicSectionPurpose.Results)
        {
            return new SectionEvidenceSufficiencyDto(
                purpose,
                EvidenceSufficiencyStatus.ResearcherInputRequired,
                "Verified Empirical / Statistical Results Required",
                retrievedPassages.Count,
                distinctSources,
                fullTextSupporting,
                inventory.MetadataOnlyCount,
                "Results sections require verified dataset outputs, statistical analysis snapshots, or documented empirical findings rather than literature citations alone.",
                ["Verify that authorized dataset or evaluation results are attached before drafting Results."],
                ["Attach verified analysis tables/charts", "Continue with acknowledged limitations"]);
        }

        if (isLowLiteraturePurpose)
        {
            return new SectionEvidenceSufficiencyDto(
                purpose,
                EvidenceSufficiencyStatus.SufficientForRequestedScope,
                "Sufficient for Requested Scope",
                retrievedPassages.Count,
                distinctSources,
                fullTextSupporting,
                inventory.MetadataOnlyCount,
                $"Section purpose ({purpose}) primarily relies on approved Research Starter decisions and institutional requirements rather than dense external citations.",
                gaps,
                ["Review approved Research Starter decisions before drafting"]);
        }

        // High-literature or general scholarly sections
        EvidenceSufficiencyStatus status;
        string explanation;

        if (distinctSources == 0)
        {
            status = EvidenceSufficiencyStatus.MissingRelevantEvidence;
            explanation = inventory.MetadataOnlyCount > 0 && inventory.FullTextAvailableCount == 0
                ? $"No full-text indexed evidence passages were retrieved ({inventory.MetadataOnlyCount} metadata-only reference(s) exist in the library, which cannot substantiate detailed empirical claims)."
                : "No relevant full-text scholarly evidence passages were retrieved for this section.";
            gaps.Add($"No full-text scholarly passages matched \"{purpose}\".");
            actions.Add("Upload relevant peer-reviewed PDF/DOCX sources");
            actions.Add("Adjust writing scope or continue with acknowledged limitations");
        }
        else if (isHighLiteraturePurpose && distinctSources < 3)
        {
            status = EvidenceSufficiencyStatus.LimitedEvidence;
            explanation = $"Only {distinctSources} distinct full-text source(s) matched this {purpose} section. Drafting is permitted, but comparative scholarly depth will be constrained and no additional citations will be fabricated.";
            gaps.Add($"Broad scholarly synthesis for {purpose} currently relies on only {distinctSources} distinct source(s).");
            if (inventory.MetadataOnlyCount > 0)
            {
                gaps.Add($"{inventory.MetadataOnlyCount} library reference(s) are metadata-only without attached full text.");
            }
            actions.Add("Upload additional peer-reviewed sources covering complementary perspectives");
            actions.Add("Continue drafting with acknowledged evidence limitations");
        }
        else if (targetWordCount is >= 1000 && distinctSources < 2)
        {
            status = EvidenceSufficiencyStatus.WeaklySupported;
            explanation = $"Target length ({targetWordCount.Value:N0} words) is broad relative to {distinctSources} retrieved source(s).";
            gaps.Add("Consider adding additional scholarly sources or narrowing the section word target.");
            actions.Add("Upload additional sources");
            actions.Add("Narrow section target word count");
        }
        else
        {
            status = EvidenceSufficiencyStatus.SufficientForRequestedScope;
            explanation = $"Retrieved {retrievedPassages.Count} relevant passage(s) across {distinctSources} distinct eligible scholarly source(s).";
        }

        if (inventory.NeedsMetadataReviewCount > 0)
        {
            actions.Add($"Review {inventory.NeedsMetadataReviewCount} reference(s) requiring metadata verification in Reference Library");
        }

        var label = status switch
        {
            EvidenceSufficiencyStatus.SufficientForRequestedScope => "Sufficient for Requested Scope",
            EvidenceSufficiencyStatus.LimitedEvidence => "Limited Evidence",
            EvidenceSufficiencyStatus.WeaklySupported => "Weakly Supported",
            EvidenceSufficiencyStatus.MissingRelevantEvidence => "Missing Relevant Evidence",
            EvidenceSufficiencyStatus.ConflictingEvidence => "Conflicting Evidence",
            _ => "Researcher Input Required"
        };

        SourceConcentrationAdvisoryDto? concentrationAdvisory = null;
        if (sectionCitationCounts is { Count: > 0 })
        {
            var thresholds = concentrationThresholds ?? CitationConcentrationThresholds.Default;
            concentrationAdvisory = AssessCitationConcentration(
                sectionCitationCounts,
                thresholds with { MinManuscriptMentions = thresholds.MinSectionMentions });
        }

        return new SectionEvidenceSufficiencyDto(
            purpose, status, label, retrievedPassages.Count, distinctSources, fullTextSupporting,
            inventory.MetadataOnlyCount, explanation, gaps, actions, concentrationAdvisory);
    }

    /// <summary>
    /// Evaluates citation concentration across a manuscript or section without imposing arbitrary quotas or
    /// penalizing short sections where one authoritative source is legitimately sufficient.
    /// Clearly distinguishes citation occurrences from distinct scholarly source counts.
    /// </summary>
    public static SourceConcentrationAdvisoryDto AssessCitationConcentration(
        IReadOnlyDictionary<Guid, int> citationCountsByReferenceId,
        CitationConcentrationThresholds? thresholds = null)
    {
        var cfg = thresholds ?? CitationConcentrationThresholds.Default;
        var nonZero = citationCountsByReferenceId.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value).ToList();
        var totalMentions = nonZero.Sum(kv => kv.Value);
        var distinct = nonZero.Count;

        if (totalMentions < cfg.MinManuscriptMentions || distinct == 0)
        {
            return new SourceConcentrationAdvisoryDto(
                IsConcentrated: false,
                TotalCitationMentions: totalMentions,
                DistinctCitedSources: distinct,
                TopTwoSourcesSharePercent: totalMentions == 0 ? 0 : 100.0,
                Explanation: distinct == 0
                    ? "No citations recorded yet."
                    : $"Scope has {totalMentions} citation occurrence(s) across {distinct} distinct source(s); concentration advisory applies only to larger sections/manuscripts (minimum {cfg.MinManuscriptMentions} occurrences) and never blocks legitimate foundational citations.");
        }

        if (distinct == 1)
        {
            return new SourceConcentrationAdvisoryDto(
                IsConcentrated: true,
                TotalCitationMentions: totalMentions,
                DistinctCitedSources: 1,
                TopTwoSourcesSharePercent: 100.0,
                Explanation: $"Advisory: All {totalMentions} citation occurrences rely on a single scholarly source (100.0%). Consider broadening scholarly evidence diversity across additional verified publications.");
        }

        var topOne = nonZero[0].Value;
        var topOneShare = Math.Round((double)topOne / totalMentions * 100.0, 1);
        var topTwo = nonZero.Take(2).Sum(kv => kv.Value);
        var topTwoShare = Math.Round((double)topTwo / totalMentions * 100.0, 1);

        var isTopTwoConcentrated = distinct >= 3 && topTwoShare >= cfg.TopTwoSharePercent;
        var isSingleSourceDominated = distinct >= 2 && topOneShare >= cfg.SingleSourceDominancePercent;
        var isConcentrated = isTopTwoConcentrated || isSingleSourceDominated;

        string explanation;
        if (isSingleSourceDominated && !isTopTwoConcentrated)
        {
            explanation = $"Advisory: 1 dominant source accounts for {topOneShare:F1}% ({topOne}/{totalMentions} citation occurrences across {distinct} distinct sources; threshold {cfg.SingleSourceDominancePercent:F0}%). This is an advisory check only — foundational single-source emphasis is permitted where academically justified.";
        }
        else if (isTopTwoConcentrated)
        {
            explanation = $"Advisory: Top 2 cited references account for {topTwoShare:F1}% ({topTwo}/{totalMentions} citation occurrences across {distinct} distinct sources; advisory threshold {cfg.TopTwoSharePercent:F0}%). Consider whether additional scholarly perspectives would strengthen balance.";
        }
        else
        {
            explanation = $"Citation occurrences ({totalMentions}) are well-distributed across {distinct} distinct scholarly sources (top-1: {topOneShare:F1}%, top-2: {topTwoShare:F1}%).";
        }

        return new SourceConcentrationAdvisoryDto(isConcentrated, totalMentions, distinct, topTwoShare, explanation);
    }
}

/// <summary>
/// Deterministic claim-to-evidence coverage analyzer. Never treats the mere presence of a citation
/// as proof of academic support, and never fabricates supporting passages.
/// </summary>
public static class ClaimEvidenceCoverageAnalyzer
{
    private static readonly Regex CitationMarkerRegex = new(
        @"\[E(?<idx>\d+)\]|\[(?<num>\d+(?:\s*[-–,]\s*\d+)*)\]|\([A-Z][A-Za-z\-]+(?:\s+(?:et\s+al\.|&\s+[A-Z][A-Za-z\-]+))?,\s*\d{4}[a-z]?\)",
        RegexOptions.Compiled);

    private static readonly Regex SubstantiveClaimRegex = new(
        @"\b(studies\s+show|research\s+(?:shows|demonstrates|indicates|confirms)|literature\s+(?:shows|suggests|reports)|significantly|outperforms|reduces\s+by|increases\s+by|according\s+to|empirically|statistically|evidence\s+suggests|most\s+organizations|the\s+majority\s+of|\d+(?:\.\d+)?\s*%)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex NegationRegex = new(
        @"\b(no\s+significant|not\s+effective|failed\s+to|does\s+not|cannot|contradicts|refutes|inferior|lower\s+than|decreased)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PositiveClaimRegex = new(
        @"\b(significantly\s+improves|highly\s+effective|outperforms|superior|higher\s+than|increased)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static ClaimEvidenceCoverageReportDto AnalyzeSection(
        string sectionHeading,
        string sectionPlainText,
        IReadOnlyList<EvidenceReferenceDto> retrievedPassages,
        IReadOnlyList<WorkspaceReferenceDto>? workspaceReferences = null)
    {
        if (string.IsNullOrWhiteSpace(sectionPlainText))
        {
            return new ClaimEvidenceCoverageReportDto(sectionHeading, 0, 0, 0, 0, 0, 0, 100.0, []);
        }

        var sentences = Regex.Split(sectionPlainText.Trim(), @"(?<=[.!?])\s+")
            .Select(s => s.Trim())
            .Where(s => s.Length >= 25)
            .ToList();

        var refsById = (workspaceReferences ?? []).ToDictionary(r => r.Id);
        var findings = new List<ClaimEvidenceFindingDto>();
        int supported = 0, metadataOnly = 0, unverified = 0, unsupported = 0, contradicted = 0;

        for (var i = 0; i < sentences.Count; i++)
        {
            var s = sentences[i];
            var markers = CitationMarkerRegex.Matches(s);
            var isSubstantiveClaim = SubstantiveClaimRegex.IsMatch(s) || markers.Count > 0;
            if (!isSubstantiveClaim) continue;

            if (markers.Count == 0)
            {
                unsupported++;
                findings.Add(new ClaimEvidenceFindingDto(
                    sectionHeading, i, s, ClaimSupportClassification.UnsupportedClaim,
                    null, null, null, null,
                    "Substantive empirical or literature claim has no supporting citation or retrieved evidence.",
                    "Add a verified scholarly citation or qualify the statement as a research hypothesis."));
                continue;
            }

            EvidenceReferenceDto? matchedEvidence = null;
            foreach (Match m in markers)
            {
                if (m.Groups["idx"].Success && int.TryParse(m.Groups["idx"].Value, out var ord)
                    && ord >= 1 && ord <= retrievedPassages.Count)
                {
                    matchedEvidence = retrievedPassages[ord - 1];
                    break;
                }
            }

            if (matchedEvidence is null && retrievedPassages.Count > 0)
            {
                matchedEvidence = FindBestOverlappingPassage(s, retrievedPassages);
            }

            if (matchedEvidence is null)
            {
                unverified++;
                findings.Add(new ClaimEvidenceFindingDto(
                    sectionHeading, i, s, ClaimSupportClassification.ValidReferenceUnverifiedSupport,
                    null, null, null, null,
                    "A citation marker is present, but no retrieved full-text evidence chunk was matched to verify the claim.",
                    "Verify the cited source's full text or attach the PDF in Reference Library."));
                continue;
            }

            if (refsById.TryGetValue(matchedEvidence.SourceId, out var srcRef) && !srcRef.HasAttachedDocument && string.IsNullOrWhiteSpace(matchedEvidence.RetrievedPassage))
            {
                metadataOnly++;
                findings.Add(new ClaimEvidenceFindingDto(
                    sectionHeading, i, s, ClaimSupportClassification.RelevantReferenceMetadataOnly,
                    matchedEvidence.SourceId, matchedEvidence.ChunkId, matchedEvidence.PageNumber, null,
                    $"Referenced source '{matchedEvidence.SourceTitle}' has bibliographic metadata only without indexed full-text support.",
                    "Attach the full-text PDF or verify the exact claim against the source document."));
                continue;
            }

            var passage = matchedEvidence.RetrievedPassage ?? string.Empty;
            var claimPositive = PositiveClaimRegex.IsMatch(s) && !NegationRegex.IsMatch(s);
            var passageNegative = NegationRegex.IsMatch(passage) && !PositiveClaimRegex.IsMatch(passage);
            var overlap = ComputeContentTokenOverlap(s, passage);

            if (overlap >= 2 && claimPositive && passageNegative)
            {
                contradicted++;
                findings.Add(new ClaimEvidenceFindingDto(
                    sectionHeading, i, s, ClaimSupportClassification.ContradictedByEvidence,
                    matchedEvidence.SourceId, matchedEvidence.ChunkId, matchedEvidence.PageNumber,
                    passage.Length > 220 ? passage[..220] + "..." : passage,
                    $"Claim polarity appears to conflict with the retrieved passage from '{matchedEvidence.SourceTitle}'.",
                    "Review the retrieved passage and revise the claim to accurately reflect the source's findings."));
            }
            else if (overlap >= 2 && !string.IsNullOrWhiteSpace(passage))
            {
                supported++;
                findings.Add(new ClaimEvidenceFindingDto(
                    sectionHeading, i, s, ClaimSupportClassification.SupportedWithEvidence,
                    matchedEvidence.SourceId, matchedEvidence.ChunkId, matchedEvidence.PageNumber,
                    passage.Length > 220 ? passage[..220] + "..." : passage,
                    $"Supported by retrieved evidence chunk from '{matchedEvidence.SourceTitle}'.",
                    "No action required."));
            }
            else
            {
                unverified++;
                findings.Add(new ClaimEvidenceFindingDto(
                    sectionHeading, i, s, ClaimSupportClassification.ValidReferenceUnverifiedSupport,
                    matchedEvidence.SourceId, matchedEvidence.ChunkId, matchedEvidence.PageNumber,
                    passage.Length > 220 ? passage[..220] + "..." : passage,
                    $"Citation present ('{matchedEvidence.SourceTitle}'), but lexical overlap with the retrieved passage is low; manual verification is recommended.",
                    "Confirm that the cited passage directly supports this specific claim."));
            }
        }

        var total = supported + metadataOnly + unverified + unsupported + contradicted;
        var pct = total == 0 ? 100.0 : Math.Round((double)supported / total * 100.0, 1);
        return new ClaimEvidenceCoverageReportDto(
            sectionHeading, total, supported, metadataOnly, unverified, unsupported, contradicted, pct, findings);
    }

    private static EvidenceReferenceDto? FindBestOverlappingPassage(string sentence, IReadOnlyList<EvidenceReferenceDto> passages)
    {
        EvidenceReferenceDto? best = null;
        var bestScore = 0;
        foreach (var p in passages)
        {
            var score = ComputeContentTokenOverlap(sentence, p.RetrievedPassage ?? p.SourceTitle);
            if (score > bestScore)
            {
                bestScore = score;
                best = p;
            }
        }
        return bestScore >= 2 ? best : null;
    }

    private static int ComputeContentTokenOverlap(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return 0;
        var tokA = Regex.Matches(a.ToLowerInvariant(), @"[a-z]{4,}").Select(m => m.Value).ToHashSet();
        var tokB = Regex.Matches(b.ToLowerInvariant(), @"[a-z]{4,}").Select(m => m.Value).ToHashSet();
        tokA.IntersectWith(tokB);
        return tokA.Count;
    }
}

/// <summary>
/// Deterministic researcher decision governance, provenance lifecycle, precedence,
/// cross-section conflict detection, and impact analysis engine (Phase 7B.6E — UAT-009).
/// Never silently promotes AI recommendations into approved decisions and never rewrites
/// approved manuscript content automatically.
/// </summary>
public static partial class ResearchDecisionGovernor
{
    private static readonly string[] KnownDatabases =
        ["PostgreSQL", "MySQL", "MariaDB", "SQL Server", "SQLite", "MongoDB", "Oracle Database", "Firebase", "DynamoDB", "Supabase"];

    private static readonly string[] KnownMobilePlatforms =
        ["companion mobile app", "mobile application", "Android app", "iOS app", "React Native", "Flutter"];

    private static readonly string[] KnownDevMethodologies =
        ["Agile", "Scrum", "Waterfall", "Spiral", "DevOps", "Kanban", "RAD"];

    [GeneratedRegex(@"\b(?:12[- ]month|twelve[- ]month|6[- ]month|six[- ]month|18[- ]month|24[- ]month|\d+\s*(?:months?|weeks?)\s+(?:duration|timeline|schedule|period))\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex DurationClaimRegex();

    [GeneratedRegex(@"\b(?:sample\s+size\s+of\s+|n\s*=\s*)(\d{2,5})\s*(?:students?|respondents?|participants?|lecturers?|users?|patients?|employees?|teachers?|informants?|subjects?)?\b|\btotal\s+of\s+(\d{2,5})\s+(?:students?|respondents?|participants?|lecturers?|users?|patients?|employees?|teachers?|informants?|subjects?)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SampleSizeRegex();

    [GeneratedRegex(@"\b(?:the\s+results\s+(?:revealed|showed|demonstrated)|empirical\s+findings\s+confirmed|was\s+successfully\s+implemented\s+and\s+deployed|the\s+survey\s+was\s+administered\s+to\s+\d+|data\s+were\s+collected\s+from\s+\d+|interviews\s+were\s+conducted\s+(?:with\s+\d+)?|respondents\s+(?:reported|indicated|stated)\s+that|participants\s+(?:reported|indicated|stated)\s+that|statistical\s+analysis\s+(?:revealed|showed|confirmed)|the\s+(?:study|system|prototype|evaluation)\s+(?:achieved|recorded|yielded)\s+\d+(?:\.\d+)?%|\btesting\s+(?:showed|confirmed|demonstrated)\s+(?:that|a\s+\d+)|questionnaire\s+results\s+(?:showed|indicated|revealed))\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex CompletedFindingsClaimRegex();

    [GeneratedRegex(@"\b(?:will|shall|is\s+proposed\s+to|is\s+expected\s+to|is\s+intended\s+to|aims\s+to|plans\s+to|tentatively|proposed|estimated|projected|indicative)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ProspectiveOrTentativeModifierRegex();

    [GeneratedRegex(@"\b(?:et\s+al\.|according\s+to|prior\s+studies|existing\s+systems?|previous\s+work|reported\s+by|in\s+the\s+literature|compared\s+with)\b|\[E\d+\]|\[\d{1,3}(?:\s*[,–-]\s*\d{1,3})*\]|\([A-Z][A-Za-z\-]+(?:\s+(?:&|and)\s+[A-Z][A-Za-z\-]+)?(?:\s+et\s+al\.)?,\s*\d{4}[a-z]?\)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex LiteratureAttributionRegex();

    [GeneratedRegex(@"\b(?:what\s+is\s+your\s+(?:age|gender|sex|income|occupation|level\s+of\s+education)|on\s+a\s+scale\s+of\s+\d+\s+to\s+\d+|strongly\s+agree|strongly\s+disagree|tick\s+the\s+(?:box|appropriate)|select\s+all\s+that\s+apply|please\s+indicate\s+your|how\s+satisfied\s+are\s+you\s+with)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex QuestionnaireItemInResearchQuestionRegex();

    [GeneratedRegex(@"\b(?:research\s+methodology\s+(?:is|was|will\s+be|adopted|used)\s+(?:an?\s+)?(?:Agile|Scrum|Waterfall|Spiral|DevOps|Kanban|RAD)|adopted\s+(?:an?\s+)?(?:Agile|Scrum|Waterfall|Spiral|DevOps|Kanban|RAD)\s+as\s+(?:the\s+|its\s+)?research\s+methodology)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ResearchMethodologySdlcConflationRegex();

    private static readonly string[] SoftwareDisciplineKeywords =
        ["software", "web app", "web application", "mobile app", "mobile application", "desktop application", "computer science", "computing", "information technology", "information system", "management system", "machine learning", "artificial intelligence", "cybersecurity", "network", "iot", "cloud", "database", "engineering", "erp", "lms", "api", "platform"];

    private static readonly string[] NonSoftwareDisciplineKeywords =
        ["business", "management", "finance", "accounting", "marketing", "economics", "education", "pedagog", "curriculum", "social science", "sociolog", "psycholog", "health", "nursing", "medical", "clinical", "law", "legal", "humanities", "literature", "history", "policy", "governance", "agriculture", "environmental", "qualitative", "quantitative", "mixed-method", "mixed method", "ethnograph"];

    /// <summary>
    /// Deterministically resolves whether a workspace represents a software/computing project
    /// so non-software disciplines (business, education, social science, health, literature-based)
    /// are never injected with software engineering terminology or SDLC-only checks.
    /// </summary>
    public static bool IsSoftwareEngineeringProject(
        string? projectType,
        string? technologyStack = null,
        string? systemArchitecture = null,
        string? softwareDevelopmentMethodology = null,
        string? functionalRequirementsSummary = null,
        SkiliteScholar.Domain.Workspaces.ResearchDiscipline? discipline = null)
    {
        // Explicit non-computing disciplines take precedence over incidental technical fields.
        // Legacy software workspaces and callers without the additive field retain their
        // existing research-type decision; Computer Science can include non-software studies.
        if (discipline.HasValue && discipline.Value is not
            (SkiliteScholar.Domain.Workspaces.ResearchDiscipline.SoftwareDevelopment or
             SkiliteScholar.Domain.Workspaces.ResearchDiscipline.ComputerScience)) return false;
        if (!string.IsNullOrWhiteSpace(technologyStack)
            || !string.IsNullOrWhiteSpace(systemArchitecture)
            || !string.IsNullOrWhiteSpace(softwareDevelopmentMethodology)
            || !string.IsNullOrWhiteSpace(functionalRequirementsSummary))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(projectType))
            return false;

        if (SoftwareDisciplineKeywords.Any(k => projectType.Contains(k, StringComparison.OrdinalIgnoreCase)))
            return true;

        if (NonSoftwareDisciplineKeywords.Any(k => projectType.Contains(k, StringComparison.OrdinalIgnoreCase)))
            return false;

        return false;
    }

    public static IReadOnlyList<ResearchDecisionRecordDto> ExtractEffectiveDecisions(
        Guid workspaceId,
        ResearchStarterExtendedProfileDto? profile)
    {
        var list = new List<ResearchDecisionRecordDto>();
        if (profile is null) return list;

        if (profile.GovernedDecisions is { Count: > 0 })
        {
            list.AddRange(profile.GovernedDecisions);
        }

        var now = DateTime.UtcNow;
        void AddIfNotGoverned(ResearchDecisionCategory cat, string label, string? val)
        {
            if (string.IsNullOrWhiteSpace(val)) return;
            if (list.Any(d => d.Category == cat && d.State is ResearchDecisionState.ResearcherApproved or ResearchDecisionState.ResearcherSupplied))
                return;

            // Preserve historical compatibility: Research Starter fields without explicit approval log are classified as ResearcherSupplied (not silently promoted).
            list.Add(new ResearchDecisionRecordDto(
                Guid.NewGuid(), workspaceId, cat, label, val.Trim(),
                ResearchDecisionState.ResearcherSupplied,
                "Research Starter Profile", now, now));
        }

        AddIfNotGoverned(ResearchDecisionCategory.TechnologyStack, "Technology Stack", profile.TechnologyStack);
        AddIfNotGoverned(ResearchDecisionCategory.SystemArchitecture, "System Architecture", profile.SystemArchitecture);
        AddIfNotGoverned(ResearchDecisionCategory.ResearchMethodology, "Research Methodology", profile.ResearchMethodology);
        AddIfNotGoverned(ResearchDecisionCategory.SoftwareDevelopmentMethodology, "Software Development Methodology", profile.SoftwareDevelopmentMethodology);
        AddIfNotGoverned(ResearchDecisionCategory.DataCollectionMethod, "Data Collection Methods", profile.DataCollectionMethods);
        AddIfNotGoverned(ResearchDecisionCategory.TargetPopulation, "Target Population", profile.TargetPopulation);
        AddIfNotGoverned(ResearchDecisionCategory.ResearchInstitution, "Institution", profile.ProjectInstitution);

        return list;
    }

    public static ResearchDecisionRecordDto ProposeAiDecision(
        Guid workspaceId,
        ResearchDecisionCategory category,
        string label,
        string proposedValue,
        string reasoning,
        DateTime utcNow) =>
        new(
            DecisionId: Guid.NewGuid(),
            WorkspaceId: workspaceId,
            Category: category,
            Label: label,
            Value: proposedValue.Trim(),
            State: ResearchDecisionState.ProposedByAi,
            ProvenanceSource: "AI Recommendation (Awaiting Researcher Confirmation)",
            CreatedUtc: utcNow,
            UpdatedUtc: utcNow,
            SupportingReasoning: reasoning,
            RevisionNumber: 1);

    public static ResearchDecisionRecordDto ApproveDecision(
        ResearchDecisionRecordDto decision,
        string? editedValue,
        DateTime utcNow) =>
        decision with
        {
            PreviousValue = !string.IsNullOrWhiteSpace(editedValue) && !string.Equals(editedValue.Trim(), decision.Value, StringComparison.Ordinal)
                ? decision.Value
                : decision.PreviousValue,
            Value = string.IsNullOrWhiteSpace(editedValue) ? decision.Value : editedValue.Trim(),
            State = ResearchDecisionState.ResearcherApproved,
            ProvenanceSource = "Explicit Researcher Approval",
            UpdatedUtc = utcNow,
            RevisionNumber = decision.RevisionNumber + 1
        };

    public static ResearchDecisionRecordDto RejectDecision(ResearchDecisionRecordDto decision, DateTime utcNow) =>
        decision with
        {
            State = ResearchDecisionState.Rejected,
            ProvenanceSource = "Rejected by Researcher",
            UpdatedUtc = utcNow,
            RevisionNumber = decision.RevisionNumber + 1
        };

    public const string GovernedDecisionsStorageKey = "__system_governed_decisions_v1";

    public static ResearchDecisionRecordDto ReconsiderDecision(
        ResearchDecisionRecordDto rejectedOrDeferred,
        DateTime utcNow,
        string? note = null)
        => rejectedOrDeferred with
        {
            State = ResearchDecisionState.ProposedByAi,
            SupportingReasoning = note ?? rejectedOrDeferred.SupportingReasoning,
            UpdatedUtc = utcNow,
            RevisionNumber = rejectedOrDeferred.RevisionNumber + 1
        };

    public static ResearchDecisionRecordDto DeferDecision(ResearchDecisionRecordDto decision, DateTime utcNow) =>
        decision with
        {
            State = ResearchDecisionState.Deferred,
            ProvenanceSource = "Deferred by Researcher",
            UpdatedUtc = utcNow,
            RevisionNumber = decision.RevisionNumber + 1
        };

    public static DecisionImpactAssessmentDto AssessDecisionChangeImpact(
        ResearchDecisionRecordDto updatedDecision,
        string previousValue,
        IReadOnlyList<(string SectionHeading, string PlainText)> manuscriptSections,
        IReadOnlyList<(string Title, string Source)> diagrams,
        IReadOnlyList<(string Caption, string SerializedCells)> tables)
    {
        var term = previousValue.Trim();
        var affectedSections = string.IsNullOrWhiteSpace(term)
            ? []
            : manuscriptSections
                .Where(s => s.PlainText.Contains(term, StringComparison.OrdinalIgnoreCase))
                .Select(s => s.SectionHeading)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        var affectedDiagrams = string.IsNullOrWhiteSpace(term)
            ? []
            : diagrams
                .Where(d => d.Title.Contains(term, StringComparison.OrdinalIgnoreCase) || d.Source.Contains(term, StringComparison.OrdinalIgnoreCase))
                .Select(d => d.Title)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        var affectedTables = string.IsNullOrWhiteSpace(term)
            ? []
            : tables
                .Where(t => t.Caption.Contains(term, StringComparison.OrdinalIgnoreCase) || t.SerializedCells.Contains(term, StringComparison.OrdinalIgnoreCase))
                .Select(t => t.Caption)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        var summary = $"Decision \"{updatedDecision.Label}\" changed from \"{previousValue}\" to \"{updatedDecision.Value}\": " +
            $"{affectedSections.Count} section(s), {affectedDiagrams.Count} diagram(s), and {affectedTables.Count} table(s) reference the previous value and should be reviewed.";

        return new DecisionImpactAssessmentDto(
            updatedDecision, previousValue, affectedSections, affectedDiagrams, affectedTables, summary);
    }

    public static string BuildDecisionGovernancePromptDirective(
        IReadOnlyList<ResearchDecisionRecordDto> decisions,
        ProjectImplementationStatus implementationStatus)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## RESEARCHER DECISION GOVERNANCE & PRECEDENCE (STRICT):");
        sb.AppendLine("Precedence: (1) Researcher-Approved Decisions > (2) Institutional Template > (3) Current Researcher Instructions > (4) Research Starter > (5) Verified Implementation/Statistical Evidence > (6) Scholarly Evidence > (7) AI Recommendations.");

        var approved = decisions.Where(d => d.State is ResearchDecisionState.ResearcherApproved or ResearchDecisionState.ResearcherSupplied).ToList();
        if (approved.Count > 0)
        {
            sb.AppendLine("AUTHORITATIVE RESEARCHER DECISIONS (MUST PRESERVE — NEVER CONTRADICT):");
            foreach (var d in approved) sb.AppendLine($"- {d.Label} ({d.State}): {d.Value}");
        }

        var rejected = decisions.Where(d => d.State == ResearchDecisionState.Rejected).ToList();
        if (rejected.Count > 0)
        {
            sb.AppendLine("REJECTED ALTERNATIVES (DO NOT RE-INTRODUCE AS PROJECT COMMITMENTS):");
            foreach (var d in rejected) sb.AppendLine($"- {d.Label}: {d.Value}");
        }

        var pending = decisions.Where(d => d.State is ResearchDecisionState.ProposedByAi or ResearchDecisionState.AwaitingConfirmation or ResearchDecisionState.Undetermined).ToList();
        if (pending.Count > 0)
        {
            sb.AppendLine("PENDING / UNDETERMINED DECISIONS (DISCUSS AS OPTIONS REQUIRING APPROVAL — DO NOT STATE AS FINALIZED):");
            foreach (var d in pending) sb.AppendLine($"- {d.Label}: {d.Value}");
        }

        sb.AppendLine(implementationStatus == ProjectImplementationStatus.Proposed
            ? "DOCUMENT STAGE: PROPOSAL — Use planned/proposed framing. Do NOT fabricate completed implementation outcomes, survey results, or deployment metrics."
            : $"DOCUMENT STAGE: {implementationStatus} — Distinguish proposed design from verified implementation evidence and actual empirical findings.");

        sb.AppendLine("NEVER silently introduce unapproved databases, mobile applications, project durations, or sample sizes as finalized researcher commitments.");
        return sb.ToString();
    }

    /// <summary>
    /// Detects unconfirmed/conflicting project decisions inside prose or diagram source while
    /// protecting literature comparisons and properly attributed external systems from false positives.
    /// </summary>
    public static IReadOnlyList<DecisionConflictFindingDto> DetectDecisionConflicts(
        string sectionHeading,
        AcademicSectionPurpose purpose,
        string textOrDiagramSource,
        IReadOnlyList<ResearchDecisionRecordDto> decisions,
        ProjectImplementationStatus implementationStatus = ProjectImplementationStatus.Proposed,
        bool isDiagramSource = false,
        bool isSoftwareProject = true)
    {
        var findings = new List<DecisionConflictFindingDto>();
        if (string.IsNullOrWhiteSpace(textOrDiagramSource)) return findings;

        // Literature comparisons legitimately discuss alternative technologies/databases from external papers
        var isLiteratureReviewSection = !isDiagramSource && purpose is
            AcademicSectionPurpose.LiteratureReviewConcepts or AcademicSectionPurpose.ExistingSystemsComparison;

        var approvedAllText = string.Join(" ", decisions
            .Where(d => d.State is ResearchDecisionState.ResearcherApproved or ResearchDecisionState.ResearcherSupplied)
            .Select(d => d.Value));

        var rejectedValues = decisions
            .Where(d => d.State == ResearchDecisionState.Rejected)
            .ToList();

        // 1. Rejected alternatives re-introduced as project choices
        foreach (var rej in rejectedValues)
        {
            if (string.IsNullOrWhiteSpace(rej.Value) || isLiteratureReviewSection) continue;
            var idx = FindProjectDecisionMention(textOrDiagramSource, rej.Value, isDiagramSource);
            if (idx >= 0)
            {
                findings.Add(new(
                    "DEC_REJECTED_ALTERNATIVE",
                    rej.Category,
                    sectionHeading,
                    rej.Value,
                    null,
                    ExtractWindow(textOrDiagramSource, idx),
                    $"Content re-introduces \"{rej.Value}\", which was explicitly rejected by the researcher.",
                    "Remove the rejected technology/option or explicitly reconsider the decision in Research Starter.",
                    IsCritical: true));
            }
        }

        // 2. Database governance check (software projects only — e.g., MySQL introduced when PostgreSQL approved or DB undetermined)
        if (isSoftwareProject && !isLiteratureReviewSection)
        {
            var approvedDbs = KnownDatabases.Where(db => approvedAllText.Contains(db, StringComparison.OrdinalIgnoreCase)).ToList();
            var explicitDbDecision = decisions.FirstOrDefault(d => d.Category == ResearchDecisionCategory.Database && d.State is ResearchDecisionState.ResearcherApproved or ResearchDecisionState.ResearcherSupplied);
            var approvedDbLabel = explicitDbDecision?.Value ?? (approvedDbs.Count > 0 ? string.Join(", ", approvedDbs) : null);

            foreach (var db in KnownDatabases)
            {
                var idx = FindProjectDecisionMention(textOrDiagramSource, db, isDiagramSource);
                if (idx < 0) continue;
                if (approvedAllText.Contains(db, StringComparison.OrdinalIgnoreCase)) continue;


                var reason = approvedDbLabel is not null
                    ? $"{(isDiagramSource ? "Diagram" : "Section")} introduces \"{db}\", which conflicts with the approved database decision (\"{approvedDbLabel}\")."
                    : $"{(isDiagramSource ? "Diagram" : "Section")} introduces \"{db}\" as a database choice, but no database decision has been approved by the researcher.";

                findings.Add(new(
                    approvedDbLabel is not null ? "DEC_CONFLICTING_DATABASE" : "DEC_UNCONFIRMED_DATABASE",
                    ResearchDecisionCategory.Database,
                    sectionHeading,
                    db,
                    approvedDbLabel,
                    ExtractWindow(textOrDiagramSource, idx),
                    reason,
                    approvedDbLabel is not null
                        ? $"Update text/diagram to use approved database \"{approvedDbLabel}\" or formally revise the database decision."
                        : $"Approve \"{db}\", choose another database, or mark it explicitly as a proposed option.",
                    IsCritical: approvedDbLabel is not null));
            }
        }

        // 3. Unapproved mobile platform check (software projects only)
        if (isSoftwareProject && !isLiteratureReviewSection)
        {
            foreach (var mob in KnownMobilePlatforms)
            {
                var idx = FindProjectDecisionMention(textOrDiagramSource, mob, isDiagramSource);
                if (idx < 0) continue;
                if (approvedAllText.Contains(mob, StringComparison.OrdinalIgnoreCase)
                    || approvedAllText.Contains("mobile", StringComparison.OrdinalIgnoreCase))
                    continue;


                findings.Add(new(
                    "DEC_UNCONFIRMED_PLATFORM",
                    ResearchDecisionCategory.ApplicationPlatform,
                    sectionHeading,
                    mob,
                    approvedAllText.Length > 0 ? approvedAllText : null,
                    ExtractWindow(textOrDiagramSource, idx),
                    $"{(isDiagramSource ? "Diagram" : "Section")} introduces \"{mob}\" without an approved mobile-platform decision.",
                    "Confirm whether a mobile application is in scope or revise to match the approved web/desktop platform.",
                    IsCritical: false));
                break;
            }
        }

        // 4. Conflicting software development methodology (software projects only — e.g., Waterfall vs approved Agile)
        if (isSoftwareProject && !isLiteratureReviewSection)
        {
            var approvedMethods = KnownDevMethodologies.Where(m => approvedAllText.Contains(m, StringComparison.OrdinalIgnoreCase)).ToList();
            if (approvedMethods.Count > 0)
            {
                foreach (var meth in KnownDevMethodologies)
                {
                    if (approvedMethods.Contains(meth, StringComparer.OrdinalIgnoreCase)) continue;
                    var m = Regex.Match(textOrDiagramSource, $@"\b{Regex.Escape(meth)}\b", RegexOptions.IgnoreCase);
                    if (!m.Success || HasNearbyLiteratureAttribution(textOrDiagramSource, m.Index)) continue;

                    findings.Add(new(
                        "DEC_CONFLICTING_METHODOLOGY",
                        ResearchDecisionCategory.SoftwareDevelopmentMethodology,
                        sectionHeading,
                        meth,
                        string.Join(", ", approvedMethods),
                        ExtractWindow(textOrDiagramSource, m.Index),
                        $"Section references \"{meth}\" methodology, which conflicts with the approved methodology ({string.Join(", ", approvedMethods)}).",
                        $"Align with approved methodology ({string.Join(", ", approvedMethods)}) or explicitly clarify as a contrasted alternative.",
                        IsCritical: true));
                }
            }
        }

        // 5. Unapproved project duration (e.g., "twelve-month" when no ResearchDuration decision exists)
        if (!isLiteratureReviewSection && !isDiagramSource)
        {
            var hasApprovedDuration = decisions.Any(d =>
                d.Category is ResearchDecisionCategory.ResearchDuration or ResearchDecisionCategory.ProjectTimeline
                && d.State is ResearchDecisionState.ResearcherApproved or ResearchDecisionState.ResearcherSupplied);
            if (!hasApprovedDuration)
            {
                var dm = DurationClaimRegex().Match(textOrDiagramSource);
                if (dm.Success
                    && !HasNearbyLiteratureAttribution(textOrDiagramSource, dm.Index)
                    && !HasLeadingProspectiveModifier(textOrDiagramSource, dm.Index))
                {
                    findings.Add(new(
                        "DEC_UNCONFIRMED_DURATION",
                        ResearchDecisionCategory.ResearchDuration,
                        sectionHeading,
                        dm.Value,
                        null,
                        ExtractWindow(textOrDiagramSource, dm.Index),
                        $"Section states a specific project duration (\"{dm.Value}\") without an approved project duration decision.",
                        "Confirm your project duration in Research Starter or label the duration explicitly as a proposed estimate.",
                        IsCritical: false));
                }
            }
        }

        // 6. Proposal-stage manuscript prematurely claiming completed empirical results or deployment
        if (implementationStatus == ProjectImplementationStatus.Proposed && !isLiteratureReviewSection && !isDiagramSource)
        {
            foreach (Match cm in CompletedFindingsClaimRegex().Matches(textOrDiagramSource))
            {
                if (HasNearbyLiteratureAttribution(textOrDiagramSource, cm.Index)) continue;
                if (HasLeadingProspectiveModifier(textOrDiagramSource, cm.Index)) continue;

                findings.Add(new(
                    "DEC_PROPOSAL_COMPLETED_CLAIM",
                    ResearchDecisionCategory.ResearchMethodology,
                    sectionHeading,
                    cm.Value,
                    "Proposed (Research Proposal Stage)",
                    ExtractWindow(textOrDiagramSource, cm.Index),
                    $"Project is at the Proposal stage, but prose states completed empirical/implementation outcomes (\"{cm.Value}\").",
                    "Reframe using proposed/planned academic tense or update Implementation Status if the system/study has actually been completed.",
                    IsCritical: true));
                break;
            }
        }

        // 7. Questionnaire / survey instrument items presented as formal Research Questions
        if (!isDiagramSource && purpose == AcademicSectionPurpose.ResearchQuestions)
        {
            var qm = QuestionnaireItemInResearchQuestionRegex().Match(textOrDiagramSource);
            if (qm.Success)
            {
                findings.Add(new(
                    "DEC_QUESTIONNAIRE_IN_RQ",
                    ResearchDecisionCategory.ResearchMethodology,
                    sectionHeading,
                    qm.Value,
                    "Formal Academic Research Questions",
                    ExtractWindow(textOrDiagramSource, qm.Index),
                    $"Research Questions section contains survey/questionnaire phrasing (\"{qm.Value}\"). Research questions should frame scholarly inquiry rather than individual respondent prompts.",
                    "Move respondent-level items into the Questionnaire / Research Instrument module and formulate analytical research questions aligned with your objectives.",
                    IsCritical: false));
            }
        }

        // 8. Conflation of Research Methodology with Software Development Methodology (SDLC)
        if (!isDiagramSource && !isLiteratureReviewSection)
        {
            var sm = ResearchMethodologySdlcConflationRegex().Match(textOrDiagramSource);
            if (sm.Success && !HasNearbyLiteratureAttribution(textOrDiagramSource, sm.Index))
            {
                findings.Add(new(
                    "DEC_METHODOLOGY_SDLC_CONFLATION",
                    ResearchDecisionCategory.ResearchMethodology,
                    sectionHeading,
                    sm.Value,
                    "Distinct Research Methodology vs. Software Development Methodology",
                    ExtractWindow(textOrDiagramSource, sm.Index),
                    $"Prose conflates academic research methodology with software development lifecycle (\"{sm.Value}\").",
                    "Distinguish your empirical research methodology (e.g., qualitative, quantitative, mixed-methods, design science) from your software development process (e.g., Agile, Scrum, Waterfall).",
                    IsCritical: false));
            }
        }

        // 9. Sampling methodology consistency (detects conflicting sampling strategies in the same scope
        //    while explicitly preserving academically valid multistage and mixed-methods sampling designs)
        if (!isDiagramSource && !isLiteratureReviewSection)
        {
            var isMultistageOrMixed = MultistageSamplingContextRegex().IsMatch(textOrDiagramSource);
            var approvedSampling = decisions.FirstOrDefault(d =>
                d.Category == ResearchDecisionCategory.SamplingTechnique
                && d.State is ResearchDecisionState.ResearcherApproved or ResearchDecisionState.ResearcherSupplied);

            var mentionedSampling = SamplingTechniqueRegex()
                .Matches(textOrDiagramSource)
                .Cast<Match>()
                .Where(m => !HasNearbyLiteratureAttribution(textOrDiagramSource, m.Index))
                .Select(m => (Raw: m.Value, Normalized: NormalizeSamplingFamily(m.Value), m.Index))
                .GroupBy(x => x.Normalized, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            if (approvedSampling is not null && !string.IsNullOrWhiteSpace(approvedSampling.Value))
            {
                var approvedLower = approvedSampling.Value.ToLowerInvariant();
                foreach (var ms in mentionedSampling)
                {
                    if (!approvedLower.Contains(ms.Normalized, StringComparison.OrdinalIgnoreCase) && !isMultistageOrMixed)
                    {
                        findings.Add(new(
                            "DEC_CONFLICTING_SAMPLING_METHOD",
                            ResearchDecisionCategory.SamplingTechnique,
                            sectionHeading,
                            ms.Raw,
                            approvedSampling.Value,
                            ExtractWindow(textOrDiagramSource, ms.Index),
                            $"Section mentions \"{ms.Raw}\", which conflicts with the approved sampling decision \"{approvedSampling.Value}\".",
                            "Align the sampling description with your approved Researcher Decision or clarify if this is an intentional multistage/mixed-methods strand.",
                            IsCritical: true));
                    }
                }
            }
            else if (mentionedSampling.Count >= 2 && !isMultistageOrMixed)
            {
                var hasProbability = mentionedSampling.Any(x => x.Normalized is "simple random" or "stratified" or "systematic" or "cluster");
                var hasNonProbability = mentionedSampling.Any(x => x.Normalized is "convenience" or "purposive" or "snowball" or "quota");
                if (hasProbability && hasNonProbability)
                {
                    var listed = string.Join(" vs. ", mentionedSampling.Select(x => x.Raw));
                    findings.Add(new(
                        "DEC_UNRESOLVED_SAMPLING_CONFLICT",
                        ResearchDecisionCategory.SamplingTechnique,
                        sectionHeading,
                        listed,
                        null,
                        ExtractWindow(textOrDiagramSource, mentionedSampling[0].Index),
                        $"Section states multiple potentially conflicting sampling methods ({listed}) without explaining a multistage or mixed-methods strand structure.",
                        "Clarify which sampling method applies to each participant group/strand (multistage/mixed-methods) or confirm a single approved sampling strategy.",
                        IsCritical: false));
                }
            }
        }

        return findings;
    }

    private static string NormalizeSamplingFamily(string raw)
    {
        var lower = raw.ToLowerInvariant();
        if (lower.Contains("simple random")) return "simple random";
        if (lower.Contains("stratified")) return "stratified";
        if (lower.Contains("systematic")) return "systematic";
        if (lower.Contains("cluster")) return "cluster";
        if (lower.Contains("purposive") || lower.Contains("judgmental")) return "purposive";
        if (lower.Contains("convenience")) return "convenience";
        if (lower.Contains("snowball")) return "snowball";
        if (lower.Contains("quota")) return "quota";
        return lower.Trim();
    }

    /// <summary>
    /// Extracts table cell text from structured blocks so decision governance scans tables as well as prose.
    /// </summary>
    public static string ExtractTableCellsText(IReadOnlyList<StructuredBlock>? blocks)
    {
        if (blocks is null || blocks.Count == 0) return string.Empty;
        var sb = new StringBuilder();
        foreach (var b in blocks)
        {
            if (b.BlockType != "table" || b.TableRows is null) continue;
            foreach (var row in b.TableRows)
            {
                if (row.Cells is { Count: > 0 })
                {
                    sb.AppendLine(string.Join(" | ", row.Cells));
                }
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Detects conflicting sample sizes stated across different sections of the same manuscript.
    /// </summary>
    public static IReadOnlyList<DecisionConflictFindingDto> DetectCrossSectionSampleSizeConflicts(
        IReadOnlyList<(string SectionHeading, AcademicSectionPurpose Purpose, string PlainText)> sections)
    {
        var findings = new List<DecisionConflictFindingDto>();
        var observations = new List<(string Heading, int SampleSize, string Excerpt)>();

        foreach (var (heading, purpose, text) in sections)
        {
            if (purpose is AcademicSectionPurpose.LiteratureReviewConcepts or AcademicSectionPurpose.ExistingSystemsComparison)
                continue;

            foreach (Match m in SampleSizeRegex().Matches(text))
            {
                if (HasNearbyLiteratureAttribution(text, m.Index)) continue;
                var localWindow = ExtractWindow(text, m.Index);
                // Preserve valid multistage / mixed-methods subsamples (e.g., interview subsample n=15 vs survey n=120)
                if (SubsampleOrPopulationContextRegex().IsMatch(localWindow)) continue;

                var rawNum = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                if (int.TryParse(rawNum, out var n) && n >= 10)
                {
                    observations.Add((heading, n, localWindow));
                    break;
                }
            }
        }

        var distinctSizes = observations.Select(o => o.SampleSize).Distinct().ToList();
        if (distinctSizes.Count > 1)
        {
            var first = observations[0];
            foreach (var other in observations.Skip(1).Where(o => o.SampleSize != first.SampleSize))
            {
                findings.Add(new(
                    "DEC_CONFLICTING_SAMPLE_SIZE",
                    ResearchDecisionCategory.SampleSize,
                    other.Heading,
                    $"n = {other.SampleSize}",
                    $"n = {first.SampleSize} (in {first.Heading})",
                    other.Excerpt,
                    $"Sample size in \"{other.Heading}\" (n = {other.SampleSize}) conflicts with \"{first.Heading}\" (n = {first.SampleSize}).",
                    "Reconcile the approved sample size across methodology and proposal sections.",
                    IsCritical: true));
            }
        }

        return findings;
    }

    private static int FindProjectDecisionMention(string text, string value, bool isDiagramSource)
    {
        foreach (Match mention in Regex.Matches(text, $@"(?<!\w){Regex.Escape(value)}(?!\w)", RegexOptions.IgnoreCase))
        {
            if (isDiagramSource) return mention.Index;
            var start = mention.Index;
            while (start > 0 && text[start - 1] is not ('.' or '!' or '?' or ';' or '\n')) start--;
            var end = mention.Index + mention.Length;
            while (end < text.Length && text[end] is not ('.' or '!' or '?' or ';' or '\n')) end++;
            var sentence = text[start..end];
            var localIndex = mention.Index - start;
            // Contrastive clauses have independent subjects and commitments.
            foreach (Match boundary in Regex.Matches(sentence, @",?\s+\b(?:while|whereas|but|however)\b\s*", RegexOptions.IgnoreCase))
            {
                if (boundary.Index + boundary.Length <= localIndex)
                    start = mention.Index - localIndex + boundary.Index + boundary.Length;
                else { end = mention.Index - localIndex + boundary.Index; break; }
            }
            var clause = text[start..end];
            if (Regex.IsMatch(clause, @"\b(?:excludes?|excluded|rejects?|rejected|without|will\s+not|does\s+not|not\s+(?:use|include|implement)|future\s+(?:work|research)|may\s+be\s+considered|could\s+be|if\s+(?:selected|approved))\b", RegexOptions.IgnoreCase)) continue;
            if (Regex.IsMatch(clause, @"\b(?:literature\s+review|previous\s+researchers?|previous\s+studies|prior\s+studies|reviewed\s+system|existing\s+systems?|published\s+(?:systems?|technologies))\b", RegexOptions.IgnoreCase)) continue;
            // A citation must not exempt an explicit commitment by the current project.
            if (Regex.IsMatch(clause, @"\b(?:(?:proposed|our|this|current)\s+(?:research|study|project|system)|the\s+(?:project|system|study))\b.*\b(?:will|shall|uses?|includes?|implements?|adopts?|is\s+(?:developed|built))\b", RegexOptions.IgnoreCase)) return mention.Index;
            if (!HasNearbyLiteratureAttribution(text, mention.Index)) return mention.Index;
        }
        return -1;
    }

    private static bool HasNearbyLiteratureAttribution(string text, int index)
    {
        var start = Math.Max(0, index - 95);
        var len = Math.Min(text.Length - start, 200);
        var window = text.Substring(start, len);
        return LiteratureAttributionRegex().IsMatch(window)
            || ContrastiveOrExistingSystemRegex().IsMatch(window);
    }

    private static Regex SamplingTechniqueRegex() => _samplingTechniqueRegex;
    private static readonly Regex _samplingTechniqueRegex = new(
        @"\b(simple\s+random\s+sampling|stratified\s+(?:random\s+)?sampling|systematic\s+sampling|cluster\s+sampling|purposive\s+sampling|judgmental\s+sampling|convenience\s+sampling|snowball\s+sampling|quota\s+sampling)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static Regex MultistageSamplingContextRegex() => _multistageSamplingContextRegex;
    private static readonly Regex _multistageSamplingContextRegex = new(
        @"\b(multistage|multi-stage|two-stage|three-stage|mixed[\s-]methods|quantitative\s+strand|qualitative\s+strand|first\s+stage|second\s+stage|phase\s+1|phase\s+2|followed\s+by\s+(?:purposive|stratified|random)|subsample|sub-sample|for\s+interviews|for\s+the\s+survey)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static Regex SubsampleOrPopulationContextRegex() => _subsampleOrPopulationContextRegex;
    private static readonly Regex _subsampleOrPopulationContextRegex = new(
        @"\b(subsample|sub-sample|interview|focus\s+group|pilot|usability\s+test|key\s+informants|qualitative\s+strand|total\s+population|target\s+population|population\s+of)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static Regex ContrastiveOrExistingSystemRegex() => _contrastiveOrExistingSystemRegex;
    private static readonly Regex _contrastiveOrExistingSystemRegex = new(
        @"\b(rather\s+than|instead\s+of|unlike|compared\s+(?:to|with)|in\s+contrast\s+to|as\s+opposed\s+to|existing\s+system|legacy\s+system|commercial\s+system|prior\s+system|previous\s+system|rejected\s+in\s+favor\s+of)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static bool HasLeadingProspectiveModifier(string text, int index)
    {
        var start = Math.Max(0, index - 40);
        var len = Math.Max(0, index - start);
        if (len == 0) return false;
        var prefix = text.Substring(start, len);
        return ProspectiveOrTentativeModifierRegex().IsMatch(prefix);
    }

    private static string ExtractWindow(string text, int index)
    {
        var start = Math.Max(0, index - 35);
        var len = Math.Min(text.Length - start, 120);
        return Regex.Replace(text.Substring(start, len), @"\s+", " ").Trim();
    }
}
