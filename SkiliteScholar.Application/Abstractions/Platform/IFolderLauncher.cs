namespace SkiliteScholar.Application.Abstractions.Platform;

/// <summary>
/// Opens local folders in the operating system file manager.
/// </summary>
public interface IFolderLauncher
{
    /// <summary>
    /// Opens <paramref name="path"/> in the file manager, creating it first if necessary.
    /// </summary>
    /// <returns><c>true</c> when the folder was opened.</returns>
    bool TryOpenFolder(string path, out string? errorMessage);
}
