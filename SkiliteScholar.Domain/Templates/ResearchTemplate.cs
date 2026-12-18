using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Domain.Templates;

/// <summary>
/// A workspace-scoped dynamic research template. At most one template per workspace may be Active.
/// </summary>
public class ResearchTemplate
{
    public const int MaxNameLength = 150;
    public const int MaxDescriptionLength = 1000;

    public Guid Id { get; set; }

    public Guid WorkspaceId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    public TemplateOrigin Origin { get; set; } = TemplateOrigin.Manual;

    public TemplateStatus Status { get; set; } = TemplateStatus.Draft;

    public string? OriginalFileName { get; set; }

    /// <summary>Safe GUID-based filename stored under Workspaces\{ResearcherId}\{WorkspaceId}\Templates\.</summary>
    public string? StoredFileName { get; set; }

    public string? FileContentHash { get; set; }

    public string? ImportWarningsSummary { get; set; }

    public int Revision { get; set; } = 1;

    public int ConcurrencyVersion { get; set; } = 1;

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public DateTime? ActivatedUtc { get; set; }

    public TemplateFormattingOptions Formatting { get; set; } = TemplateFormattingOptions.CreateDefault();

    public Workspace? Workspace { get; set; }

    public ICollection<ResearchTemplateSection> Sections { get; set; } = [];

    public ICollection<TemplateRevision> Revisions { get; set; } = [];
}
