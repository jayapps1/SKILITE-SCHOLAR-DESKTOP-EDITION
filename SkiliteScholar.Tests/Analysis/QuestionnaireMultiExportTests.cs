using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Infrastructure.Export;
using SkiliteScholar.Infrastructure.Questionnaires;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    [Fact]
    public async Task PartB_MultipleLongInstruments_ExportIndependentRealTablesAndPaginatedDocxPdf()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950292", "Synthetic multiple export");
        var ids = new List<Guid>();
        for (var instrument = 0; instrument < 2; instrument++)
        {
            var gridId = Guid.NewGuid();
            var questions = new List<SaveQuestionnaireQuestionRequest>
            {
                new(gridId, "Service grid", "Q01", "Rate each documented service", QuestionnaireQuestionType.MultipleChoiceGrid, true, 0, [])
                { Design = new(gridId, null, QuestionnaireItemOrigin.ResearcherCreated) { GridRows = ["Availability", "Accessibility"], GridColumns = ["Good", "Adequate", "Poor"] } }
            };
            for (var item = 1; item <= 16; item++)
                questions.Add(new(Guid.NewGuid(), "Detailed service review", $"Q{item + 1:00}",
                    $"Item {item}: " + string.Concat(Enumerable.Repeat("Describe the service experience during the last month and explain one concrete observation. ", 7)),
                    QuestionnaireQuestionType.LongText, false, item, []));
            var design = QuestionnaireInstrumentDesign.Empty with { Introduction = $"Independent population {instrument + 1}",
                ConsentWording = "Participation is voluntary.", ClosingStatement = $"END-OF-INSTRUMENT-{instrument + 1}" };
            var q = await env.Questionnaires.CreateAuthoredAsync(workspace.Id,
                new($"Independent instrument {instrument + 1}", null, $"Population {instrument + 1}", "Synthetic export verification", design, questions));
            q = await env.Questionnaires.SetInstrumentApprovalAsync(workspace.Id, q.Id, q.DatasetRevision, InstrumentApprovalState.Approved);
            ids.Add(q.Id);
        }
        var exporter = new QuestionnaireInstrumentExportService(env.Questionnaires,
            new DocumentExportProfileService(env.Scope.ContextFactory, env.CurrentUser, env.Clock), new AcademicDocxExporter(), new AcademicPdfExporter());
        var snapshot = await exporter.PreviewAsync(workspace.Id, ids, QuestionnaireExportAudience.Respondent);
        Assert.Equal(2, snapshot.Sections.Count);
        Assert.True(snapshot.Pages.Count > 2);
        Assert.All(snapshot.Sections, section => Assert.Single(section.Blocks, b => b.BlockType == "table"));
        var directory = Path.Combine(Directory.GetCurrentDirectory(), "TestOutputs", "Phase7E4B1E_PartB_QuestionnaireGeneration", "Exports");
        Directory.CreateDirectory(directory);
        var docx = Path.Combine(directory, "synthetic-multiple-long-grid-instruments.docx");
        var pdf = Path.Combine(directory, "synthetic-multiple-long-grid-instruments.pdf");
        await exporter.ExportAsync(workspace.Id, ids, QuestionnaireExportAudience.Respondent, ExportFormat.Docx, docx);
        await exporter.ExportAsync(workspace.Id, ids, QuestionnaireExportAudience.Respondent, ExportFormat.Pdf, pdf);
        using (var document = WordprocessingDocument.Open(docx, false))
        {
            var body = document.MainDocumentPart!.Document!.Body!;
            Assert.Equal(2, body.Descendants<Table>().Count());
            Assert.Contains("END-OF-INSTRUMENT-1", body.InnerText); Assert.Contains("END-OF-INSTRUMENT-2", body.InnerText);
            Assert.All(ids, id => Assert.DoesNotContain(id.ToString(), body.InnerText));
            Assert.DoesNotContain("Researcher review:", body.InnerText);
        }
        using var pdfDocument = UglyToad.PdfPig.PdfDocument.Open(pdf);
        Assert.True(pdfDocument.NumberOfPages > 2);
        var text = string.Join("\n", pdfDocument.GetPages().Select(p => p.Text));
        Assert.Contains("Independent instrument 1", text); Assert.Contains("Independent instrument 2", text);
        Assert.Contains("END-OF-INSTRUMENT-1", text); Assert.Contains("END-OF-INSTRUMENT-2", text);
        Assert.Contains("Accessibility", text);
        Assert.All(ids, id => Assert.DoesNotContain(id.ToString(), text));
        foreach (var page in pdfDocument.GetPages())
            Assert.All(page.Letters.Where(letter => !string.IsNullOrWhiteSpace(letter.Value)), letter =>
            {
                Assert.True(letter.BoundingBox.Left >= -1 && letter.BoundingBox.Right <= page.Width + 1);
                Assert.True(letter.BoundingBox.Bottom >= -1 && letter.BoundingBox.Top <= page.Height + 1);
            });
    }
}
