using Serilog;
using Serilog.Events;
using SkiliteScholar.Application.Abstractions.Storage;

namespace SkiliteScholar.Infrastructure.Logging;

/// <summary>
/// Creates the application's Serilog logger, writing rolling files to the Logs directory.
/// </summary>
/// <remarks>
/// Entity Framework sensitive data logging is never enabled, and log statements must not include
/// passwords, API keys or document contents.
/// </remarks>
public static class SerilogConfiguration
{
    public const string LogFilePrefix = "skilite-scholar-";

    public static Serilog.Core.Logger CreateLogger(IApplicationPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Directory.CreateDirectory(paths.LogsDirectory);

        return new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .WriteTo.File(
                Path.Combine(paths.LogsDirectory, LogFilePrefix + ".log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                fileSizeLimitBytes: 10 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }
}
