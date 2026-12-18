namespace SkiliteScholar.Application.Settings;

/// <summary>
/// Curated font and layout choices offered on the Settings page. These are standard Windows fonts,
/// so documents remain portable between institutional computers.
/// </summary>
public static class FontCatalog
{
    public static IReadOnlyList<string> InterfaceFonts { get; } =
        ["Segoe UI", "Calibri", "Arial", "Verdana", "Tahoma"];

    public static IReadOnlyList<string> DocumentFonts { get; } =
        ["Times New Roman", "Cambria", "Calibri", "Arial", "Georgia"];

    public static IReadOnlyList<double> DocumentFontSizes { get; } = [10, 11, 12, 13, 14];

    public static IReadOnlyList<double> DocumentLineSpacings { get; } = [1.0, 1.15, 1.5, 2.0];
}
