using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiliteScholar.Application.Writer;

namespace SkiliteScholar.Desktop.Controls;

/// <summary>
/// Safe, bidirectional serializer between WPF FlowDocument and provider-independent StructuredSectionContent (JSON v1).
/// Never uses XamlReader.Parse on untrusted XAML.
/// </summary>
public static class FlowDocumentStructuredSerializer
{
    public static FlowDocument ToFlowDocument(
        StructuredSectionContent? content,
        DocumentFormattingSettingsDto formatting,
        string? workspaceRootPath,
        Brush defaultForeground)
    {
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily(string.IsNullOrWhiteSpace(formatting.FontFamily) ? "Times New Roman" : formatting.FontFamily),
            FontSize = PtToDip(formatting.BodyFontSizePt > 0 ? formatting.BodyFontSizePt : 12.0),
            PagePadding = new Thickness(48, 42, 48, 42),
            TextAlignment = TextAlignment.Left,
            Foreground = defaultForeground
        };

        if (content is null || content.Blocks.Count == 0)
        {
            doc.Blocks.Add(CreateStyledParagraph(formatting, TextAlignment.Left, 0));
            return doc;
        }

        foreach (var block in content.Blocks)
        {
            switch (block.BlockType.ToLowerInvariant())
            {
                case "heading1":
                case "heading2":
                case "heading3":
                case "paragraph":
                    doc.Blocks.Add(BuildParagraph(block, formatting));
                    break;
                case "bullet_list":
                case "numbered_list":
                    doc.Blocks.Add(BuildList(block, formatting));
                    break;
                case "table":
                    doc.Blocks.Add(BuildTable(block, formatting));
                    break;
                case "image":
                    if (block.Image is not null)
                    {
                        doc.Blocks.Add(BuildImageBlock(block.Image, workspaceRootPath));
                    }
                    break;
                default:
                    doc.Blocks.Add(BuildParagraph(block, formatting));
                    break;
            }
        }

        if (doc.Blocks.Count == 0)
        {
            doc.Blocks.Add(CreateStyledParagraph(formatting, TextAlignment.Left, 0));
        }

