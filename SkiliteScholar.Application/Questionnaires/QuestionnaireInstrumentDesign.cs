using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Application.Questionnaires;

/// <summary>Local authoring approval is separate from collection, publication and institutional ethics approval.</summary>
public enum InstrumentApprovalState { Draft, UnderReview, Approved, ReadyForCollection, RevisionRequired }

/// <summary>Local item review is distinct from whole-instrument and institutional approval.</summary>
public enum QuestionnaireContentReviewState { Pending, Approved, Rejected }

/// <summary>Identifies authorship without inventing source validity.</summary>
public enum QuestionnaireItemOrigin { ResearcherCreated, AiGenerated, Imported, AdaptedPublishedInstrument }

/// <summary>Stable section identity survives changes to its heading or position.</summary>
public sealed record QuestionnaireDesignSection(Guid Id, string Title, string? Instructions, int DisplayOrder);

/// <summary>A discrete answer either continues to a later section or ends participation.</summary>
public sealed record QuestionnaireBranch(Guid QuestionId, string Answer, Guid? DestinationSectionId, bool EndParticipation = false);

/// <summary>Preserves authoring information alongside canonical questionnaire questions and response datasets.</summary>
public sealed record QuestionnaireInstrumentDesign(
    string Introduction, string Instructions, string? ConsentWording, string ClosingStatement,
    string Language, int? ExpectedMinutes, string CollectionStage, Guid? InstrumentPlanId,
    IReadOnlyList<QuestionnaireDesignSection> Sections, IReadOnlyList<QuestionnaireBranch> Branches,
    IReadOnlyList<QuestionnaireItemDesign> Items)
{
    public static QuestionnaireInstrumentDesign Empty { get; } = new("", "", null, "", "", null, "Undocumented", null, [], [], []);
    /// <summary>Durable batch retry identity, independent of human titles and repeated question numbers.</summary>
    public string? GenerationOperationKey { get; init; }
    public IReadOnlyList<QuestionnaireQualityDecision> QualityDecisions { get; init; } = [];
}

/// <summary>Supplemental item metadata never replaces canonical wording, options, types or mappings.</summary>
public sealed record QuestionnaireItemDesign(Guid QuestionId, Guid? SectionId, QuestionnaireItemOrigin Origin,
    string? Construct = null, string? AnalysisMethod = null, string? Attribution = null, string? UseRestrictions = null,
    int? MinimumSelections = null, int? MaximumSelections = null, int? MaximumTextLength = null,
    bool IsConsent = false)
{
    /// <summary>Unapproved generation relationships; canonical approved mappings remain separate.</summary>
    public IReadOnlyList<Guid> SuggestedObjectiveIds { get; init; } = [];
    public IReadOnlyList<Guid> SuggestedResearchQuestionIds { get; init; } = [];
    public string? MappingExplanation { get; init; }
    public QuestionnaireContentReviewState ContentReview { get; init; }
    public string? ContentReviewReason { get; init; }
    public int? ContentReviewedRevision { get; init; }
    public DateTime? ContentReviewedUtc { get; init; }
    public IReadOnlyList<string> GridRows { get; init; } = [];
    public IReadOnlyList<string> GridColumns { get; init; } = [];
    public bool AllowOtherOption { get; init; }
    public string OtherOptionLabel { get; init; } = "Other";
    public double? MinimumNumericValue { get; init; }
    public double? MaximumNumericValue { get; init; }
    public int? MinimumTextLength { get; init; }
}

/// <summary>A fully editable draft creates one canonical instrument and no respondent records.</summary>
public sealed record CreateAuthoredQuestionnaireRequest(string Title, string? Description, string Population, string Purpose,
    QuestionnaireInstrumentDesign Design, IReadOnlyList<SaveQuestionnaireQuestionRequest> Questions);

/// <summary>A material edit carries the exact reviewed version and an explicit collected-data amendment decision.</summary>
public sealed record AmendQuestionnaireStructureRequest(Guid WorkspaceId, Guid QuestionnaireId, int ExpectedRevision,
    IReadOnlyList<SaveQuestionnaireQuestionRequest> Questions, string Reason, bool CollectedDataImpactReviewed = false)
{
    public string? ImpactFingerprint { get; init; }
}

