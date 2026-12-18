using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Platform;

namespace SkiliteScholar.Infrastructure.Platform;

public sealed class FolderLauncher(ILogger<FolderLauncher> logger) : IFolderLauncher
{
    public bool TryOpenFolder(string path, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            errorMessage = "No folder was specified.";
            return false;
        }

        try
        {
            Directory.CreateDirectory(path);
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
                Verb = "open"
            });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            logger.LogWarning(ex, "Unable to open folder {Path}", path);
            errorMessage = "The folder could not be opened. Check that it exists and that you have permission to access it.";
            return false;
        }
    }
}
