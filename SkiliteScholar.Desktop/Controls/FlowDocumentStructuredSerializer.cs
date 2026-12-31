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
    private sealed record FigureReferenceTag(Guid Id);
    private sealed record TableReferenceTag(Guid Id);
    public static void RefreshFigureReferenceLabels(FlowDocument document, IReadOnlyDictionary<Guid, string> labels)
        => RefreshObjectReferenceLabels(document, labels, null);
    public static void RefreshTableReferenceLabels(FlowDocument document, IReadOnlyDictionary<Guid, string> labels)
        => RefreshObjectReferenceLabels(document, null, labels);
    private static void RefreshObjectReferenceLabels(FlowDocument document, IReadOnlyDictionary<Guid, string>? figures,
        IReadOnlyDictionary<Guid, string>? tables)
    {
        var changes = new List<(Run Run, string Label)>();
        void Inlines(InlineCollection inlines)
        {
            foreach (var inline in inlines)
                if (inline is Run { Tag: FigureReferenceTag figure } run && figures is not null) changes.Add((run, figures.GetValueOrDefault(figure.Id, "[Missing figure]")));
                else if (inline is Run { Tag: TableReferenceTag table } tableRun && tables is not null) changes.Add((tableRun, tables.GetValueOrDefault(table.Id, "[Missing table]")));
                else if (inline is Span span) Inlines(span.Inlines);
        }
        void Blocks(BlockCollection blocks)
        {
            foreach (var block in blocks)
                if (block is Paragraph paragraph) Inlines(paragraph.Inlines);
                else if (block is List list) foreach (var item in list.ListItems) Blocks(item.Blocks);
                else if (block is Table table) foreach (var group in table.RowGroups) foreach (var row in group.Rows) foreach (var cell in row.Cells) Blocks(cell.Blocks);
                else if (block is Section section) Blocks(section.Blocks);
        }
        Blocks(document.Blocks);
        // WPF invalidates parent text enumerators when a Run changes. Collect first, then mutate.
        foreach (var change in changes) if (change.Run.Text != change.Label) change.Run.Text = change.Label;
    }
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
                        Runs: runs,
                        SpaceBeforePt: DipToPt(p.Margin.Top),
                        PageBreakBefore: p.BreakPageBefore));

                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        if (plainSb.Length > 0) plainSb.AppendLine().AppendLine();
                        plainSb.Append(text);
                    }
                    break;

                case List list:
                    var (listType, listStyle) = list.MarkerStyle switch
                    {
                        TextMarkerStyle.Decimal => ("numbered_list", "decimal"),
                        TextMarkerStyle.UpperRoman => ("numbered_list", "upper_roman"),
                        TextMarkerStyle.LowerRoman => ("numbered_list", "lower_roman"),
                        TextMarkerStyle.UpperLatin => ("numbered_list", "upper_alpha"),
                        TextMarkerStyle.LowerLatin => ("numbered_list", "lower_alpha"),
                        _ => ("bullet_list", "disc")
                    };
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
                    blocks.Add(new StructuredBlock(listType, ListItems: items, ListStyle: listStyle));
                    break;

                case Table table:
                    var rows = new List<StructuredTableRow>();
                    foreach (var rg in table.RowGroups)
                    {
                        foreach (var row in rg.Rows)
                        {
                            var cells = new List<string>();
                            var richCells = new List<IReadOnlyList<StructuredInlineRun>>();
                            foreach (var cell in row.Cells)
                            {
                                var cellText = new TextRange(cell.ContentStart, cell.ContentEnd).Text.Trim();
                                cells.Add(cellText);
                                var cellRuns = new List<StructuredInlineRun>();
                                foreach (var paragraph in cell.Blocks.OfType<Paragraph>())
                                {
                                    if (cellRuns.Count > 0) cellRuns.Add(new StructuredInlineRun("\n"));
                                    cellRuns.AddRange(ExtractRuns(paragraph.Inlines));
                                }
                                richCells.Add(cellRuns.Count > 0 ? cellRuns : [new StructuredInlineRun(cellText)]);
                            }
                            rows.Add(new StructuredTableRow(cells, richCells));
                            if (cells.Any(c => !string.IsNullOrWhiteSpace(c)))
                            {
                                if (plainSb.Length > 0) plainSb.AppendLine();
                                plainSb.Append(string.Join(" | ", cells));
                            }
                        }
                    }
                    blocks.Add(CaptureTable(table, rows, blocks));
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

        var topPt = block.SpaceBeforePt >= 0 ? block.SpaceBeforePt : 0.0;
        var bottomPt = block.SpaceAfterPt >= 0 ? block.SpaceAfterPt : fmt.ParagraphSpacingAfterPt;
        p.Margin = new Thickness(PtToDip(block.LeftIndentPt), PtToDip(topPt), 0, PtToDip(bottomPt));
        if (block.PageBreakBefore) p.BreakPageBefore = true;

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
        var markerStyle = (block.ListStyle?.ToLowerInvariant(), block.BlockType.ToLowerInvariant()) switch
        {
            ("upper_roman", _) => TextMarkerStyle.UpperRoman,
            ("lower_roman", _) => TextMarkerStyle.LowerRoman,
            ("upper_alpha", _) => TextMarkerStyle.UpperLatin,
            ("lower_alpha", _) => TextMarkerStyle.LowerLatin,
            ("decimal", _) => TextMarkerStyle.Decimal,
            (_, "numbered_list") => TextMarkerStyle.Decimal,
            _ => TextMarkerStyle.Disc
        };

        var list = new List
        {
            MarkerStyle = markerStyle,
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
            Tag = block,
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

                for (var cellIndex = 0; cellIndex < rowData.Cells.Count; cellIndex++)
                {
                    var p = CreateStyledParagraph(fmt, TextAlignment.Left, 0);
                    p.Margin = new Thickness(0);
                    foreach (var run in rowData.GetCellRuns(cellIndex)) p.Inlines.Add(BuildRun(run));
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
        if (r.Underline || r.Strikethrough)
        {
            var decs = new TextDecorationCollection();
            if (r.Underline) decs.Add(TextDecorations.Underline);
            if (r.Strikethrough) decs.Add(TextDecorations.Strikethrough);
            run.TextDecorations = decs;
        }
        if (r.Superscript)
        {
            run.BaselineAlignment = BaselineAlignment.Superscript;
            run.FontSize = PtToDip((r.FontSizePt ?? 12.0) * 0.78);
        }
        else if (r.Subscript)
        {
            run.BaselineAlignment = BaselineAlignment.Subscript;
            run.FontSize = PtToDip((r.FontSizePt ?? 12.0) * 0.78);
        }
        if (!string.IsNullOrWhiteSpace(r.FontFamily)) run.FontFamily = new FontFamily(r.FontFamily);
        if (!r.Superscript && !r.Subscript && r.FontSizePt is > 6 and <= 72) run.FontSize = PtToDip(r.FontSizePt.Value);
        if (TryParseBrush(r.ForegroundHex) is { } fg) run.Foreground = fg;
        if (TryParseBrush(r.HighlightHex) is { } bg) run.Background = bg;

        if (r.CitationAnchorId.HasValue)
        {
            run.Tag = r.CitationAnchorId.Value;
            run.Foreground ??= new SolidColorBrush(Color.FromRgb(29, 78, 216));
            run.Background ??= new SolidColorBrush(Color.FromArgb(40, 37, 99, 235));
        }
        else if (r.FigureAnchorId.HasValue) run.Tag = new FigureReferenceTag(r.FigureAnchorId.Value);
        else if (r.TableAnchorId.HasValue) run.Tag = new TableReferenceTag(r.TableAnchorId.Value);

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

    /// <summary>
    /// Removes all inline citation runs matching <paramref name="anchorId"/> from a live WPF FlowDocument
    /// so deleting a citation anchor from the side panel stays synchronized with the editor surface.
    /// </summary>
    public static int RemoveCitationAnchorRuns(FlowDocument doc, Guid anchorId)
    {
        var removed = 0;
        void WalkInlines(InlineCollection inlines)
        {
            var toRemove = new List<Inline>();
            foreach (var inline in inlines)
            {
                if (inline is Run run && run.Tag is Guid g && g == anchorId)
                {
                    toRemove.Add(inline);
                }
                else if (inline is Span span)
                {
                    WalkInlines(span.Inlines);
                }
            }
            foreach (var rem in toRemove)
            {
                inlines.Remove(rem);
                removed++;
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
        return removed;
    }

    /// <summary>
    /// Resolves the authoritative stable SectionId that owns <paramref name="targetBlock"/> inside an
    /// assembled Final Document FlowDocument by walking preceding <see cref="SectionBoundaryTag"/> headers.
    /// Returns null if the block is inside cover metadata, bibliography metadata, or outside any section.
    /// </summary>
    public static Guid? ResolveSectionIdForBlock(FlowDocument doc, Block? targetBlock)
    {
        if (doc is null || targetBlock is null) return null;

        // Walk up to the top-level Block owned directly by doc.Blocks (e.g. from a Paragraph inside a ListItem/TableCell)
        var topBlock = targetBlock;
        while (topBlock is not null && !ReferenceEquals(topBlock.Parent, doc))
        {
            topBlock = topBlock.Parent as Block ?? FindAncestorTopBlock(doc, topBlock);
            if (topBlock is null) break;
        }
        if (topBlock is null) return null;

        Guid? activeSectionId = null;
        foreach (var block in doc.Blocks)
        {
            if (block.Tag is SectionBoundaryTag boundary)
            {
                activeSectionId = boundary.SectionId;
                if (ReferenceEquals(block, topBlock)) return activeSectionId;
                continue;
            }

            if (block.Tag is string meta && (meta == "cover_meta" || meta == "bibliography_meta"))
            {
                if (meta == "bibliography_meta") activeSectionId = null;
                if (ReferenceEquals(block, topBlock)) return null;
                continue;
            }

            if (ReferenceEquals(block, topBlock))
            {
                return activeSectionId;
            }
        }

        return null;
    }

    /// <summary>
    /// Returns all distinct SectionIds spanned by a selection range in an assembled Final Document FlowDocument.
    /// If the returned list has more than 1 element, the selection crosses structural section boundaries.
    /// </summary>
    public static IReadOnlyList<Guid> GetSelectedSectionIds(FlowDocument doc, TextPointer? start, TextPointer? end)
    {
        if (doc is null || start is null || end is null) return [];

        var startBlock = FindOwningTopBlock(doc, start);
        var endBlock = FindOwningTopBlock(doc, end);
        if (startBlock is null && endBlock is null) return [];
        if (ReferenceEquals(startBlock, endBlock))
        {
            var single = ResolveSectionIdForBlock(doc, startBlock);
            return single.HasValue ? [single.Value] : [];
        }

        var result = new List<Guid>();
        var seen = new HashSet<Guid>();
        Guid? activeSectionId = null;
        var inRange = false;

        foreach (var block in doc.Blocks)
        {
            if (block.Tag is SectionBoundaryTag boundary)
            {
                activeSectionId = boundary.SectionId;
            }
            else if (block.Tag is string meta && meta == "bibliography_meta")
            {
                activeSectionId = null;
            }

            if (ReferenceEquals(block, startBlock)) inRange = true;

            if (inRange && activeSectionId.HasValue && seen.Add(activeSectionId.Value))
            {
                result.Add(activeSectionId.Value);
            }

            if (ReferenceEquals(block, endBlock)) break;
        }

        return result;
    }

    private static Block? FindOwningTopBlock(FlowDocument doc, TextPointer pointer)
    {
        DependencyObject? cur = pointer.Parent;
        while (cur is not null)
        {
            if (cur is Block b && ReferenceEquals(b.Parent, doc)) return b;
            cur = LogicalTreeHelper.GetParent(cur);
        }
        return null;
    }

    private static Block? FindAncestorTopBlock(FlowDocument doc, DependencyObject obj)
    {
        DependencyObject? cur = LogicalTreeHelper.GetParent(obj);
        while (cur is not null)
        {
            if (cur is Block b && ReferenceEquals(b.Parent, doc)) return b;
            cur = LogicalTreeHelper.GetParent(cur);
        }
        return null;
    }

    private static List<StructuredInlineRun> ExtractRuns(InlineCollection inlines)
    {
        var list = new List<StructuredInlineRun>();
        foreach (var inline in inlines)
        {
            ExtractInlineRecursive(inline, false, false, false, false, false, false, null, null, null, null, list);
        }
        return list;
    }

    private static void ExtractInlineRecursive(
        Inline inline, bool bold, bool italic, bool underline, bool strike, bool sup, bool sub,
        string? fontFamily, double? fontSizePt, string? fgHex, string? bgHex,
        List<StructuredInlineRun> target)
    {
        var isBold = bold || inline.FontWeight == FontWeights.Bold || inline.FontWeight == FontWeights.SemiBold;
        var isItalic = italic || inline.FontStyle == FontStyles.Italic;
        var isUnder = underline || (inline.TextDecorations is not null && inline.TextDecorations.Contains(TextDecorations.Underline[0]));
        var isStrike = strike || (inline.TextDecorations is not null && inline.TextDecorations.Contains(TextDecorations.Strikethrough[0]));
        var isSup = sup || inline.BaselineAlignment == BaselineAlignment.Superscript;
        var isSub = sub || inline.BaselineAlignment == BaselineAlignment.Subscript;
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
                target.Add(new StructuredInlineRun(run.Text, isBold, isItalic, isUnder, ff, fs, fg, bg, anchorId, isStrike, isSup, isSub,
                    FigureAnchorId: (run.Tag as FigureReferenceTag)?.Id,
                    TableAnchorId: (run.Tag as TableReferenceTag)?.Id));
                break;
            case LineBreak:
                target.Add(new StructuredInlineRun("\n", isBold, isItalic, isUnder, ff, fs, fg, bg, null, isStrike, isSup, isSub));
                break;
            case Span span:
                foreach (var child in span.Inlines)
                {
                    ExtractInlineRecursive(child, isBold, isItalic, isUnder, isStrike, isSup, isSub, ff, fs, fg, bg, target);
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

    internal static string DetectHeadingTag(Paragraph p)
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

    public sealed record AssembledSectionInput(
        Guid SectionId,
        string DisplayHeading,
        int NestingLevel,
        StructuredSectionContent Content);

    /// <summary>
    /// Builds a single continuous editable FlowDocument containing the Cover Page, Table of Contents,
    /// every active manuscript section (tagged with its stable SectionId for lossless reconciliation),
    /// and the compiled Bibliography.
    /// </summary>
    public static FlowDocument BuildAssembledFinalFlowDocument(
        string documentTitle,
        string? subtitle,
        string? institutionName,
        string? studentName,
        string? supervisorName,
        string? academicYear,
        IReadOnlyList<AssembledSectionInput> sections,
        IReadOnlyList<string> bibliographyEntries,
        DocumentFormattingSettingsDto formatting,
        string? workspaceRootPath,
        Brush defaultForeground)
    {
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily(string.IsNullOrWhiteSpace(formatting.FontFamily) ? "Times New Roman" : formatting.FontFamily),
            FontSize = PtToDip(formatting.BodyFontSizePt > 0 ? formatting.BodyFontSizePt : 12.0),
            PagePadding = new Thickness(64, 52, 56, 52),
            TextAlignment = TextAlignment.Left,
            Foreground = defaultForeground
        };

        // Cover Page block (tagged as non-section metadata header so reconciliation preserves section edits cleanly)
        if (!string.IsNullOrWhiteSpace(institutionName))
        {
            doc.Blocks.Add(new Paragraph(new Run(institutionName.ToUpperInvariant()))
            {
                Tag = "cover_meta",
                TextAlignment = TextAlignment.Center,
                FontWeight = FontWeights.Bold,
                FontSize = PtToDip(14),
                Margin = new Thickness(0, 12, 0, 8)
            });
        }

        doc.Blocks.Add(new Paragraph(new Run((documentTitle ?? "ACADEMIC RESEARCH PROJECT").ToUpperInvariant()))
        {
            Tag = "cover_meta",
            TextAlignment = TextAlignment.Center,
            FontWeight = FontWeights.Bold,
            FontSize = PtToDip(16),
            Margin = new Thickness(0, 18, 0, 14)
        });

        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            doc.Blocks.Add(new Paragraph(new Run(subtitle))
            {
                Tag = "cover_meta",
                TextAlignment = TextAlignment.Center,
                FontStyle = FontStyles.Italic,
                FontSize = PtToDip(11.5),
                Margin = new Thickness(0, 0, 0, 12)
            });
        }

        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(studentName)) metaParts.Add($"Author: {studentName}");
        if (!string.IsNullOrWhiteSpace(supervisorName)) metaParts.Add($"Supervisor: {supervisorName}");
        if (!string.IsNullOrWhiteSpace(academicYear)) metaParts.Add(academicYear);
        if (metaParts.Count > 0)
        {
            doc.Blocks.Add(new Paragraph(new Run(string.Join("   ·   ", metaParts)))
            {
                Tag = "cover_meta",
                TextAlignment = TextAlignment.Center,
                FontSize = PtToDip(11),
                Margin = new Thickness(0, 0, 0, 28)
            });
        }

        // Assembled editable sections (each section begins with a SectionMarker header tagged with its Guid SectionId)
        foreach (var sec in sections)
        {
            var headingSize = sec.NestingLevel switch
            {
                0 => Math.Max(15.0, formatting.BodyFontSizePt + 3.0),
                1 => Math.Max(13.5, formatting.BodyFontSizePt + 1.5),
                _ => Math.Max(12.5, formatting.BodyFontSizePt + 0.5)
            };

            doc.Blocks.Add(new Paragraph(new Run(sec.DisplayHeading))
            {
                Tag = new SectionBoundaryTag(sec.SectionId, sec.DisplayHeading),
                FontWeight = FontWeights.Bold,
                FontSize = PtToDip(headingSize),
                Margin = new Thickness(0, sec.NestingLevel == 0 ? 22 : 14, 0, 8),
                BorderBrush = new SolidColorBrush(Color.FromArgb(45, 100, 116, 139)),
                BorderThickness = sec.NestingLevel == 0 ? new Thickness(0, 0, 0, 1) : new Thickness(0),
                Padding = sec.NestingLevel == 0 ? new Thickness(0, 0, 0, 4) : new Thickness(0)
            });

            var secFlow = ToFlowDocument(sec.Content, formatting, workspaceRootPath, defaultForeground);
            foreach (var b in secFlow.Blocks.ToList())
            {
                secFlow.Blocks.Remove(b);
                doc.Blocks.Add(b);
            }
        }

        // References section (tagged as bibliography_meta so it is not merged into the last chapter on save)
        if (bibliographyEntries.Count > 0)
        {
            doc.Blocks.Add(new Paragraph(new Run("REFERENCES"))
            {
                Tag = "bibliography_meta",
                FontWeight = FontWeights.Bold,
                FontSize = PtToDip(14.5),
                Margin = new Thickness(0, 24, 0, 10)
            });

            foreach (var entry in bibliographyEntries)
            {
                doc.Blocks.Add(new Paragraph(new Run(entry))
                {
                    Tag = "bibliography_meta",
                    FontSize = PtToDip(11.5),
                    Margin = new Thickness(24, 0, 0, 6),
                    TextIndent = -24
                });
            }
        }

        return doc;
    }

    /// <summary>Replace generated bibliography metadata only; live section objects, IDs and pending edits remain intact.</summary>
    public static void RefreshBibliographyMetadata(FlowDocument document, IReadOnlyList<string> entries)
    {
        var existing = document.Blocks.Where(block => Equals(block.Tag, "bibliography_meta")).ToArray();
        if (existing.Length == 0 && !document.Blocks.Any(block => block.Tag is SectionBoundaryTag)) return;
        foreach (var block in existing) document.Blocks.Remove(block);
        if (entries.Count == 0) return;
        document.Blocks.Add(new Paragraph(new Run("REFERENCES"))
        {
            Tag = "bibliography_meta", FontWeight = FontWeights.Bold,
            FontSize = PtToDip(14.5), Margin = new Thickness(0, 24, 0, 10)
        });
        foreach (var entry in entries)
            document.Blocks.Add(new Paragraph(new Run(entry))
            {
                Tag = "bibliography_meta", FontSize = PtToDip(11.5),
                Margin = new Thickness(24, 0, 0, 6), TextIndent = -24
            });
    }

    public sealed record SectionBoundaryTag(Guid SectionId, string Heading);

    /// <summary>
    /// Reconciles an edited assembled Final Document FlowDocument back into per-section
    /// <see cref="StructuredSectionContent"/> payloads keyed by stable <see cref="Guid"/> SectionId.
    /// </summary>
    public static Dictionary<Guid, (StructuredSectionContent Content, string PlainText)> SplitAssembledFinalFlowDocumentBySection(FlowDocument doc)
    {
        var buckets = new Dictionary<Guid, List<Block>>();
        Guid? activeSectionId = null;

        foreach (var block in doc.Blocks)
        {
            if (block.Tag is SectionBoundaryTag boundary)
            {
                activeSectionId = boundary.SectionId;
                if (!buckets.ContainsKey(activeSectionId.Value))
                {
                    buckets[activeSectionId.Value] = [];
                }
                continue;
            }

            if (block.Tag is string meta && (meta == "cover_meta" || meta == "bibliography_meta"))
            {
                if (meta == "bibliography_meta") activeSectionId = null;
                continue;
            }

            if (activeSectionId.HasValue)
            {
                buckets[activeSectionId.Value].Add(block);
            }
        }

        var result = new Dictionary<Guid, (StructuredSectionContent Content, string PlainText)>(buckets.Count);
        foreach (var (secId, blocks) in buckets)
        {
            var temp = new FlowDocument();
            // Extract without mutating the live editor's FlowDocument!
            var extractedBlocks = new List<StructuredBlock>();
            var plainSb = new StringBuilder();
            foreach (var b in blocks)
            {
                ExtractSingleBlock(b, extractedBlocks, plainSb);
            }
            result[secId] = (new StructuredSectionContent(1, extractedBlocks), plainSb.ToString().Trim());
        }

        return result;
    }

    private static void ExtractSingleBlock(Block block, List<StructuredBlock> blocks, StringBuilder plainSb)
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
                    Runs: runs,
                    SpaceBeforePt: DipToPt(p.Margin.Top),
                    PageBreakBefore: p.BreakPageBefore));

                if (!string.IsNullOrWhiteSpace(text))
                {
                    if (plainSb.Length > 0) plainSb.AppendLine().AppendLine();
                    plainSb.Append(text);
                }
                break;

            case List list:
                var (listType, listStyle) = list.MarkerStyle switch
                {
                    TextMarkerStyle.Decimal => ("numbered_list", "decimal"),
                    TextMarkerStyle.UpperRoman => ("numbered_list", "upper_roman"),
                    TextMarkerStyle.LowerRoman => ("numbered_list", "lower_roman"),
                    TextMarkerStyle.UpperLatin => ("numbered_list", "upper_alpha"),
                    TextMarkerStyle.LowerLatin => ("numbered_list", "lower_alpha"),
                    _ => ("bullet_list", "disc")
                };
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
                blocks.Add(new StructuredBlock(listType, ListItems: items, ListStyle: listStyle));
                break;

            case Table table:
                var rows = new List<StructuredTableRow>();
                foreach (var rg in table.RowGroups)
                {
                    foreach (var row in rg.Rows)
                    {
                        var cells = new List<string>();
                            var richCells = new List<IReadOnlyList<StructuredInlineRun>>();
                        foreach (var cell in row.Cells)
                        {
                            var cellText = new TextRange(cell.ContentStart, cell.ContentEnd).Text.Trim();
                            cells.Add(cellText);
                                var cellRuns = new List<StructuredInlineRun>();
                                foreach (var paragraph in cell.Blocks.OfType<Paragraph>())
                                {
                                    if (cellRuns.Count > 0) cellRuns.Add(new StructuredInlineRun("\n"));
                                    cellRuns.AddRange(ExtractRuns(paragraph.Inlines));
                                }
                                richCells.Add(cellRuns.Count > 0 ? cellRuns : [new StructuredInlineRun(cellText)]);
                        }
                        rows.Add(new StructuredTableRow(cells, richCells));
                        if (cells.Any(c => !string.IsNullOrWhiteSpace(c)))
                        {
                            if (plainSb.Length > 0) plainSb.AppendLine();
                            plainSb.Append(string.Join(" | ", cells));
                        }
                    }
                }
                blocks.Add(CaptureTable(table, rows, blocks));
                break;

            case BlockUIContainer container when container.Tag is StructuredImageRef imgRef:
                blocks.Add(new StructuredBlock("image", Image: imgRef));
                break;
        }
    }

    private static StructuredBlock CaptureTable(Table table, IReadOnlyList<StructuredTableRow> rows,
        IReadOnlyList<StructuredBlock> precedingBlocks)
    {
        var captured = table.Tag is StructuredBlock metadata
            ? metadata with { TableRows = rows } : new StructuredBlock("table", TableRows: rows);
        if (!captured.TableAnchorId.HasValue || precedingBlocks.Any(block =>
                block.BlockType == "table" && block.TableAnchorId == captured.TableAnchorId))
            captured = captured with { TableAnchorId = Guid.NewGuid() };
        // Keep the assigned identity in the live editor so subsequent autosaves reuse it.
        table.Tag = captured;
        return captured;
    }

    public static double PtToDip(double pt) => pt * 96.0 / 72.0;
    public static double DipToPt(double dip) => dip * 72.0 / 96.0;
}
