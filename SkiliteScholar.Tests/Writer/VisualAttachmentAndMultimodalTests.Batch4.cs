using System.Security.Cryptography;
using System.Text;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Infrastructure.Writer;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Domain.Export;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SkiliteScholar.Tests.Writer;

public sealed partial class VisualAttachmentAndMultimodalTests
{
    // Procedurally encoded two-pixel red/blue fixture, containing no researcher material.
    private static readonly byte[] SyntheticJpeg = Convert.FromBase64String("/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQERMUFRUVDA8XGBYUGBIUFRT/2wBDAQMEBAUEBQkFBQkUDQsNFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBT/wAARCAABAAIDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD4H8Q/8h/Uv+vmX/0M0UUV/ptkP/Ipwn/XuH/pKPAzr/kZ4r/r5P8A9KZ//9k=");

    [Fact]
    public async Task Batch4_JpegBytesAspectAndInlinePlacementSurviveDocxAndPdfExport()
    {
        var (scope, _, service, export, _, workspace, _, section) = await CreateHarnessAsync();
        using var cleanup = scope;
        var path = Path.Combine(scope.RootDirectory, "synthetic-study-photo.jpg"); await File.WriteAllBytesAsync(path, SyntheticJpeg);
        var validation = await service.ValidateAndStageFileAsync(workspace, path);
        Assert.True(validation.IsValid, validation.ErrorMessage);
        var asset = validation.Attachment!;
        Assert.Equal(2, asset.WidthPx); Assert.Equal(1, asset.HeightPx);
        await service.InsertVisualAttachmentAsFigureAsync(workspace, section, asset with { FigureInsertionBlockIndex = 0 }, captionOverride: "Synthetic study illustration");
        var compilation = new ExportCompilationRequest(workspace, ExportScopeKind.CompleteProject, IncludeCoverPage: false, IncludeTableOfContents: false);
        var docx = await export.ExportAsync(new DocumentExportRequest(workspace, compilation, ExportFormat.Docx,
            Path.Combine(scope.RootDirectory, "visual.docx"), ConfirmProceedWithWarnings: true));
        Assert.True(docx.Succeeded, docx.ErrorMessage);
        using (var document = WordprocessingDocument.Open(docx.HistoryRecord!.FilePath, false))
        {
            var image = Assert.Single(document.MainDocumentPart!.ImageParts);
            Assert.Equal("image/jpeg", image.ContentType);
            using var bytes = new MemoryStream(); using var imageStream = image.GetStream(); await imageStream.CopyToAsync(bytes);
            Assert.Equal(SyntheticJpeg, bytes.ToArray());
            var body = document.MainDocumentPart.Document!.Body!;
            var elements = body.Elements().ToList();
            var imagePosition = elements.FindIndex(e => e.Descendants<Drawing>().Any());
            var prosePosition = elements.FindIndex(e => e.InnerText.Contains("The database schema", StringComparison.Ordinal));
            Assert.True(imagePosition >= 0 && prosePosition > imagePosition);
            var extent = Assert.Single(body.Descendants<DocumentFormat.OpenXml.Drawing.Wordprocessing.Extent>());
            Assert.Equal(2.0, (double)extent.Cx!.Value / extent.Cy!.Value, 4);
        }
        var pdf = await export.ExportAsync(new DocumentExportRequest(workspace, compilation, ExportFormat.Pdf,
            Path.Combine(scope.RootDirectory, "visual.pdf"), ConfirmProceedWithWarnings: true));
        Assert.True(pdf.Succeeded, pdf.ErrorMessage);
        var pdfBytes = await File.ReadAllBytesAsync(pdf.HistoryRecord!.FilePath);
        Assert.Contains("/DCTDecode", Encoding.ASCII.GetString(pdfBytes));
        Assert.True(pdfBytes.AsSpan().IndexOf(SyntheticJpeg) >= 0);
        Assert.Equal(SyntheticJpeg, await File.ReadAllBytesAsync(asset.FullLocalPath));
    }
    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<rect onload='bad()'/>")]
    [InlineData("<use href='https://example.invalid/private'/>")]
    [InlineData("<style>@import 'https://example.invalid/a.css';</style>")]
    [InlineData("<rect style='fill:url(https://example.invalid/a)'/>")]
    [InlineData("<foreignObject><div>active</div></foreignObject>")]
    public void Batch4_SvgChecksEntireOriginalRatherThanPrefix(string unsafeContent)
    {
        var original = Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><!--"
            + new string(' ', 20_000) + "-->" + unsafeContent + "</svg>");
        Assert.NotNull(VisualAssetSafety.ValidateSvg(original));
    }

    [Theory]
    [InlineData("<!DOCTYPE svg [<!ENTITY x SYSTEM 'file:///private'>]><svg>&x;</svg>")]
    [InlineData("<svg><g></svg>")]
    [InlineData("<svg><use href='&#104;ttps://example.invalid/a'/></svg>")]
    public void Batch4_MalformedXmlEntitiesAndEncodedExternalResourcesAreRejected(string source) =>
        Assert.NotNull(VisualAssetSafety.ValidateSvg(Encoding.UTF8.GetBytes(source)));

    [Fact]
    public void Batch4_PassiveSvgRemainsUnchanged()
    {
        var original = Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><defs><path id='a' d='M0 0L1 1'/></defs><use href='#a'/></svg>");
        var before = SHA256.HashData(original);
        Assert.Null(VisualAssetSafety.ValidateSvg(original));
        Assert.Equal(before, SHA256.HashData(original));
    }

    [Fact]
    public async Task Batch4_StoredOriginalHashIsVerifiedBeforeEvidencePersistence()
    {
        var (scope, _, service, _, _, workspace, _, _) = await CreateHarnessAsync();
        using var cleanup = scope;
        var result = await service.StageClipboardPngAsync(workspace, ValidPngA);
        Assert.True(result.IsValid);
        var asset = result.Attachment!;
        Assert.Equal(ValidPngA, await File.ReadAllBytesAsync(asset.FullLocalPath));
        await File.WriteAllBytesAsync(asset.FullLocalPath, ValidPngB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAttachmentToProjectEvidenceAsync(workspace, asset));
        Assert.Empty(await service.ListImageEvidenceForWorkspaceAsync(workspace));
    }

    [Fact]
    public async Task Batch4_ForgedForeignPathIsRejectedEvenWithCurrentWorkspaceIdentifier()
    {
        var (scope, _, service, _, _, workspace, otherWorkspace, _) = await CreateHarnessAsync();
        using var cleanup = scope;
        var asset = (await service.StageClipboardPngAsync(otherWorkspace, ValidPngA)).Attachment!;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SaveAttachmentToProjectEvidenceAsync(workspace, asset with { WorkspaceId = workspace }));
    }

    [Fact]
    public async Task Batch4_ConceptualFrameworkInsertionKeepsAcademicClassificationAndOriginalBytes()
    {
        var (scope, _, service, _, _, workspace, _, section) = await CreateHarnessAsync();
        using var cleanup = scope;
        var asset = (await service.StageClipboardPngAsync(workspace, ValidPngA,
            classification: VisualEvidenceClassification.ConceptualFramework)).Attachment!;
        var figure = await service.InsertVisualAttachmentAsFigureAsync(workspace, section, asset);
        Assert.Equal(ValidPngA, await File.ReadAllBytesAsync(figure.RenderedPngFullPath!));
        await using var db = await scope.ContextFactory.CreateDbContextAsync();
        Assert.Equal(DiagramType.ConceptualFramework, (await db.DiagramArtifacts.FindAsync(figure.DiagramArtifactId))!.DiagramType);
    }

    [Fact]
    public async Task Batch4_SvgOriginalAndDerivedRepresentationHaveSeparateHashesAndOneEvidenceIdentity()
    {
        var (scope, _, service, _, _, workspace, _, section) = await CreateHarnessAsync();
        using var cleanup = scope;
        var svg = Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 1 1'><rect width='1' height='1' fill='white'/></svg>");
        var file = Path.Combine(scope.RootDirectory, "study.svg"); await File.WriteAllBytesAsync(file, svg);
        var asset = (await service.ValidateAndStageFileAsync(workspace, file)).Attachment!;
        var identity = await service.SaveAttachmentToProjectEvidenceAsync(workspace, asset);
        await service.RegisterDerivedPngAsync(workspace, identity, ValidPngA);
        var library = Assert.Single(await service.ListImageEvidenceForWorkspaceAsync(workspace));
        Assert.Equal(identity, library.EvidenceId);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(svg)), library.ContentSha256);
        Assert.NotEqual(library.ContentSha256, library.VisualMetadata!.ExportRepresentationSha256);
        Assert.Equal(svg, await File.ReadAllBytesAsync(library.FullLocalPath));
        var inserted = await service.InsertVisualAttachmentAsFigureAsync(workspace, section, asset);
        Assert.Equal(ValidPngA, await File.ReadAllBytesAsync(inserted.RenderedPngFullPath!));
        Assert.Single(await service.ListImageEvidenceForWorkspaceAsync(workspace));
    }

    [Fact]
    public async Task Batch4_SectionAssociationsAreReversibleAndDoNotOverwriteApprovedClassification()
    {
        var (scope, _, service, _, _, workspace, _, section) = await CreateHarnessAsync();
        using var cleanup = scope;
        var asset = (await service.StageClipboardPngAsync(workspace, ValidPngA)).Attachment!;
        var identity = await service.SaveAttachmentToProjectEvidenceAsync(workspace, asset, section);
        var original = Assert.Single(await service.ListImageEvidenceForWorkspaceAsync(workspace));
        await service.UpdateVisualMetadataAsync(workspace, identity, "Approved conceptual model", "Synthetic study model",
            original.VisualMetadata! with { Classification = VisualEvidenceClassification.ConceptualFramework, ClassificationApproved = true }, original.ConcurrencyVersion);
        await service.SaveAttachmentToProjectEvidenceAsync(workspace, asset); // Routine reimport cannot replace reviewed metadata.
        var retained = Assert.Single(await service.ListImageEvidenceForWorkspaceAsync(workspace));
        Assert.Equal(VisualEvidenceClassification.ConceptualFramework, retained.VisualMetadata!.Classification);
        Assert.Equal(section, Assert.Single(retained.VisualMetadata.SectionIds));
        await service.SetSectionAssociationAsync(workspace, identity, section, false);
        Assert.Empty(Assert.Single(await service.ListImageEvidenceForWorkspaceAsync(workspace)).VisualMetadata!.SectionIds);
        Assert.True(File.Exists(asset.FullLocalPath));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SetSectionAssociationAsync(workspace, identity, Guid.NewGuid(), true));
    }

    [Fact]
    public async Task Batch4_ManagedForeignWorkspaceCannotBeReimportedAsAnExternalFile()
    {
        var (scope, _, service, _, _, workspace, other, _) = await CreateHarnessAsync();
        using var cleanup = scope;
        var foreign = (await service.StageClipboardPngAsync(other, ValidPngA)).Attachment!;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ValidateAndStageFileAsync(workspace, foreign.FullLocalPath));
    }

    [Fact]
    public void Batch4_ProseRewriteRetainsCanonicalFigureOrderCaptionAndOccurrenceWithoutDuplication()
    {
        var occurrence = Guid.NewGuid();
        var image = new StructuredBlock("image", Image: new("Evidence/Visuals/original.png", "Approved caption", 600, 300, FigureAnchorId: occurrence));
        StructuredBlock[] existing = [new("paragraph", Runs: [new("Introduction")]), image, new("paragraph", Runs: [new("Explanation")])];
        StructuredBlock[] replacement = [new("paragraph", Runs: [new("Rewritten introduction")]), image, new("paragraph", Runs: [new("Rewritten explanation")])];
        var result = VisualFigurePreservation.PreserveForProseReplacement(existing, replacement);
        Assert.Equal(3, result.Count); Assert.Same(image, result[1]);
        Assert.Single(result, b => b.Image?.FigureAnchorId == occurrence);
        Assert.Equal("Approved caption", result[1].Image!.AltText);
    }

    [Fact]
    public async Task Batch4_AdditiveMigrationsPreserveLegacyEvidenceAndOriginalFile()
    {
        var (scope, user, service, _, _, workspace, _, _) = await CreateHarnessAsync();
        using var cleanup = scope;
        await using var db = await scope.ContextFactory.CreateDbContextAsync();
        var migrator = db.Database.GetService<IMigrator>();
        var previous = db.Database.GetMigrations().Last(m => !m.EndsWith("AddVisualEvidenceMetadata", StringComparison.Ordinal)
            && !m.EndsWith("AddFigureExplanationProvenance", StringComparison.Ordinal));
        await migrator.MigrateAsync(previous); // This database is disposable; no real researcher database is accessed.
        var evidence = Guid.NewGuid(); var hash = Convert.ToHexStringLower(SHA256.HashData(ValidPngA)); var now = DateTime.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO ProjectEvidenceItems
            (Id, WorkspaceId, Title, Category, OriginalFileName, StoredFileName, FileExtension, MimeType, SizeBytes, ContentHash,
             VerificationStatus, IncludeInAiContext, ContainsLikelySecrets, LifecycleStatus, CreatedUtc, UpdatedUtc, ConcurrencyVersion)
            VALUES ({evidence}, {workspace}, {"Legacy original"}, {"Other"}, {"legacy.png"}, {"legacy.png"}, {".png"}, {"image/png"},
             {ValidPngA.Length}, {hash}, {"Unverified"}, {true}, {false}, {"Active"}, {now}, {now}, {1})");
        var directory = Path.Combine(scope.Paths.GetWorkspaceDirectory(user.ResearcherId!.Value, workspace), "Evidence", evidence.ToString("D"));
        Directory.CreateDirectory(directory); var file = Path.Combine(directory, "legacy.png"); await File.WriteAllBytesAsync(file, ValidPngA);
        await migrator.MigrateAsync();
        var retained = await db.ProjectEvidenceItems.FindAsync(evidence);
        Assert.NotNull(retained); Assert.Null(retained.VisualMetadataJson); Assert.Equal(hash, retained.ContentHash);
        Assert.Equal(ValidPngA, await File.ReadAllBytesAsync(file));
        var library = Assert.Single(await service.ListImageEvidenceForWorkspaceAsync(workspace));
        Assert.Equal(file, library.FullLocalPath); Assert.Null(library.VisualMetadata);
    }

    [Fact]
    public async Task Batch4_ConcurrentEvidenceSavesShareIdentityAndCancelledImportPreservesOriginal()
    {
        var (scope, _, service, _, _, workspace, _, _) = await CreateHarnessAsync(); using var cleanup = scope;
        var asset = (await service.StageClipboardPngAsync(workspace, ValidPngA)).Attachment!;
        var identities = await Task.WhenAll(service.SaveAttachmentToProjectEvidenceAsync(workspace, asset), service.SaveAttachmentToProjectEvidenceAsync(workspace, asset));
        Assert.Equal(identities[0], identities[1]); Assert.Single(await service.ListImageEvidenceForWorkspaceAsync(workspace));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ValidateAndStageFileAsync(workspace, asset.FullLocalPath, ct: cancelled.Token));
        Assert.Equal(ValidPngA, await File.ReadAllBytesAsync(asset.FullLocalPath));
    }
}
