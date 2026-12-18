using SkiliteScholar.Application.Abstractions.Storage;

namespace SkiliteScholar.Infrastructure.Storage;

/// <summary>
/// Default implementation of <see cref="IApplicationPaths"/>. The root is
/// <c>%LOCALAPPDATA%\SkiliteScholar</c> in production; tests pass an isolated temporary root.
/// </summary>
public sealed class ApplicationPaths : IApplicationPaths
{
    public const string ApplicationFolderName = "SkiliteScholar";
    public const string DatabaseFileName = "scholar.db";

    public ApplicationPaths(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            throw new ArgumentException("A root directory is required.", nameof(rootDirectory));
        }

        if (!Path.IsPathFullyQualified(rootDirectory))
        {
            throw new ArgumentException("The root directory must be an absolute path.", nameof(rootDirectory));
        }

        RootDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        DatabaseDirectory = Path.Combine(RootDirectory, "Database");
        ProfilesDirectory = Path.Combine(RootDirectory, "Profiles");
        WorkspacesDirectory = Path.Combine(RootDirectory, "Workspaces");
        CacheDirectory = Path.Combine(RootDirectory, "Cache");
        CacheDocumentsDirectory = Path.Combine(CacheDirectory, "Documents");
        CacheThumbnailsDirectory = Path.Combine(CacheDirectory, "Thumbnails");
        CacheDiagramsDirectory = Path.Combine(CacheDirectory, "Diagrams");
        CachePreviewsDirectory = Path.Combine(CacheDirectory, "Previews");
        CacheTemporaryDirectory = Path.Combine(CacheDirectory, "Temporary");
        CacheWebView2Directory = Path.Combine(CacheDirectory, "WebView2");
        BackupsDirectory = Path.Combine(RootDirectory, "Backups");
        LogsDirectory = Path.Combine(RootDirectory, "Logs");
        SettingsDirectory = Path.Combine(RootDirectory, "Settings");
        DatabaseFilePath = Path.Combine(DatabaseDirectory, DatabaseFileName);
        RequiredDirectories =
        [
            RootDirectory,
            DatabaseDirectory,
            ProfilesDirectory,
            WorkspacesDirectory,
            CacheDirectory,
            CacheDocumentsDirectory,
            CacheThumbnailsDirectory,
            CacheDiagramsDirectory,
            CachePreviewsDirectory,
            CacheTemporaryDirectory,
            CacheWebView2Directory,
            BackupsDirectory,
            LogsDirectory,
            SettingsDirectory
        ];
    }

    public string RootDirectory { get; }

    public string DatabaseDirectory { get; }

    public string ProfilesDirectory { get; }

    public string WorkspacesDirectory { get; }

    public string CacheDirectory { get; }

    public string CacheDocumentsDirectory { get; }

    public string CacheThumbnailsDirectory { get; }

    public string CacheDiagramsDirectory { get; }

    public string CachePreviewsDirectory { get; }

    public string CacheTemporaryDirectory { get; }

    public string CacheWebView2Directory { get; }

    public string BackupsDirectory { get; }

    public string LogsDirectory { get; }

    public string SettingsDirectory { get; }

    public string DatabaseFilePath { get; }

    public IReadOnlyList<string> RequiredDirectories { get; }

    public string GetResearcherProfileDirectory(Guid researcherId)
    {
        EnsureValidId(researcherId, nameof(researcherId));
        return Path.Combine(ProfilesDirectory, researcherId.ToString("N"));
    }

    public string GetResearcherAvatarDirectory(Guid researcherId) =>
        Path.Combine(GetResearcherProfileDirectory(researcherId), "Avatar");

    public string GetResearcherCredentialsDirectory(Guid researcherId) =>
        Path.Combine(GetResearcherProfileDirectory(researcherId), "Credentials");

    public string GetResearcherPreferencesDirectory(Guid researcherId) =>
        Path.Combine(GetResearcherProfileDirectory(researcherId), "Preferences");

    public string GetResearcherWorkspacesDirectory(Guid researcherId)
    {
        EnsureValidId(researcherId, nameof(researcherId));
        return Path.Combine(WorkspacesDirectory, researcherId.ToString("N"));
    }

    public string GetWorkspaceDirectory(Guid researcherId, Guid workspaceId)
    {
        EnsureValidId(workspaceId, nameof(workspaceId));
        return Path.Combine(GetResearcherWorkspacesDirectory(researcherId), workspaceId.ToString("N"));
    }

    private static void EnsureValidId(Guid id, string paramName)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Identifier must not be empty.", paramName);
        }
    }

    /// <summary>
    /// Resolves the per-user local application data root without hardcoding any user name.
    /// </summary>
    public static string GetDefaultRootDirectory()
    {
        var localAppData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);

        if (string.IsNullOrWhiteSpace(localAppData))
        {
            throw new InvalidOperationException("The local application data folder could not be resolved for the current user.");
        }

        return Path.Combine(localAppData, ApplicationFolderName);
    }

    public static ApplicationPaths CreateDefault() => new(GetDefaultRootDirectory());
}
