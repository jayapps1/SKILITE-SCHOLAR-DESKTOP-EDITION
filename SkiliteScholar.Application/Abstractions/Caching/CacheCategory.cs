namespace SkiliteScholar.Application.Abstractions.Caching;

/// <summary>
/// Application-managed disk cache categories under <c>%LOCALAPPDATA%\SkiliteScholar\Cache</c>.
/// WebView2 storage is intentionally excluded so ordinary cache cleanup never removes active
/// WebView2 browser user data.
/// </summary>
public enum CacheCategory
{
    Documents = 0,
    Thumbnails = 1,
    Diagrams = 2,
    Previews = 3,
    Temporary = 4
}
