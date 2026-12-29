using System.Data;
using SkiliteScholar.Application.Writer;
using System.Windows;
using System.Windows.Controls;

namespace SkiliteScholar.Desktop.Views.Dialogs;

public sealed record AcademicTableEditResult(
    string Caption,
    string SourceAttribution,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    bool InsertCrossReferenceSentence,
    IReadOnlyList<StructuredTableRow>? StructuredRows = null);

/// <summary>
/// Researcher-facing modal grid editor for creating or editing arbitrary academic tables
/// (manual tables, AI-proposed tables, or linked DocumentTableAnchor tables) while preserving
/// stable table identity, citations inside cells, and multiline cell values.
/// </summary>
public partial class AcademicTableEditorDialog : Window
{
    private readonly DataTable _table = new();
    private readonly Dictionary<(DataRow Row, DataColumn Column), IReadOnlyList<StructuredInlineRun>> _richCells = [];
    private readonly Dictionary<DataColumn, IReadOnlyList<StructuredInlineRun>> _richHeaders = [];
    private readonly Func<AcademicTableEditResult, Task<bool>>? _persistAsync;

    public AcademicTableEditResult? Result { get; private set; }

    public AcademicTableEditorDialog(
        string dialogTitle,
        string initialCaption,
        string initialSource,
        IReadOnlyList<string> initialHeaders,
        IReadOnlyList<IReadOnlyList<string>> initialRows,
        bool showCrossReferenceOption = true,
        IReadOnlyList<StructuredTableRow>? structuredRows = null,
        Func<AcademicTableEditResult, Task<bool>>? persistAsync = null)
    {
        InitializeComponent();
        _persistAsync = persistAsync;
        DialogTitleText.Text = dialogTitle;
        CaptionTextBox.Text = initialCaption;
        SourceTextBox.Text = initialSource;
        InsertCrossRefCheckBox.Visibility = showCrossReferenceOption ? Visibility.Visible : Visibility.Collapsed;

        var headers = initialHeaders.Count > 0
            ? initialHeaders.Select((h, idx) => string.IsNullOrWhiteSpace(h) ? $"Column {idx + 1}" : h.Trim()).ToList()
            : ["Column 1", "Column 2", "Column 3"];

        // Ensure unique column names in DataTable while preserving visible headers
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in headers)
        {
            var unique = MakeUniqueColumnName(h, usedNames);
            _table.Columns.Add(unique, typeof(string));
        }

        if (structuredRows is { Count: > 0 })
            for (var c = 0; c < _table.Columns.Count && c < structuredRows[0].Cells.Count; c++)
                _richHeaders[_table.Columns[c]] = structuredRows[0].GetCellRuns(c);

        if (initialRows.Count == 0)
        {
            AddEmptyRow();
            AddEmptyRow();
        }
        else
        {
            var sourceRowIndex = 1;
            foreach (var r in initialRows)
            {
                var dr = _table.NewRow();
                for (var c = 0; c < _table.Columns.Count; c++)
                {
                    dr[c] = c < r.Count ? (r[c] ?? string.Empty) : string.Empty;
                    if (structuredRows is not null && sourceRowIndex < structuredRows.Count && c < structuredRows[sourceRowIndex].Cells.Count)
                        _richCells[(dr, _table.Columns[c])] = structuredRows[sourceRowIndex].GetCellRuns(c);
                }
                _table.Rows.Add(dr);
                sourceRowIndex++;
            }
        }

