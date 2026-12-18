namespace SkiliteScholar.Application.Abstractions.Storage;

/// <summary>
/// Creates the local application directory structure. The operation is idempotent and never
/// deletes or overwrites existing content.
/// </summary>
public interface IApplicationDirectoryInitializer
{
    DirectoryInitializationResult EnsureDirectories();
}

public sealed record DirectoryInitializationResult(
    IReadOnlyList<string> CreatedDirectories,
    IReadOnlyList<string> ExistingDirectories);
