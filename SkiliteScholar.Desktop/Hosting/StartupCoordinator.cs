using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Persistence;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.Settings;
using SkiliteScholar.Desktop.Services;

namespace SkiliteScholar.Desktop.Hosting;

/// <summary>
/// Runs the ordered, repeatable startup sequence: directories → database → preferences → theme.
/// </summary>
public sealed class StartupCoordinator(
    IApplicationDirectoryInitializer directoryInitializer,
    IDatabaseInitializer databaseInitializer,
    ISettingsService settingsService,
    IThemeService themeService,
    StartupState startupState,
    TimeProvider timeProvider,
    ILogger<StartupCoordinator> logger)
{
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        startupState.StartedAt = timeProvider.GetLocalNow();

        var directories = directoryInitializer.EnsureDirectories();
        logger.LogInformation(
            "Application directories ready ({Created} created, {Existing} existing)",
            directories.CreatedDirectories.Count,
            directories.ExistingDirectories.Count);

        startupState.Database = await databaseInitializer.InitializeAsync(cancellationToken);

        var preferences = await settingsService.LoadAsync(cancellationToken);
        themeService.Initialize(preferences);
    }
}
