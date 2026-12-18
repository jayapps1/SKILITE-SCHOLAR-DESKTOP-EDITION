namespace SkiliteScholar.Domain.Writer;

public enum SectionCompletionStatus
{
    NotStarted = 0,
    InProgress = 1,
    DraftComplete = 2,
    Reviewed = 3
}

public enum DocumentPaperAppearance
{
    LightPaper = 0,
    FollowAppTheme = 1
}

public enum DraftInsertionMode
{
    InsertAtCursor = 0,
    AppendToSection = 1,
    ReplaceSection = 2
}
