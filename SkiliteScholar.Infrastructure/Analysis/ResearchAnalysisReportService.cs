using System.Text;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Writer;

namespace SkiliteScholar.Infrastructure.Analysis;

/// <summary>
/// Connects deterministic Research Analysis results with optional AI academic interpretation
/// and existing Research Writer report sections (respecting the active institutional template
/// without hardcoding Chapter 4 or overwriting existing manuscript text).
/// </summary>
public sealed class ResearchAnalysisReportService(
    IAiGenerationService aiGeneration,
    ICurrentUserContext currentUser,
    IResearchDocumentService documentService,
    IStatisticalChartRenderer chartRenderer,
    ILogger<ResearchAnalysisReportService> logger,
    IWorkspaceStorageService? workspaceStorage = null,
    IDocumentTableService? documentTableService = null,
    IDocumentFigureService? documentFigureService = null,
    IStatisticalAnalysisService? statisticalAnalysisService = null,
    SkiliteScholar.Application.Questionnaires.IQuestionnaireWorkbenchService? questionnaireService = null) : IResearchAnalysisReportService
{
    public async Task<(bool Succeeded, string Message)> InsertQuestionnaireAppendixAsync(Guid workspaceId, Guid questionnaireId,
        Guid targetSectionId, CancellationToken cancellationToken = default)
    {
        if (questionnaireService is null) return (false, "Questionnaire service is unavailable.");
        var questionnaire = await questionnaireService.GetByIdAsync(workspaceId, questionnaireId, cancellationToken).ConfigureAwait(false);
        if (questionnaire is null || questionnaire.Status == SkiliteScholar.Domain.Questionnaires.QuestionnaireStatus.Archived)
            return (false, "Select an active questionnaire in this workspace.");
        if (questionnaire.InstrumentApproval is not (SkiliteScholar.Application.Questionnaires.InstrumentApprovalState.Approved
            or SkiliteScholar.Application.Questionnaires.InstrumentApprovalState.ReadyForCollection))
            return (false, "Approve the current questionnaire instrument before adding it to an appendix. Local approval does not establish institutional ethics approval.");
        var section = await documentService.GetSectionAsync(workspaceId, targetSectionId, cancellationToken).ConfigureAwait(false);
        if (section is null || section.Classification != SkiliteScholar.Domain.Templates.SectionClassification.Appendix)
            return (false, "Choose an Appendix section permitted by the active institutional document. No appendix section is created automatically.");
        var label = questionnaire.IsSimulated ? SkiliteScholar.Application.Questionnaires.QuestionnaireClassification.SimulatedLabel + " | " : "";
        var heading = label + "Questionnaire: " + questionnaire.Title;
        var design = await questionnaireService.GetInstrumentDesignAsync(workspaceId, questionnaireId, cancellationToken).ConfigureAwait(false);
        var rendered = QuestionnaireInstrumentRendering.Build(questionnaire, design, QuestionnaireExportAudience.Respondent);
        var inserted = new[] { new StructuredBlock("heading2", Runs: [new(heading)], QuestionnaireInstrumentId: questionnaireId) }
            .Concat(rendered).ToArray();
        var content = section.Content ?? StructuredSectionContent.Empty;
        // A stable source identity prevents duplicate insertion even when the instrument is renamed.
        if ((content.Blocks ?? []).Any(b => b.QuestionnaireInstrumentId == questionnaireId))
            return (false, "This questionnaire is already present in the selected appendix. Review its existing content instead of inserting a duplicate.");
        var blocks = (content.Blocks ?? []).Concat(inserted).ToArray();
        var result = await documentService.SaveSectionContentAsync(new(workspaceId, section.Id, content with { Blocks = blocks },
            string.Join("\n", new[] { section.PlainTextSnapshot, QuestionnaireInstrumentRendering.PlainText(inserted) }), section.ConcurrencyVersion), cancellationToken).ConfigureAwait(false);
        return (result.Succeeded, result.Succeeded ? "Inserted the selected questionnaire instrument into its appendix; respondent rows were not included." : result.ErrorMessage ?? "Appendix insertion failed.");
    }
    public async Task<(bool Succeeded, string Content, string? ModelUsed, string? ErrorMessage)> GenerateAcademicInterpretationAsync(
        Guid workspaceId,
        StatisticalAnalysisResultDto result,
        string interpretationMode,
        CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated || !currentUser.ResearcherId.HasValue)
        {
            return (false, string.Empty, null, "Sign in to your Starter or paid account to use optional AI academic interpretation. Deterministic statistical results remain available offline.");
        }

        var sb = new StringBuilder();
        sb.AppendLine($"You are an academic research methodologist assisting with: {interpretationMode}.");
        sb.AppendLine("STRICT RULES:");
        sb.AppendLine("1. Use ONLY the exact computed statistical values supplied below. Never invent or alter numbers, p-values, or sample sizes.");
        sb.AppendLine("2. Do not confuse correlation with causation.");
        sb.AppendLine("3. Do not generalize small or convenience samples to entire populations.");
        sb.AppendLine("4. Acknowledge any stated statistical limitations.");
        sb.AppendLine();
        sb.AppendLine($"Method: {result.MethodDisplayName}");
        sb.AppendLine($"Variable / Question: {result.VariableSummaryTitle}");
        sb.AppendLine($"Source: {result.ProvenanceSummary}");
        sb.AppendLine($"Sample Size: {result.SampleSize}, Valid: {result.ValidCount}, Missing: {result.MissingCount}, Excluded: {result.ExcludedCount}");
        if (!string.IsNullOrWhiteSpace(result.PrimaryStatisticLabel) && result.PrimaryStatisticValue.HasValue)
        {
            sb.AppendLine($"Primary Statistic: {result.PrimaryStatisticLabel} = {result.PrimaryStatisticValue:F4}, p = {(result.PValue.HasValue ? result.PValue.Value.ToString("F4") : "N/A")}");
        }
        foreach (var t in result.Tables)
        {
            sb.AppendLine($"Table: {t.Title}");
            sb.AppendLine(string.Join(" | ", t.Headers));
            foreach (var r in t.Rows.Take(20)) sb.AppendLine(string.Join(" | ", r));
        }
        if (result.AssumptionsAndLimitations.Count > 0)
        {
            sb.AppendLine("Limitations:");
            foreach (var lim in result.AssumptionsAndLimitations) sb.AppendLine($"- {lim}");
        }

        try
        {
            var resp = await aiGeneration.GenerateTextAsync(
                new AiExecutionRouteOverride(TaskRole: AiTaskRole.ResearchAssistant),
                "Write concise, rigorous, evidence-grounded academic interpretation based strictly on the provided deterministic statistical output.",
                sb.ToString(),
                workspaceId: workspaceId,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (!resp.Succeeded)
            {
                return (false, string.Empty, resp.ReturnedModelId,
                    $"AI interpretation could not be generated ({resp.ErrorMessage ?? "provider unavailable"}). Your deterministic statistical results remain unaffected and fully usable offline.");
            }

            return (true, resp.Content, resp.ReturnedModelId, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Optional AI academic interpretation failed for workspace {WorkspaceId}", workspaceId);
            return (false, string.Empty, null,
                $"AI interpretation is currently unavailable ({ex.Message}). Your deterministic statistical results remain unaffected and fully usable offline.");
        }
    }

    public async Task<(bool Succeeded, string Message)> InsertResultIntoReportAsync(
        Guid workspaceId,
        Guid targetSectionId,
        StatisticalAnalysisResultDto result,
        ChartCustomizationOptions? chartOptions,
        string? academicInterpretation,
        bool includeChart,
        bool includeTable,
        bool includeInterpretation,
        CancellationToken cancellationToken = default)
        => await InsertResultCoreAsync(
            workspaceId, targetSectionId, result, chartOptions, academicInterpretation,
            includeChart, includeTable, includeInterpretation, analysisRunId: null, datasetRevisionAtRun: null, cancellationToken).ConfigureAwait(false);

    public async Task<(bool Succeeded, string Message)> InsertSavedAnalysisRunIntoReportAsync(
        Guid workspaceId,
        Guid targetSectionId,
        Guid analysisRunId,
        bool includeChart,
        bool includeTable,
        bool includeInterpretation,
        bool allowStaleOverride = false,
        CancellationToken cancellationToken = default)
    {
        if (statisticalAnalysisService is null)
        {
            return (false, "Statistical analysis service is not available.");
        }

        var runs = await statisticalAnalysisService.ListSavedRunsAsync(workspaceId, cancellationToken: cancellationToken).ConfigureAwait(false);
        var run = runs.FirstOrDefault(r => r.Id == analysisRunId);
        if (run is null)
        {
            return (false, "The selected statistical analysis snapshot was not found in the active workspace.");
        }

        if (run.IsPotentiallyStale && !allowStaleOverride)
        {
            return (false,
                $"Analysis snapshot \"{run.Title}\" is stale (run on dataset revision {run.DatasetRevisionAtRun}, current revision is {run.CurrentDatasetRevision}). Re-run the analysis or explicitly confirm stale insertion.");
        }

        if (run.Result is null)
        {
            return (false, $"Analysis snapshot \"{run.Title}\" does not contain valid computed statistical results.");
        }

        return await InsertResultCoreAsync(
            workspaceId,
            targetSectionId,
            run.Result,
            run.ChartOptions,
            run.AcademicInterpretation,
            includeChart,
            includeTable,
            includeInterpretation,
            analysisRunId: run.Id,
            datasetRevisionAtRun: run.DatasetRevisionAtRun,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<(bool Succeeded, string Message)> InsertResultCoreAsync(
        Guid workspaceId,
        Guid targetSectionId,
        StatisticalAnalysisResultDto result,
        ChartCustomizationOptions? chartOptions,
        string? academicInterpretation,
        bool includeChart,
        bool includeTable,
        bool includeInterpretation,
        Guid? analysisRunId,
        int? datasetRevisionAtRun,
        CancellationToken cancellationToken)
    {
        try
        {
            var doc = await documentService.GetOrInitializeForWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
            var targetSummary = doc.Sections.FirstOrDefault(s => s.Id == targetSectionId);
            if (targetSummary is null)
            {
                return (false, "No eligible section was found in the active Research Writer document.");
            }

            if (!includeTable && !includeChart && !(includeInterpretation && !string.IsNullOrWhiteSpace(academicInterpretation)))
            {
                return (false, "Select at least one component (table, chart, or interpretation) to insert.");
            }

            var insertedParts = new List<string>();
            var readableSource = (result.IsSimulated ? SkiliteScholar.Application.Questionnaires.QuestionnaireClassification.SimulatedLabel + " | " : "")
                + result.QuestionnaireTitle + $" | revision {result.DatasetRevision} | valid n = {result.ValidCount}"
                + (string.IsNullOrWhiteSpace(result.TargetPopulation) ? "" : " | " + result.TargetPopulation)
                + (string.IsNullOrWhiteSpace(result.ResearchPurpose) ? "" : " | " + result.ResearchPurpose);

            // 1. Insert verified statistical table(s) via DocumentTableService so they receive Table X.Y numbering & List of Tables tracking
            if (includeTable && result.Tables.Count > 0)
            {
                if (documentTableService is not null)
                {
                    foreach (var t in result.Tables)
                    {
                        var sourceNote = string.IsNullOrWhiteSpace(t.Footnote)
                            ? $"Source: {readableSource}"
                            : $"Source: {readableSource}. {t.Footnote}";
                        var tblRes = await documentTableService.InsertCustomTableIntoSectionAsync(
                            new InsertCustomTableIntoSectionRequest(
                                WorkspaceId: workspaceId,
                                DocumentId: doc.Id,
                                SectionId: targetSummary.Id,
                                Caption: t.Title,
                                Headers: t.Headers,
                                Rows: t.Rows,
                                SourceAttribution: sourceNote,
                                InsertCrossReferenceSentence: false,
                                AnalysisRunId: analysisRunId,
                                DatasetRevisionAtRun: datasetRevisionAtRun),
                            cancellationToken).ConfigureAwait(false);
                        if (!tblRes.Succeeded)
                        {
                            return (false, tblRes.ErrorMessage ?? "Could not insert statistical table.");
                        }
                    }
                }
                else
                {
                    var detail = await documentService.GetSectionAsync(workspaceId, targetSummary.Id, cancellationToken).ConfigureAwait(false);
                    if (detail is not null)
                    {
                        var blocks = detail.Content.Blocks.ToList();
                        var t = result.Tables[0];
                        var tableRows = new List<StructuredTableRow> { new(t.Headers) };
                        foreach (var row in t.Rows) tableRows.Add(new StructuredTableRow(row));
                        blocks.Add(new StructuredBlock("paragraph", Runs: [new StructuredInlineRun($"{t.Title} (n = {result.ValidCount}; Source: {readableSource})", Bold: true)]));
                        blocks.Add(new StructuredBlock("table", TableRows: tableRows, TableCaption: t.Title, TableSourceAttribution: readableSource, AnalysisRunId: analysisRunId, DatasetRevisionAtRun: datasetRevisionAtRun));
                        await documentService.SaveSectionContentAsync(new SaveSectionContentRequest(
                            workspaceId, detail.Id, detail.Content with { Blocks = blocks }, detail.PlainTextSnapshot, detail.ConcurrencyVersion), cancellationToken).ConfigureAwait(false);
                    }
                }
                insertedParts.Add(result.Tables.Count > 1 ? $"{result.Tables.Count} statistical tables" : "statistical table");
            }

            // 2. Render & persist statistical chart PNG/SVG into workspace storage and register a real DocumentFigureAnchor
            if (includeChart)
            {
                var rendered = chartRenderer.RenderChart(result, chartOptions ?? new ChartCustomizationOptions(result.RecommendedChartType));
                if (workspaceStorage is not null && documentFigureService is not null && rendered.PngBytes is { Length: > 0 } && currentUser.ResearcherId.HasValue)
                {
                    var chartsDir = Path.Combine(workspaceStorage.GetWorkspaceRootPath(currentUser.ResearcherId.Value, workspaceId), "Charts");
                    Directory.CreateDirectory(chartsDir);
                    var fileBase = $"stat_{(analysisRunId ?? Guid.NewGuid()):N}_{DateTime.UtcNow:yyyyMMddHHmmss}";
                    var pngRel = Path.Combine("Charts", $"{fileBase}.png").Replace('\\', '/');
                    var pngFull = Path.Combine(chartsDir, $"{fileBase}.png");
                    await File.WriteAllBytesAsync(pngFull, rendered.PngBytes, cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(rendered.SvgMarkup))
                    {
                        var svgFull = Path.Combine(chartsDir, $"{fileBase}.svg");
                        await File.WriteAllTextAsync(svgFull, rendered.SvgMarkup, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
                    }

                    var displayScale = Math.Min(1d, Math.Min(620d / rendered.Width, 420d / rendered.Height));
                    await documentFigureService.InsertRenderedImageFigureIntoSectionAsync(
                        new InsertRenderedImageFigureRequest(
                            WorkspaceId: workspaceId,
                            SectionId: targetSummary.Id,
                            Caption: rendered.Caption,
                            RelativeWorkspaceImagePath: pngRel,
                            WidthPx: Math.Max(1, (int)Math.Round(rendered.Width * displayScale)),
                            HeightPx: Math.Max(1, (int)Math.Round(rendered.Height * displayScale)),
                            SourceAttribution: $"Source: {readableSource}",
                            InsertCrossReferenceSentence: false,
                            AnalysisRunId: analysisRunId,
                            DatasetRevisionAtRun: datasetRevisionAtRun),
                        cancellationToken).ConfigureAwait(false);
                    insertedParts.Add("statistical chart figure");
                }
                else
                {
                    var detail = await documentService.GetSectionAsync(workspaceId, targetSummary.Id, cancellationToken).ConfigureAwait(false);
                    if (detail is not null)
                    {
                        var blocks = detail.Content.Blocks.ToList();
                        blocks.Add(new StructuredBlock("paragraph", Runs: [new StructuredInlineRun($"[{rendered.Caption}]", Italic: true)]));
                        var plain = string.IsNullOrWhiteSpace(detail.PlainTextSnapshot) ? $"[{rendered.Caption}]" : $"{detail.PlainTextSnapshot.TrimEnd()}\n\n[{rendered.Caption}]";
                        await documentService.SaveSectionContentAsync(new SaveSectionContentRequest(
                            workspaceId, detail.Id, detail.Content with { Blocks = blocks }, plain, detail.ConcurrencyVersion), cancellationToken).ConfigureAwait(false);
                    }
                    insertedParts.Add("figure caption & provenance");
                }
            }

            // 3. Append academic interpretation paragraph if requested
            if (includeInterpretation && !string.IsNullOrWhiteSpace(academicInterpretation))
            {
                if (result.IsSimulated) academicInterpretation = SkiliteScholar.Application.Questionnaires.QuestionnaireClassification.SimulatedLabel + "\n" + academicInterpretation;
                var detail = await documentService.GetSectionAsync(workspaceId, targetSummary.Id, cancellationToken).ConfigureAwait(false);
                if (detail is not null)
                {
                    var blocks = detail.Content.Blocks.ToList();
                    blocks.Add(new StructuredBlock(
                        "paragraph",
                        "Justify",
                        Runs: [new StructuredInlineRun(academicInterpretation.Trim())], AnalysisRunId: analysisRunId, DatasetRevisionAtRun: datasetRevisionAtRun));
                    var plain = string.IsNullOrWhiteSpace(detail.PlainTextSnapshot)
                        ? academicInterpretation.Trim()
                        : $"{detail.PlainTextSnapshot.TrimEnd()}\n\n{academicInterpretation.Trim()}";
                    var saveRes = await documentService.SaveSectionContentAsync(new SaveSectionContentRequest(
                        WorkspaceId: workspaceId,
                        SectionId: detail.Id,
                        Content: detail.Content with { Blocks = blocks },
                        PlainTextSnapshot: plain,
                        ExpectedConcurrencyVersion: detail.ConcurrencyVersion), cancellationToken).ConfigureAwait(false);
                    if (!saveRes.Succeeded)
                    {
                        return (false, saveRes.ErrorMessage ?? "Could not save academic interpretation.");
                    }
                }
                insertedParts.Add("academic interpretation");
            }

            return (true, $"Appended {string.Join(", ", insertedParts)} into \"{targetSummary.Title}\" without overwriting existing manuscript content.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to insert analysis result into report section {SectionId}", targetSectionId);
            return (false, $"Could not insert into report: {ex.Message}");
        }
    }
}
