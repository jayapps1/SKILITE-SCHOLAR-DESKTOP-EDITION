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
