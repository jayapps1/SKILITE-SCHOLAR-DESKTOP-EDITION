using DocumentFormat.OpenXml.Packaging;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Infrastructure.Export;
using SkiliteScholar.Infrastructure.Questionnaires;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    [Fact]
    public async Task PartB_ApprovedStandaloneExports_ProduceRealDocxPdfAndExcludePrivateRowsAndIdentifiers()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950277", "Synthetic exports");
        var q = await env.Questionnaires.CreateAsync(workspace.Id, new("Customer experience — café"));
        var id = Guid.NewGuid();
        q = await env.Questionnaires.SaveQuestionsAsync(workspace.Id, q.Id,
            [new(id, "Experience", "Q01", "Describe your experience with the café service", QuestionnaireQuestionType.OpenEndedText, true, 0, [])]);
        var exporter = new QuestionnaireInstrumentExportService(env.Questionnaires,
            new DocumentExportProfileService(env.Scope.ContextFactory, env.CurrentUser, env.Clock), new AcademicDocxExporter(), new AcademicPdfExporter());
        await Assert.ThrowsAsync<InvalidOperationException>(() => exporter.PreviewAsync(workspace.Id, [q.Id], QuestionnaireExportAudience.Respondent));
        q = await env.Questionnaires.SaveInstrumentDesignAsync(workspace.Id, q.Id, q.DatasetRevision,
            QuestionnaireInstrumentDesign.Empty with { Introduction = "Voluntary synthetic customer study", Instructions = "Answer independently", ClosingStatement = "Thank you" }, "Initial export design");
        q = await env.Questionnaires.SetInstrumentApprovalAsync(workspace.Id, q.Id, q.DatasetRevision, InstrumentApprovalState.Approved);
        var preview = await exporter.PreviewAsync(workspace.Id, [q.Id], QuestionnaireExportAudience.Respondent);
        Assert.NotEmpty(preview.Pages);
        Assert.Contains(preview.Sections, s => s.PlainText.Contains("Voluntary synthetic"));
        var directory = Path.Combine(Directory.GetCurrentDirectory(), "TestOutputs", "Phase7E4B1E_PartB_QuestionnaireGeneration", "Exports");
        Directory.CreateDirectory(directory);
        var docx = Path.Combine(directory, "synthetic-customer-questionnaire.docx");
        var pdf = Path.Combine(directory, "synthetic-customer-questionnaire.pdf");
        Assert.True(await exporter.ExportAsync(workspace.Id, [q.Id], QuestionnaireExportAudience.Respondent, ExportFormat.Docx, docx) > 0);
        Assert.True(await exporter.ExportAsync(workspace.Id, [q.Id], QuestionnaireExportAudience.Respondent, ExportFormat.Pdf, pdf) > 0);
        using var document = WordprocessingDocument.Open(docx, false);
        var body = document.MainDocumentPart!.Document!.Body!.InnerText;
        Assert.Contains("café", body);
        Assert.Contains("Describe your experience", body);
        Assert.DoesNotContain(id.ToString(), body);
        Assert.DoesNotContain(q.Id.ToString(), body);
        Assert.DoesNotContain("Researcher review:", body);
        using var pdfDocument = UglyToad.PdfPig.PdfDocument.Open(pdf);
        var text = string.Join("\n", pdfDocument.GetPages().Select(p => p.Text));
        Assert.Contains("Describe your experience", text);
        Assert.DoesNotContain(id.ToString(), text);
    }

    [Fact]
    public async Task PartB_WriterContext_ExcludesDraftAndIncludesApprovedStructureWithoutInventedAdministration()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950278", "Synthetic Writer instrument context");
        var q = await env.Questionnaires.CreateAsync(workspace.Id, new("Approved instrument sentinel"));
        q = await env.Questionnaires.SaveQuestionsAsync(workspace.Id, q.Id,
            [new(Guid.NewGuid(), "Experience", "Q01", "Describe current service practices", QuestionnaireQuestionType.OpenEndedText, false, 0, [])]);
        var alignment = Alignment(env);
        Assert.DoesNotContain("Approved instrument sentinel", await alignment.ApprovedWriterContextAsync(workspace.Id));
        q = await env.Questionnaires.SetInstrumentApprovalAsync(workspace.Id, q.Id, q.DatasetRevision, InstrumentApprovalState.Approved);
        var context = await alignment.ApprovedWriterContextAsync(workspace.Id);
        Assert.Contains("Approved instrument sentinel", context);
        Assert.Contains("no collected responses", context);
        Assert.Contains("Do not claim administration", context);
        await env.Questionnaires.SetInstrumentApprovalAsync(workspace.Id, q.Id, q.DatasetRevision, InstrumentApprovalState.RevisionRequired);
        Assert.DoesNotContain("Approved instrument sentinel", await alignment.ApprovedWriterContextAsync(workspace.Id));
    }
}
