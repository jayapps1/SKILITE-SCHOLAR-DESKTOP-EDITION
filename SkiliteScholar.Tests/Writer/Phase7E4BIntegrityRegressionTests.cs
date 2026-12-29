using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Infrastructure.Export;
using System.IO.Compression;
using System.Xml.Linq;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Writer;

public sealed partial class Phase7B5DAcademicDocumentCompilationTests
{
    [Fact]
    public async Task DashboardTitleQuality_FlagsContaminationAndTruncationWithoutChangingApprovedText()
    {
        using var storage = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(storage);
        var contaminated = await h.AddRefAsync("Journal of Campus Engineering Evidence synthesis for institutional records", "Lee", "Mina", 2024);
        var truncated = await h.AddRefAsync("Evidence synthesis of", "Chen", "Li", 2023);
        var group = await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, h.Sec11Id, [contaminated.Id, truncated.Id]));
        await h.SaveSectionWithRunsAsync(h.Sec11Id, [("Published context ", group[0])]);
        var health = await h.RecoverySvc.AssessHealthAndPreviewRecoveryAsync(h.WorkspaceId);
        var quality = health.Findings.Where(f => f.ActionKind == RecoveryActionKind.FlagPublicationMetadataQuality).ToArray();
        Assert.Equal(2, quality.Length);
        Assert.All(quality, finding => { Assert.False(finding.CanAutoApply); Assert.True(finding.RequiresConfirmation); });
        Assert.Equal(contaminated.Title, (await h.RefLib.GetByIdAsync(h.WorkspaceId, contaminated.Id))!.Title);
        Assert.Equal(truncated.Title, (await h.RefLib.GetByIdAsync(h.WorkspaceId, truncated.Id))!.Title);
        Assert.True(Assert.Single(health.IntegrityOverview!.Indicators, i => i.Key == "metadata_conflicts").Count >= 2);
    }

    [Fact]
    public async Task EditableWordRoundTrip_PreservesRichTableGroupCitationsAndRejectsForeignSectionMapping()
    {
        using var storage = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(storage);
        var first = await h.AddRefAsync("Evidence Validation Methods", "Lee", "Mina", 2024);
        var second = await h.AddRefAsync("Comparative Data Review", "Chen", "Li", 2023);
        var group = await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, h.Sec11Id, [first.Id, second.Id]));
        var section = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        await h.DocSvc.SaveSectionContentAsync(new(h.WorkspaceId, section.Id,
            new(1, [new("table", TableCaption: "Comparative evidence", TableRows: [new(["Evidence"]),
                new(["Evidence [99]"], [[new("Evidence "), new("[99]", Bold: true, CitationAnchorId: group[0].Id)]])])]),
            "Evidence [99]", section.ConcurrencyVersion));
        await h.CiteSvc.RefreshInlineCitationsAsync(h.WorkspaceId);
        var output = Path.Combine(@"D:\SkiliteScholarDesktop\TestOutputs\Phase7E4B_IntegrityRegression\Artifacts", $"Run-{Guid.NewGuid():N}", "EditableRichTable.docx");
        var exported = await h.Exporter.ExportAsync(new(h.WorkspaceId,
            new(h.WorkspaceId, ExportScopeKind.CompleteProject, IncludeCoverPage: false, IncludeTableOfContents: false, IncludeReferences: false),
            ExportFormat.Docx, output, ConfirmProceedWithWarnings: true, ExportMode: DocxExportMode.EditableResearchDocument));
        Assert.True(exported.Succeeded, exported.ErrorMessage);
        using (var package = ZipFile.OpenRead(output))
        using (var stream = package.GetEntry("word/document.xml")!.Open())
        {
            var xml = XDocument.Load(stream);
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            Assert.Contains(xml.Descendants(w + "tbl").SelectMany(t => t.Descendants(w + "bookmarkStart")),
                b => (string?)b.Attribute(w + "name") == AcademicDocxExporter.BuildBookmarkName("sk_cit", group[0].Id));
            Assert.Contains(xml.Descendants(w + "tbl").SelectMany(t => t.Descendants(w + "r")),
                r => r.Element(w + "rPr")?.Element(w + "b") is not null && string.Concat(r.Descendants(w + "t").Select(t => t.Value)).Contains("[1]"));
        }
        var preview = await h.RoundTrip.AnalyzeForImportAsync(h.WorkspaceId, output);
        Assert.True(preview.Validation.IsValid);
        var recovered = Assert.Single(preview.RecoveredSections, s => s.TargetSectionId == section.Id);
        var table = Assert.Single(recovered.Blocks, b => b.BlockType == "table");
        Assert.Contains(StructuredContentTraversal.EnumerateRuns([table]), r => r.CitationAnchorId == group[0].Id && r.Bold);
        Assert.DoesNotContain(preview.DetectedCitations, c => group.Any(a => a.Id == c.AnchorId) && c.Status == "Removed");
        var rejected = await h.RoundTrip.CommitReimportAsync(new(h.WorkspaceId, output,
            SectionOverrides: [new(recovered.RecoveredIndex, h.Sec12Id)], ConfirmProceedWithWarnings: true));
        Assert.False(rejected.Succeeded);
        var committed = await h.RoundTrip.CommitReimportAsync(new(h.WorkspaceId, output, ConfirmProceedWithWarnings: true));
        Assert.True(committed.Succeeded, committed.ErrorMessage);
        var bibliography = await h.CiteSvc.BuildBibliographyReportAsync(h.WorkspaceId);
        Assert.Equal(2, bibliography.CitedReferences.Count);
        Assert.All(bibliography.CitedReferences, reference => Assert.Equal(1, reference.CitationCount));
    }

    [Fact]
    public async Task AnchoredTable_RichCitationRefreshAndExportUseTheSameCellIdentity()
    {
        using var storage = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(storage);
        var section = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        var inserted = await h.TableSvc.InsertCustomTableIntoSectionAsync(new(h.WorkspaceId, section.ResearchDocumentId,
            section.Id, "Evidence comparison", ["Measure", "Evidence"], [["Quality", "Pending"]]));
        Assert.True(inserted.Succeeded);
        var reference = await h.AddRefAsync("Evidence Validation", "Lee", "Mina", 2024);
        var citation = (await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, section.Id, [reference.Id])))[0];
        section = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, section.Id))!;
        IReadOnlyList<StructuredTableRow> rows = [new(["Measure", "Evidence"]),
            new(["Quality", "Evidence [99]"], [[new("Quality")], [new("Evidence "), new("[99]", CitationAnchorId: citation.Id)]])];
        var request = new UpdateTableContentRequest(h.WorkspaceId, inserted.Anchor!.Id, "Evidence comparison", null,
            rows[0].VisibleCells, rows.Skip(1).Select(r => r.VisibleCells).ToArray(), rows, section.ConcurrencyVersion);
        Assert.NotNull(await h.TableSvc.UpdateTableContentAsync(request));
        await h.CiteSvc.RefreshInlineCitationsAsync(h.WorkspaceId);
        var current = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, section.Id))!;
        Assert.NotNull(current.LastSavedUtc);
        Assert.Contains("Evidence [1]", current.PlainTextSnapshot);
        var snapshot = await h.Compiler.CompileAsync(new(h.WorkspaceId, ExportScopeKind.CompleteProject, TableNumberingMode: TableNumberingMode.Continuous));
        var table = Assert.Single(snapshot.Tables);
        Assert.Equal(inserted.Anchor.Id, table.TableAnchorId);
        Assert.Equal("Table 1", table.FormattedLabel);
        Assert.Equal("Evidence [1]", table.Rows[0][1]);
        var output = Path.Combine(@"D:\SkiliteScholarDesktop\TestOutputs\Phase7E4B_IntegrityRegression\Artifacts", $"Run-{Guid.NewGuid():N}", "AnchoredRichTable.docx");
        await new AcademicDocxExporter().ExportAsync(snapshot, output);
        using var package = ZipFile.OpenRead(output);
        using var xmlStream = package.GetEntry("word/document.xml")!.Open();
        var xml = XDocument.Load(xmlStream);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        Assert.Contains("Evidence [1]", string.Concat(xml.Descendants(w + "tbl").SelectMany(t => t.Descendants(w + "t")).Select(t => t.Value)));
        Assert.Single(xml.Descendants(w + "p"), p => string.Concat(p.Descendants(w + "t").Select(t => t.Value)) == "Table 1: Evidence comparison");
        await Assert.ThrowsAsync<DocumentConcurrencyException>(() => h.TableSvc.UpdateTableContentAsync(request with { Caption = "Stale caption" }));
        Assert.Equal("Evidence comparison", Assert.Single(await h.TableSvc.GetDocumentTablesAsync(h.WorkspaceId, section.ResearchDocumentId)).Caption);
    }

    [Fact]
    public async Task InlineAndRegisteredTables_ShareNumberingWithoutMergingIdenticalHeaders()
    {
        using var storage = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(storage);
        var section = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        await h.DocSvc.SaveSectionContentAsync(new(h.WorkspaceId, section.Id,
            new(1, [new("table", TableRows: [new(["Measure"]), new(["Quality"])], TableCaption: "Table 9.1: Inline comparison")]),
            "Measure Quality", section.ConcurrencyVersion));
        await h.TableSvc.InsertCustomTableIntoSectionAsync(new(h.WorkspaceId, section.ResearchDocumentId,
            h.Sec12Id, "Registered comparison", ["Measure"], [["Quality"]]));
        var saved = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, section.Id))!;
        var id = saved.Content.Blocks[0].TableAnchorId;
        Assert.NotNull(id);
        var continuous = await h.Compiler.CompileAsync(new(h.WorkspaceId, ExportScopeKind.CompleteProject, TableNumberingMode: TableNumberingMode.Continuous));
        Assert.Equal(new[] { "Table 1", "Table 2" }, continuous.Tables.Select(t => t.FormattedLabel));
        Assert.Equal(id, continuous.Tables[0].TableAnchorId);
        Assert.Equal("Inline comparison", continuous.Tables[0].Caption);
        var chapter = await h.Compiler.CompileAsync(new(h.WorkspaceId, ExportScopeKind.CompleteProject, TableNumberingMode: TableNumberingMode.ChapterBased));
        Assert.Equal(new[] { "Table 1.1", "Table 1.2" }, chapter.Tables.Select(t => t.FormattedLabel));
        Assert.Equal(id, chapter.Tables[0].TableAnchorId);
        var partial = await h.Compiler.CompileAsync(new(h.WorkspaceId, ExportScopeKind.IndividualSection,
            TargetSectionId: h.Sec12Id, TableNumberingMode: TableNumberingMode.Continuous));
        Assert.Equal("Table 2", Assert.Single(partial.Tables).FormattedLabel);
    }

    [Fact]
    public async Task RecoveryStates_DistinguishPersistedUnsavedAndHistoricalContent()
    {
        using var storage = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(storage);
        var section = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        var accepted = new StructuredSectionContent(1, [new("paragraph", Runs: [new("Accepted content.")])]);
        await h.DocSvc.SaveSectionContentAsync(new(h.WorkspaceId, section.Id, accepted, "Accepted content.", section.ConcurrencyVersion));
        await h.DocSvc.SaveRecoverySnapshotAsync(h.WorkspaceId, section.Id, accepted, "Accepted content.");
        Assert.Equal(DocumentRecoveryState.AlreadyPersisted, Assert.Single(await h.DocSvc.GetPendingRecoverySnapshotsAsync(h.WorkspaceId)).State);
        var unsaved = new StructuredSectionContent(1, [new("paragraph", Runs: [new("New unsaved content.")])]);
        await h.DocSvc.SaveRecoverySnapshotAsync(h.WorkspaceId, section.Id, unsaved, "New unsaved content.");
        var snapshot = Assert.Single(await h.DocSvc.GetPendingRecoverySnapshotsAsync(h.WorkspaceId));
        Assert.Equal(DocumentRecoveryState.UnsavedEdits, snapshot.State);
        await using (var db = storage.ContextFactory.CreateDbContext())
        {
            var entity = await db.ResearchDocumentSections.SingleAsync(s => s.Id == section.Id);
            entity.LastSavedUtc = snapshot.CapturedUtc.AddSeconds(1);
            await db.SaveChangesAsync();
        }
        Assert.Equal(DocumentRecoveryState.HistoricalAcceptedRevision, Assert.Single(await h.DocSvc.GetPendingRecoverySnapshotsAsync(h.WorkspaceId)).State);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.DocSvc.SaveRecoverySnapshotAsync(h.WorkspaceId, Guid.NewGuid(), unsaved, "Foreign section"));
    }

    [Fact]
    public async Task SavingOlderContent_PreservesNewerRecoverySnapshot()
    {
        using var storage = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(storage);
        var section = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        await h.DocSvc.SaveRecoverySnapshotAsync(h.WorkspaceId, section.Id,
            new(1, [new("paragraph", Runs: [new("Newer recoverable edits.")])]), "Newer recoverable edits.");
        await using (var db = storage.ContextFactory.CreateDbContext())
        {
            var snapshot = await db.ResearchDocumentRecoverySnapshots.SingleAsync(s => s.SectionId == section.Id);
            // A snapshot from a later capture must survive this older save's retirement cutoff.
            snapshot.CapturedUtc = DateTime.UtcNow.AddMinutes(1);
            await db.SaveChangesAsync();
        }
        await h.DocSvc.SaveSectionContentAsync(new(h.WorkspaceId, section.Id,
            new(1, [new("paragraph", Runs: [new("Older save payload.")])]), "Older save payload.", section.ConcurrencyVersion));
        var preserved = Assert.Single(await h.DocSvc.GetPendingRecoverySnapshotsAsync(h.WorkspaceId));
        Assert.Equal("Newer recoverable edits.", preserved.PlainTextSnapshot);
        Assert.Equal(DocumentRecoveryState.UnsavedEdits, preserved.State);
    }

    [Fact]
    public async Task IntegrityMetadata_ExchangedDoiIsReviewableWithoutChangingReferences()
    {
        using var storage = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(storage);
        var reference = await h.RefLib.SaveReferenceAsync(new(h.WorkspaceId, null,
            "Implementing QR code and Geolocation Technologies for the Student Attendance System",
            SkiliteScholar.Domain.Sources.AcademicSourceType.JournalArticle,
            [new("Taju and colleagues")], PublicationYear: 2024, Doi: "10.14569/IJACSA.2014.050310"));
        var anchor = (await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, h.Sec11Id, [reference.Id])))[0];
        await h.SaveSectionWithRunsAsync(h.Sec11Id, [("Published comparison ", anchor)]);
        var report = await h.RecoverySvc.AssessHealthAndPreviewRecoveryAsync(h.WorkspaceId);
        var conflict = Assert.Single(report.Findings, f => f.ActionKind == RecoveryActionKind.FlagPublicationIdentityConflict);
        Assert.Equal(reference.Id, conflict.TargetEntityId);
        Assert.False(conflict.CanAutoApply);
        Assert.True(conflict.RequiresConfirmation);
        Assert.Equal(reference.Doi, (await h.RefLib.GetByIdAsync(h.WorkspaceId, reference.Id))!.Doi);
    }

    [Fact]
    public async Task CorrectionPreview_RejectsChangedManuscriptRevision()
    {
        using var storage = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(storage);
        var preview = await h.RecoverySvc.AssessHealthAndPreviewRecoveryAsync(h.WorkspaceId);
        var section = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        await h.DocSvc.SaveSectionContentAsync(new(h.WorkspaceId, h.Sec11Id,
            new(1, [new("paragraph", Runs: [new("New researcher edits.")])]), "New researcher edits.", section.ConcurrencyVersion));
        await Assert.ThrowsAsync<DocumentConcurrencyException>(() => h.RecoverySvc.ApplyRecoveryAsync(
            new(h.WorkspaceId, ApplyAllSafeFixes: true, ExpectedDocumentRevision: preview.DocumentRevision)));
        Assert.Contains("New researcher edits", (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!.PlainTextSnapshot);
    }

    [Fact]
    public async Task RichTableCitation_SurvivesSaveRefreshCompileAndDisconnection()
    {
        using var storage = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(storage);
        var reference = await h.AddRefAsync("Classroom Data Quality", "Chen", "Li", 2024);
        var anchor = (await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, h.Sec11Id, [reference.Id])))[0];
        var section = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        var row = new StructuredTableRow(["stale label"], [[new("Evidence "), new("[99]", CitationAnchorId: anchor.Id)]]);
        var content = new StructuredSectionContent(1, [new("table", TableRows: [new(["Evidence"]), row])]);
        await h.DocSvc.SaveSectionContentAsync(new(h.WorkspaceId, h.Sec11Id, content, "Evidence [99]", section.ConcurrencyVersion));
        await h.CiteSvc.RefreshInlineCitationsAsync(h.WorkspaceId);
        var restored = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        var restoredRow = restored.Content.Blocks.Single().TableRows![1];
        Assert.Equal(anchor.Id, restoredRow.GetCellRuns(0)[1].CitationAnchorId);
        Assert.Equal("Evidence [1]", restoredRow.VisibleCells[0]);
        var bibliography = await h.CiteSvc.BuildBibliographyReportAsync(h.WorkspaceId);
        Assert.Equal(1, Assert.Single(bibliography.CitedReferences).CitationCount);
        var snapshot = await h.Compiler.CompileAsync(new(h.WorkspaceId, ExportScopeKind.CompleteProject));
        Assert.Single(snapshot.Bibliography);
        var output = Path.Combine(@"D:\SkiliteScholarDesktop\TestOutputs\Phase7E4B_IntegrityRegression", "Artifacts", $"Run-{Guid.NewGuid():N}");
        Directory.CreateDirectory(output);
        var docx = Path.Combine(output, "CitationRichTable.docx");
        var pdf = Path.Combine(output, "CitationRichTable.pdf");
        Assert.True(await new AcademicDocxExporter().ExportAsync(snapshot, docx) > 0);
        Assert.True(await new AcademicPdfExporter().ExportAsync(snapshot, pdf) > 0);
        using (var package = ZipFile.OpenRead(docx))
        {
            using var stream = package.GetEntry("word/document.xml")!.Open();
            var xml = XDocument.Load(stream);
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            Assert.NotEmpty(xml.Descendants(w + "tbl"));
            Assert.Contains("Evidence [1]", string.Concat(xml.Descendants(w + "t").Select(e => e.Value)));
        }

        Assert.Contains(snapshot.Sections.SelectMany(s => s.Blocks).SelectMany(b => b.TableRows ?? []),
            r => r.VisibleCells.Contains("Evidence [1]"));
        var health = await h.RecoverySvc.AssessHealthAndPreviewRecoveryAsync(h.WorkspaceId);
        Assert.DoesNotContain(health.Findings, f => f.ActionKind == RecoveryActionKind.PruneGhostCitationAnchor && f.TargetEntityId == anchor.Id);

        await h.DocSvc.SaveSectionContentAsync(new(h.WorkspaceId, h.Sec11Id,
            new(1, [new("paragraph", Runs: [new("Revised narrative without a citation.")])]),
            "Revised narrative without a citation.", restored.ConcurrencyVersion));
        Assert.Empty((await h.CiteSvc.BuildBibliographyReportAsync(h.WorkspaceId)).CitedReferences);
        Assert.Equal(0, (await h.RefLib.GetByIdAsync(h.WorkspaceId, reference.Id))!.CitationUsageCount);
        Assert.Equal(0, Assert.Single(await h.RefLib.ListForWorkspaceAsync(h.WorkspaceId)).CitationUsageCount);
        await using var db = storage.ContextFactory.CreateDbContext();
        Assert.True(await db.DocumentCitationAnchors.AnyAsync(a => a.Id == anchor.Id));
        health = await h.RecoverySvc.AssessHealthAndPreviewRecoveryAsync(h.WorkspaceId);
        Assert.Contains(health.Findings, f => f.TargetEntityId == anchor.Id && !f.CanAutoApply && f.RequiresConfirmation);
    }

    [Fact]
    public async Task CurrentCitationConcentration_ExcludesHistoricalRows_Uses94VisibleWorks()
    {
        using var storage = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(storage);
        var references = new List<WorkspaceReferenceDto>();
        for (var i = 0; i < 7; i++) references.Add(await h.AddRefAsync($"Evidence Diversity Study {i}", $"Author{i}", "Researcher", 2020 + i));
        var runs = new List<StructuredInlineRun>();
        var expected = new[] { 36, 34, 5, 5, 5, 5, 4 };
        for (var source = 0; source < expected.Length; source++)
            for (var occurrence = 0; occurrence < expected[source]; occurrence++)
            {
                var anchor = (await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, h.Sec11Id, [references[source].Id])))[0];
                runs.Add(new("Evidence "));
                runs.Add(new(anchor.FormattedInTextLabel, CitationAnchorId: anchor.Id));
            }
        for (var i = 0; i < 36; i++)
            await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, h.Sec11Id, [references[i % 7].Id]));
        var section = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        await h.DocSvc.SaveSectionContentAsync(new(h.WorkspaceId, h.Sec11Id,
            new(1, [new("paragraph", Runs: runs)]), string.Concat(runs.Select(r => r.Text)), section.ConcurrencyVersion));
        var report = await h.CiteSvc.BuildBibliographyReportAsync(h.WorkspaceId);
        Assert.Equal(94, report.CitedReferences.Sum(r => r.CitationCount));
        Assert.Equal(70, report.CitedReferences.OrderByDescending(r => r.CitationCount).Take(2).Sum(r => r.CitationCount));
        Assert.Equal(7, report.CitedReferences.Count);
        var health = await h.RecoverySvc.AssessHealthAndPreviewRecoveryAsync(h.WorkspaceId);
        var advisory = Assert.Single(health.Findings, f => f.SectionHeading == "Manuscript Evidence Diversity");
        Assert.Contains("70/94", advisory.Reason);
        Assert.Equal(36, health.Findings.Count(f => f.ActionKind == RecoveryActionKind.PruneGhostCitationAnchor));
        Assert.All(health.Findings.Where(f => f.ActionKind == RecoveryActionKind.PruneGhostCitationAnchor), f => Assert.False(f.CanAutoApply));
        await using var db = storage.ContextFactory.CreateDbContext();
        Assert.Equal(130, await db.DocumentCitationAnchors.CountAsync(a => a.WorkspaceId == h.WorkspaceId));
        var output = @"D:\SkiliteScholarDesktop\TestOutputs\Phase7E4B_IntegrityRegression";
        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, $"citation-reconciliation-{Guid.NewGuid():N}.json"), JsonSerializer.Serialize(new
        {
            Scope = "Current active manuscript structured content; stored disconnected rows preserved",
            StoredRows = 130, VisibleWorks = report.CitedReferences.Sum(r => r.CitationCount),
            DistinctSources = report.CitedReferences.Count, DisconnectedRows = 36,
            Findings = health.Findings
        }, new JsonSerializerOptions { WriteIndented = true }));

    }
}

