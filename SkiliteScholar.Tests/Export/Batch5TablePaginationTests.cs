using System.Text.Json;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Infrastructure.Export;
using SkiliteScholar.Tests.Helpers;
using UglyToad.PdfPig;

namespace SkiliteScholar.Tests.Export;

public sealed partial class Phase7B5EPreviewExportProductionTests
{
    [Fact]
    public async Task Batch5_OversizedTableRow_RetainsEveryLineAcrossPdfPages_AndEditableWordGrid()
    {
        using var scope = new IsolatedStorageScope();
        var harness = await DsamsExportHarness.CreateAsync(scope);
        var tokens = Enumerable.Range(0, 320).Select(i => $"RETAIN{i:D4}").ToArray();
        var prose = string.Join("\n", tokens);
        var tableId = Guid.NewGuid();
        var content = new StructuredSectionContent(1,
        [
            new StructuredBlock("paragraph", Runs: [new("See "), new("Table obsolete", TableAnchorId: tableId)]),
            new StructuredBlock("table", "Left", TableRows:
            [
                new StructuredTableRow(["Research explanation", "Count"]),
                new StructuredTableRow([prose, "123.45"]),
                new StructuredTableRow(["FINAL_LOGICAL_ROW", "678.90"])
            ], TableAnchorId: tableId, TableCaption: "Synthetic retained table")
        ]);
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var section = await db.ResearchDocumentSections.FirstAsync(s => s.Id == harness.Sec11Id);
            section.StructuredContentJson = JsonSerializer.Serialize(content, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            section.PlainTextSnapshot = prose;
            section.WordCount = tokens.Length;
            await db.SaveChangesAsync();
        }
        var snapshot = await harness.Compiler.CompileAsync(new ExportCompilationRequest(harness.WorkspaceId,
            ExportScopeKind.SelectedSections, SelectedSectionIds: [harness.Sec11Id], IncludeSubsections: false,
            IncludeCoverPage: false, IncludeTableOfContents: false, IncludeReferences: false));
        var slices = snapshot.Pages.SelectMany(p => p.Blocks).Where(b => b.TableLayout is not null).ToArray();
        Assert.True(slices.Length > 2);
        Assert.Equal(1, slices.Count(b => b.TableLayout!.IsFinalSlice));
        var fragments = slices.SelectMany(b => b.TableLayout!.Rows).ToArray();
        Assert.True(fragments.Count(r => r.SourceRowIndex == 0) > 1);
        var retainedLines = fragments.Where(r => r.SourceRowIndex == 0).SelectMany(r => r.CellLines[0]).ToArray();
        Assert.Equal(tokens, retainedLines);
        Assert.All(slices, s => Assert.True(s.TableLayout!.ColumnWidthsPt[0] > s.TableLayout.ColumnWidthsPt[1]));
        var resolvedReference = Assert.Single(StructuredContentTraversal.EnumerateRuns(snapshot.Sections.Single().Blocks), r => r.TableAnchorId == tableId);
        Assert.DoesNotContain("obsolete", resolvedReference.Text);

        var pdfPath = Path.Combine(scope.RootDirectory, "oversized-row.pdf");
        await new AcademicPdfExporter().ExportAsync(snapshot, pdfPath);
        using (var pdf = PdfDocument.Open(pdfPath))
        {
            var text = string.Concat(pdf.GetPages().Select(p => p.Text));
            Assert.All(tokens, token => Assert.Equal(1, text.Split(token, StringSplitOptions.None).Length - 1));
            Assert.Contains("FINAL_LOGICAL_ROW", text);
            Assert.Contains("678.90", text);
        }

        var docxPath = Path.Combine(scope.RootDirectory, "oversized-row.docx");
        await new AcademicDocxExporter().ExportAsync(snapshot, docxPath);
        using var word = WordprocessingDocument.Open(docxPath, false);
        var table = Assert.Single(word.MainDocumentPart!.Document!.Body!.Elements<Table>());
        Assert.Equal(2, table.GetFirstChild<TableGrid>()!.Elements<GridColumn>().Count());
        Assert.Equal(3, table.Elements<TableRow>().Count());
        Assert.All(tokens, token => Assert.Contains(token, table.InnerText));
        Assert.All(table.Elements<TableRow>().Skip(1), row => Assert.Empty(row.Descendants<CantSplit>()));
        var hyperlink = Assert.Single(word.MainDocumentPart.Document.Body.Descendants<Hyperlink>(), h => h.Anchor?.Value == $"sk_tbl_{tableId:N}");
        Assert.Equal(resolvedReference.Text, hyperlink.InnerText);
        Assert.Contains(word.MainDocumentPart.Document.Body.Descendants<BookmarkStart>(), b => b.Name?.Value == hyperlink.Anchor!.Value);
        var schemaErrors = new DocumentFormat.OpenXml.Validation.OpenXmlValidator()
            .Validate(word).Select(e => $"{e.Path?.XPath}: {e.Description}").ToArray();
        Assert.True(schemaErrors.Length == 0, string.Join(Environment.NewLine, schemaErrors));
    }
}
