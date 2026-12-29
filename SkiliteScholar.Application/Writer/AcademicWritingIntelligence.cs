using System.Text;
using System.Text.RegularExpressions;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Application.Writer;

public enum AcademicSectionPurpose
{
    General = 0,
    Background = 1,
    ProblemStatement = 2,
    Justification = 3,
    ResearchObjectives = 4,
    ResearchQuestions = 5,
    LiteratureReviewConcepts = 6,
    ExistingSystemsComparison = 7,
    ConceptualFramework = 8,
    Methodology = 9,
    SystemDesignArchitecture = 10,
    RequirementsSpecification = 11,
    Implementation = 12,
    Results = 13,
    Discussion = 14,
    Conclusion = 15,
    ProjectScheduleTimeline = 16
}

public enum AcademicVisualPreference
{
    Automatic = 0,
    TextOnly = 1,
    TextAndTables = 2,
    TextAndDiagrams = 3,
    TextTablesAndDiagrams = 4,
    Custom = 5
}

public enum AcademicArtefactKind
{
    ComparisonMatrix = 0,
    ConceptualFrameworkDiagram = 1,
    ConceptualFrameworkTable = 2,
    ArchitectureDiagram = 3,
    Flowchart = 4,
    EntityRelationshipDiagram = 5,
    SequenceDiagram = 6,
    FunctionalRequirementsTable = 7,
    NonFunctionalRequirementsTable = 8,
    ImplementationScheduleTable = 9,
    GanttChart = 10,
    VerifiedStatisticalTable = 11,
    VerifiedStatisticalChart = 12
}

public enum AcademicQualityStatus
{
    ReadyForResearcherReview = 0,
    RequiresImprovement = 1,
    MissingSupportingEvidence = 2,
    MissingStructuredContent = 3,
    PossibleRepetition = 4,
    IncompleteAcademicCoverage = 5,
    RequiresResearcherDecision = 6
}

public sealed record AcademicContentPlanDto(
    AcademicSectionPurpose Purpose,
    string PurposeLabel,
    string PurposeGuidanceDirective,
    IReadOnlyList<string> RequiredArguments,
    AcademicVisualPreference VisualPreference,
    IReadOnlyList<AcademicArtefactKind> RecommendedArtefacts,
    IReadOnlyList<string> ReusableExistingArtefacts,
    IReadOnlyList<string> PriorSectionContextSummaries,
    IReadOnlyList<string> MissingInformationNotes,
    string WordAllocationGuidance,
    string AntiRepetitionDirective);

public sealed record ProposedDiagramDraftDto(
    Guid ProposalId,
    string Title,
    string DiagramType,
    string EditableMermaidSource,
    bool IsValidSyntax,
    bool IsSafeForRendering,
    IReadOnlyList<string> ValidationIssues,
    string ProvenanceNote,
    bool IsApproved = false);

public sealed record MissingArtefactFindingDto(
    string SectionHeading,
    string ExpectedArtefactType,
    string Excerpt,
    string Reason,
    string SuggestedAction);

public sealed record PlaceholderWritingFindingDto(
    string SectionHeading,
    int WordCount,
    int PromissoryPhraseCount,
    string Reason,
    string SuggestedAction);

public sealed record CrossSectionRepetitionFindingDto(
    Guid SourceSectionId,
    string SourceSectionHeading,
    Guid RepeatedSectionId,
    string RepeatedSectionHeading,
    double SimilarityScore,
    string Excerpt,
    string Explanation,
    string SuggestedImprovement);

public sealed record StructuredTableValidationResultDto(
    bool IsValid,
    int ColumnCount,
    int DataRowCount,
    IReadOnlyList<string> Issues,
    StructuredBlock NormalizedBlock);

public sealed record MermaidValidationResultDto(
    bool IsValid,
    bool IsSafe,
    string DetectedDiagramType,
    IReadOnlyList<string> Issues);

public sealed record ProjectScheduleItemDto(
    string TaskId,
    string ActivityName,
    string PhaseOrGroup,
    DateOnly? StartDate,
    DateOnly? EndDate,
    string? RelativePeriodLabel = null,
    string? DependsOnTaskId = null,
    bool IsMilestone = false,
    IReadOnlyList<ProjectScheduleDependencyDto>? Dependencies = null);

public enum ProjectScheduleDependencyKind { FinishToStart, StartToStart, FinishToFinish, StartToFinish }
public sealed record ProjectScheduleDependencyDto(string PredecessorTaskId,
    ProjectScheduleDependencyKind Kind = ProjectScheduleDependencyKind.FinishToStart, int LagDays = 0);

public sealed record AcademicQualityFindingDto(
    string Code,
    string Dimension,
    string Message,
    bool IsCritical,
    string SuggestedAction);

public sealed record AcademicQualityReportDto(
    AcademicQualityStatus Status,
    string StatusLabel,
    AcademicSectionPurpose EvaluatedPurpose,
    IReadOnlyList<AcademicQualityFindingDto> Findings,
    IReadOnlyList<MissingArtefactFindingDto> MissingArtefacts,
    PlaceholderWritingFindingDto? PlaceholderFinding,
    string DisclaimerNote);

