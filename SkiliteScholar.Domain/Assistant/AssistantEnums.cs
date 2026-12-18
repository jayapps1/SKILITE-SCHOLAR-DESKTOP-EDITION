namespace SkiliteScholar.Domain.Assistant;

public enum ResearchContextMode
{
    GeneralResearch = 0,
    SourceGroundedResearch = 1,
    SectionAssistance = 2,
    ProjectDocumentation = 3,
    AcademicWritingImprovement = 4,
    AiDraftPreparation = 5
}

public enum ResearchRequestType
{
    GeneralQuestion = 0,
    SourceGroundedQuestion = 1,
    TopicExplanation = 2,
    BackgroundGeneration = 3,
    ProblemStatementAssistance = 4,
    ObjectiveRefinement = 5,
    ResearchQuestionSuggestions = 6,
    LiteratureComparison = 7,
    ResearchGapExploration = 8,
    MethodologyAssistance = 9,
    TechnicalExplanation = 10,
    SectionDrafting = 11,
    SourceSummarization = 12,
    EvidenceVerificationAssistance = 13
}

public enum ResearchMessageRole
{
    User = 0,
    Assistant = 1
}

/// <summary>
/// Distinguishes citation identity validity from actual academic support.
/// Automated checks are assistance only and never replace researcher verification.
/// </summary>
public enum EvidenceReviewStatus
{
    SourceLinked = 0,
    RequiresEvidenceReview = 1,
    MissingSupportingEvidence = 2,
    InvalidCitation = 3
}

public enum ConversationLifecycleStatus
{
    Active = 0,
    Archived = 1
}

public enum GenerationResponseStatus
{
    Completed = 0,
    PartialOrCancelled = 1,
    Failed = 2
}
