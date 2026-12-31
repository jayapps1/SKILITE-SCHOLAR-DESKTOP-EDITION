using System.Windows.Media;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Desktop.Controls;

namespace SkiliteScholar.Desktop.Tests;

public sealed partial class QuestionnaireManagerWorkflowTests
{
    [Fact]
    public Task Batch5_TableReferenceIdentitySurvivesRichEditorCapture_WithoutChangingCitationsOrFigures() => OnDispatcher(() =>
    {
        var table = Guid.NewGuid(); var figure = Guid.NewGuid(); var citation = Guid.NewGuid();
        var content = new StructuredSectionContent(1, [new("paragraph", Runs:
            [new("Table 2.3", TableAnchorId: table), new("Figure 3.1", FigureAnchorId: figure),
             new("[1]", CitationAnchorId: citation)])]);
        var document = FlowDocumentStructuredSerializer.ToFlowDocument(content, DocumentFormattingSettingsDto.Default, null, Brushes.Black);
        FlowDocumentStructuredSerializer.RefreshTableReferenceLabels(document, new Dictionary<Guid, string> { [table] = "Table 4.1" });
        var runs = StructuredContentTraversal.EnumerateRuns(FlowDocumentStructuredSerializer.FromFlowDocument(document).Content.Blocks).ToArray();
        Assert.Equal("Table 4.1", Assert.Single(runs, r => r.TableAnchorId == table).Text);
        Assert.Equal("Figure 3.1", Assert.Single(runs, r => r.FigureAnchorId == figure).Text);
        Assert.Equal("[1]", Assert.Single(runs, r => r.CitationAnchorId == citation).Text);
        return Task.CompletedTask;
    });
}