/// <summary>
/// Dynamic, discipline-agnostic academic section classifier and content planner (0 AI credits).
/// Never hardcodes any individual research project; operates on SectionClassification, heading semantics,
/// institutional instructions, visual preferences, existing workspace artefacts, and accepted prior sections.
/// </summary>
public static class AcademicContentPlanner
{
    public static AcademicSectionPurpose ClassifyPurpose(
        SectionClassification classification,
        string? sectionHeading,
        AcademicSectionPurpose? explicitOverride = null,
        bool isSoftwareProject = true)
    {
        if (explicitOverride.HasValue) return explicitOverride.Value;

        var h = (sectionHeading ?? string.Empty).Trim().ToLowerInvariant();

        if (ContainsAny(h, "problem statement", "statement of the problem", "research problem"))
            return AcademicSectionPurpose.ProblemStatement;
        if (ContainsAny(h, "justification", "rationale", "significance of the study", "significance"))
            return AcademicSectionPurpose.Justification;
        if (ContainsAny(h, "research objective", "specific objective", "general objective", "aims and objectives", "objectives"))
            return AcademicSectionPurpose.ResearchObjectives;
        if (ContainsAny(h, "hypothesis testing", "statistical testing", "statistical evaluation"))
            return AcademicSectionPurpose.Results;
        if (ContainsAny(h, "research question", "hypothes"))
            return AcademicSectionPurpose.ResearchQuestions;
        if (ContainsAny(h, "conceptual framework", "theoretical framework", "conceptual model"))
            return AcademicSectionPurpose.ConceptualFramework;
        if (isSoftwareProject && ContainsAny(h, "existing system", "related system", "related work", "empirical review", "comparative review", "state of the art"))
            return AcademicSectionPurpose.ExistingSystemsComparison;
        if (!isSoftwareProject && ContainsAny(h, "comparative review", "empirical review", "related work", "state of the art"))
            return AcademicSectionPurpose.LiteratureReviewConcepts;
        if (ContainsAny(h, "relevant concept", "key concept", "literature review", "review of literature", "theoretical background"))
            return AcademicSectionPurpose.LiteratureReviewConcepts;
        if (isSoftwareProject && ContainsAny(h, "requirement", "functional requirement", "non-functional", "system specification"))
            return AcademicSectionPurpose.RequirementsSpecification;
        if (ContainsAny(h, "timeline", "schedule", "work plan", "workplan", "gantt", "project plan", "milestones"))
            return AcademicSectionPurpose.ProjectScheduleTimeline;
        if (isSoftwareProject && ContainsAny(h, "system design", "architecture", "database design", "data flow", "entity relationship"))
            return AcademicSectionPurpose.SystemDesignArchitecture;
        if (ContainsAny(h, "methodology", "research design", "data collection", "sampling", "research method"))
            return AcademicSectionPurpose.Methodology;
        if (isSoftwareProject
            && ContainsAny(h, "implementation", "development", "prototyp", "deployment", "testing")
            && !ContainsAny(h, "curriculum development", "economic development", "professional development", "scale development", "organizational development", "hypothesis testing", "statistical testing"))
            return AcademicSectionPurpose.Implementation;
        if (ContainsAny(h, "result", "finding", "data analysis", "evaluation"))
            return AcademicSectionPurpose.Results;
        if (ContainsAny(h, "discussion", "interpretation"))
            return AcademicSectionPurpose.Discussion;
        if (ContainsAny(h, "conclusion", "recommendation", "future work", "summary"))
            return AcademicSectionPurpose.Conclusion;
        if (ContainsAny(h, "background", "introduction", "context of the study", "overview"))
            return AcademicSectionPurpose.Background;

        return classification switch
        {
            SectionClassification.Background => AcademicSectionPurpose.Background,
            SectionClassification.ProblemStatement => AcademicSectionPurpose.ProblemStatement,
            SectionClassification.ResearchAim or SectionClassification.ResearchObjectives => AcademicSectionPurpose.ResearchObjectives,
            SectionClassification.ResearchQuestions => AcademicSectionPurpose.ResearchQuestions,
            SectionClassification.LiteratureReview => AcademicSectionPurpose.LiteratureReviewConcepts,
            SectionClassification.Methodology => AcademicSectionPurpose.Methodology,
            SectionClassification.SystemArchitecture or SectionClassification.DatabaseDesign => isSoftwareProject ? AcademicSectionPurpose.SystemDesignArchitecture : AcademicSectionPurpose.Methodology,
            SectionClassification.Implementation or SectionClassification.Testing => isSoftwareProject ? AcademicSectionPurpose.Implementation : AcademicSectionPurpose.Results,
            SectionClassification.Results => AcademicSectionPurpose.Results,
            SectionClassification.Conclusion or SectionClassification.Recommendations => AcademicSectionPurpose.Conclusion,
            _ => AcademicSectionPurpose.General
        };
    }

    public static AcademicContentPlanDto BuildPlan(
        SectionClassification classification,
        string sectionHeading,
        AcademicVisualPreference visualPreference,
        IReadOnlyList<AcademicArtefactKind>? customArtefacts = null,
        AcademicSectionPurpose? purposeOverride = null,
        IReadOnlyList<string>? priorSectionSummaries = null,
        IReadOnlyList<string>? existingArtefacts = null,
        int? targetWordCount = null,
        bool isSoftwareProject = true)
    {
        var purpose = ClassifyPurpose(classification, sectionHeading, purposeOverride, isSoftwareProject);
        var (label, directive, args) = GetPurposeSpecification(purpose);
        var recommended = ResolveRecommendedArtefacts(purpose, visualPreference, customArtefacts, isSoftwareProject);

        var wordGuidance = targetWordCount is > 0
            ? $"Target approximately {targetWordCount.Value:N0} words with substantive academic depth (never pad with filler or cut sentences)."
            : purpose is AcademicSectionPurpose.ResearchObjectives or AcademicSectionPurpose.ResearchQuestions
                ? "Keep concise, measurable, and directly aligned with the researcher's approved objectives/questions."
                : "Develop substantive, complete academic paragraphs covering every required concept without relying on promissory placeholder sentences.";

        var antiRepetition = priorSectionSummaries is { Count: > 0 }
            ? "Build upon established context from earlier sections without re-explaining the same background problem, definitions, or technology trade-offs verbatim. Reference prior sections concisely and add distinct section-specific depth."
            : "Avoid repeating identical explanations across paragraphs; maintain focused progression toward this section's specific academic purpose.";

        var missingNotes = new List<string>();
        if (purpose == AcademicSectionPurpose.ProjectScheduleTimeline)
        {
            missingNotes.Add("Do not assume a 12-month or arbitrary project duration; use only approved dates/periods or clearly label proposed dates as requiring researcher confirmation.");
        }
        if (purpose == AcademicSectionPurpose.RequirementsSpecification)
        {
            missingNotes.Add("Do not invent performance targets as established commitments; label unconfirmed measurable targets as proposed values pending researcher approval.");
        }
        if (purpose == AcademicSectionPurpose.Results)
        {
            missingNotes.Add("Use only verified statistical outputs or researcher-supplied data; never fabricate numerical findings or sample sizes.");
        }

        return new AcademicContentPlanDto(
            Purpose: purpose,
            PurposeLabel: label,
            PurposeGuidanceDirective: directive,
            RequiredArguments: args,
            VisualPreference: visualPreference,
            RecommendedArtefacts: recommended,
            ReusableExistingArtefacts: existingArtefacts ?? [],
            PriorSectionContextSummaries: priorSectionSummaries ?? [],
            MissingInformationNotes: missingNotes,
            WordAllocationGuidance: wordGuidance,
            AntiRepetitionDirective: antiRepetition);
    }

