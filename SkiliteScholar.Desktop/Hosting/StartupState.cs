using SkiliteScholar.Application.Abstractions.Persistence;

namespace SkiliteScholar.Desktop.Hosting;

/// <summary>
/// Facts established during application startup, shown in the status bar.
/// </summary>
public sealed class StartupState
{
    public DatabaseInitializationResult? Database { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public bool IsDatabaseReady => Database is not null;
}
