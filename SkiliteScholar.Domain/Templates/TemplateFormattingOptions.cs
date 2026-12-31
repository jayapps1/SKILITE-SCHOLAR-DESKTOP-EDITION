namespace SkiliteScholar.Domain.Templates;

/// <summary>
/// Editable institutional and document-level formatting preferences for a research template.
/// </summary>
public class TemplateFormattingOptions
{
    /// <summary>Optional versioned field provenance; imported sample typography is distinct from approved institutional instructions.</summary>
    public string? RequirementsJson { get; set; }
    public string FontFamily { get; set; } = "Times New Roman";

    public double BodyFontSizePt { get; set; } = 12.0;

    public double Heading1FontSizePt { get; set; } = 14.0;

    public double Heading2FontSizePt { get; set; } = 13.0;

    public double Heading3FontSizePt { get; set; } = 12.0;

    public double LineSpacing { get; set; } = 1.5;

    public double ParagraphSpacingAfterPt { get; set; } = 6.0;

    public TextAlignmentOption TextAlignment { get; set; } = TextAlignmentOption.Justified;

    public PageSizeOption PageSize { get; set; } = PageSizeOption.A4;

    public PageOrientationOption PageOrientation { get; set; } = PageOrientationOption.Portrait;

    public double MarginTopCm { get; set; } = 2.54;

    public double MarginBottomCm { get; set; } = 2.54;

    public double MarginLeftCm { get; set; } = 3.81; // 1.5 in binding margin

    public double MarginRightCm { get; set; } = 2.54;

    public bool EnableChapterNumbering { get; set; } = true;

    public bool EnableSectionNumbering { get; set; } = true;

    public CitationStyleOption CitationStyle { get; set; } = CitationStyleOption.Numbered;

    public bool NumberFiguresByChapter { get; set; } = true;

    public bool NumberTablesByChapter { get; set; } = true;

    public static TemplateFormattingOptions CreateDefault() => new();
}