    public static string BuildPromptDirective(AcademicContentPlanDto plan)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"## ACADEMIC SECTION PURPOSE ({plan.PurposeLabel}):");
        sb.AppendLine(plan.PurposeGuidanceDirective);
        if (plan.RequiredArguments.Count > 0)
        {
            sb.AppendLine("Key academic elements to address substantively:");
            foreach (var arg in plan.RequiredArguments) sb.AppendLine($"- {arg}");
        }
        sb.AppendLine($"Word & Depth Guidance: {plan.WordAllocationGuidance}");
        sb.AppendLine($"Anti-Repetition & Continuity: {plan.AntiRepetitionDirective}");
        sb.AppendLine("CRITICAL: Do NOT write placeholder meta-commentary such as 'This section will discuss...' without actually developing and explaining those concepts substantively.");

        // Visual preference contract
        sb.AppendLine();
        sb.AppendLine("## STRUCTURED TABLES & VISUAL CONTENT CONTRACT:");
        switch (plan.VisualPreference)
        {
            case AcademicVisualPreference.TextOnly:
                sb.AppendLine("TEXT-ONLY MODE: Produce clean academic prose only. Do NOT promise or refer to any new table, figure, diagram, matrix, or Gantt chart (never write 'the table below' or 'Figure X illustrates' unless referencing an explicitly supplied existing figure).");
                break;

            case AcademicVisualPreference.TextAndTables:
                sb.AppendLine("TEXT AND TABLES MODE: Where a structured table adds academic clarity, emit a complete, valid Markdown pipe table with clear headers, consistent column counts, and source citations inside cells where evidence-backed. NEVER write 'the table below' unless you actually include the complete Markdown table immediately in your response.");
                break;

            case AcademicVisualPreference.TextAndDiagrams:
                sb.AppendLine("TEXT AND DIAGRAMS MODE: Where a diagram adds academic value, emit a valid fenced ```mermaid code block using standard Mermaid syntax (flowchart, erDiagram, sequenceDiagram, classDiagram, or gantt) based strictly on approved project details. NEVER invent unapproved technologies or promise a diagram without supplying it.");
                break;

            default:
                if (plan.RecommendedArtefacts.Count > 0)
                {
                    sb.AppendLine($"Recommended structured artefacts for this section: {string.Join(", ", plan.RecommendedArtefacts)}.");
                }
                sb.AppendLine("If your prose introduces a table ('the table below', 'Table X summarizes'), you MUST emit the complete Markdown pipe table in this response (use 'Not reported' / 'Insufficient evidence' when source data is absent — never fabricate values).");
                sb.AppendLine("If your prose introduces a new diagram or Gantt chart, you MUST emit a valid fenced ```mermaid code block based strictly on approved project information (never fabricate screenshots or unapproved components).");
                break;
        }

        if (plan.ReusableExistingArtefacts.Count > 0)
        {
            sb.AppendLine("Existing workspace diagrams/tables/analyses available for reference (do not duplicate):");
            foreach (var art in plan.ReusableExistingArtefacts.Take(6)) sb.AppendLine($"- {art}");
        }

        if (plan.PriorSectionContextSummaries.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## RELEVANT ACCEPTED PRIOR SECTIONS (FOR CONTINUITY — DO NOT REPEAT VERBATIM):");
            foreach (var s in plan.PriorSectionContextSummaries.Take(5)) sb.AppendLine($"- {s}");
        }

        if (plan.MissingInformationNotes.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## EVIDENCE & DECISION GOVERNANCE GUARDRAILS:");
            foreach (var n in plan.MissingInformationNotes) sb.AppendLine($"- {n}");
        }

        return sb.ToString();
    }

    private static (string Label, string Directive, IReadOnlyList<string> Args) GetPurposeSpecification(AcademicSectionPurpose purpose) => purpose switch
    {
        AcademicSectionPurpose.Background => (
            "Background of the Study",
            "Establish the broader disciplinary/operational context progressively, trace relevant developments using scholarly evidence, and narrow cleanly toward the specific research context without prematurely detailing the entire proposed solution.",
            ["Broader domain context", "Relevant scholarly or technological evolution", "Specific operational context leading to the study"]),

        AcademicSectionPurpose.ProblemStatement => (
            "Problem Statement",
            "Articulate the specific unresolved problem, its documented consequences, limitations of existing approaches, and the resulting research gap — clearly distinguishing documented evidence from assumptions requiring empirical investigation.",
            ["Specific unresolved problem", "Evidence-backed consequences", "Limitations of existing solutions", "Clear research gap"]),

        AcademicSectionPurpose.Justification => (
            "Justification / Significance",
            "Explain why the proposed study is necessary, articulate expected scholarly/practical contributions, and identify beneficiaries without repeating the Background or Problem Statement verbatim.",
            ["Why the study is needed now", "Expected theoretical/practical contributions", "Beneficiaries and impact"]),

        AcademicSectionPurpose.ResearchObjectives => (
            "Research Objectives",
            "Preserve researcher-approved general and specific objectives using clear, measurable academic verbs without bloating concise objectives into repetitive prose.",
            ["General objective", "Measurable specific objectives aligned with the problem"]),

        AcademicSectionPurpose.ResearchQuestions => (
            "Research Questions",
            "Present formal research questions (or hypotheses) aligned 1:1 with the research objectives. Do not substitute survey/questionnaire items for formal research questions.",
            ["Formal research questions aligned with objectives"]),

        AcademicSectionPurpose.LiteratureReviewConcepts => (
            "Review of Relevant Concepts & Literature",
            "Substantively define, explain, and critically synthesize the core concepts and scholarly perspectives — comparing methodologies, strengths, limitations, and contradictions rather than merely announcing what will be discussed.",
            ["Clear scholarly definitions of core concepts", "Critical synthesis and comparison across studies", "Relevance to the current study"]),

        AcademicSectionPurpose.ExistingSystemsComparison => (
            "Review of Existing Systems / Related Work",
            "Evaluate documented existing systems/studies using eligible scholarly references, compare capabilities, technologies, strengths, and limitations (using a structured comparison matrix where appropriate), and connect identified gaps to the proposed study.",
            ["Documented existing systems with verified citations", "Structured capability/limitation comparison", "Explicit gap analysis"]),

        AcademicSectionPurpose.ConceptualFramework => (
            "Conceptual Framework",
            "Identify the core constructs or components appropriate to the research design, explain their relationships and theoretical/empirical basis, provide a corresponding structured table or diagram where justified, and explain how the framework guides the study.",
            ["Core constructs/components", "Basis for relationships", "How the framework guides the study"]),

        AcademicSectionPurpose.Methodology => (
            "Research Methodology",
            "Explain the approved research design, data collection procedures, population/sampling approach, instrument validation, data analysis methods, and ethical considerations without inventing unapproved sample sizes, populations, or institutions.",
            ["Approved research design", "Data collection and sampling procedures", "Validation, analysis, and ethics"]),

        AcademicSectionPurpose.SystemDesignArchitecture => (
            "System Design & Architecture",
            "Explain the approved system architecture, components, responsibilities, data flows, and interactions while strictly preserving approved technology choices (never silently introducing unapproved databases, mobile apps, or platforms).",
            ["Approved architectural layers/components", "Component interactions and data flow", "Design rationale"]),

        AcademicSectionPurpose.RequirementsSpecification => (
            "Functional & Non-Functional Requirements",
            "Present structured functional and/or non-functional requirements with stable IDs (e.g., FR-01, NFR-01), actors, expected behaviour, and priorities. Label any unconfirmed measurable targets as proposed values pending researcher approval.",
            ["Structured functional requirements", "Non-functional quality attributes", "Traceability to study objectives"]),

        AcademicSectionPurpose.ProjectScheduleTimeline => (
            "Project Schedule & Timeline",
            "Present a coherent schedule of research/implementation activities, durations, dependencies, and milestones consistent with approved dates (or clearly labelled proposed periods requiring approval).",
            ["Ordered activities and milestones", "Dependencies and realistic sequencing", "Explicit approval status for dates"]),

        AcademicSectionPurpose.Results => (
            "Results & Findings",
            "Present verified empirical or statistical findings accurately using actual tables/charts from authorized datasets, describe observed patterns objectively, and distinguish empirical results from interpretation.",
            ["Verified findings and metrics", "Objective pattern description", "Clear separation of results from interpretation"]),

        AcademicSectionPurpose.Discussion => (
            "Discussion",
            "Interpret the verified findings in relation to prior literature, directly address research objectives and questions, and discuss theoretical, practical, and methodological implications and limitations.",
            ["Comparison with prior literature", "Alignment with objectives/questions", "Implications and limitations"]),

        AcademicSectionPurpose.Conclusion => (
            "Conclusion & Recommendations",
            "Synthesize established findings directly against the research objectives and provide grounded recommendations without introducing unsupported new findings.",
            ["Synthesis against objectives", "Grounded recommendations", "Limitations and future work"]),

        _ => (
            "Academic Section",
            "Develop clear, rigorous, evidence-grounded academic prose tailored to the institutional template instructions and section heading.",
            ["Substantive coverage of section topic", "Logical academic progression", "Evidence-grounded reasoning"])
    };

    private static IReadOnlyList<AcademicArtefactKind> ResolveRecommendedArtefacts(
        AcademicSectionPurpose purpose,
        AcademicVisualPreference pref,
        IReadOnlyList<AcademicArtefactKind>? custom,
        bool isSoftwareProject = true)
    {
        if (pref == AcademicVisualPreference.TextOnly) return [];
        if (pref == AcademicVisualPreference.Custom && custom is { Count: > 0 }) return custom;

        var auto = purpose switch
        {
            AcademicSectionPurpose.ExistingSystemsComparison => new[] { AcademicArtefactKind.ComparisonMatrix },
            AcademicSectionPurpose.ConceptualFramework => new[] { AcademicArtefactKind.ConceptualFrameworkDiagram, AcademicArtefactKind.ConceptualFrameworkTable },
            AcademicSectionPurpose.SystemDesignArchitecture => isSoftwareProject
                ? new[] { AcademicArtefactKind.ArchitectureDiagram, AcademicArtefactKind.EntityRelationshipDiagram }
                : Array.Empty<AcademicArtefactKind>(),
            AcademicSectionPurpose.RequirementsSpecification => isSoftwareProject
                ? new[] { AcademicArtefactKind.FunctionalRequirementsTable, AcademicArtefactKind.NonFunctionalRequirementsTable }
                : Array.Empty<AcademicArtefactKind>(),
            AcademicSectionPurpose.ProjectScheduleTimeline => isSoftwareProject
                ? new[] { AcademicArtefactKind.ImplementationScheduleTable, AcademicArtefactKind.GanttChart }
                : new[] { AcademicArtefactKind.GanttChart },
            AcademicSectionPurpose.Results => new[] { AcademicArtefactKind.VerifiedStatisticalTable, AcademicArtefactKind.VerifiedStatisticalChart },
            _ => Array.Empty<AcademicArtefactKind>()
        };

        return pref switch
        {
            AcademicVisualPreference.TextAndTables => auto.Where(IsTableArtefact).ToList(),
            AcademicVisualPreference.TextAndDiagrams => auto.Where(a => !IsTableArtefact(a)).ToList(),
            _ => auto
        };
    }

    private static bool IsTableArtefact(AcademicArtefactKind kind) => kind is
        AcademicArtefactKind.ComparisonMatrix
        or AcademicArtefactKind.ConceptualFrameworkTable
        or AcademicArtefactKind.FunctionalRequirementsTable
        or AcademicArtefactKind.NonFunctionalRequirementsTable
        or AcademicArtefactKind.ImplementationScheduleTable
        or AcademicArtefactKind.VerifiedStatisticalTable;

    private static bool ContainsAny(string text, params string[] terms) =>
        terms.Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Deterministic, zero-AI academic quality, missing-artefact, placeholder-writing,