/// <summary>Appends parsed questions using the same reviewed amendment boundary as individual edits.</summary>
public sealed record AppendQuestionnaireBulkRequest(Guid WorkspaceId, Guid QuestionnaireId, int ExpectedRevision, string Text,
    string? Section, QuestionnaireQuestionType DefaultType, string Reason, bool CollectedDataImpactReviewed = false)
{
    public string? ImpactFingerprint { get; init; }
}

/// <summary>Counts actual dependencies; a changed display order is distinguished from measurement changes.</summary>
public sealed record QuestionnaireAmendmentImpact(string Fingerprint, int Revision, int ResponseCount,
    int ChangedExistingQuestions, int AddedQuestions, int RemovedQuestions, int ReorderedOrRegroupedQuestions,
    int AffectedMappings, int AnalysisRunCount)
{
    public string Description => $"Revision {Revision}: {ResponseCount} response rows. Measurement changes: {ChangedExistingQuestions}; "
        + $"added items: {AddedQuestions}; removed items: {RemovedQuestions}; reordered/regrouped items: {ReorderedOrRegroupedQuestions}. "
        + $"Affected stored mappings: {AffectedMappings}. Analysis runs tied to this questionnaire: {AnalysisRunCount}. "
        + "Saved response values and prior structure are retained. Advancing this questionnaire revision requires its existing findings to be reviewed; other questionnaires retain their revisions.";
}

/// <summary>Distinguishes route-based skips from unanswered visible required items without recording real responses.</summary>
public sealed record QuestionnairePreviewRoute(IReadOnlyList<Guid> VisibleSectionIds, IReadOnlyList<Guid> DeliberatelySkippedQuestionIds,
    IReadOnlyList<Guid> MissingRequiredQuestionIds, IReadOnlyList<Guid>? PendingQuestionIds = null);

/// <summary>A reasoned review decision acknowledges a finding; it never silently changes academic wording or waives a structural blocker.</summary>
public sealed record QuestionnaireQualityDecision(Guid? QuestionId, string Reason, bool AcceptedForCorrection,
    string Justification, int ReviewedRevision, DateTime CreatedUtc);

public sealed record ReviewQuestionnaireQualityRequest(Guid WorkspaceId, Guid QuestionnaireId, int ExpectedRevision,
    Guid? QuestionId, string Reason, bool AcceptedForCorrection, string Justification);

