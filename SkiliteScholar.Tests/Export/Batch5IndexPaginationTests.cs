using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Export;
using SkiliteScholar.Tests.Helpers;
using UglyToad.PdfPig;

namespace SkiliteScholar.Tests.Export;

public sealed partial class Phase7B5EPreviewExportProductionTests
{
    [Fact]
    public async Task Batch5_LongTableOfContents_ReflowsAndRemapsEveryPhysicalDestination()
    {
        using var scope = new IsolatedStorageScope();
        var harness = await DsamsExportHarness.CreateAsync(scope);
        var ids = new List<Guid>();
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var documentId = await db.ResearchDocuments.Where(d => d.WorkspaceId == harness.WorkspaceId).Select(d => d.Id).SingleAsync();
            for (var i = 0; i < 85; i++)
            {
                var id = Guid.NewGuid(); ids.Add(id);
                db.ResearchDocumentSections.Add(new ResearchDocumentSection { Id = id, ResearchDocumentId = documentId,
                    ParentSectionId = harness.Ch1Id, DisplayOrder = i + 100, NestingLevel = 1, DisplayNumber = $"1.{i + 100}",
                    Title = $"INDEX{i:D3} A representative institutional heading with several descriptive academic terms for wrapped index entries",
                    CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            }
            await db.SaveChangesAsync();
        }
        var snapshot = await harness.Compiler.CompileAsync(new ExportCompilationRequest(harness.WorkspaceId,
            ExportScopeKind.SelectedSections, SelectedSectionIds: ids, IncludeSubsections: false,
            IncludeCoverPage: false, IncludeTableOfContents: true, IncludeReferences: false));
        Assert.True(snapshot.Pages.Count(p => p.IsPreliminary) > 1);
        Assert.Equal(Enumerable.Range(1, snapshot.Pages.Count), snapshot.Pages.Select(p => p.PhysicalPageIndex));
        foreach (var entry in snapshot.TocEntries)
        {
            var page = snapshot.Pages.Single(p => p.PhysicalPageIndex == entry.PhysicalPageIndex);
            Assert.False(page.IsPreliminary);
            Assert.Equal(entry.FormattedPageNumber, page.FormattedPageNumber);
            Assert.Contains(page.Blocks, b => b.Text == entry.Label);
        }
        var path = Path.Combine(scope.RootDirectory, "multipage-index.pdf");
        await new AcademicPdfExporter().ExportAsync(snapshot, path);
        using var pdf = PdfDocument.Open(path);
        var text = string.Concat(pdf.GetPages().Select(p => p.Text));
        foreach (var index in Enumerable.Range(0, 85))
            Assert.Equal(2, text.Split($"INDEX{index:D3}", StringSplitOptions.None).Length - 1);
    }
}
