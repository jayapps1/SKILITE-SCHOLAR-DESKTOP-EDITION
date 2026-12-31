namespace SkiliteScholar.Application.Writer;

public enum DocumentOutlineAction { Add, Rename, Move, Remove, Restore }

/// <summary>One reviewed outline operation against the displayed document revision.</summary>
public sealed record EditDocumentOutlineRequest(Guid WorkspaceId, DocumentOutlineAction Action,
    Guid? SectionId, string? Title, Guid? ParentSectionId, int DisplayOrder, int ExpectedDocumentRevision,
    bool ConfirmRemoval = false);

public sealed record OutlineChangeImpactDto(int DocumentRevision, IReadOnlyList<string> SectionTitles,
    int WordCount, int CitationCount, int FigureCount, int TableCount);

public sealed record TemplateReplacementRow(Guid? ExistingSectionId, Guid? TargetTemplateSectionId,
    string Change, string OldHeading, string NewHeading, int WordCount);
public sealed record TemplateReplacementPreview(Guid TargetTemplateId, int TargetTemplateRevision,
    int DocumentRevision, IReadOnlyList<TemplateReplacementRow> Rows, bool ResetResearcherOutline = false);
public sealed record ReplaceDocumentTemplateRequest(Guid WorkspaceId, Guid TargetTemplateId,
    int ExpectedTemplateRevision, int ExpectedDocumentRevision, bool ConfirmReplacement,
    bool ApplyTemplateFormatting = false, bool ResetResearcherOutline = false);