public sealed class Phase7E4BContextTests
{
    [Fact]
    public void RichCellEdits_PreserveSuppliedIdentityAndRejectAmbiguousChanges()
    {
        var id = Guid.NewGuid();
        IReadOnlyList<StructuredInlineRun> original = [new("Evidence "), new("[1]", Bold: true, CitationAnchorId: id)];
        Assert.True(RichTableCellEditor.TryRewrite(original, "Updated evidence [1] with context", out var rewritten));
        Assert.Equal(id, Assert.Single(rewritten, r => r.CitationAnchorId.HasValue).CitationAnchorId);
        Assert.True(Assert.Single(rewritten, r => r.CitationAnchorId.HasValue).Bold);
        Assert.False(RichTableCellEditor.TryRewrite(original, "Evidence [2]", out _));
        Assert.False(RichTableCellEditor.TryRewrite(original, "Evidence [1] and [1]", out _));
        Assert.True(RichTableCellEditor.TryRewrite([new("Ordinary [7]")], "Ordinary [8]", out var numeric));
        Assert.All(numeric, r => Assert.Null(r.CitationAnchorId));
    }

    [Fact]
    public void CaptionNormalization_UsesMetadataWithoutChangingOtherNumericText()
    {
        var blocks = new List<StructuredBlock>
        {
            new("paragraph", Runs: [new("The threshold is 2.1 and the sample date is 2024.")]),
            new("paragraph", Runs: [new("Table 2.1: Evidence Comparison", Bold: true)]),
            new("table", TableCaption: "Table 2.1: Evidence Comparison", TableRows: [new(["Measure"]), new(["Value"])])
        };
        var normalized = AcademicTableCaptionNormalizer.Normalize(blocks);
        Assert.Equal(2, normalized.Count);
        Assert.Equal("Evidence Comparison", normalized[1].TableCaption);
        Assert.Equal("The threshold is 2.1 and the sample date is 2024.", normalized[0].Runs![0].Text);
        Assert.Equal(3, blocks.Count); // Compilation never mutates stored manuscript blocks.
        var citationCaption = blocks[1] with { Runs = [new("Table 2.1: Evidence Comparison", CitationAnchorId: Guid.NewGuid())] };
        Assert.Equal(2, AcademicTableCaptionNormalizer.Normalize([citationCaption, blocks[2]]).Count);
    }

