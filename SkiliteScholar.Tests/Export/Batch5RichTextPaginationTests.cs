using System.Text.Json;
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
    public async Task Batch5_LongParagraph_IsSplitWithoutTextLoss_AndPdfRetainsItalicAndBoldRuns()
    {
        using var scope = new IsolatedStorageScope();
        var harness = await DsamsExportHarness.CreateAsync(scope);
        var tokens = Enumerable.Range(0, 1600).Select(i => $"PARA{i:D4}").ToArray();
        var content = new StructuredSectionContent(1, [new("paragraph", Runs:
            [new("BOLD_MARKER ", Bold: true), new("ITALIC_MARKER ", Italic: true), new(string.Join(' ', tokens))])]);
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var section = await db.ResearchDocumentSections.FirstAsync(s => s.Id == harness.Sec11Id);
            section.StructuredContentJson = JsonSerializer.Serialize(content, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            section.PlainTextSnapshot = string.Join(' ', tokens);
            section.WordCount = tokens.Length;
            await db.SaveChangesAsync();
        }
        var snapshot = await harness.Compiler.CompileAsync(new ExportCompilationRequest(harness.WorkspaceId,
            ExportScopeKind.SelectedSections, SelectedSectionIds: [harness.Sec11Id], IncludeSubsections: false,
            IncludeCoverPage: false, IncludeTableOfContents: false, IncludeReferences: false));
        Assert.True(snapshot.Pages.Count > 2);
        Assert.Contains(snapshot.Pages.SelectMany(p => p.Blocks).Where(b => b.TextLines is not null)
            .SelectMany(b => b.TextLines!).SelectMany(l => l.Runs), r => r.Italic && r.Text.Contains("ITALIC_MARKER"));
        var path = Path.Combine(scope.RootDirectory, "long-rich-paragraph.pdf");
        await new AcademicPdfExporter().ExportAsync(snapshot, path);
        using var pdf = PdfDocument.Open(path);
        var text = string.Concat(pdf.GetPages().Select(p => p.Text));
        Assert.All(tokens, token => Assert.Equal(1, text.Split(token, StringSplitOptions.None).Length - 1));
        var italic = string.Concat(pdf.GetPages().SelectMany(p => p.Letters)
            .Where(l => l.FontName?.Contains("Italic", StringComparison.OrdinalIgnoreCase) == true).Select(l => l.Value));
        Assert.Contains("ITALIC_MARKER", italic);
        var bold = string.Concat(pdf.GetPages().SelectMany(p => p.Letters)
            .Where(l => l.FontName?.Contains("Bold", StringComparison.OrdinalIgnoreCase) == true).Select(l => l.Value));
        Assert.Contains("BOLD_MARKER", bold);
    }
}
