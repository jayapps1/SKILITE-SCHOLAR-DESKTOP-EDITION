namespace SkiliteScholar.Domain.Templates;

public enum TemplateOrigin
{
    BuiltIn = 0,
    ImportedDocx = 1,
    Manual = 2,
    ImportedPdf = 3
}

public enum TemplateStatus
{
    Draft = 0,
    Active = 1,
    Archived = 2
}

public enum SectionClassification
{
    PreliminaryPage = 0,
    Chapter = 1,
    Background = 2,
    ProblemStatement = 3,
    ResearchAim = 4,
    ResearchObjectives = 5,
    ResearchQuestions = 6,
    LiteratureReview = 7,
    Methodology = 8,
    SystemArchitecture = 9,
    DatabaseDesign = 10,
    Implementation = 11,
    Testing = 12,
    Results = 13,
    Conclusion = 14,
    Recommendations = 15,
    References = 16,
    Appendix = 17,
    Custom = 18
}

public enum PageSizeOption
{
    A4 = 0,
    Letter = 1
}

public enum PageOrientationOption
{
    Portrait = 0,
    Landscape = 1
}

public enum TextAlignmentOption
{
    Justified = 0,
    Left = 1
}

public enum CitationStyleOption
{
    Numbered = 0,
    IEEE = 1,
    APA = 2,
    Harvard = 3,
    Vancouver = 4,
    Chicago = 5,
    MLA = 6
}