        RebindGrid();
    }

    private void RebindGrid()
    {
        TableDataGrid.ItemsSource = null;
        TableDataGrid.ItemsSource = _table.DefaultView;
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        ValidationSummaryText.Text =
            $"Preview: {_table.Columns.Count} column(s) × {_table.Rows.Count} data row(s). " +
            "Use Enter or double-click any cell to edit. Column consistency is enforced automatically on save.";
    }

    private void AddEmptyRow()
    {
        var dr = _table.NewRow();
        for (var c = 0; c < _table.Columns.Count; c++) dr[c] = string.Empty;
        _table.Rows.Add(dr);
    }

    private void OnAddRowClick(object sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        AddEmptyRow();
        UpdateSummary();
    }

    private void OnRemoveRowClick(object sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        if (_table.Rows.Count <= 1)
        {
            ValidationSummaryText.Text = "A table must contain at least one data row.";
            return;
        }
        var idx = TableDataGrid.SelectedIndex;
        if (idx < 0 || idx >= _table.Rows.Count) idx = _table.Rows.Count - 1;
        _table.Rows.RemoveAt(idx);
        UpdateSummary();
    }

    private void OnMoveRowUpClick(object sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        var idx = TableDataGrid.SelectedIndex;
        if (idx <= 0 || idx >= _table.Rows.Count) return;
        SwapRows(idx, idx - 1);
        TableDataGrid.SelectedIndex = idx - 1;
    }

    private void OnMoveRowDownClick(object sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        var idx = TableDataGrid.SelectedIndex;
        if (idx < 0 || idx >= _table.Rows.Count - 1) return;
        SwapRows(idx, idx + 1);
        TableDataGrid.SelectedIndex = idx + 1;
    }

    private void SwapRows(int a, int b)
    {
        for (var c = 0; c < _table.Columns.Count; c++)
        {
            var column = _table.Columns[c];
            var first = _richCells.GetValueOrDefault((_table.Rows[a], column));
            var second = _richCells.GetValueOrDefault((_table.Rows[b], column));
            _richCells.Remove((_table.Rows[a], column));
            _richCells.Remove((_table.Rows[b], column));
            if (second is not null) _richCells[(_table.Rows[a], column)] = second;
            if (first is not null) _richCells[(_table.Rows[b], column)] = first;
            (_table.Rows[a][c], _table.Rows[b][c]) = (_table.Rows[b][c], _table.Rows[a][c]);
        }
    }

    private void OnAddColumnClick(object sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        var baseName = string.IsNullOrWhiteSpace(ColumnNameInput.Text)
            ? $"Column {_table.Columns.Count + 1}"
            : ColumnNameInput.Text.Trim();
        var used = _table.Columns.Cast<DataColumn>().Select(c => c.ColumnName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var col = _table.Columns.Add(MakeUniqueColumnName(baseName, used), typeof(string));
        foreach (DataRow dr in _table.Rows) dr[col] = string.Empty;
        ColumnNameInput.Text = string.Empty;
        RebindGrid();
    }

    private void OnRenameColumnClick(object sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        var newName = ColumnNameInput.Text?.Trim();
        if (string.IsNullOrWhiteSpace(newName))
        {
            ValidationSummaryText.Text = "Enter a new column name in the input box, select a cell in the target column, then click Rename Column.";
            return;
        }
        var colIdx = TableDataGrid.CurrentColumn?.DisplayIndex ?? (_table.Columns.Count - 1);
        if (colIdx < 0 || colIdx >= _table.Columns.Count) return;
        var used = _table.Columns.Cast<DataColumn>()
            .Where((_, idx) => idx != colIdx)
            .Select(c => c.ColumnName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        _table.Columns[colIdx].ColumnName = MakeUniqueColumnName(newName, used);
        ColumnNameInput.Text = string.Empty;
        RebindGrid();
    }

    private void OnRemoveColumnClick(object sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        if (_table.Columns.Count <= 1)
        {
            ValidationSummaryText.Text = "A table must retain at least one column.";
            return;
        }
        var colIdx = TableDataGrid.CurrentColumn?.DisplayIndex ?? (_table.Columns.Count - 1);
        if (colIdx < 0 || colIdx >= _table.Columns.Count) colIdx = _table.Columns.Count - 1;
        _table.Columns.RemoveAt(colIdx);
        RebindGrid();
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        var caption = string.IsNullOrWhiteSpace(CaptionTextBox.Text) ? "Academic Table" : CaptionTextBox.Text.Trim();
        var source = SourceTextBox.Text?.Trim() ?? string.Empty;
        var columns = TableDataGrid.Columns.OrderBy(c => c.DisplayIndex)
            .Select(c => _table.Columns[c.Header?.ToString() ?? string.Empty]).Where(c => c is not null).Cast<DataColumn>().ToArray();
        if (columns.Length == 0) columns = _table.Columns.Cast<DataColumn>().ToArray();
        var headers = columns.Select(c => c.ColumnName.Trim()).ToArray();
        var headerRuns = new List<IReadOnlyList<StructuredInlineRun>>();
        foreach (var column in columns)
        {
            if (!RichTableCellEditor.TryRewrite(_richHeaders.GetValueOrDefault(column) ?? [new(column.ColumnName)], column.ColumnName, out var runs))
            {
                ValidationSummaryText.Text = "A linked citation label changed. Edit or remove that citation in the manuscript editor, then reopen this table.";
                return;
            }
            headerRuns.Add(runs);
        }
        var structuredRows = new List<StructuredTableRow> { new(headers, headerRuns) };
        var rows = new List<IReadOnlyList<string>>();
        foreach (DataRow row in _table.Rows)
        {
            var cells = columns.Select(c => row[c]?.ToString() ?? string.Empty).ToArray();
            var rich = new List<IReadOnlyList<StructuredInlineRun>>();
            for (var c = 0; c < columns.Length; c++)
            {
                if (!RichTableCellEditor.TryRewrite(_richCells.GetValueOrDefault((row, columns[c])) ?? [new(cells[c])], cells[c], out var runs))
                {
                    ValidationSummaryText.Text = "A linked citation was changed or duplicated ambiguously. Your edits remain here; use the manuscript editor to change citation links.";
                    return;
                }
                rich.Add(runs);
            }
            rows.Add(cells);
            structuredRows.Add(new(cells, rich));
        }
        Result = new AcademicTableEditResult(caption, source, headers, rows, InsertCrossRefCheckBox.IsChecked == true, structuredRows);
        if (_persistAsync is not null)
        {
            IsEnabled = false;
            ValidationSummaryText.Text = "Saving table...";
            try
            {
                if (!await _persistAsync(Result))
                {
                    ValidationSummaryText.Text = "The table was not saved. Your edits remain here; retry Save or cancel to keep the previous manuscript.";
                    return;
                }
            }
            catch (Exception ex)
            {
                ValidationSummaryText.Text = $"Save failed; your edits remain here. {ex.Message}";
                return;
            }
            finally { IsEnabled = true; }
        }
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Result = null;
        DialogResult = false;
        Close();
    }

    private void CommitPendingEdits()
    {
        TableDataGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        TableDataGrid.CommitEdit(DataGridEditingUnit.Row, true);
    }

    private static string MakeUniqueColumnName(string baseName, HashSet<string> used)
    {
        var candidate = baseName;
        var suffix = 2;
        while (!used.Add(candidate))
        {
            candidate = $"{baseName} ({suffix++})";
        }
        return candidate;
    }
}
