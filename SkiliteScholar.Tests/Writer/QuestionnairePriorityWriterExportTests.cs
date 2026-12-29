using System.IO.Compression;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Tests.Helpers;
using UglyToad.PdfPig;

namespace SkiliteScholar.Tests.Writer;

public sealed partial class Phase7B5DAcademicDocumentCompilationTests
{
    [Fact]
    public async Task PriorityQuestionnaires_ApprovedWriterContextAcrossDatasets_SimulatedDocxPdfExports()
    {
        using var scope = new IsolatedStorageScope(); var h = await DsamsHarness.CreateAsync(scope);
        var workbench = h.Services.GetRequiredService<IQuestionnaireWorkbenchService>();
        var analysis = h.Services.GetRequiredService<IStatisticalAnalysisService>();
        var reports = h.Services.GetRequiredService<IResearchAnalysisReportService>();
        var saved = new List<SavedAnalysisRunDto>();
        var questionIds = new List<Guid>(); var questionnaireIds = new List<Guid>();
        int aiBefore;
        await using (var db = scope.ContextFactory.CreateDbContext()) aiBefore = await db.AiUsageRecords.CountAsync();
        foreach (var purpose in new[] { "Requirements", "Evaluation" })
        {
            var q = await workbench.CreateAsync(h.WorkspaceId, new(purpose + " simulated survey")); var item = Guid.NewGuid();
            questionIds.Add(item); questionnaireIds.Add(q.Id);
            q = await workbench.SaveQuestionsAsync(h.WorkspaceId, q.Id, [new(item, "Feedback", "Q01", "Q01. Service feedback", QuestionnaireQuestionType.SingleChoice, false, 0, ["Useful", "Needs work"])]);
            await workbench.ConfigureStudyAsync(h.WorkspaceId, q.Id, q.DatasetRevision, purpose == "Requirements" ? "Customers" : "Evaluators", purpose, true);
            var currentInstrument = (await workbench.GetByIdAsync(h.WorkspaceId, q.Id))!;
            await workbench.SetInstrumentApprovalAsync(h.WorkspaceId, q.Id, currentInstrument.DatasetRevision, InstrumentApprovalState.Approved);
            await workbench.BulkSaveRespondentsAsync(h.WorkspaceId, q.Id, [new(null, "R1", null, [new(item, "Useful")]), new(null, "R2", null, [new(item, "Needs work")])]);
            var result = (await analysis.AnalyseQuestionnairesAsync(new(h.WorkspaceId, [q.Id], IncludeSimulated: true))).Questionnaires.Single().Results.Single();
            saved.Add(await analysis.SaveAnalysisRunAsync(new(h.WorkspaceId, q.Id, purpose + " approved result", result,
                AcademicInterpretation: purpose + " fixture: one response per category; this is a software test.", Status: AnalysisFindingStatus.ApprovedFinding)));
            await analysis.SaveAnalysisRunAsync(new(h.WorkspaceId, q.Id, "UNAPPROVED SENTINEL", result, AcademicInterpretation: "MUST NOT ENTER WRITER"));
        }
        var contextEngine = h.Services.GetRequiredService<IResearchContextEngine>();
        var contextRequest = new BuildResearchContextRequest(h.WorkspaceId, "Summarise approved questionnaire findings", IncludeAcademicRetrieval: false, IncludeResearchStarter: false, IncludeActiveTemplate: false, IncludeResearchNotes: false);
        var context = await contextEngine.BuildContextAsync(contextRequest);
        Assert.Equal(2, context.StatisticalFindingSummaries!.Count);
        Assert.All(context.StatisticalFindingSummaries, f => { Assert.Equal(AnalysisFindingStatus.ApprovedFinding, f.Status); Assert.True(f.IsSimulated); Assert.Contains("Frequency=1", f.EvidenceSummary); });
        var prompt = h.Services.GetRequiredService<IResearchPromptBuilder>().BuildPrompt(context);
        var promptJson = JsonSerializer.Serialize(prompt);
        Assert.Contains("Requirements", promptJson); Assert.Contains("Evaluation", promptJson);
        Assert.Contains(QuestionnaireClassification.SimulatedLabel, promptJson); Assert.DoesNotContain("UNAPPROVED SENTINEL", promptJson);
        foreach (var run in saved)
        {
            var inserted = await reports.InsertSavedAnalysisRunIntoReportAsync(h.WorkspaceId, h.Sec31Id, run.Id, true, true, true);
            Assert.True(inserted.Succeeded, inserted.Message);
        }
        Assert.False((await reports.InsertQuestionnaireAppendixAsync(h.WorkspaceId, questionnaireIds[0], h.Sec31Id)).Succeeded);
        var appendixId = Guid.NewGuid();
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var sourceSection = await db.ResearchDocumentSections.SingleAsync(s => s.Id == h.Sec31Id);
            db.ResearchDocumentSections.Add(new SkiliteScholar.Domain.Writer.ResearchDocumentSection
            {
                Id = appendixId, ResearchDocumentId = sourceSection.ResearchDocumentId, Title = "Questionnaire Instruments",
                DisplayNumber = "A", DisplayOrder = 10, Classification = SkiliteScholar.Domain.Templates.SectionClassification.Appendix,
                CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }
        foreach (var questionnaireId in questionnaireIds)
        {
            var appendix = await reports.InsertQuestionnaireAppendixAsync(h.WorkspaceId, questionnaireId, appendixId);
            Assert.True(appendix.Succeeded, appendix.Message);
        }
        var appendixContent = await h.DocSvc.GetSectionAsync(h.WorkspaceId, appendixId);
        Assert.Contains("Requirements simulated survey", appendixContent!.PlainTextSnapshot);
        Assert.Contains("Evaluation simulated survey", appendixContent.PlainTextSnapshot);
        var output = Path.Combine(@"D:\SkiliteScholarDesktop\TestOutputs\Phase7E4B1A_QuestionnaireCorrections\Artifacts", "Writer-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(output);
        var compilation = new ExportCompilationRequest(h.WorkspaceId, IncludeCoverPage: false, IncludeTableOfContents: false);
        var docx = Path.Combine(output, "SimulatedQuestionnaireReport.docx"); var pdf = Path.Combine(output, "SimulatedQuestionnaireReport.pdf");
        var docxResult = await h.Exporter.ExportAsync(new(h.WorkspaceId, compilation, ExportFormat.Docx, docx, true));
        await File.WriteAllTextAsync(Path.Combine(output, "DocxExportResult.json"), JsonSerializer.Serialize(docxResult, new JsonSerializerOptions { WriteIndented = true }));
        Assert.True(docxResult.Succeeded, JsonSerializer.Serialize(docxResult));
        var pdfResult = await h.Exporter.ExportAsync(new(h.WorkspaceId, compilation, ExportFormat.Pdf, pdf, true));
        Assert.True(pdfResult.Succeeded, JsonSerializer.Serialize(pdfResult));
        using (var zip = ZipFile.OpenRead(docx))
        using (var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open())) Assert.Contains(QuestionnaireClassification.SimulatedLabel, await reader.ReadToEndAsync());
        using (var document = PdfDocument.Open(pdf)) Assert.Contains(QuestionnaireClassification.SimulatedLabel, string.Join(" ", document.GetPages().Select(p => p.Text)));
        var figureReport = await h.Services.GetRequiredService<IDocumentFigureService>().BuildListOfFiguresAsync(h.WorkspaceId);
        var chartPath = figureReport.Entries.First(f => !f.DiagramArtifactId.HasValue).RenderedPngFullPath!;
        Assert.All(figureReport.Entries.Where(f => !f.DiagramArtifactId.HasValue), figure =>
            Assert.All(questionnaireIds, questionnaireId => Assert.DoesNotContain(questionnaireId.ToString(), figure.Caption)));
        Assert.StartsWith(scope.RootDirectory, chartPath, StringComparison.OrdinalIgnoreCase);
        var temporarilyMoved = chartPath + ".isolated-test-backup";
        File.Move(chartPath, temporarilyMoved);
        try
        {
            var missingChart = await h.Compiler.CompileAsync(compilation);
            Assert.Contains(missingChart.Validation.Issues, issue => issue.IsBlockingError && issue.Category.Contains("Broken Visual"));
        }
        finally { File.Move(temporarilyMoved, chartPath); }
        await workbench.SaveRespondentAsync(h.WorkspaceId, questionnaireIds[0], new(null, "R3", null, [new(questionIds[0], "Useful")]));
        var refreshedContext = await contextEngine.BuildContextAsync(contextRequest);
        Assert.Single(refreshedContext.StatisticalFindingSummaries!);
        Assert.Equal(questionnaireIds[1], refreshedContext.StatisticalFindingSummaries![0].QuestionnaireId);
        await using (var db = scope.ContextFactory.CreateDbContext()) Assert.Equal(aiBefore, await db.AiUsageRecords.CountAsync());
        await File.WriteAllTextAsync(Path.Combine(output, "WriterIntegrationResults.json"), JsonSerializer.Serialize(new { context.StatisticalFindingSummaries, AfterUpdate = refreshedContext.StatisticalFindingSummaries, docx, pdf, aiBefore }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
