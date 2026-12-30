using SkiliteScholar.Domain.Auth;

namespace SkiliteScholar.Domain.Workspaces;

/// <summary>
/// A researcher-owned, isolated academic research workspace.
/// </summary>
public class Workspace
{
    public const int MinTitleLength = 3;
    public const int MaxTitleLength = 120;
    public const int MaxDescriptionLength = 600;

    public Guid Id { get; set; }

    public Guid OwnerResearcherId { get; set; }

    public string Title { get; set; } = string.Empty;

    public string? ShortDescription { get; set; }

    public ResearchDiscipline ResearchDiscipline { get; set; } = ResearchDiscipline.SoftwareDevelopment;

    public ResearchMode ResearchMode { get; set; } = ResearchMode.Hybrid;

    public ResearchDocumentType DocumentType { get; set; } = ResearchDocumentType.FinalYearProjectReport;

    public WorkspaceStatus Status { get; set; } = WorkspaceStatus.Active;

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public DateTime? LastOpenedUtc { get; set; }

    public DateTime? ArchivedUtc { get; set; }

    public ResearcherAccount? Owner { get; set; }

    public static Workspace Create(
        Guid ownerResearcherId,
        string title,
        string? shortDescription,
        ResearchMode researchMode,
        DateTime utcNow,
        ResearchDocumentType documentType = ResearchDocumentType.FinalYearProjectReport,
        ResearchDiscipline researchDiscipline = ResearchDiscipline.SoftwareDevelopment)
    {
        if (ownerResearcherId == Guid.Empty)
        {
            throw new ArgumentException("A valid owner researcher identifier is required.", nameof(ownerResearcherId));
        }

        var validatedTitle = ValidateTitle(title);
        var validatedDescription = ValidateDescription(shortDescription);
        ValidateResearchMode(researchMode);
        ValidateDocumentType(documentType);
        if (!Enum.IsDefined(researchDiscipline)) throw new ArgumentOutOfRangeException(nameof(researchDiscipline));

        return new Workspace
        {
            Id = Guid.NewGuid(),
            OwnerResearcherId = ownerResearcherId,
            Title = validatedTitle,
            ShortDescription = validatedDescription,
            ResearchDiscipline = researchDiscipline,
            ResearchMode = researchMode,
            DocumentType = documentType,
            Status = WorkspaceStatus.Active,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow,
            LastOpenedUtc = utcNow
        };
    }

    public void UpdateDetails(
        string title,
        string? shortDescription,
        ResearchMode researchMode,
        DateTime utcNow,
        ResearchDocumentType? documentType = null)
    {
        if (Status == WorkspaceStatus.Archived)
        {
            throw new InvalidOperationException("Archived workspaces cannot be edited until they are restored.");
        }

        Title = ValidateTitle(title);
        ShortDescription = ValidateDescription(shortDescription);
        ValidateResearchMode(researchMode);
        ResearchMode = researchMode;
        if (documentType.HasValue)
        {
            ValidateDocumentType(documentType.Value);
            DocumentType = documentType.Value;
        }
        UpdatedUtc = utcNow;
    }

    public void MarkOpened(DateTime utcNow)
    {
        if (Status == WorkspaceStatus.Archived)
        {
            throw new InvalidOperationException("Archived workspaces cannot be opened until they are restored.");
        }

        LastOpenedUtc = utcNow;
    }

    public void Archive(DateTime utcNow)
    {
        if (Status == WorkspaceStatus.Archived)
        {
            return;
        }

        Status = WorkspaceStatus.Archived;
        ArchivedUtc = utcNow;
        UpdatedUtc = utcNow;
    }

    public void Restore(DateTime utcNow)
    {
        if (Status == WorkspaceStatus.Active)
        {
            return;
        }

        Status = WorkspaceStatus.Active;
        ArchivedUtc = null;
        UpdatedUtc = utcNow;
    }

    public static string ValidateTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new ArgumentException("Workspace title is required.", nameof(title));
        }

        var trimmed = title.Trim();
        if (trimmed.Length < MinTitleLength || trimmed.Length > MaxTitleLength)
        {
            throw new ArgumentException($"Workspace title must be between {MinTitleLength} and {MaxTitleLength} characters.", nameof(title));
        }

        if (trimmed.Any(char.IsControl))
        {
            throw new ArgumentException("Workspace title contains invalid control characters.", nameof(title));
        }

        return trimmed;
    }

    public static string? ValidateDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return null;
        }

        var trimmed = description.Trim();
        if (trimmed.Length > MaxDescriptionLength)
        {
            throw new ArgumentException($"Workspace description must not exceed {MaxDescriptionLength} characters.", nameof(description));
        }

        return trimmed;
    }

    public static void ValidateResearchMode(ResearchMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentException("The selected research mode is not supported.", nameof(mode));
        }
    }

    public static void ValidateDocumentType(ResearchDocumentType documentType)
    {
        if (!Enum.IsDefined(documentType))
        {
            throw new ArgumentException("The selected document type is not supported.", nameof(documentType));
        }
    }
}
