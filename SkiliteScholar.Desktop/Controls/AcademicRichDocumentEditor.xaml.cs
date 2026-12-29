using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using SkiliteScholar.Application.Writer;

namespace SkiliteScholar.Desktop.Controls;

/// <summary>
/// Shared professional native WPF academic rich-text document editor serving BOTH:
/// - Structure &amp; Section Editor (single active section editing)
/// - Final Document Editor (complete assembled academic document editing)
/// Preserves structured formatting, stable CitationAnchorId runs, tables, figures,
/// institutional margins, accurate horizontal ruler, and Find &amp; Replace.
/// </summary>
public partial class AcademicRichDocumentEditor : UserControl
{
    private bool _suppressTextChanged;
    private double _zoom = 1.0;
    private double _marginLeftInches = 1.25;
    private double _marginRightInches = 1.0;
    private double _marginTopInches = 1.0;
    private double _marginBottomInches = 1.0;
    private double _pageWidthDip = 794.0; // A4 (210mm @ 96 DPI)
    private DocumentFormattingSettingsDto _formatting = DocumentFormattingSettingsDto.Default;
    private TextPointer? _lastFindPointer;

    public event EventHandler? SaveRequested;
    public event EventHandler? InsertCitationRequested;
    public event EventHandler? InsertFigureRequested;
    public event EventHandler? ContentModified;
    public event EventHandler<bool>? FocusModeToggled;
    public event EventHandler<int>? ConvertHeadingToSubsectionRequested;

    public int? TryGetHeadingBlockIndexAtCaret()
    {
        var para = EditorRichTextBox.CaretPosition?.Paragraph;
        if (para is null || EditorRichTextBox.Document is null) return null;
        var tag = FlowDocumentStructuredSerializer.DetectHeadingTag(para);
        if (tag is not ("heading1" or "heading2" or "heading3")) return null;

        var idx = 0;
        foreach (var blk in EditorRichTextBox.Document.Blocks)
        {
            if (ReferenceEquals(blk, para)) return idx;
            idx++;
        }
        return null;
    }