/// and cross-section repetition analyzer. Never deletes manuscript paragraphs and never
/// implies an official academic grade.
/// </summary>
public static partial class AcademicQualityAnalyzer
{
    [GeneratedRegex(@"\b(?:the\s+table\s+below|table\s+below|following\s+table|the\s+comparison\s+matrix\s+(?:below|presents|summarises|summarizes)|as\s+shown\s+in\s+table\s+\d+(?:\.\d+)?|table\s+\d+(?:\.\d+)?\s+(?:below|presents|summarises|summarizes|shows))\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex PromisedTableRegex();

    [GeneratedRegex(@"\b(?:the\s+(?:figure|diagram|chart|architecture\s+diagram|conceptual\s+framework\s+diagram|flowchart|gantt\s+chart)\s+below|following\s+(?:figure|diagram|chart|gantt\s+chart)|(?:as\s+)?(?:shown|illustrated|depicted|presented)\s+in\s+figure\s+\d+(?:\.\d+)?|figure\s+\d+(?:\.\d+)?\s+(?:below|illustrates|shows|presents|depicts))\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex PromisedFigureRegex();

    [GeneratedRegex(@"\b(?:this\s+section\s+(?:will\s+(?:discuss|examine|explore|review|present|outline|cover)|aims\s+to\s+(?:discuss|explain|examine|review)|focuses\s+on\s+discussing)|the\s+following\s+(?:concepts|topics|themes|sections)\s+will\s+be\s+(?:examined|discussed|reviewed|explored)|the\s+literature\s+review\s+will\s+(?:cover|examine|discuss))\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex PlaceholderPhraseRegex();

    [GeneratedRegex(@"(?:""[^""]+""|“[^”]+”|\b(?:et\s+al\.|according\s+to|reported\s+in|cited\s+in)\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex QuotedOrExternalRefContextRegex();

    public static IReadOnlyList<MissingArtefactFindingDto> DetectMissingArtefacts(
        IReadOnlyList<StructuredBlock> blocks,
        string sectionHeading,
        int sectionLinkedTableCount = 0,
        int sectionLinkedFigureCount = 0,
        IReadOnlySet<string>? documentFigureLabels = null)
    {
        var findings = new List<MissingArtefactFindingDto>();
        if (blocks is null || blocks.Count == 0) return findings;

        var hasTable = sectionLinkedTableCount > 0 || blocks.Any(b => string.Equals(b.BlockType, "table", StringComparison.OrdinalIgnoreCase));
        var hasFigure = sectionLinkedFigureCount > 0 || blocks.Any(b => b.BlockType is "image" or "figure");

        foreach (var block in blocks)
        {
            if (block.BlockType is "heading1" or "heading2" or "heading3" or "table" or "image" or "figure") continue;
            var text = block.Runs is { Count: > 0 } ? string.Concat(block.Runs.Select(r => r.Text)).Trim() : string.Empty;
            if (string.IsNullOrWhiteSpace(text)) continue;

            // Avoid false positives when referencing an external paper's table/figure in a quote or citation clause
            var isExternalQuote = text.StartsWith('"') || text.StartsWith('“');
            if (isExternalQuote) continue;

            var numberedFigureMentions = Regex.Matches(text, @"\b(?:Figure|Fig\.)\s*(?<number>\d+(?:\.\d+)*)", RegexOptions.IgnoreCase);
            if (documentFigureLabels is not null)
            {
                foreach (Match mention in numberedFigureMentions)
                {
                    var label = $"Figure {mention.Groups["number"].Value}";
                    if (documentFigureLabels.Contains(label) || IsExternalPublicationTableMention(text, mention.Index)) continue;
                    findings.Add(new(sectionHeading, "Figure", ExtractSnippet(text, mention.Index),
                        $"Prose refers to {label}, but no registered figure with that label exists in the active manuscript.",
                        "Review the figure target, insert an approved existing figure, or revise the cross-reference."));
                }
            }

            if (!hasTable)
            {
                var tm = PromisedTableRegex().Match(text);
                if (tm.Success && !IsExternalPublicationTableMention(text, tm.Index))
                {
                    findings.Add(new MissingArtefactFindingDto(
                        sectionHeading,
                        "Structured Table",
                        ExtractSnippet(text, tm.Index),
                        $"Prose refers to \"{tm.Value}\", but this section contains no structured table.",
                        "Generate the missing structured table, insert an existing table, or revise the unsupported reference."));
                }
            }

            if (!hasFigure)
            {
                var fm = PromisedFigureRegex().Match(text);
                if (fm.Success && !IsExternalPublicationTableMention(text, fm.Index)
                    && !(documentFigureLabels is not null && numberedFigureMentions.Count > 0))
                {
                    var expected = fm.Value.Contains("gantt", StringComparison.OrdinalIgnoreCase)
                        ? "Gantt Chart"
                        : fm.Value.Contains("diagram", StringComparison.OrdinalIgnoreCase) ? "Diagram" : "Figure";
                    findings.Add(new MissingArtefactFindingDto(
                        sectionHeading,
                        expected,
                        ExtractSnippet(text, fm.Index),
                        $"Prose refers to \"{fm.Value}\", but this section contains no figure or diagram.",
                        "Generate a diagram in Diagram Studio, insert an existing figure from Evidence & Figures, or revise the sentence."));
                }
            }
        }

        return findings;
    }

    public static PlaceholderWritingFindingDto? DetectPlaceholderWriting(
        IReadOnlyList<StructuredBlock> blocks,
        string sectionHeading,
        AcademicSectionPurpose purpose,
        bool isProposalStage = false)
    {
        // Short introductory/objective sections are allowed to be brief or promissory
        if (purpose is AcademicSectionPurpose.ResearchObjectives or AcademicSectionPurpose.ResearchQuestions or AcademicSectionPurpose.General)
            return null;

        var prose = string.Join("\n\n", blocks
            .Where(b => b.BlockType is "paragraph")
            .Select(b => b.Runs is { Count: > 0 } ? string.Concat(b.Runs.Select(r => r.Text)).Trim() : string.Empty)
            .Where(s => !string.IsNullOrWhiteSpace(s)));

        var wordCount = CountWords(prose);
        if (wordCount == 0) return null;

        var matches = PlaceholderPhraseRegex().Matches(prose).Count;
        // In proposal-stage documents, brief introductory/justification overviews legitimately use prospective framing;
        // require a stricter threshold there while still flagging substantive placeholder sections (Literature Review, Methodology, etc.).
        var minMatches = isProposalStage && purpose is AcademicSectionPurpose.Background or AcademicSectionPurpose.Justification ? 3 : 2;
        var maxWords = isProposalStage && purpose is AcademicSectionPurpose.Background or AcademicSectionPurpose.Justification ? 160 : 220;

        if (matches >= minMatches && wordCount < maxWords)
        {
            return new PlaceholderWritingFindingDto(
                sectionHeading,
                wordCount,
                matches,
                $"Section \"{sectionHeading}\" ({wordCount} words) contains {matches} promissory placeholder statement(s) announcing what will be discussed without substantively developing the concepts.",
                "Use Expand / Strengthen Academic Discussion to develop each concept with evidence-grounded analysis.");
        }

        return null;
    }

    public static IReadOnlyList<CrossSectionRepetitionFindingDto> AssessCrossSectionRepetition(
        IReadOnlyList<(Guid SectionId, string SectionHeading, AcademicSectionPurpose Purpose, IReadOnlyList<StructuredBlock> Blocks)> sections)
    {
        var findings = new List<CrossSectionRepetitionFindingDto>();
        if (sections is null || sections.Count == 0) return findings;

        var extracted = new List<(Guid SectionId, string Heading, AcademicSectionPurpose Purpose, string Kind, string RawText, string NormalizedText, HashSet<string> Shingles)>();

        foreach (var sec in sections)
        {
            foreach (var b in sec.Blocks)
            {
                if (string.Equals(b.BlockType, "paragraph", StringComparison.OrdinalIgnoreCase))
                {
                    var text = b.Runs is { Count: > 0 } ? string.Concat(b.Runs.Select(r => r.Text)).Trim() : string.Empty;
                    if (CountWords(text) < 18) continue;
                    if (text.StartsWith('"') || text.StartsWith('“')) continue; // protect direct quotations

                    var normalized = NormalizeForDuplicateComparison(text);
                    var shingles = BuildWordShingles(normalized, 3);
                    if (shingles.Count < 6) continue;

                    extracted.Add((sec.SectionId, sec.SectionHeading, sec.Purpose, "paragraph", text, normalized, shingles));
                }
                else if (b.BlockType is "bullet_list" or "numbered_list" && b.ListItems is { Count: > 0 })
                {
                    // Detect duplicate objectives, duplicate research questions, and repeated methodology/list items
                    foreach (var itemRuns in b.ListItems)
                    {
                        var itemText = string.Concat(itemRuns.Select(r => r.Text)).Trim();
                        if (CountWords(itemText) < 6) continue;
                        if (itemText.StartsWith('"') || itemText.StartsWith('“')) continue;

                        var normalized = NormalizeForDuplicateComparison(itemText);
                        var shingles = BuildWordShingles(normalized, 3);
                        if (shingles.Count < 3) continue;

                        var itemKind = sec.Purpose switch
                        {
                            AcademicSectionPurpose.ResearchObjectives => "objective",
                            AcademicSectionPurpose.ResearchQuestions => "research_question",
                            _ => "list_item"
                        };
                        extracted.Add((sec.SectionId, sec.SectionHeading, sec.Purpose, itemKind, itemText, normalized, shingles));
                    }
                }
            }
        }

        if (extracted.Count < 2) return findings;

        // Inverted shingle index avoids quadratic all-pairs comparison on 200-page manuscripts.
        var shingleIndex = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < extracted.Count; i++)
        {
            foreach (var sh in extracted[i].Shingles)
            {
                if (!shingleIndex.TryGetValue(sh, out var posting))
                {
                    posting = [];
                    shingleIndex[sh] = posting;
                }
                if (posting.Count < 24) // cap ultra-common boilerplate shingles
                {
                    posting.Add(i);
                }
            }
        }

        var reportedPairs = new HashSet<string>(StringComparer.Ordinal);
        var candidateOverlap = new Dictionary<int, int>();

        for (var i = 0; i < extracted.Count; i++)
        {
            candidateOverlap.Clear();
            foreach (var sh in extracted[i].Shingles)
            {
                if (!shingleIndex.TryGetValue(sh, out var posting)) continue;
                foreach (var j in posting)
                {
                    if (j <= i) continue;
                    candidateOverlap[j] = candidateOverlap.TryGetValue(j, out var c) ? c + 1 : 1;
                }
            }

            foreach (var (j, sharedCount) in candidateOverlap)
            {
                var a = extracted[i];
                var b = extracted[j];
                var sameSection = a.SectionId == b.SectionId;

                // Protect legitimate academic objectives/research questions from cross-section repetition flagging,
                // while still catching accidental intra-section duplication of objectives or research questions.
                if (!sameSection
                    && (a.Purpose is AcademicSectionPurpose.ResearchObjectives or AcademicSectionPurpose.ResearchQuestions
                        || b.Purpose is AcademicSectionPurpose.ResearchObjectives or AcademicSectionPurpose.ResearchQuestions))
                {
                    continue;
                }

                // Exact normalized match (even when numeric citation markers [1] vs [3] differ!) or Jaccard overlap
                var exactNormalized = string.Equals(a.NormalizedText, b.NormalizedText, StringComparison.Ordinal);
                var minThreshold = (a.Kind is "objective" or "research_question" || b.Kind is "objective" or "research_question") ? 0.65 : 0.55;
                if (!exactNormalized && sharedCount < 2) continue;

                var sim = exactNormalized ? 1.0 : ComputeJaccard(a.Shingles, b.Shingles);
                if (sim < minThreshold) continue;

                var pairKey = $"{a.SectionId:N}|{b.SectionId:N}|{i}|{j}";
                if (!reportedPairs.Add(pairKey)) continue;

                var kindLabel = (a.Kind, sameSection, sim) switch
                {
                    ("objective", true, _) => "Duplicate research objective within the same section",
                    ("research_question", true, _) => "Duplicate research question within the same section",
                    (_, true, >= 0.90) => "Exact or near-identical duplicate block within the same section",
                    (_, true, _) => "Substantially repeated prose within the same section",
                    (_, false, >= 0.90) => "Nearly identical paragraph across sections",
                    _ => "Substantially repeated explanation across sections"
                };

                var explanation = sameSection
                    ? $"{kindLabel} ({sim:P0} overlap, ignoring citation marker/numbering differences) appears multiple times inside \"{b.Heading}\"."
                    : $"{kindLabel} ({sim:P0} overlap) repeats content already developed in \"{a.Heading}\".";

                var recommendation = sameSection
                    ? $"Review and remove the unintended duplicate in \"{b.Heading}\" (non-destructive recovery checkpoint recommended)."
                    : $"Condense or rewrite this block in \"{b.Heading}\" to reference \"{a.Heading}\" concisely while adding section-specific depth.";

                findings.Add(new CrossSectionRepetitionFindingDto(
                    a.SectionId,
                    a.Heading,
                    b.SectionId,
                    b.Heading,
                    Math.Round(sim, 2),
                    b.RawText.Length > 140 ? b.RawText[..140] + "…" : b.RawText,
                    explanation,
                    recommendation));
            }
        }

        return findings;
    }

    /// <summary>
    /// Normalizes text strictly for deterministic duplicate comparison (Unicode FormKC, academic ligatures,
    /// citation markers, numbering prefixes, punctuation, and case). Never mutates persisted manuscript content.
    /// </summary>
    public static string NormalizeForDuplicateComparison(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var norm = text.Normalize(NormalizationForm.FormKC)
            .Replace("\uFB01", "fi", StringComparison.Ordinal)
            .Replace("\uFB02", "fl", StringComparison.Ordinal)
            .Replace("\uFB00", "ff", StringComparison.Ordinal)
            .Replace("\uFB03", "ffi", StringComparison.Ordinal)
            .Replace("\uFB04", "ffl", StringComparison.Ordinal);

        // Strip leading objective/RQ/list numbering prefixes (e.g., "RQ1:", "Objective 2.", "1.", "a)")
        norm = Regex.Replace(norm, @"^\s*(?:(?:RQ|RO|O|Q|Objective|Question)\s*\d+\s*[:.\-\u2013\u2014]|\d+(?:\.\d+)*\s*[:.)\-]|[a-zA-Z]\))\s*", string.Empty, RegexOptions.IgnoreCase);
        // Strip numeric and evidence citation markers ([1], [1, 2], [1-3], [E1])
        norm = Regex.Replace(norm, @"\[\s*(?:E?\d+(?:\s*[-–,]\s*E?\d+)*)\s*\]", " ");
        // Strip parenthetical author-year citations ((Smith, 2024), (Smith & Jones, 2021; Doe, 2022))
        norm = Regex.Replace(norm, @"\((?:[A-Z][A-Za-z'\-]+(?:\s+(?:et\s+al\.|&|and)\s+[A-Z][A-Za-z'\-]+)?,\s*\d{4}[a-z]?(?:;\s*)?)+\)", " ");
        norm = Regex.Replace(norm.ToLowerInvariant(), @"[^\p{L}\p{N}\s]+", " ");
        norm = Regex.Replace(norm, @"\s+", " ").Trim();
        return norm;
    }

    public static AcademicQualityReportDto AssessSectionQuality(
        IReadOnlyList<StructuredBlock> blocks,
        string sectionHeading,
        AcademicSectionPurpose purpose,
        AcademicCompletenessAssessmentDto? completeness,
        int sectionLinkedTableCount = 0,
        int sectionLinkedFigureCount = 0,
        IReadOnlyList<string>? tableValidationWarnings = null)
    {
        var findings = new List<AcademicQualityFindingDto>();
        var missingArtefacts = DetectMissingArtefacts(blocks, sectionHeading, sectionLinkedTableCount, sectionLinkedFigureCount);
        var placeholder = DetectPlaceholderWriting(blocks, sectionHeading, purpose);

        foreach (var ma in missingArtefacts)
        {
            findings.Add(new("QUAL_MISSING_ARTEFACT", "Structured Content", ma.Reason, IsCritical: true, ma.SuggestedAction));
        }

        if (placeholder is not null)
        {
            findings.Add(new("QUAL_PLACEHOLDER_WRITING", "Substantive Development", placeholder.Reason, IsCritical: false, placeholder.SuggestedAction));
        }

        if (completeness is { IsComplete: false })
        {
            findings.Add(new("QUAL_INCOMPLETE_CONTENT", "Response Completeness", completeness.Summary, IsCritical: true, "Use Continue Writing to complete the section."));
        }

        foreach (var tw in tableValidationWarnings ?? [])
        {
            findings.Add(new("QUAL_TABLE_VALIDATION", "Structured Tables", tw, IsCritical: false, "Review and correct the generated table structure before acceptance."));
        }

        var status = missingArtefacts.Count > 0
            ? AcademicQualityStatus.MissingStructuredContent
            : completeness is { IsComplete: false }
                ? AcademicQualityStatus.IncompleteAcademicCoverage
                : placeholder is not null
                    ? AcademicQualityStatus.RequiresImprovement
                    : AcademicQualityStatus.ReadyForResearcherReview;

        var label = status switch
        {
            AcademicQualityStatus.MissingStructuredContent => "Missing Structured Content",
            AcademicQualityStatus.IncompleteAcademicCoverage => "Incomplete Academic Coverage",
            AcademicQualityStatus.RequiresImprovement => "Requires Improvement",
            AcademicQualityStatus.PossibleRepetition => "Possible Repetition",
            AcademicQualityStatus.MissingSupportingEvidence => "Missing Supporting Evidence",
            AcademicQualityStatus.RequiresResearcherDecision => "Requires Researcher Decision",
            _ => "Ready for Researcher Review"
        };

        return new AcademicQualityReportDto(
            status,
            label,
            purpose,
            findings,
            missingArtefacts,
            placeholder,
            "Automated advisory checks assist editorial review and do not represent an official academic grade.");
    }

    private static bool IsExternalPublicationTableMention(string text, int matchIndex)
    {
        var start = Math.Max(0, matchIndex - 50);
        var window = text.Substring(start, Math.Min(text.Length - start, 90));
        return QuotedOrExternalRefContextRegex().IsMatch(window)
            && !window.Contains("below", StringComparison.OrdinalIgnoreCase);
    }

    private static string ExtractSnippet(string text, int idx)
    {
        var start = Math.Max(0, idx - 30);
        var len = Math.Min(text.Length - start, 120);
        return text.Substring(start, len).Trim();
    }

    private static int CountWords(string text) =>
        string.IsNullOrWhiteSpace(text) ? 0 : Regex.Matches(text, @"\b[\p{L}\p{N}'-]+\b").Count;

    private static HashSet<string> BuildWordShingles(string text, int n)
    {
        var words = Regex.Matches(text.ToLowerInvariant(), @"[a-z0-9]{3,}")
            .Select(m => m.Value)
            .ToList();
        var set = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i <= words.Count - n; i++)
        {
            set.Add($"{words[i]} {words[i + 1]} {words[i + 2]}");
        }
        return set;
    }

    private static double ComputeJaccard(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 || b.Count == 0) return 0;
        var intersection = a.Count(b.Contains);
        var union = a.Count + b.Count - intersection;
        return union == 0 ? 0 : (double)intersection / union;
    }
}

/// <summary>
/// Validates and normalizes AI-generated structured tables (header presence, consistent column counts,
/// duplicate row removal, and excessive dimension guards) while preserving inline citations in cells.
/// </summary>
public static class StructuredTableValidator
{
    public const int MaxRecommendedColumns = 12;
    public const int MaxRecommendedRows = 120;

    public static StructuredTableValidationResultDto ValidateAndNormalize(StructuredBlock tableBlock)
    {
        var issues = new List<string>();
        var rows = tableBlock.TableRows?.ToList() ?? [];

        if (rows.Count == 0)
        {
            issues.Add("Structured table has no header or data rows.");
            return new StructuredTableValidationResultDto(false, 0, 0, issues, tableBlock);
        }

        var headerCols = rows[0].Cells.Count;
        if (headerCols < 2)
        {
            issues.Add("Table header must contain at least 2 columns.");
        }
        if (headerCols > MaxRecommendedColumns)
        {
            issues.Add($"Table has {headerCols} columns (exceeds recommended A4 print width of {MaxRecommendedColumns} columns).");
        }
        if (rows.Count - 1 > MaxRecommendedRows)
        {
            issues.Add($"Table has {rows.Count - 1} data rows (exceeds recommended {MaxRecommendedRows} rows).");
        }

        var normalizedRows = new List<StructuredTableRow> { rows[0] };
        var seenRowKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mismatchedRows = 0;
        var duplicateRows = 0;

        for (var r = 1; r < rows.Count; r++)
        {
            var cells = rows[r].Cells.ToList();
            if (cells.Count != headerCols)
            {
                mismatchedRows++;
                while (cells.Count < headerCols) cells.Add(string.Empty);
                if (cells.Count > headerCols) cells = cells.Take(headerCols).ToList();
            }

            var key = string.Join("||", cells.Select(c => c.Trim()));
            if (!string.IsNullOrWhiteSpace(key.Replace("|", string.Empty)) && !seenRowKeys.Add(key))
            {
                duplicateRows++;
                continue;
            }

            normalizedRows.Add(new StructuredTableRow(cells));
        }

        if (mismatchedRows > 0)
        {
            issues.Add($"Normalized {mismatchedRows} row(s) whose column count did not match the {headerCols}-column header.");
        }
        if (duplicateRows > 0)
        {
            issues.Add($"Removed {duplicateRows} exact duplicate table row(s).");
        }
        if (normalizedRows.Count < 2)
        {
            issues.Add("Table contains a header row but zero data rows (may have been truncated).");
        }

        var normalized = tableBlock with { TableRows = normalizedRows };
        var isValid = headerCols >= 2 && normalizedRows.Count >= 2;
        return new StructuredTableValidationResultDto(isValid, headerCols, Math.Max(0, normalizedRows.Count - 1), issues, normalized);
    }
}

/// <summary>
/// Validates editable Mermaid diagram source for syntax support and security before rendering
/// (blocks script injection, javascript: links, external resource directives, and unsupported types).
/// </summary>
public static partial class MermaidDiagramValidator
{
    private static readonly string[] SupportedPrefixes =
    [
        "flowchart", "graph", "sequenceDiagram", "classDiagram", "erDiagram", "gantt", "stateDiagram", "stateDiagram-v2"
    ];

    [GeneratedRegex(@"(<script|</script|javascript:|on\w+\s*=|%%\{\s*init\s*:|click\s+\S+\s+(?:href|call)\s+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex UnsafeMermaidDirectiveRegex();

    public static MermaidValidationResultDto Validate(string? mermaidSource)
    {
        var issues = new List<string>();
        if (string.IsNullOrWhiteSpace(mermaidSource))
        {
            return new MermaidValidationResultDto(false, true, "Unknown", ["Diagram source is empty."]);
        }

        var trimmed = mermaidSource.Trim();
        var isSafe = !UnsafeMermaidDirectiveRegex().IsMatch(trimmed);
        if (!isSafe)
        {
            issues.Add("Diagram source contains disallowed script, click-handler, or unsafe init directives and was blocked for security.");
        }

        var lines = trimmed.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => !l.StartsWith("%%", StringComparison.Ordinal))
            .ToList();

        if (lines.Count < 2)
        {
            issues.Add("Diagram source is incomplete (fewer than 2 substantive lines).");
            return new MermaidValidationResultDto(false, isSafe, "Unknown", issues);
        }

        var firstLine = lines[0];
        var detected = SupportedPrefixes.FirstOrDefault(p => firstLine.StartsWith(p, StringComparison.OrdinalIgnoreCase));
        if (detected is null)
        {
            issues.Add($"Unsupported or unrecognized Mermaid diagram header: \"{firstLine}\".");
            return new MermaidValidationResultDto(false, isSafe, "Unsupported", issues);
        }

        if (lines.Count > 120)
        {
            issues.Add($"Diagram contains {lines.Count} lines, which may be too dense for readable A4 printing.");
        }

        return new MermaidValidationResultDto(isSafe && issues.Count == 0, isSafe, detected, issues);
    }
}

/// <summary>
/// Deterministic project schedule table and editable Mermaid Gantt chart generator.
/// Never invents unapproved dates or silently assumes a 12-month project duration.
/// </summary>
public static class ProjectTimelineBuilder
{
    public static (StructuredBlock ScheduleTable, string EditableGanttMermaid, IReadOnlyList<string> Warnings) BuildScheduleAndGantt(
        IReadOnlyList<ProjectScheduleItemDto> items, string projectTitle)
    {
        if (items is null || items.Count == 0)
            return (new StructuredBlock("table", TableRows: []), string.Empty,
                ["No approved project schedule activities were supplied. Provide approved boundaries before generating a timeline."]);
        var warnings = ProjectScheduleValidator.Validate(items).ToList();
        var calendar = items.All(i => i.StartDate.HasValue && i.EndDate.HasValue);
        var relative = items.All(i => !i.StartDate.HasValue && !i.EndDate.HasValue
            && ProjectScheduleValidator.TryRelativeBounds(i, out _, out _, out _, out _));
        var safeIds = items.Select(i => Regex.Replace(i.TaskId, @"[^A-Za-z0-9_]", "_")).ToArray();
        var canRender = (calendar || relative) && items.All(item => !string.IsNullOrWhiteSpace(item.TaskId)) && safeIds.All(id => !string.IsNullOrWhiteSpace(id))
            && safeIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() == items.Count
            && !items.Any(i => i.StartDate > i.EndDate)
            && !items.Any(i => i.IsMilestone && (calendar ? i.StartDate != i.EndDate
                : ProjectScheduleValidator.TryRelativeBounds(i, out _, out _, out _, out var range) && range));
        if (!canRender) warnings.Add("The complete schedule is retained in the table. Gantt rendering requires unambiguous, aligned approved boundaries and task identities; no dates or durations were invented.");
        var rows = new List<StructuredTableRow> { new(["ID", "Activity", "Phase", "Start", "End", "Dependency"]) };
        var source = new StringBuilder();
        source.AppendLine("gantt");
        source.AppendLine($"    title {SanitizeMermaidText(projectTitle)}");
        source.AppendLine(calendar ? "    dateFormat YYYY-MM-DD" : "    dateFormat X");
        if (relative)
        {
            var weeks = items.Any(i => ProjectScheduleValidator.TryRelativeBounds(i, out _, out _, out var unit, out _) && unit == "weeks");
            source.AppendLine(weeks ? "    axisFormat Week %V" : "    axisFormat Day %j");
        }
        foreach (var group in items.GroupBy(i => string.IsNullOrWhiteSpace(i.PhaseOrGroup) ? "Project Activities" : i.PhaseOrGroup.Trim()))
        {
            source.AppendLine($"    section {SanitizeMermaidText(group.Key)}");
            foreach (var item in group)
            {
                var dependencies = ProjectScheduleValidator.Dependencies(item);
                rows.Add(new([item.TaskId, item.ActivityName, group.Key,
                    item.StartDate?.ToString("yyyy-MM-dd") ?? item.RelativePeriodLabel ?? "Researcher approval required",
                    item.EndDate?.ToString("yyyy-MM-dd") ?? item.RelativePeriodLabel ?? "Researcher approval required",
                    string.Join("; ", dependencies.Select(d => $"{d.PredecessorTaskId} ({d.Kind}, lag/lead {d.LagDays}d)"))]));
                foreach (var dependency in dependencies)
                    source.AppendLine($"    %% dependency after {SanitizeMermaidText(dependency.PredecessorTaskId)} -> {SanitizeMermaidText(item.TaskId)}: {dependency.Kind}, lagDays {dependency.LagDays}");
                if (!canRender) continue;
                string start, end;
                if (calendar)
                {
                    start = item.StartDate!.Value.ToString("yyyy-MM-dd");
                    end = item.EndDate!.Value.ToString("yyyy-MM-dd");
                }
                else
                {
                    ProjectScheduleValidator.TryRelativeBounds(item, out var startDay, out var endDay, out _, out _);
                    start = (startDay * 86400L).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    end = (endDay * 86400L).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                var id = Regex.Replace(item.TaskId, @"[^A-Za-z0-9_]", "_");
                source.AppendLine($"    {SanitizeMermaidText(item.ActivityName)} :{(item.IsMilestone ? "milestone, " : "")}{id}, {start}, {end}");
            }
        }
        return (new StructuredBlock("table", TableRows: rows), canRender ? source.ToString().TrimEnd() : string.Empty, warnings);
    }

    /// <summary>
    /// Produces a single synchronized set of narrative plan, schedule table, and Mermaid Gantt chart
    /// from one canonical list of approved or proposed schedule activities.
    /// </summary>
    public static (string NarrativePlan, StructuredBlock ScheduleTable, string EditableGanttMermaid, IReadOnlyList<string> Warnings)
        BuildSynchronizedScheduleArtifacts(IReadOnlyList<ProjectScheduleItemDto> items, string projectTitle)
    {
        var (table, gantt, warnings) = BuildScheduleAndGantt(items, projectTitle);
        if (items is null || items.Count == 0)
        {
            return (string.Empty, table, gantt, warnings);
        }

        var sb = new StringBuilder();
        sb.Append($"The proposed schedule for {projectTitle} comprises {items.Count} structured activities");
        var dated = items.Where(i => i.StartDate.HasValue && i.EndDate.HasValue).ToList();
        if (dated.Count > 0)
        {
            var minStart = dated.Min(i => i.StartDate!.Value);
            var maxEnd = dated.Max(i => i.EndDate!.Value);
            sb.Append($" spanning from {minStart:yyyy-MM-dd} to {maxEnd:yyyy-MM-dd}");
        }
        sb.AppendLine(":");
        foreach (var item in items)
        {
            var span = item.StartDate.HasValue && item.EndDate.HasValue
                ? $"{item.StartDate.Value:yyyy-MM-dd} to {item.EndDate.Value:yyyy-MM-dd}"
                : item.RelativePeriodLabel ?? "duration pending approval";
            sb.AppendLine($"- {item.ActivityName} ({item.PhaseOrGroup ?? "General"}): {span}.");
        }

        return (sb.ToString().TrimEnd(), table, gantt, warnings);
    }

    private static string SanitizeMermaidText(string raw) =>
        Regex.Replace((raw ?? string.Empty).Replace(":", " -").Replace("\r", " ").Replace("\n", " "), @"\s+", " ").Trim();
}
