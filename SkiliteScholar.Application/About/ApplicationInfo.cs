namespace SkiliteScholar.Application.About;

/// <summary>
/// Descriptive information about the running application build.
/// </summary>
public sealed record ApplicationInfo(
    string ProductName,
    string Edition,
    string Version,
    string RuntimeVersion,
    string OperatingSystem,
    string Architecture);