    private void OnEditorContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (ConvertHeadingMenuItem is not null)
        {
            var headingIdx = TryGetHeadingBlockIndexAtCaret();
            ConvertHeadingMenuItem.IsEnabled = headingIdx.HasValue;
            ConvertHeadingMenuItem.Visibility = headingIdx.HasValue ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnConvertHeadingToSubsectionClick(object sender, RoutedEventArgs e)
    {
        var headingIdx = TryGetHeadingBlockIndexAtCaret();
        if (headingIdx.HasValue)
        {
            ConvertHeadingToSubsectionRequested?.Invoke(this, headingIdx.Value);
        }
    }

    private bool _isFocusMode;

    public AcademicRichDocumentEditor()
    {
        InitializeComponent();
        Loaded += (_, _) => RenderRuler();
    }

    public FlowDocument Document
    {
        get => EditorRichTextBox.Document;
        set
        {
            _suppressTextChanged = true;
            try
            {
                EditorRichTextBox.Document = value ?? new FlowDocument();
                ApplyInstitutionalPageMargins();
                _lastFindPointer = null;
            }
            finally
            {
                _suppressTextChanged = false;
            }
        }
    }

    public void SetSaveStatus(string statusText)
    {
        SaveStatusText.Text = statusText;
    }

    public void ConfigurePageLayout(
        DocumentFormattingSettingsDto formatting,
        double marginLeftInches = 1.25,
        double marginRightInches = 1.0,
        double marginTopInches = 1.0,
        double marginBottomInches = 1.0,
        double pageWidthDip = 794.0)
    {
        _formatting = formatting;
        _marginLeftInches = Math.Clamp(marginLeftInches, 0.4, 2.5);
        _marginRightInches = Math.Clamp(marginRightInches, 0.4, 2.5);
        _marginTopInches = Math.Clamp(marginTopInches, 0.4, 2.5);
        _marginBottomInches = Math.Clamp(marginBottomInches, 0.4, 2.5);
        _pageWidthDip = Math.Clamp(pageWidthDip, 640.0, 1120.0);

        PaperBorder.Width = _pageWidthDip;
        RulerCanvas.Width = _pageWidthDip;
        ApplyInstitutionalPageMargins();
        RenderRuler();
    }

    public void LoadStructuredSection(
        StructuredSectionContent content,
        DocumentFormattingSettingsDto formatting,
        string? workspaceRootPath)
    {
        _formatting = formatting;
        var doc = FlowDocumentStructuredSerializer.ToFlowDocument(
            content, formatting, workspaceRootPath, EditorRichTextBox.Foreground);
        Document = doc;
        SetSaveStatus("Saved");
    }

    public (StructuredSectionContent Content, string PlainText) CaptureStructuredSection()
    {
        return FlowDocumentStructuredSerializer.FromFlowDocument(EditorRichTextBox.Document);
    }

    public Dictionary<Guid, (StructuredSectionContent Content, string PlainText)> CaptureAssembledSectionsById()
    {
        return FlowDocumentStructuredSerializer.SplitAssembledFinalFlowDocumentBySection(EditorRichTextBox.Document);
    }

    /// <summary>
    /// Resolves the stable SectionId containing the current caret in an assembled Final Document.
    /// Returns null if the caret is outside any manuscript section (e.g., cover page or bibliography).
    /// </summary>
    public Guid? TryGetActiveSectionIdAtCaret()
    {
        if (EditorRichTextBox.Document is null) return null;
        var block = EditorRichTextBox.CaretPosition?.Paragraph as Block;
        return FlowDocumentStructuredSerializer.ResolveSectionIdForBlock(EditorRichTextBox.Document, block);
    }

    /// <summary>
    /// Returns all distinct SectionIds spanned by the current selection in an assembled Final Document.
    /// </summary>
    public IReadOnlyList<Guid> GetSelectedSectionIds()
    {
        if (EditorRichTextBox.Document is null || EditorRichTextBox.Selection is null) return [];
        return FlowDocumentStructuredSerializer.GetSelectedSectionIds(
            EditorRichTextBox.Document,
            EditorRichTextBox.Selection.Start,
            EditorRichTextBox.Selection.End);
    }

    public int RemoveCitationAnchorRuns(Guid anchorId)
    {
        if (EditorRichTextBox.Document is null) return 0;
        _suppressTextChanged = true;
        try
        {
            return FlowDocumentStructuredSerializer.RemoveCitationAnchorRuns(EditorRichTextBox.Document, anchorId);
        }
        finally
        {
            _suppressTextChanged = false;
        }
    }

    public void InsertLiveCitationRun(Guid anchorId, string formattedLabel)
    {
        var paragraph = EditorRichTextBox.CaretPosition?.Paragraph
            ?? EditorRichTextBox.Document.Blocks.OfType<Paragraph>().LastOrDefault();
        if (paragraph is null)
        {
            paragraph = new Paragraph();
            EditorRichTextBox.Document.Blocks.Add(paragraph);
        }

        var citeRun = new Run(formattedLabel)
        {
            Tag = anchorId,
            Foreground = new SolidColorBrush(Color.FromRgb(29, 78, 216)),
            Background = new SolidColorBrush(Color.FromArgb(40, 37, 99, 235))
        };
        paragraph.Inlines.Add(new Run(" "));
        paragraph.Inlines.Add(citeRun);
        EditorRichTextBox.Focus();
        SetSaveStatus("Unsaved edits");
        ContentModified?.Invoke(this, EventArgs.Empty);
    }

    public void RefreshCitationLabels(IReadOnlyDictionary<Guid, string> labelByAnchorId)
    {
        _suppressTextChanged = true;
        try
        {
            FlowDocumentStructuredSerializer.RefreshCitationRunLabels(EditorRichTextBox.Document, labelByAnchorId);
        }
        finally
        {
            _suppressTextChanged = false;
        }
    }

    public void RefreshBibliographyMetadata(IReadOnlyList<string> entries)
    {
        var wasSuppressed = _suppressTextChanged;
        _suppressTextChanged = true;
        try { FlowDocumentStructuredSerializer.RefreshBibliographyMetadata(EditorRichTextBox.Document, entries); }
        finally { _suppressTextChanged = wasSuppressed; }
    }

    private void ApplyInstitutionalPageMargins()
    {
        if (EditorRichTextBox.Document is null) return;
        EditorRichTextBox.Document.PagePadding = new Thickness(
            _marginLeftInches * 96.0,
            _marginTopInches * 96.0,
            _marginRightInches * 96.0,
            _marginBottomInches * 96.0);
        EditorRichTextBox.Document.PageWidth = _pageWidthDip;
    }

    private void RenderRuler()
    {
        RulerCanvas.Children.Clear();
        var leftPx = _marginLeftInches * 96.0;
        var rightPx = _marginRightInches * 96.0;
        var printableWidth = Math.Max(100.0, _pageWidthDip - leftPx - rightPx);

        var marginBrush = TryFindResource("Brush.Border") as Brush ?? Brushes.LightGray;
        var tickBrush = TryFindResource("Brush.Text.Secondary") as Brush ?? Brushes.Gray;
        var accentBrush = TryFindResource("Brush.Accent") as Brush ?? Brushes.SteelBlue;

        // Left shaded margin zone
        var leftZone = new Rectangle { Width = leftPx, Height = 22, Fill = marginBrush, Opacity = 0.35 };
        Canvas.SetLeft(leftZone, 0);
        RulerCanvas.Children.Add(leftZone);

        // Right shaded margin zone
        var rightZone = new Rectangle { Width = rightPx, Height = 22, Fill = marginBrush, Opacity = 0.35 };
        Canvas.SetLeft(rightZone, _pageWidthDip - rightPx);
        RulerCanvas.Children.Add(rightZone);

        // Margin boundary indicators
        var leftLine = new Line { X1 = leftPx, X2 = leftPx, Y1 = 0, Y2 = 22, Stroke = accentBrush, StrokeThickness = 1.5 };
        var rightLine = new Line { X1 = _pageWidthDip - rightPx, X2 = _pageWidthDip - rightPx, Y1 = 0, Y2 = 22, Stroke = accentBrush, StrokeThickness = 1.5 };
        RulerCanvas.Children.Add(leftLine);
        RulerCanvas.Children.Add(rightLine);

        // Accurate 1/4-inch tick marks & inch numbers across printable width
        var totalInches = (int)Math.Ceiling(_pageWidthDip / 96.0);
        for (var q = 0; q <= totalInches * 4; q++)
        {
            var x = q * 24.0;
            if (x > _pageWidthDip) break;
            var isWhole = q % 4 == 0;
            var isHalf = q % 2 == 0;
            var tickH = isWhole ? 10 : (isHalf ? 7 : 4);
            var tick = new Line
            {
                X1 = x,
                X2 = x,
                Y1 = 22 - tickH,
                Y2 = 22,
                Stroke = tickBrush,
                StrokeThickness = isWhole ? 1.0 : 0.6
            };
            RulerCanvas.Children.Add(tick);

            if (isWhole && q > 0)
            {
                var lbl = new TextBlock
                {
                    Text = $"{q / 4}\"",
                    FontSize = 9,
                    Foreground = tickBrush
                };
                Canvas.SetLeft(lbl, x - 5);
                Canvas.SetTop(lbl, 1);
                RulerCanvas.Children.Add(lbl);
            }
        }
    }

    private void OnEditorTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressTextChanged) return;
        SetSaveStatus("Unsaved edits");
        ContentModified?.Invoke(this, EventArgs.Empty);
    }

    private void OnUndoClick(object sender, RoutedEventArgs e) { EditorRichTextBox.Undo(); EditorRichTextBox.Focus(); }
    private void OnRedoClick(object sender, RoutedEventArgs e) { EditorRichTextBox.Redo(); EditorRichTextBox.Focus(); }
    private void OnSaveClick(object sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);

    private void OnBoldClick(object sender, RoutedEventArgs e) { EditingCommands.ToggleBold.Execute(null, EditorRichTextBox); EditorRichTextBox.Focus(); }
    private void OnItalicClick(object sender, RoutedEventArgs e) { EditingCommands.ToggleItalic.Execute(null, EditorRichTextBox); EditorRichTextBox.Focus(); }
    private void OnUnderlineClick(object sender, RoutedEventArgs e) { EditingCommands.ToggleUnderline.Execute(null, EditorRichTextBox); EditorRichTextBox.Focus(); }

    private void OnStrikethroughClick(object sender, RoutedEventArgs e)
    {
        var sel = EditorRichTextBox.Selection;
        if (sel is null) return;
        var current = sel.GetPropertyValue(Inline.TextDecorationsProperty) as TextDecorationCollection;
        var hasStrike = current is not null && current.Contains(TextDecorations.Strikethrough[0]);
        sel.ApplyPropertyValue(Inline.TextDecorationsProperty, hasStrike ? null : TextDecorations.Strikethrough);
        EditorRichTextBox.Focus();
    }

    private void OnSuperscriptClick(object sender, RoutedEventArgs e)
    {
        var sel = EditorRichTextBox.Selection;
        if (sel is null) return;
        var current = sel.GetPropertyValue(Inline.BaselineAlignmentProperty);
        var isSup = current is BaselineAlignment ba && ba == BaselineAlignment.Superscript;
        sel.ApplyPropertyValue(Inline.BaselineAlignmentProperty, isSup ? BaselineAlignment.Baseline : BaselineAlignment.Superscript);
        sel.ApplyPropertyValue(TextElement.FontSizeProperty, isSup ? FlowDocumentStructuredSerializer.PtToDip(_formatting.BodyFontSizePt) : FlowDocumentStructuredSerializer.PtToDip(_formatting.BodyFontSizePt * 0.78));
        EditorRichTextBox.Focus();
    }

    private void OnSubscriptClick(object sender, RoutedEventArgs e)
    {
        var sel = EditorRichTextBox.Selection;
        if (sel is null) return;
        var current = sel.GetPropertyValue(Inline.BaselineAlignmentProperty);
        var isSub = current is BaselineAlignment ba && ba == BaselineAlignment.Subscript;
        sel.ApplyPropertyValue(Inline.BaselineAlignmentProperty, isSub ? BaselineAlignment.Baseline : BaselineAlignment.Subscript);
        sel.ApplyPropertyValue(TextElement.FontSizeProperty, isSub ? FlowDocumentStructuredSerializer.PtToDip(_formatting.BodyFontSizePt) : FlowDocumentStructuredSerializer.PtToDip(_formatting.BodyFontSizePt * 0.78));
        EditorRichTextBox.Focus();
    }

    private void OnParagraphStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || StyleCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        var p = EditorRichTextBox.CaretPosition?.Paragraph;
        if (p is null) return;
        p.Tag = tag;
        var (pt, bold) = tag switch
        {
            "heading1" => (Math.Max(16.0, _formatting.BodyFontSizePt + 4), true),
            "heading2" => (Math.Max(14.0, _formatting.BodyFontSizePt + 2), true),
            "heading3" => (Math.Max(12.5, _formatting.BodyFontSizePt + 0.5), true),
            _ => (_formatting.BodyFontSizePt, false)
        };
        p.FontSize = FlowDocumentStructuredSerializer.PtToDip(pt);
        p.FontWeight = bold ? FontWeights.Bold : FontWeights.Normal;
        EditorRichTextBox.Focus();
    }

    private void OnFontFamilyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || FontFamilyCombo.SelectedItem is not ComboBoxItem item || item.Content is not string family) return;
        EditorRichTextBox.Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, new FontFamily(family));
        EditorRichTextBox.Focus();
    }

    private void OnFontSizeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || FontSizeCombo.SelectedItem is not ComboBoxItem item || !double.TryParse(item.Content?.ToString(), out var pt)) return;
        EditorRichTextBox.Selection.ApplyPropertyValue(TextElement.FontSizeProperty, FlowDocumentStructuredSerializer.PtToDip(pt));
        EditorRichTextBox.Focus();
    }

    private void OnTextColorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || TextColorCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        Brush brush = tag switch
        {
            "Navy" => new SolidColorBrush(Color.FromRgb(30, 58, 138)),
            "Crimson" => new SolidColorBrush(Color.FromRgb(185, 28, 28)),
            "Forest" => new SolidColorBrush(Color.FromRgb(21, 128, 61)),
            "Slate" => new SolidColorBrush(Color.FromRgb(71, 85, 105)),
            _ => new SolidColorBrush(Color.FromRgb(15, 23, 42))
        };
        EditorRichTextBox.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, brush);
        EditorRichTextBox.Focus();
    }

    private void OnHighlightChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || HighlightCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        Brush brush = tag switch
        {
            "Yellow" => new SolidColorBrush(Color.FromArgb(140, 254, 240, 138)),
            "Blue" => new SolidColorBrush(Color.FromArgb(120, 191, 219, 254)),
            "Green" => new SolidColorBrush(Color.FromArgb(120, 187, 247, 208)),
            _ => Brushes.Transparent
        };
        EditorRichTextBox.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, brush);
        EditorRichTextBox.Focus();
    }

    private void OnAlignLeftClick(object sender, RoutedEventArgs e) { EditingCommands.AlignLeft.Execute(null, EditorRichTextBox); EditorRichTextBox.Focus(); }
    private void OnAlignCenterClick(object sender, RoutedEventArgs e) { EditingCommands.AlignCenter.Execute(null, EditorRichTextBox); EditorRichTextBox.Focus(); }
    private void OnAlignRightClick(object sender, RoutedEventArgs e) { EditingCommands.AlignRight.Execute(null, EditorRichTextBox); EditorRichTextBox.Focus(); }
    private void OnAlignJustifyClick(object sender, RoutedEventArgs e) { EditingCommands.AlignJustify.Execute(null, EditorRichTextBox); EditorRichTextBox.Focus(); }

    private void OnBulletListClick(object sender, RoutedEventArgs e)
    {
        EditingCommands.ToggleBullets.Execute(null, EditorRichTextBox);
        EditorRichTextBox.Focus();
    }

    private void OnNumberedListStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || NumberedListCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string styleTag) return;
        var marker = styleTag switch
        {
            "upper_roman" => TextMarkerStyle.UpperRoman,
            "lower_roman" => TextMarkerStyle.LowerRoman,
            "upper_alpha" => TextMarkerStyle.UpperLatin,
            "lower_alpha" => TextMarkerStyle.LowerLatin,
            _ => TextMarkerStyle.Decimal
        };

        var list = FindAncestorList(EditorRichTextBox.CaretPosition?.Parent);
        if (list is null)
        {
            EditingCommands.ToggleNumbering.Execute(null, EditorRichTextBox);
            list = FindAncestorList(EditorRichTextBox.CaretPosition?.Parent);
        }
        if (list is not null)
        {
            list.MarkerStyle = marker;
        }
        EditorRichTextBox.Focus();
    }

    private static List? FindAncestorList(DependencyObject? obj)
    {
        while (obj is not null)
        {
            if (obj is List l) return l;
            obj = LogicalTreeHelper.GetParent(obj);
        }
        return null;
    }

    private void OnIncreaseIndentClick(object sender, RoutedEventArgs e)
    {
        var p = EditorRichTextBox.CaretPosition?.Paragraph;
        if (p is not null)
        {
            p.Margin = new Thickness(Math.Min(p.Margin.Left + 24, 192), p.Margin.Top, p.Margin.Right, p.Margin.Bottom);
        }
        EditorRichTextBox.Focus();
    }

    private void OnDecreaseIndentClick(object sender, RoutedEventArgs e)
    {
        var p = EditorRichTextBox.CaretPosition?.Paragraph;
        if (p is not null)
        {
            p.Margin = new Thickness(Math.Max(0, p.Margin.Left - 24), p.Margin.Top, p.Margin.Right, p.Margin.Bottom);
        }
        EditorRichTextBox.Focus();
    }

    private void OnLineSpacingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || LineSpacingCombo.SelectedItem is not ComboBoxItem item || !double.TryParse(item.Tag?.ToString(), out var mult)) return;
        var p = EditorRichTextBox.CaretPosition?.Paragraph;
        if (p is not null)
        {
            p.LineHeight = p.FontSize * mult;
        }
        EditorRichTextBox.Focus();
    }

    private void OnSpaceBeforeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || SpaceBeforeCombo.SelectedItem is not ComboBoxItem item || !double.TryParse(item.Tag?.ToString(), out var pt)) return;
        var p = EditorRichTextBox.CaretPosition?.Paragraph;
        if (p is not null)
        {
            p.Margin = new Thickness(p.Margin.Left, FlowDocumentStructuredSerializer.PtToDip(pt), p.Margin.Right, p.Margin.Bottom);
        }
        EditorRichTextBox.Focus();
    }

    private void OnSpaceAfterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || SpaceAfterCombo.SelectedItem is not ComboBoxItem item || !double.TryParse(item.Tag?.ToString(), out var pt)) return;
        var p = EditorRichTextBox.CaretPosition?.Paragraph;
        if (p is not null)
        {
            p.Margin = new Thickness(p.Margin.Left, p.Margin.Top, p.Margin.Right, FlowDocumentStructuredSerializer.PtToDip(pt));
        }
        EditorRichTextBox.Focus();
    }

    private void OnInsertTableClick(object sender, RoutedEventArgs e)
    {
        var table = new Table
        {
            CellSpacing = 0,
            BorderBrush = new SolidColorBrush(Color.FromRgb(180, 192, 210)),
            BorderThickness = new Thickness(0.8),
            Margin = new Thickness(0, 8, 0, 10)
        };
        var rg = new TableRowGroup();
        for (var r = 0; r < 3; r++)
        {
            var row = new TableRow();
            if (r == 0)
            {
                row.FontWeight = FontWeights.SemiBold;
                row.Background = new SolidColorBrush(Color.FromArgb(30, 37, 99, 235));
            }
            for (var c = 0; c < 3; c++)
            {
                var cellText = r == 0 ? $"Column {c + 1}" : string.Empty;
                row.Cells.Add(new TableCell(new Paragraph(new Run(cellText)) { Margin = new Thickness(0) })
                {
                    BorderBrush = new SolidColorBrush(Color.FromRgb(180, 192, 210)),
                    BorderThickness = new Thickness(0.6),
                    Padding = new Thickness(8, 5, 8, 5)
                });
            }
            rg.Rows.Add(row);
        }
        table.RowGroups.Add(rg);

        var curBlock = EditorRichTextBox.CaretPosition?.Paragraph;
        if (curBlock is not null && EditorRichTextBox.Document.Blocks.Contains(curBlock))
        {
            EditorRichTextBox.Document.Blocks.InsertAfter(curBlock, table);
        }
        else
        {
            EditorRichTextBox.Document.Blocks.Add(table);
        }
        EditorRichTextBox.Focus();
    }

    private void OnInsertFigureClick(object sender, RoutedEventArgs e) => InsertFigureRequested?.Invoke(this, EventArgs.Empty);
    private void OnInsertCitationClick(object sender, RoutedEventArgs e) => InsertCitationRequested?.Invoke(this, EventArgs.Empty);

    private void OnInsertPageBreakClick(object sender, RoutedEventArgs e)
    {
        var p = EditorRichTextBox.CaretPosition?.Paragraph;
        if (p is not null)
        {
            p.BreakPageBefore = !p.BreakPageBefore;
            SetSaveStatus(p.BreakPageBefore ? "Page break added (unsaved)" : "Page break removed (unsaved)");
        }
        EditorRichTextBox.Focus();
    }

    private void OnToggleFindBarClick(object sender, RoutedEventArgs e)
    {
        FindReplaceBar.Visibility = FindReplaceBar.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (FindReplaceBar.Visibility == Visibility.Visible) FindBox.Focus();
    }

    private void OnFindNextClick(object sender, RoutedEventArgs e)
    {
        var query = FindBox.Text;
        if (string.IsNullOrEmpty(query)) return;
        var start = _lastFindPointer ?? EditorRichTextBox.Document.ContentStart;
        var pos = FindTextRange(start, EditorRichTextBox.Document.ContentEnd, query);
        if (pos is null && _lastFindPointer is not null)
        {
            pos = FindTextRange(EditorRichTextBox.Document.ContentStart, EditorRichTextBox.Document.ContentEnd, query);
        }
        if (pos is not null)
        {
            EditorRichTextBox.Selection.Select(pos.Start, pos.End);
            _lastFindPointer = pos.End;
            EditorRichTextBox.Focus();
        }
    }

    private void OnReplaceAllClick(object sender, RoutedEventArgs e)
    {
        var query = FindBox.Text;
        if (string.IsNullOrEmpty(query)) return;
        var replacement = ReplaceBox.Text ?? string.Empty;
        var count = 0;
        var cursor = EditorRichTextBox.Document.ContentStart;
        while (true)
        {
            var found = FindTextRange(cursor, EditorRichTextBox.Document.ContentEnd, query, skipCitationRuns: true);
            if (found is null) break;
            found.Text = replacement;
            cursor = found.End;
            count++;
        }
        SetSaveStatus(count > 0 ? $"Replaced {count} match(es) (unsaved)" : "No matches found");
    }

    private static TextRange? FindTextRange(TextPointer start, TextPointer end, string query, bool skipCitationRuns = false)
    {
        var cur = start;
        while (cur is not null && cur.CompareTo(end) < 0)
        {
            if (cur.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                if (skipCitationRuns && cur.Parent is Run r && r.Tag is Guid)
                {
                    cur = cur.GetNextContextPosition(LogicalDirection.Forward);
                    continue;
                }
                var runText = cur.GetTextInRun(LogicalDirection.Forward);
                var idx = runText.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    var matchStart = cur.GetPositionAtOffset(idx);
                    var matchEnd = matchStart?.GetPositionAtOffset(query.Length);
                    if (matchStart is not null && matchEnd is not null)
                    {
                        return new TextRange(matchStart, matchEnd);
                    }
                }
            }
            cur = cur.GetNextContextPosition(LogicalDirection.Forward);
        }
        return null;
    }

    private void OnApplyTemplateStyleClick(object sender, RoutedEventArgs e)
    {
        var doc = EditorRichTextBox.Document;
        doc.FontFamily = new FontFamily(string.IsNullOrWhiteSpace(_formatting.FontFamily) ? "Times New Roman" : _formatting.FontFamily);
        var bodyDip = FlowDocumentStructuredSerializer.PtToDip(_formatting.BodyFontSizePt > 0 ? _formatting.BodyFontSizePt : 12.0);
        doc.FontSize = bodyDip;
        foreach (var p in doc.Blocks.OfType<Paragraph>())
        {
            if (p.Tag is "cover_meta" or "bibliography_meta" or FlowDocumentStructuredSerializer.SectionBoundaryTag) continue;
            p.FontFamily = doc.FontFamily;
            p.FontSize = bodyDip;
            p.LineHeight = bodyDip * (_formatting.LineSpacing is >= 1.0 and <= 3.0 ? _formatting.LineSpacing : 1.5);
        }
        SetSaveStatus("Template style applied (unsaved)");
        EditorRichTextBox.Focus();
    }

    private void OnZoomOutClick(object sender, RoutedEventArgs e) => SetZoom(_zoom - 0.1);
    private void OnZoomInClick(object sender, RoutedEventArgs e) => SetZoom(_zoom + 0.1);

    private void OnFitWidthClick(object sender, RoutedEventArgs e)
    {
        var avail = Math.Max(400.0, EditorScrollViewer.ActualWidth - 64.0);
        SetZoom(Math.Clamp(avail / _pageWidthDip, 0.65, 1.35));
    }

    private void SetZoom(double factor)
    {
        _zoom = Math.Clamp(Math.Round(factor, 2), 0.6, 1.75);
        EditorScaleTransform.ScaleX = _zoom;
        EditorScaleTransform.ScaleY = _zoom;
        ZoomLabel.Text = $"{(int)Math.Round(_zoom * 100)}%";
    }

    private void OnToggleFocusModeClick(object sender, RoutedEventArgs e)
    {
        _isFocusMode = !_isFocusMode;
        FocusModeButton.Content = _isFocusMode ? "Exit Focus" : "Focus";
        FocusModeToggled?.Invoke(this, _isFocusMode);
    }
}