        return doc;
    }

    public static (StructuredSectionContent Content, string PlainText) FromFlowDocument(FlowDocument doc)
    {
        var blocks = new List<StructuredBlock>();
        var plainSb = new StringBuilder();

        foreach (var block in doc.Blocks)
        {
            switch (block)
            {
                case Paragraph p:
                    var runs = ExtractRuns(p.Inlines);
                    var text = string.Concat(runs.Select(r => r.Text));
                    var blockType = DetectHeadingTag(p);
                    var lineSpacing = p.LineHeight > 0 && p.FontSize > 0
                        ? Math.Round(p.LineHeight / p.FontSize, 2)
                        : 1.5;

                    blocks.Add(new StructuredBlock(
                        blockType,
                        p.TextAlignment.ToString(),
                        Math.Clamp(lineSpacing, 1.0, 3.0),
                        DipToPt(p.Margin.Bottom),
                        DipToPt(p.Margin.Left),
                        Runs: runs));

                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        if (plainSb.Length > 0) plainSb.AppendLine().AppendLine();
                        plainSb.Append(text);
                    }
                    break;

                case List list:
                    var listType = list.MarkerStyle == TextMarkerStyle.Decimal ? "numbered_list" : "bullet_list";
                    var items = new List<IReadOnlyList<StructuredInlineRun>>();
                    foreach (var li in list.ListItems)
                    {
                        var itemRuns = new List<StructuredInlineRun>();
                        foreach (var b in li.Blocks.OfType<Paragraph>())
                        {
                            itemRuns.AddRange(ExtractRuns(b.Inlines));
                        }
                        items.Add(itemRuns);
                        var itemText = string.Concat(itemRuns.Select(r => r.Text));
                        if (!string.IsNullOrWhiteSpace(itemText))
                        {
                            if (plainSb.Length > 0) plainSb.AppendLine();
                            plainSb.Append("• ").Append(itemText);
                        }
                    }
                    blocks.Add(new StructuredBlock(listType, ListItems: items));
                    break;

                case Table table:
                    var rows = new List<StructuredTableRow>();
                    foreach (var rg in table.RowGroups)
                    {
                        foreach (var row in rg.Rows)
                        {
                            var cells = new List<string>();
                            foreach (var cell in row.Cells)
                            {
                                var cellText = new TextRange(cell.ContentStart, cell.ContentEnd).Text.Trim();
                                cells.Add(cellText);
                            }
                            rows.Add(new StructuredTableRow(cells));
                            if (cells.Any(c => !string.IsNullOrWhiteSpace(c)))
                            {
                                if (plainSb.Length > 0) plainSb.AppendLine();
                                plainSb.Append(string.Join(" | ", cells));
                            }
                        }
                    }
                    blocks.Add(new StructuredBlock("table", TableRows: rows));
                    break;

                case BlockUIContainer container when container.Tag is StructuredImageRef imgRef:
                    blocks.Add(new StructuredBlock("image", Image: imgRef));
                    break;
            }
        }

        return (new StructuredSectionContent(1, blocks), plainSb.ToString().Trim());
    }

    public static BlockUIContainer BuildImageBlock(StructuredImageRef imgRef, string? workspaceRootPath)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 8) };
        var fullPath = !string.IsNullOrWhiteSpace(workspaceRootPath)
            ? Path.Combine(workspaceRootPath, imgRef.RelativeWorkspacePath)
            : imgRef.RelativeWorkspacePath;

        if (File.Exists(fullPath))
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(fullPath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();

            panel.Children.Add(new Image
            {
                Source = bmp,
                MaxWidth = imgRef.WidthPx > 0 ? imgRef.WidthPx : 460,
                MaxHeight = imgRef.HeightPx > 0 ? imgRef.HeightPx : 320,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left
            });
        }

        if (!string.IsNullOrWhiteSpace(imgRef.AltText))
        {
            panel.Children.Add(new TextBlock
            {
                Text = imgRef.AltText,
                FontStyle = FontStyles.Italic,
                FontSize = 11,
                Foreground = Brushes.Gray,
                Margin = new Thickness(0, 4, 0, 0)
            });
        }

        return new BlockUIContainer(panel) { Tag = imgRef };
    }

    private static Paragraph BuildParagraph(StructuredBlock block, DocumentFormattingSettingsDto fmt)
    {
        var align = Enum.TryParse<TextAlignment>(block.Alignment, true, out var parsed) ? parsed : TextAlignment.Left;
        var p = CreateStyledParagraph(fmt, align, block.LeftIndentPt);
        p.Tag = block.BlockType;

        if (block.SpaceAfterPt >= 0)
        {
            p.Margin = new Thickness(PtToDip(block.LeftIndentPt), 0, 0, PtToDip(block.SpaceAfterPt));
        }

        var (headingSizePt, isBold) = block.BlockType.ToLowerInvariant() switch
        {
            "heading1" => (Math.Max(16.0, fmt.BodyFontSizePt + 4), true),
            "heading2" => (Math.Max(14.0, fmt.BodyFontSizePt + 2), true),
            "heading3" => (Math.Max(12.5, fmt.BodyFontSizePt + 0.5), true),
            _ => (fmt.BodyFontSizePt > 0 ? fmt.BodyFontSizePt : 12.0, false)
        };

        p.FontSize = PtToDip(headingSizePt);
        if (isBold) p.FontWeight = FontWeights.Bold;
        if (block.LineSpacing is >= 1.0 and <= 3.0)
        {
            p.LineHeight = p.FontSize * block.LineSpacing;
        }

        if (block.Runs is { Count: > 0 })
        {
            foreach (var r in block.Runs)
            {
                p.Inlines.Add(BuildRun(r));
            }
        }

        return p;
    }

    private static List BuildList(StructuredBlock block, DocumentFormattingSettingsDto fmt)
    {
        var list = new List
        {
            MarkerStyle = block.BlockType == "numbered_list" ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
            Margin = new Thickness(20, 4, 0, 8)
        };

        if (block.ListItems is not null)
        {
            foreach (var itemRuns in block.ListItems)
            {
                var p = CreateStyledParagraph(fmt, TextAlignment.Left, 0);
                foreach (var r in itemRuns) p.Inlines.Add(BuildRun(r));
                list.ListItems.Add(new ListItem(p));
            }
        }

        return list;
    }

    private static Table BuildTable(StructuredBlock block, DocumentFormattingSettingsDto fmt)
    {
        var table = new Table
        {
            CellSpacing = 0,
            BorderBrush = new SolidColorBrush(Color.FromRgb(180, 192, 210)),
            BorderThickness = new Thickness(0.8),
            Margin = new Thickness(0, 8, 0, 10)
        };

        var group = new TableRowGroup();
        var rowIndex = 0;
        if (block.TableRows is not null)
        {
            foreach (var rowData in block.TableRows)
            {
                var row = new TableRow();
                if (rowIndex == 0)
                {
                    row.FontWeight = FontWeights.SemiBold;
                    row.Background = new SolidColorBrush(Color.FromArgb(30, 37, 99, 235));
                }

                foreach (var cellText in rowData.Cells)
                {
                    var p = CreateStyledParagraph(fmt, TextAlignment.Left, 0);
                    p.Margin = new Thickness(0);
                    p.Inlines.Add(new Run(cellText));
                    var cell = new TableCell(p)
                    {
                        BorderBrush = new SolidColorBrush(Color.FromRgb(180, 192, 210)),
                        BorderThickness = new Thickness(0.6),
                        Padding = new Thickness(8, 5, 8, 5)
                    };
                    row.Cells.Add(cell);
                }
                group.Rows.Add(row);
                rowIndex++;
            }
        }

        table.RowGroups.Add(group);
        return table;
    }

    private static Run BuildRun(StructuredInlineRun r)
    {
        var run = new Run(r.Text);
        if (r.Bold) run.FontWeight = FontWeights.Bold;
        if (r.Italic) run.FontStyle = FontStyles.Italic;
        if (r.Underline) run.TextDecorations = TextDecorations.Underline;
        if (!string.IsNullOrWhiteSpace(r.FontFamily)) run.FontFamily = new FontFamily(r.FontFamily);
        if (r.FontSizePt is > 6 and <= 72) run.FontSize = PtToDip(r.FontSizePt.Value);
        if (TryParseBrush(r.ForegroundHex) is { } fg) run.Foreground = fg;
        if (TryParseBrush(r.HighlightHex) is { } bg) run.Background = bg;

        if (r.CitationAnchorId.HasValue)
        {
            run.Tag = r.CitationAnchorId.Value;
            run.Foreground ??= new SolidColorBrush(Color.FromRgb(29, 78, 216));
            run.Background ??= new SolidColorBrush(Color.FromArgb(40, 37, 99, 235));
        }

        return run;
    }

    /// <summary>
    /// Updates live inline citation labels in-place inside a WPF FlowDocument when citation style,
    /// numbering, section order, or reference metadata changes, without touching unrelated prose.
    /// </summary>
    public static int RefreshCitationRunLabels(FlowDocument doc, IReadOnlyDictionary<Guid, string> labelByAnchorId)
    {
        var updated = 0;
        void WalkInlines(InlineCollection inlines)
        {
            foreach (var inline in inlines)
            {
                if (inline is Run run && run.Tag is Guid anchorId && labelByAnchorId.TryGetValue(anchorId, out var newLabel))
                {
                    if (!string.Equals(run.Text, newLabel, StringComparison.Ordinal))
                    {
                        run.Text = newLabel;
                        updated++;
                    }
                }
                else if (inline is Span span)
                {
                    WalkInlines(span.Inlines);
                }
            }
        }

        foreach (var block in doc.Blocks)
        {
            if (block is Paragraph p) WalkInlines(p.Inlines);
            else if (block is List list)
            {
                foreach (var li in list.ListItems)
                {
                    foreach (var pChild in li.Blocks.OfType<Paragraph>()) WalkInlines(pChild.Inlines);
                }
            }
        }

        return updated;
    }

    private static List<StructuredInlineRun> ExtractRuns(InlineCollection inlines)
    {
        var list = new List<StructuredInlineRun>();
        foreach (var inline in inlines)
        {
            ExtractInlineRecursive(inline, false, false, false, null, null, null, null, list);
        }
        return list;
    }

    private static void ExtractInlineRecursive(
        Inline inline, bool bold, bool italic, bool underline,
        string? fontFamily, double? fontSizePt, string? fgHex, string? bgHex,
        List<StructuredInlineRun> target)
    {
        var isBold = bold || inline.FontWeight == FontWeights.Bold || inline.FontWeight == FontWeights.SemiBold;
        var isItalic = italic || inline.FontStyle == FontStyles.Italic;
        var isUnder = underline || (inline.TextDecorations is not null && inline.TextDecorations.Contains(TextDecorations.Underline[0]));
        var ff = inline.ReadLocalValue(TextElement.FontFamilyProperty) != DependencyProperty.UnsetValue
            ? inline.FontFamily.Source
            : fontFamily;
        var fs = inline.ReadLocalValue(TextElement.FontSizeProperty) != DependencyProperty.UnsetValue
            ? Math.Round(DipToPt(inline.FontSize), 1)
            : fontSizePt;
        var fg = inline.ReadLocalValue(TextElement.ForegroundProperty) != DependencyProperty.UnsetValue && inline.Foreground is SolidColorBrush fgBrush
            ? fgBrush.Color.ToString()
            : fgHex;
        var bg = inline.ReadLocalValue(TextElement.BackgroundProperty) != DependencyProperty.UnsetValue && inline.Background is SolidColorBrush bgBrush
            ? bgBrush.Color.ToString()
            : bgHex;

        switch (inline)
        {
            case Run run when !string.IsNullOrEmpty(run.Text):
                Guid? anchorId = run.Tag is Guid g ? g : null;
                target.Add(new StructuredInlineRun(run.Text, isBold, isItalic, isUnder, ff, fs, fg, bg, anchorId));
                break;
            case LineBreak:
                target.Add(new StructuredInlineRun("\n", isBold, isItalic, isUnder, ff, fs, fg, bg));
                break;
            case Span span:
                foreach (var child in span.Inlines)
                {
                    ExtractInlineRecursive(child, isBold, isItalic, isUnder, ff, fs, fg, bg, target);
                }
                break;
        }
    }

    private static Paragraph CreateStyledParagraph(DocumentFormattingSettingsDto fmt, TextAlignment alignment, double leftIndentPt)
    {
        var bodyDip = PtToDip(fmt.BodyFontSizePt > 0 ? fmt.BodyFontSizePt : 12.0);
        return new Paragraph
        {
            TextAlignment = alignment,
            FontSize = bodyDip,
            LineHeight = bodyDip * (fmt.LineSpacing is >= 1.0 and <= 3.0 ? fmt.LineSpacing : 1.5),
            Margin = new Thickness(PtToDip(leftIndentPt), 0, 0, PtToDip(fmt.ParagraphSpacingAfterPt >= 0 ? fmt.ParagraphSpacingAfterPt : 6.0))
        };
    }

    private static string DetectHeadingTag(Paragraph p)
    {
        if (p.Tag is string s && s is "heading1" or "heading2" or "heading3" or "paragraph")
        {
            return s;
        }
        return "paragraph";
    }

    private static SolidColorBrush? TryParseBrush(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        try { return (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; }
        catch { return null; }
    }

    public static double PtToDip(double pt) => pt * 96.0 / 72.0;
    public static double DipToPt(double dip) => dip * 72.0 / 96.0;
}
