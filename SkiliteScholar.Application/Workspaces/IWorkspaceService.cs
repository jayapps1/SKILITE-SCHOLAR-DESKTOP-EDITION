using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Application.Workspaces;

public enum WorkspaceSortBy
{
    LastOpenedDesc = 0,
    UpdatedDesc = 1,
    CreatedDesc = 2,
    TitleAsc = 3
}

public sealed record WorkspaceQuery(
    string? SearchText = null,
    WorkspaceStatus? StatusFilter = null,
    ResearchMode? ModeFilter = null,
    WorkspaceSortBy SortBy = WorkspaceSortBy.LastOpenedDesc,
    ResearchDocumentType? DocumentTypeFilter = null);

/// <summary>New desktop flows explicitly choose a discipline. The optional legacy default
/// preserves callers and saved requests created before multidisciplinary selection existed.</summary>
public sealed record CreateWorkspaceRequest(
    string Title,
    string? ShortDescription,
    ResearchMode ResearchMode,
    ResearchDocumentType DocumentType = ResearchDocumentType.FinalYearProjectReport,
    ResearchDiscipline ResearchDiscipline = ResearchDiscipline.SoftwareDevelopment);

public sealed record UpdateWorkspaceRequest(
    string Title,
    string? ShortDescription,
    ResearchMode ResearchMode,
    ResearchDocumentType? DocumentType = null);

public sealed record WorkspaceDto(
    Guid Id,
    Guid OwnerResearcherId,
    string Title,
    string? ShortDescription,
    ResearchDiscipline ResearchDiscipline,
    ResearchMode ResearchMode,
    WorkspaceStatus Status,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    DateTime? LastOpenedUtc,
    DateTime? ArchivedUtc,
    string StorageDirectoryPath,
    long StorageBytes,
    ResearchDocumentType DocumentType = ResearchDocumentType.FinalYearProjectReport);

public sealed record WorkspaceDirectoryCleanupResult(
    bool Succeeded,
    int RemainingLockedFiles,
    string? ErrorMessage);

public sealed record WorkspaceDeletionResult(
    bool Succeeded,
    bool DatabaseRecordDeleted,
    bool FilesPreservedByUser,
    bool FilesDeletedCompletely,
    int RemainingLockedFiles,
    string? ErrorMessage,
    string? DiagnosticReferenceId = null);

/// <summary>
/// Actual counts of workspace-owned records and storage displayed in the deletion confirmation dialog.
/// </summary>
public sealed record WorkspaceDeletionImpactDto(
    Guid WorkspaceId,
    string WorkspaceTitle,
    int DocumentSectionCount,
    int DocumentWordCount,
    int AcademicSourceCount,
    int QuestionnaireCount,
    int RespondentCount,
    int FigureCount,
    int TableCount,
    int VersionCount,
    long LocalStorageBytes,
    bool IsCloudSyncEnabled);

/// <summary>
/// Manages researcher-scoped workspace directories safely under <c>Workspaces\{ResearcherId}\{WorkspaceId}\</c>.
/// </summary>
public interface IWorkspaceStorageService
{
    IReadOnlyList<string> SubdirectoryNames { get; }

    string GetWorkspaceRootPath(Guid researcherId, Guid workspaceId);

    Task<string> EnsureWorkspaceDirectoriesAsync(Guid researcherId, Guid workspaceId, CancellationToken cancellationToken = default);

    Task<long> CalculateStorageBytesAsync(Guid researcherId, Guid workspaceId, CancellationToken cancellationToken = default);

    Task<WorkspaceDirectoryCleanupResult> DeleteWorkspaceDirectoryAsync(Guid researcherId, Guid workspaceId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Ownership-enforced workspace lifecycle service. Every operation derives the owner from
/// <see cref="SkiliteScholar.Application.Auth.ICurrentUserContext"/> and rejects unauthenticated or locked access.
/// </summary>
public interface IWorkspaceService
{
    Task<WorkspaceDto> CreateAsync(CreateWorkspaceRequest request, CancellationToken cancellationToken = default);

    Task<WorkspaceDto?> GetByIdAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WorkspaceDto>> ListAsync(WorkspaceQuery? query = null, CancellationToken cancellationToken = default);

    Task<WorkspaceDto> UpdateAsync(Guid workspaceId, UpdateWorkspaceRequest request, CancellationToken cancellationToken = default);

    Task<WorkspaceDto> OpenAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task CloseActiveAsync(CancellationToken cancellationToken = default);

    Task<WorkspaceDto> ArchiveAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<WorkspaceDto> RestoreAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<WorkspaceDeletionResult> DeletePermanentlyAsync(
        Guid workspaceId,
        string freshTotpCode,
        bool keepWorkspaceFiles = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Computes actual workspace dependency counts for the deletion confirmation dialog.
    /// </summary>
    Task<WorkspaceDeletionImpactDto?> GetDeletionImpactAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<WorkspaceDeletionImpactDto?>(null);

    Task SyncWorkspaceContextAsync(bool restoreLastOpened = false, CancellationToken cancellationToken = default);

    /// <summary>Centralized ownership guard for future research modules (Phases 3+).</summary>
    Task EnsureAuthorizedOwnerAsync(Guid workspaceId, CancellationToken cancellationToken = default);
}
