using System.Windows.Documents;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Desktop.Controls;

namespace SkiliteScholar.Desktop.Tests;

public sealed class TableSerializationTests
{
    [Fact]
    public async Task RepeatedCapturesRetainTableIdentityAndCopiedTablesReceiveDistinctIdentities()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                static Table CreateTable()
                {
                    var table = new Table();
                    var group = new TableRowGroup();
                    var row = new TableRow();
                    row.Cells.Add(new TableCell(new Paragraph(new Run("Evidence"))));
                    group.Rows.Add(row);
                    table.RowGroups.Add(group);
                    return table;
                }
                var document = new FlowDocument();
                var first = CreateTable();
                document.Blocks.Add(first);
                var before = FlowDocumentStructuredSerializer.FromFlowDocument(document).Content;
                var id = Assert.Single(before.Blocks).TableAnchorId;
                Assert.NotNull(id);
                Assert.Equal(id, Assert.Single(FlowDocumentStructuredSerializer.FromFlowDocument(document).Content.Blocks).TableAnchorId);
                var copied = CreateTable();
                copied.Tag = first.Tag;
                document.Blocks.Add(copied);
                var withCopy = FlowDocumentStructuredSerializer.FromFlowDocument(document).Content;
                Assert.Equal(id, withCopy.Blocks[0].TableAnchorId);
                Assert.NotEqual(id, withCopy.Blocks[1].TableAnchorId);
                var repeated = FlowDocumentStructuredSerializer.FromFlowDocument(document).Content;
                Assert.Equal(withCopy.Blocks[1].TableAnchorId, repeated.Blocks[1].TableAnchorId);
                completion.SetResult();
            }
            catch (Exception exception) { completion.SetException(exception); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }
}
