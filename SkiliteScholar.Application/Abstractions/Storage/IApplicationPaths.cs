namespace SkiliteScholar.Application.Abstractions.Storage;

/// <summary>
/// Resolves every local storage location used by the application.
/// All user data lives outside the source/installation directory so that rebuilding or
/// updating the application never removes research data.
/// </summary>
public interface IApplicationPaths
{
    /// <summary>Root data directory, e.g. <c>%LOCALAPPDATA%\SkiliteScholar</c>.</summary>
    string RootDirectory { get; }

    string DatabaseDirectory { get; }

    string ProfilesDirectory { get; }

    string WorkspacesDirectory { get; }

    string CacheDirectory { get; }

    string CacheDocumentsDirectory { get; }

    string CacheThumbnailsDirectory { get; }

    string CacheDiagramsDirectory { get; }

    string CachePreviewsDirectory { get; }

    string CacheTemporaryDirectory { get; }

    string CacheWebView2Directory { get; }

    string BackupsDirectory { get; }

    string LogsDirectory { get; }

    string SettingsDirectory { get; }

    /// <summary>Full path of the SQLite database file.</summary>
    string DatabaseFilePath { get; }

    /// <summary>All directories that must exist before the application can run.</summary>
    IReadOnlyList<string> RequiredDirectories { get; }

    string GetResearcherProfileDirectory(Guid researcherId);

    string GetResearcherAvatarDirectory(Guid researcherId);

    string GetResearcherCredentialsDirectory(Guid researcherId);

    string GetResearcherPreferencesDirectory(Guid researcherId);

    string GetResearcherWorkspacesDirectory(Guid researcherId);

    string GetWorkspaceDirectory(Guid researcherId, Guid workspaceId);
}