/// <summary>Deterministic navigation and structural validation shared by authoring and local preview.</summary>
public static class QuestionnaireBranching
{
    /// <summary>
    /// Rejects backward navigation to prevent loops and rejects unknown answer/destination identities.
    /// Forward-only branching supports a finite respondent path without altering any saved responses.
    /// </summary>
    public static IReadOnlyList<QuestionnaireQualityFinding> Validate(QuestionnaireDetailDto questionnaire, QuestionnaireInstrumentDesign design)
    {
        var findings = new List<QuestionnaireQualityFinding>();
        var sections = design.Sections.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
        var items = design.Items.GroupBy(i => i.QuestionId).ToDictionary(g => g.Key, g => g.First());
        var questions = questionnaire.Questions.ToDictionary(q => q.Id);
        if (design.Sections.Any(s => s.Id == Guid.Empty) || design.Sections.Select(s => s.Id).Distinct().Count() != design.Sections.Count)
            Error(null, "Section identities are empty or repeated.", "Assign each section its own stable identity.");
        if (design.Sections.Any(s => string.IsNullOrWhiteSpace(s.Title) || s.Title.Length > QuestionnaireQuestion.MaxSectionTitleLength))
            Error(null, "Section heading is empty or too long.", "Use a section heading of 160 characters or fewer.");
        if (design.Sections.Select(s => s.Title.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != design.Sections.Count)
            Error(null, "Section headings are repeated within this instrument.", "Use distinct headings so question-to-section editing remains unambiguous.");
        if (design.Sections.Any(s => s.DisplayOrder < 0) || design.Sections.Select(s => s.DisplayOrder).Distinct().Count() != design.Sections.Count)
            Error(null, "Section ordering is ambiguous.", "Give each section a distinct non-negative position.");
        foreach (var item in design.Items)
        {
            if (!questions.ContainsKey(item.QuestionId) || item.SectionId.HasValue && !sections.ContainsKey(item.SectionId.Value))
                Error(item.QuestionId, "Item or section identity is not part of this instrument.", "Choose an existing question and section.");
            if (item.MinimumSelections < 0 || item.MaximumSelections < 0 || item.MaximumSelections < item.MinimumSelections || item.MaximumTextLength < 1)
                Error(item.QuestionId, "Invalid response validation limits.", "Use non-negative selection counts and a positive text length.");
            if (item.MinimumTextLength < 0 || item.MinimumTextLength > item.MaximumTextLength
                || item.MaximumTextLength > QuestionnaireResponseValue.MaxValueLength
                || item.MinimumNumericValue > item.MaximumNumericValue
                || item.MinimumNumericValue.HasValue && !double.IsFinite(item.MinimumNumericValue.Value)
                || item.MaximumNumericValue.HasValue && !double.IsFinite(item.MaximumNumericValue.Value))
                Error(item.QuestionId, "Response bounds are invalid or exceed supported storage.", "Use ordered finite bounds within the response storage limit.");
            if (questions.TryGetValue(item.QuestionId, out var configuredQuestion))
            {
                var availableSelections = (QuestionnaireQuestionTypes.IsGrid(configuredQuestion.QuestionType) ? item.GridColumns.Count : configuredQuestion.Options.Count)
                    + (item.AllowOtherOption ? 1 : 0);
                if (item.MaximumSelections > availableSelections || item.MinimumSelections > availableSelections)
                    Error(item.QuestionId, "Selection bounds exceed the option count.", "Choose bounds within the available options.");
                var singleAnswer = configuredQuestion.QuestionType == QuestionnaireQuestionType.MultipleChoiceGrid
                    || QuestionnaireQuestionTypes.AnalysisType(configuredQuestion.QuestionType) is QuestionnaireQuestionType.SingleChoice or QuestionnaireQuestionType.YesNo or QuestionnaireQuestionType.LikertScale;
                if (singleAnswer && (item.MinimumSelections > 1 || item.MaximumSelections > 1))
                    Error(item.QuestionId, "Single-answer response limits cannot require multiple selections.", "Use a maximum of one selection or choose a checkbox structure.");
                if (QuestionnaireQuestionTypes.IsGrid(configuredQuestion.QuestionType)
                    && (item.GridRows.Count == 0 || item.GridColumns.Count < 2 || InvalidLabels(item.GridRows) || InvalidLabels(item.GridColumns)))
                    Error(item.QuestionId, "Grid rows or columns are missing, empty or repeated.", "Provide distinct row labels and at least two distinct column labels.");
                if (item.AllowOtherOption && (string.IsNullOrWhiteSpace(item.OtherOptionLabel) || item.OtherOptionLabel.Length > QuestionnaireQuestionOption.MaxLabelLength
                    || configuredQuestion.Options.Any(o => o.Label.Equals(item.OtherOptionLabel, StringComparison.OrdinalIgnoreCase))
                    || QuestionnaireQuestionTypes.AnalysisType(configuredQuestion.QuestionType) is not (QuestionnaireQuestionType.SingleChoice or QuestionnaireQuestionType.MultipleChoice)))
                    Error(item.QuestionId, "The other-response label is missing.", "Enter a respondent-facing label.");
            }
            if (item.Origin == QuestionnaireItemOrigin.AdaptedPublishedInstrument && string.IsNullOrWhiteSpace(item.Attribution))
                Error(item.QuestionId, "Adapted instrument attribution is missing.", "Record the actual instrument source and applicable use restrictions.");
        }
        static bool InvalidLabels(IReadOnlyList<string> labels) => labels.Any(l => string.IsNullOrWhiteSpace(l) || l.Length > QuestionnaireQuestionOption.MaxLabelLength)
            || labels.Distinct(StringComparer.OrdinalIgnoreCase).Count() != labels.Count;
        foreach (var grid in questionnaire.Questions.Where(q => QuestionnaireQuestionTypes.IsGrid(q.QuestionType)))
            if (!items.ContainsKey(grid.Id)) Error(grid.Id, "Grid metadata is missing.", "Configure rows and columns before saving.");
        foreach (var branch in design.Branches)
        {
            if (!questions.TryGetValue(branch.QuestionId, out var question))
            { Error(branch.QuestionId, "Branch source question is missing.", "Select a question in this instrument."); continue; }
            if (question.QuestionType is not (QuestionnaireQuestionType.SingleChoice or QuestionnaireQuestionType.Dropdown or QuestionnaireQuestionType.YesNo))
                Error(question.Id, "Branching requires a single-choice or Yes/No source.", "Choose a discrete single-answer source question.");
            if (!question.Options.Any(o => string.Equals(o.Label, branch.Answer, StringComparison.Ordinal)))
                Error(question.Id, "Branch condition does not match a response option.", "Select an exact existing option label.");
            if (branch.EndParticipation)
            {
                if (branch.DestinationSectionId.HasValue) Error(question.Id, "End-participation branch also has a destination.", "Choose either a destination or end participation.");
                continue;
            }
            if (!branch.DestinationSectionId.HasValue || !sections.TryGetValue(branch.DestinationSectionId.Value, out var destination))
            { Error(question.Id, "Branch destination is missing.", "Choose an existing destination section."); continue; }
            if (!items.TryGetValue(question.Id, out var sourceItem) || !sourceItem.SectionId.HasValue || !sections.TryGetValue(sourceItem.SectionId.Value, out var source))
            { Error(question.Id, "Branch source has no valid section.", "Place the source question in a section."); continue; }
            if (destination.DisplayOrder <= source.DisplayOrder)
                Error(question.Id, "Circular or backward navigation is not allowed.", "Choose a later section or end participation.");
        }
        foreach (var repeated in design.Branches.GroupBy(b => (b.QuestionId, b.Answer)).Where(g => g.Count() > 1))
            Error(repeated.Key.QuestionId, "An answer has conflicting branch destinations.", "Keep one destination per answer.");
        foreach (var consent in design.Items.Where(i => i.IsConsent))
            if (!design.Branches.Any(b => b.QuestionId == consent.QuestionId && b.EndParticipation))
                Error(consent.QuestionId, "Consent has no refusal exit.", "Add an explicit refusal option that ends participation before requesting research responses.");
        // A section may have a single navigation source. This avoids contradictory answers from
        // two branching items selecting different next sections in the same respondent path.
        foreach (var group in design.Branches.Where(b => items.ContainsKey(b.QuestionId)).GroupBy(b => items[b.QuestionId].SectionId))
            if (group.Select(b => b.QuestionId).Distinct().Count() > 1)
                Error(null, "A section has multiple navigation-source questions.", "Use one routing question per section or split the section.");
        if (design.Sections.Count > 0 && findings.Count == 0)
        {
            var ordered = design.Sections.OrderBy(s => s.DisplayOrder).ToArray();
            var reachable = new HashSet<Guid> { ordered[0].Id };
            for (var index = 0; index < ordered.Length; index++)
            {
                var section = ordered[index];
                if (!reachable.Contains(section.Id)) continue;
                var sourceIds = design.Items.Where(i => i.SectionId == section.Id).Select(i => i.QuestionId).ToHashSet();
                var branches = design.Branches.Where(b => sourceIds.Contains(b.QuestionId)).ToArray();
                foreach (var destination in branches.Where(b => b.DestinationSectionId.HasValue)) reachable.Add(destination.DestinationSectionId!.Value);
                var sourceQuestion = branches.Length == 0 ? null : questions[branches[0].QuestionId];
                var allOptionsRoute = sourceQuestion is not null && sourceQuestion.Options.Count > 0
                    && sourceQuestion.Options.All(o => branches.Any(b => b.Answer == o.Label));
                if (!allOptionsRoute && index + 1 < ordered.Length) reachable.Add(ordered[index + 1].Id);
            }
            foreach (var section in ordered.Where(s => !reachable.Contains(s.Id)))
                findings.Add(new(questionnaire.Id, null, section.Title, QuestionnaireQualitySeverity.BlockingStructuralError,
                    "Section is unreachable through the configured navigation.", "Correct the routing or remove the unused draft section."));
        }
        return findings;

        void Error(Guid? questionId, string reason, string action) => findings.Add(new(questionnaire.Id, questionId,
            questions.GetValueOrDefault(questionId ?? Guid.Empty)?.SectionTitle, QuestionnaireQualitySeverity.BlockingStructuralError, reason, action));
    }

    /// <summary>Computes a preview route only; it never creates genuine respondent records.</summary>
    public static IReadOnlyList<Guid> PreviewSections(QuestionnaireInstrumentDesign design, IReadOnlyDictionary<Guid, string> answers)
    {
        var result = new List<Guid>();
        var sections = design.Sections.OrderBy(s => s.DisplayOrder).ToArray();
        var visited = new HashSet<Guid>();
        for (var index = 0; index < sections.Length; index++)
        {
            var section = sections[index];
            if (!visited.Add(section.Id)) throw new InvalidOperationException("Preview encountered circular navigation.");
            result.Add(section.Id);
            // An unanswered consent gate must never reveal later research-response sections.
            if (design.Items.Any(i => i.SectionId == section.Id && i.IsConsent && !answers.ContainsKey(i.QuestionId))) break;
            var sourceIds = design.Items.Where(i => i.SectionId == section.Id).Select(i => i.QuestionId).ToHashSet();
            var branches = design.Branches.Where(b => sourceIds.Contains(b.QuestionId) && answers.TryGetValue(b.QuestionId, out var answer) && answer == b.Answer).ToArray();
            if (branches.Any(b => b.EndParticipation)) break;
            var destinations = branches.Where(b => b.DestinationSectionId.HasValue).Select(b => b.DestinationSectionId!.Value).Distinct().ToArray();
            if (destinations.Length > 1) throw new InvalidOperationException("This section has conflicting navigation answers.");
            if (destinations.Length == 0) continue;
            var next = Array.FindIndex(sections, s => s.Id == destinations[0]);
            if (next <= index) throw new InvalidOperationException("Preview destination is missing or is not a later section.");
            index = next - 1;
        }
        return result;
    }

    /// <summary>Computes visible missing responses separately from questions deliberately omitted by navigation.</summary>
    public static QuestionnairePreviewRoute Evaluate(QuestionnaireDetailDto questionnaire, QuestionnaireInstrumentDesign design,
        IReadOnlyDictionary<Guid, string> answers)
    {
        var blockers = Validate(questionnaire, design);
        if (blockers.Count > 0) throw new InvalidOperationException(string.Join(" ", blockers.Select(f => f.Reason)));
        var visible = PreviewSections(design, answers);
        var visibleIds = design.Items.Where(i => i.SectionId is null || visible.Contains(i.SectionId.Value)).Select(i => i.QuestionId).ToHashSet();
        var skipped = design.Items.Where(i => i.SectionId.HasValue && !visible.Contains(i.SectionId.Value)).Select(i => i.QuestionId).ToArray();
        var missing = questionnaire.Questions.Where(q => q.IsRequired && (visibleIds.Contains(q.Id) || !design.Items.Any(i => i.QuestionId == q.Id))
            && (!answers.TryGetValue(q.Id, out var answer) || string.IsNullOrWhiteSpace(answer))).Select(q => q.Id).ToArray();
        var awaitingConsent = design.Items.Any(i => i.IsConsent && i.SectionId.HasValue && visible.Contains(i.SectionId.Value)
            && (!answers.TryGetValue(i.QuestionId, out var answer) || string.IsNullOrWhiteSpace(answer)));
        return awaitingConsent ? new(visible, [], missing, skipped) : new(visible, skipped, missing, []);
    }
}

/// <summary>Explicit item, section or bulk review bound to the exact instrument version.</summary>
public sealed record ReviewQuestionnaireContentRequest(Guid WorkspaceId, Guid QuestionnaireId, int ExpectedRevision,
    IReadOnlyList<Guid> QuestionIds, QuestionnaireContentReviewState State, string Justification);
