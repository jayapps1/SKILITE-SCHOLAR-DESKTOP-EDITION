namespace SkiliteScholar.Domain.ResearchStarter;

public enum ResearchStarterStatus
{
    NotStarted = 0,
    Draft = 1,
    Ready = 2
}

public enum CustomFieldType
{
    SingleLineText = 0,
    MultilineText = 1,
    Integer = 2,
    Decimal = 3,
    Date = 4,
    Boolean = 5,
    SingleChoice = 6,
    MultipleChoice = 7,
    List = 8
}

public enum CustomFieldStatus
{
    Active = 0,
    Archived = 1
}

public enum WritingStylePreference
{
    NaturalAcademic = 0,
    FormalAcademic = 1,
    SimpleAcademic = 2,
    Technical = 3
}

public enum EnglishSpellingConvention
{
    British = 0,
    American = 1
}

public enum ExplanationDepthPreference
{
    Concise = 0,
    Balanced = 1,
    Comprehensive = 2
}

/// <summary>
/// Tracks actual software implementation & evaluation maturity so AI writing never fabricates
/// completed results when a project is still proposed or in progress.
/// </summary>
public enum ProjectImplementationStatus
{
    Proposed = 0,
    InProgress = 1,
    PrototypeBuilt = 2,
    ImplementedAndTested = 3,
    EvaluatedAndCompleted = 4
}

public static class ProjectImplementationStatusMetadata
{
    public static string GetDisplayName(ProjectImplementationStatus status) => status switch
    {
        ProjectImplementationStatus.Proposed => "Proposed / Not Yet Implemented",
        ProjectImplementationStatus.InProgress => "In Progress (Partial Implementation)",
        ProjectImplementationStatus.PrototypeBuilt => "Prototype Built (Pending Formal Testing)",
        ProjectImplementationStatus.ImplementedAndTested => "Implemented & Tested",
        ProjectImplementationStatus.EvaluatedAndCompleted => "Evaluated & Completed",
        _ => "Proposed / Not Yet Implemented"
    };

    public static bool HasCompletedImplementation(ProjectImplementationStatus status) =>
        status is ProjectImplementationStatus.ImplementedAndTested or ProjectImplementationStatus.EvaluatedAndCompleted;
}
