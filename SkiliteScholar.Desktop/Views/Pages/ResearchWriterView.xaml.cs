using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Desktop.Controls;
using SkiliteScholar.Desktop.ViewModels.Pages;
using SkiliteScholar.Domain.Writer;

namespace SkiliteScholar.Desktop.Views.Pages;

/// <summary>
/// Native WPF Word-like Research Writer view.
/// Handles rich-text formatting commands, safe structured JSON synchronization,
/// table &amp; validated image insertion, Find &amp; Replace, and independent paper appearance.
/// </summary>
public partial class ResearchWriterView : UserControl
{
    private ResearchWriterViewModel? _vm;
    private bool _suppressEditorTextChanged;
    private TextPointer? _lastFindPointer;

    public ResearchWriterView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null)
        {
            _vm.SectionContentLoaded -= OnSectionContentLoaded;
            _vm.FormattingChanged -= OnFormattingChanged;
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _vm.InsertFormattedTextRequested -= OnInsertFormattedTextRequested;
            _vm.InsertLiveCitationRunRequested -= OnInsertLiveCitationRunRequested;
            _vm.RefreshLiveCitationRunsRequested -= OnRefreshLiveCitationRunsRequested;
            _vm.RefreshLiveFigureReferencesRequested -= OnRefreshLiveFigureReferencesRequested;
            _vm.RefreshLiveTableReferencesRequested -= OnRefreshLiveTableReferencesRequested;
            _vm.RemoveLiveCitationRunRequested -= OnRemoveLiveCitationRunRequested;
        }

        _vm = e.NewValue as ResearchWriterViewModel;
        if (_vm is not null)
        {
            _vm.RegisterEditorContentProvider(CaptureEditorContent);
            _vm.RegisterSelectedTextProvider(() => EditorRichTextBox.Selection?.Text ?? string.Empty);
            _vm.SectionContentLoaded += OnSectionContentLoaded;
            _vm.FormattingChanged += OnFormattingChanged;
            _vm.PropertyChanged += OnViewModelPropertyChanged;
            _vm.InsertFormattedTextRequested += OnInsertFormattedTextRequested;
            _vm.InsertLiveCitationRunRequested += OnInsertLiveCitationRunRequested;
            _vm.RefreshLiveCitationRunsRequested += OnRefreshLiveCitationRunsRequested;
            _vm.RefreshLiveFigureReferencesRequested += OnRefreshLiveFigureReferencesRequested;
            _vm.RefreshLiveTableReferencesRequested += OnRefreshLiveTableReferencesRequested;
            _vm.RemoveLiveCitationRunRequested += OnRemoveLiveCitationRunRequested;
            ApplyPaperAppearance();
            ApplyZoom();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_vm is not null)
        {
            _vm.SectionContentLoaded -= OnSectionContentLoaded;
            _vm.FormattingChanged -= OnFormattingChanged;
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _vm.InsertFormattedTextRequested -= OnInsertFormattedTextRequested;
            _vm.InsertLiveCitationRunRequested -= OnInsertLiveCitationRunRequested;
            _vm.RefreshLiveCitationRunsRequested -= OnRefreshLiveCitationRunsRequested;
            _vm.RefreshLiveFigureReferencesRequested -= OnRefreshLiveFigureReferencesRequested;
            _vm.RefreshLiveTableReferencesRequested -= OnRefreshLiveTableReferencesRequested;
            _vm.RemoveLiveCitationRunRequested -= OnRemoveLiveCitationRunRequested;
        }
    }

    private void OnInsertLiveCitationRunRequested(object? sender, (Guid AnchorId, string FormattedLabel) item)
    {
        if (EditorRichTextBox?.Document is null) return;
        var paragraph = EditorRichTextBox.CaretPosition?.Paragraph ?? EditorRichTextBox.Document.Blocks.OfType<Paragraph>().LastOrDefault();
        if (paragraph is null)
        {
            paragraph = new Paragraph();
            EditorRichTextBox.Document.Blocks.Add(paragraph);
        }

        var insertion = EditorRichTextBox.CaretPosition?.GetInsertionPosition(LogicalDirection.Forward);
        var citeRun = insertion is null ? new Run(item.FormattedLabel) : new Run(item.FormattedLabel, insertion);
        citeRun.Foreground = new SolidColorBrush(Color.FromRgb(29, 78, 216));
        citeRun.Background = new SolidColorBrush(Color.FromArgb(40, 37, 99, 235));
        citeRun.Tag = item.AnchorId;
        if (insertion is null) paragraph.Inlines.Add(citeRun);
        EditorRichTextBox.Focus();
    }

    private void OnRemoveLiveCitationRunRequested(object? sender, Guid anchorId)
    {
        if (EditorRichTextBox?.Document is null) return;
        FlowDocumentStructuredSerializer.RemoveCitationAnchorRuns(EditorRichTextBox.Document, anchorId);
    }

    private void OnRefreshLiveCitationRunsRequested(object? sender, IReadOnlyDictionary<Guid, string> labelMap)
    {
        if (EditorRichTextBox?.Document is null) return;
        _suppressEditorTextChanged = true;
        try
        {
            FlowDocumentStructuredSerializer.RefreshCitationRunLabels(EditorRichTextBox.Document, labelMap);
        }
        finally
        {
            _suppressEditorTextChanged = false;
        }
    }

    private void OnRefreshLiveFigureReferencesRequested(object? sender, IReadOnlyDictionary<Guid, string> labels)
    {
        _suppressEditorTextChanged = true;
        try { FlowDocumentStructuredSerializer.RefreshFigureReferenceLabels(EditorRichTextBox.Document, labels); }
        finally { _suppressEditorTextChanged = false; }
    }

    private void OnRefreshLiveTableReferencesRequested(object? sender, IReadOnlyDictionary<Guid, string> labels)
    {
        _suppressEditorTextChanged = true;
        try { FlowDocumentStructuredSerializer.RefreshTableReferenceLabels(EditorRichTextBox.Document, labels); }
        finally { _suppressEditorTextChanged = false; }
    }

    private void OnInsertFormattedTextRequested(object? sender, string text)
    {
        if (string.IsNullOrEmpty(text) || EditorRichTextBox is null) return;
        var pos = EditorRichTextBox.CaretPosition ?? EditorRichTextBox.Document.ContentEnd;
        pos.InsertTextInRun(text);
        EditorRichTextBox.Focus();
    }

    private (StructuredSectionContent Content, string PlainText) CaptureEditorContent()
    {
        var doc = EditorRichTextBox.Document ?? new FlowDocument();
        return FlowDocumentStructuredSerializer.FromFlowDocument(doc);
    }

    private void OnSectionContentLoaded(object? sender, ResearchDocumentSectionDetailDto detail)
    {
        _suppressEditorTextChanged = true;
        try
        {
            var formatting = _vm?.CurrentFormatting ?? DocumentFormattingSettingsDto.Default;
            var doc = FlowDocumentStructuredSerializer.ToFlowDocument(detail.Content, formatting, _vm?.WorkspaceRootPath, EditorRichTextBox.Foreground);
            EditorRichTextBox.Document = doc;
            _lastFindPointer = null;
            ApplyPaperAppearance();
        }
        finally
        {
            _suppressEditorTextChanged = false;
        }
    }

    private void OnFormattingChanged(object? sender, DocumentFormattingSettingsDto formatting)
    {
        ApplyPaperAppearance();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ResearchWriterViewModel.ZoomPercent))
        {
            ApplyZoom();
        }
        else if (e.PropertyName == nameof(ResearchWriterViewModel.IsLightPaperMode))
        {
            ApplyPaperAppearance();
        }
    }

    private void ApplyZoom()
    {
        if (_vm is null) return;
        var factor = Math.Clamp(_vm.ZoomPercent / 100.0, 0.75, 2.0);
        PaperScaleTransform.ScaleX = factor;
        PaperScaleTransform.ScaleY = factor;
    }

    private void ApplyPaperAppearance()
    {
        if (_vm is null) return;
        if (_vm.IsLightPaperMode)
        {
            PaperSurfaceBorder.Background = Brushes.White;
            PaperSectionHeadingText.Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42));
            EditorRichTextBox.Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42));
            EditorRichTextBox.CaretBrush = new SolidColorBrush(Color.FromRgb(37, 99, 235));
            if (EditorRichTextBox.Document is not null)
            {
                EditorRichTextBox.Document.Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42));
            }
        }
        else
        {
            PaperSurfaceBorder.SetResourceReference(Border.BackgroundProperty, "Brush.Surface");
            PaperSectionHeadingText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Primary");
            EditorRichTextBox.SetResourceReference(Control.ForegroundProperty, "Brush.Text.Primary");
            EditorRichTextBox.SetResourceReference(RichTextBox.CaretBrushProperty, "Brush.Accent");
            if (EditorRichTextBox.Document is not null && TryFindResource("Brush.Text.Primary") is Brush fg)
            {
                EditorRichTextBox.Document.Foreground = fg;
            }
        }
    }

    private void OnEditorTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEditorTextChanged || _vm is null || _vm.IsReadOnly) return;
        var (_, plain) = FlowDocumentStructuredSerializer.FromFlowDocument(EditorRichTextBox.Document);
        var words = CountWords(plain);
        _vm.NotifyEditorContentModified(words, plain.Length);
    }

    private async void OnOutlineSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_vm is null || e.NewValue is not WriterOutlineNodeViewModel node) return;
        await _vm.SelectOutlineSectionCommand.ExecuteAsync(node);
    }

    private async void OnSectionStatusSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_vm is null || !IsLoaded) return;
        if (sender is ComboBox cb && cb.SelectedItem is SectionCompletionStatus status)
        {
            await _vm.UpdateSelectedSectionStatusCommand.ExecuteAsync(status);
        }
    }

    // ---- Rich-Text Formatting Commands ----

    private void OnUndoClick(object sender, RoutedEventArgs e) { EditorRichTextBox.Undo(); EditorRichTextBox.Focus(); }
    private void OnRedoClick(object sender, RoutedEventArgs e) { EditorRichTextBox.Redo(); EditorRichTextBox.Focus(); }
    private void OnCutClick(object sender, RoutedEventArgs e) { EditorRichTextBox.Cut(); EditorRichTextBox.Focus(); }
    private void OnCopyClick(object sender, RoutedEventArgs e) { EditorRichTextBox.Copy(); EditorRichTextBox.Focus(); }
    private void OnPasteClick(object sender, RoutedEventArgs e) { EditorRichTextBox.Paste(); EditorRichTextBox.Focus(); }

    private void OnBoldClick(object sender, RoutedEventArgs e)
    {
        EditingCommands.ToggleBold.Execute(null, EditorRichTextBox);
        EditorRichTextBox.Focus();
    }

    private void OnItalicClick(object sender, RoutedEventArgs e)
    {
        EditingCommands.ToggleItalic.Execute(null, EditorRichTextBox);
        EditorRichTextBox.Focus();
    }

    private void OnUnderlineClick(object sender, RoutedEventArgs e)
    {
        EditingCommands.ToggleUnderline.Execute(null, EditorRichTextBox);
        EditorRichTextBox.Focus();
    }

    private void OnAlignLeftClick(object sender, RoutedEventArgs e)
    {
        EditingCommands.AlignLeft.Execute(null, EditorRichTextBox);
        EditorRichTextBox.Focus();
    }

    private void OnAlignCenterClick(object sender, RoutedEventArgs e)
    {
        EditingCommands.AlignCenter.Execute(null, EditorRichTextBox);
        EditorRichTextBox.Focus();
    }

    private void OnAlignRightClick(object sender, RoutedEventArgs e)
    {
        EditingCommands.AlignRight.Execute(null, EditorRichTextBox);
        EditorRichTextBox.Focus();
    }

    private void OnAlignJustifyClick(object sender, RoutedEventArgs e)
    {
        EditingCommands.AlignJustify.Execute(null, EditorRichTextBox);
        EditorRichTextBox.Focus();
    }

    private void OnBulletListClick(object sender, RoutedEventArgs e)
    {
        EditingCommands.ToggleBullets.Execute(null, EditorRichTextBox);
        EditorRichTextBox.Focus();
    }

    private void OnNumberedListClick(object sender, RoutedEventArgs e)
    {
        EditingCommands.ToggleNumbering.Execute(null, EditorRichTextBox);
        EditorRichTextBox.Focus();
    }

    private void OnIncreaseIndentClick(object sender, RoutedEventArgs e)
    {
        EditingCommands.IncreaseIndentation.Execute(null, EditorRichTextBox);
        EditorRichTextBox.Focus();
    }

    private void OnDecreaseIndentClick(object sender, RoutedEventArgs e)
    {
        EditingCommands.DecreaseIndentation.Execute(null, EditorRichTextBox);
        EditorRichTextBox.Focus();
    }

    private void OnHeadingStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || EditorRichTextBox is null) return;
        if (HeadingStyleCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;

        var paragraph = EditorRichTextBox.CaretPosition?.Paragraph;
        if (paragraph is null) return;

        switch (tag)
        {
            case "h1":
                paragraph.Tag = "heading1";
                paragraph.FontSize = 24;
                paragraph.FontWeight = FontWeights.Bold;
                paragraph.Margin = new Thickness(0, 12, 0, 6);
                break;
            case "h2":
                paragraph.Tag = "heading2";
                paragraph.FontSize = 19;
                paragraph.FontWeight = FontWeights.Bold;
                paragraph.Margin = new Thickness(0, 10, 0, 4);
                break;
            case "h3":
                paragraph.Tag = "heading3";
                paragraph.FontSize = 16;
                paragraph.FontWeight = FontWeights.SemiBold;
                paragraph.Margin = new Thickness(0, 8, 0, 4);
                break;
            default:
                paragraph.Tag = "paragraph";
                var baseSize = (_vm?.SelectedFontSize ?? 12.0) * (96.0 / 72.0);
                paragraph.FontSize = baseSize;
                paragraph.FontWeight = FontWeights.Normal;
                paragraph.Margin = new Thickness(0, 0, 0, 6);
                break;
        }
        EditorRichTextBox.Focus();
    }

    private void OnFontFamilyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || EditorRichTextBox is null || FontFamilyCombo.SelectedItem is not string family) return;
        var ff = new FontFamily(family);
        if (!EditorRichTextBox.Selection.IsEmpty)
        {
            EditorRichTextBox.Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, ff);
        }
        else if (EditorRichTextBox.Document is not null)
        {
            EditorRichTextBox.Document.FontFamily = ff;
        }
        EditorRichTextBox.Focus();
    }

    private void OnFontSizeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || EditorRichTextBox is null || FontSizeCombo.SelectedItem is not double pt) return;
        var dip = pt * (96.0 / 72.0);
        if (!EditorRichTextBox.Selection.IsEmpty)
        {
            EditorRichTextBox.Selection.ApplyPropertyValue(TextElement.FontSizeProperty, dip);
        }
        else if (EditorRichTextBox.Document is not null)
        {
            EditorRichTextBox.Document.FontSize = dip;
        }
        EditorRichTextBox.Focus();
    }

    private void OnLineSpacingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || EditorRichTextBox?.Document is null || LineSpacingCombo.SelectedItem is not double spacing) return;
        var dip = (_vm?.SelectedFontSize ?? 12.0) * (96.0 / 72.0);
        EditorRichTextBox.Document.LineHeight = dip * spacing;
        EditorRichTextBox.Focus();
    }

    private void OnTextColorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || EditorRichTextBox is null) return;
        if (TextColorCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string hex) return;
        if (string.IsNullOrWhiteSpace(hex))
        {
            EditorRichTextBox.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, EditorRichTextBox.Foreground);
        }
        else
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            EditorRichTextBox.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, brush);
        }
        EditorRichTextBox.Focus();
    }

    private void OnHighlightColorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || EditorRichTextBox is null) return;
        if (HighlightColorCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string hex) return;
        if (string.IsNullOrWhiteSpace(hex))
        {
            EditorRichTextBox.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, Brushes.Transparent);
        }
        else
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            EditorRichTextBox.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, brush);
        }
        EditorRichTextBox.Focus();
    }

    private void OnInsertTableClick(object sender, RoutedEventArgs e)
    {
        if (_vm is null || _vm.IsReadOnly || EditorRichTextBox.Document is null) return;

        var table = new Table
        {
            CellSpacing = 0,
            Margin = new Thickness(0, 8, 0, 12),
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1)
        };
        for (var c = 0; c < 3; c++) table.Columns.Add(new TableColumn());

        var group = new TableRowGroup();
        string[] headers = ["Column 1", "Column 2", "Column 3"];
        var headerRow = new TableRow { Background = new SolidColorBrush(Color.FromRgb(241, 245, 249)) };
        foreach (var h in headers)
        {
            headerRow.Cells.Add(new TableCell(new Paragraph(new Run(h) { FontWeight = FontWeights.SemiBold }))
            {
                BorderBrush = Brushes.LightGray,
                BorderThickness = new Thickness(0.5),
                Padding = new Thickness(6, 4, 6, 4)
            });
        }
        group.Rows.Add(headerRow);

        for (var r = 0; r < 2; r++)
        {
            var row = new TableRow();
            for (var c = 0; c < 3; c++)
            {
                row.Cells.Add(new TableCell(new Paragraph(new Run(string.Empty)))
                {
                    BorderBrush = Brushes.LightGray,
                    BorderThickness = new Thickness(0.5),
                    Padding = new Thickness(6, 4, 6, 4)
                });
            }
            group.Rows.Add(row);
        }

        table.RowGroups.Add(group);
        var currentBlock = EditorRichTextBox.CaretPosition?.Paragraph;
        if (currentBlock is not null)
        {
            EditorRichTextBox.Document.Blocks.InsertAfter(currentBlock, table);
            EditorRichTextBox.Document.Blocks.InsertAfter(table, new Paragraph());
        }
        else
        {
            EditorRichTextBox.Document.Blocks.Add(table);
            EditorRichTextBox.Document.Blocks.Add(new Paragraph());
        }

        EditorRichTextBox.Focus();
    }

    private int? TryGetHeadingBlockIndexAtCaret()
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
            ConvertHeadingMenuItem.IsEnabled = headingIdx.HasValue && _vm is not null && !_vm.IsReadOnly;
            ConvertHeadingMenuItem.Visibility = headingIdx.HasValue ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private async void OnConvertHeadingToSubsectionClick(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var headingIdx = TryGetHeadingBlockIndexAtCaret();
        if (headingIdx.HasValue)
        {
            await _vm.ConvertInternalHeadingAtBlockIndexAsync(headingIdx.Value);
        }
    }

    private async void OnInsertImageClick(object sender, RoutedEventArgs e)
    {
        if (_vm is null || _vm.IsReadOnly || EditorRichTextBox.Document is null) return;

        var dialog = new OpenFileDialog
        {
            Title = "Insert Local Image",
            Filter = "Supported Images (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp",
            Multiselect = false
        };
        if (dialog.ShowDialog() != true) return;

        var result = await _vm.ImportImageAsync(dialog.FileName);
        if (!result.Succeeded || string.IsNullOrWhiteSpace(result.FullFilePath) || !File.Exists(result.FullFilePath))
        {
            MessageBox.Show(result.ErrorMessage ?? "Could not import the selected image.", "Image Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.UriSource = new Uri(result.FullFilePath, UriKind.Absolute);
        bitmap.EndInit();
        bitmap.Freeze();

        var img = new Image
        {
            Source = bitmap,
            MaxWidth = 540,
            Stretch = Stretch.Uniform,
            Tag = new StructuredImageRef(result.RelativeWorkspacePath!, Path.GetFileNameWithoutExtension(dialog.FileName), 540)
        };

        var container = new BlockUIContainer(img) { Margin = new Thickness(0, 8, 0, 10) };
        var currentBlock = EditorRichTextBox.CaretPosition?.Paragraph;
        if (currentBlock is not null)
        {
            EditorRichTextBox.Document.Blocks.InsertAfter(currentBlock, container);
            EditorRichTextBox.Document.Blocks.InsertAfter(container, new Paragraph());
        }
        else
        {
            EditorRichTextBox.Document.Blocks.Add(container);
            EditorRichTextBox.Document.Blocks.Add(new Paragraph());
        }

        EditorRichTextBox.Focus();
    }

    // ---- Find & Replace ----

    private void OnFindNextClick(object sender, RoutedEventArgs e)
    {
        FindAndSelectNext(_vm?.FindQuery);
    }

    private void OnReplaceNextClick(object sender, RoutedEventArgs e)
    {
        if (_vm is null || _vm.IsReadOnly || string.IsNullOrEmpty(_vm.FindQuery)) return;
        if (!EditorRichTextBox.Selection.IsEmpty &&
            string.Equals(EditorRichTextBox.Selection.Text, _vm.FindQuery, StringComparison.OrdinalIgnoreCase) &&
            !(EditorRichTextBox.Selection.Start.Parent is Run selRun && selRun.Tag is Guid))
        {
            EditorRichTextBox.Selection.Text = _vm.ReplaceQuery ?? string.Empty;
        }
        FindAndSelectNext(_vm.FindQuery, wrapAround: true, skipCitationRuns: true);
    }

    private void OnReplaceAllClick(object sender, RoutedEventArgs e)
    {
        if (_vm is null || _vm.IsReadOnly || string.IsNullOrEmpty(_vm.FindQuery)) return;
        _lastFindPointer = EditorRichTextBox.Document.ContentStart;
        var guard = 0;
        while (guard++ < 500 && FindAndSelectNext(_vm.FindQuery, wrapAround: false, skipCitationRuns: true))
        {
            EditorRichTextBox.Selection.Text = _vm.ReplaceQuery ?? string.Empty;
        }
    }

    private bool FindAndSelectNext(string? query, bool wrapAround = true, bool skipCitationRuns = false)
    {
        if (string.IsNullOrEmpty(query) || EditorRichTextBox.Document is null) return false;

        var start = _lastFindPointer ?? EditorRichTextBox.Document.ContentStart;
        var found = FindFromPointer(start, query, skipCitationRuns);
        if (found is null && wrapAround)
        {
            found = FindFromPointer(EditorRichTextBox.Document.ContentStart, query, skipCitationRuns);
        }

        if (found is null) return false;

        EditorRichTextBox.Selection.Select(found.Value.Start, found.Value.End);
        _lastFindPointer = found.Value.End;
        EditorRichTextBox.Focus();
        return true;
    }

    private static (TextPointer Start, TextPointer End)? FindFromPointer(TextPointer start, string query, bool skipCitationRuns = false)
    {
        for (var p = start; p is not null; p = p.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (p.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.Text) continue;
            if (skipCitationRuns && p.Parent is Run r && r.Tag is Guid) continue;
            var runText = p.GetTextInRun(LogicalDirection.Forward);
            var idx = runText.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var matchStart = p.GetPositionAtOffset(idx);
                var matchEnd = matchStart?.GetPositionAtOffset(query.Length);
                if (matchStart is not null && matchEnd is not null)
                {
                    return (matchStart, matchEnd);
                }
            }
        }
        return null;
    }

    private static int CountWords(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        return text.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
    }
}