    [Fact]
    public void CitationInventory_CountsGroupedWorksAndRepeatedAppearances_WithoutCountingDisconnectedRows()
    {
        var sectionId = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var a = new DocumentCitationAnchor { Id = Guid.NewGuid(), ResearchDocumentSectionId = sectionId, ReferenceId = first, CitationGroupKey = "group" };
        var b = new DocumentCitationAnchor { Id = Guid.NewGuid(), ResearchDocumentSectionId = sectionId, ReferenceId = second, CitationGroupKey = "group" };
        var disconnected = new DocumentCitationAnchor { Id = Guid.NewGuid(), ResearchDocumentSectionId = sectionId, ReferenceId = first, CitationGroupKey = "old" };
        var section = new ResearchDocumentSection
        {
            Id = sectionId, LastSavedUtc = DateTime.UtcNow,
            StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1,
                [new("paragraph", Runs: [new("[1,2]", CitationAnchorId: a.Id), new(" Later evidence "), new("[1,2]", CitationAnchorId: a.Id)])]))
        };
        var counts = CurrentCitationInventory.CountWorks([section], [a, b, disconnected]);
        Assert.Equal(2, counts[first]);
        Assert.Equal(2, counts[second]);
        section.StructuredContentJson = JsonSerializer.Serialize(StructuredSectionContent.Empty);
        Assert.Empty(CurrentCitationInventory.CountWorks([section], [a, b, disconnected]));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not-json")]
    public void CitationInventory_LegacyFallbackDoesNotLoseStoredAssociations(string legacyJson)
    {
        var section = new ResearchDocumentSection { Id = Guid.NewGuid(), StructuredContentJson = legacyJson };
        var anchor = new DocumentCitationAnchor { Id = Guid.NewGuid(), ReferenceId = Guid.NewGuid(), ResearchDocumentSectionId = section.Id };
        Assert.Equal(1, CurrentCitationInventory.CountWorks([section], [anchor])[anchor.ReferenceId!.Value]);
    }

    [Theory]
    [InlineData("See Figure 2.1.", false)]
    [InlineData("As shown in Fig. 2.1, these factors interact.", false)]
    [InlineData("The relationships are illustrated in Figure 2.1.", false)]
    [InlineData("See Figure 3.", true)]
    public void FigureTargets_ResolveAcrossSectionsAndDetectMissingNumbers(string text, bool exists)
    {
        var findings = AcademicQualityAnalyzer.DetectMissingArtefacts([new("paragraph", Runs: [new(text)])], "Review",
            documentFigureLabels: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Figure 3" });
        Assert.Equal(!exists, findings.Any(f => f.ExpectedArtefactType == "Figure"));
    }

    [Theory]
    [InlineData("The literature review will examine mobile applications used by previous researchers.", false)]
    [InlineData("The reviewed system was developed using MySQL.", false)]
    [InlineData("The proposed project excludes mobile applications.", false)]
    [InlineData("A mobile application may be considered in future work.", false)]
    [InlineData("The proposed system will include an Android app.", true)]
    [InlineData("Previous studies used MySQL, while the proposed system will use PostgreSQL.", true)]
    [InlineData("The proposed system will use MySQL [1].", true)]
    [InlineData("The literature review examines MySQL. The proposed system will use MySQL.", true)]
    public void DecisionContext_DistinguishesLiteratureAndCommitments(string text, bool expected)
    {
        var findings = ResearchDecisionGovernor.DetectDecisionConflicts("Data collection", AcademicSectionPurpose.General, text, []);
        Assert.Equal(expected, findings.Any(f => f.Code is "DEC_UNCONFIRMED_PLATFORM" or "DEC_UNCONFIRMED_DATABASE"));
    }

    [Fact]
    public void MissingFigure_PracticalCombinedTableAndFigureSentenceIsDetected()
    {
        var findings = AcademicQualityAnalyzer.DetectMissingArtefacts(
            [new("paragraph", Runs: [new("These relationships are summarised in Table 2.1 and illustrated in Figure 2.1.")])], "Framework");
        Assert.Contains(findings, f => f.ExpectedArtefactType == "Figure");
    }

    [Fact]
    public void LegacyTableNumbers_AreNotInferredAsCitationIdentity()
    {
        var content = JsonSerializer.Deserialize<StructuredSectionContent>(
            "{\"Version\":1,\"Blocks\":[{\"BlockType\":\"table\",\"TableRows\":[{\"Cells\":[\"[42]\",\"2024\"]}]}]}")!;
        Assert.All(StructuredContentTraversal.EnumerateRuns(content.Blocks), r => Assert.Null(r.CitationAnchorId));
        Assert.Equal("[42]", content.Blocks[0].TableRows![0].VisibleCells[0]);
    }
}
