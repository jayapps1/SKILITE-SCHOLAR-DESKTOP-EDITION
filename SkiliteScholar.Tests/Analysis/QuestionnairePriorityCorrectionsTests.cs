using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Infrastructure.Analysis;
using SkiliteScholar.Infrastructure.Questionnaires;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    private sealed class ImmediateQuestionnaireProgress(Action<QuestionnaireAnalysisProgress> report) : IProgress<QuestionnaireAnalysisProgress>
    {
        public void Report(QuestionnaireAnalysisProgress value) => report(value);
    }
    private static string EvidenceDirectory
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "SkiliteScholar.sln"))) root = root.Parent;
            var path = Path.Combine(root!.FullName, "TestOutputs", "Phase7E4B1A_QuestionnaireCorrections", "Artifacts", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path); return path;
        }
    }

    [Theory]
    [InlineData("Timestamp", QuestionnaireFieldRole.Administrative)]
    [InlineData("Test data acknowledgement", QuestionnaireFieldRole.Administrative)]
    [InlineData("Q01. Role", QuestionnaireFieldRole.Demographic)]
    [InlineData("Consent acknowledgement", QuestionnaireFieldRole.ScreeningReview)]
    [InlineData("How useful is email in your work?", QuestionnaireFieldRole.ResearchItem)]
    [InlineData("Q35. Written recommendations", QuestionnaireFieldRole.ResearchItem)]
    public void PriorityClassification_ConservativeOriginalLabels(string header, QuestionnaireFieldRole expected)
    {
        Assert.Equal(expected, QuestionnaireClassification.Suggest(header).Role);
        if (header.StartsWith("Q01")) Assert.Equal("Q01", QuestionnaireClassification.OriginalCode(header, 2));
    }

    [Fact]
    public async Task PriorityImport_150Rows35Items_OriginalIdsFinalItem_Reimport_AnalysisAndRestart()
    {
        using var env = new TestEnv();
        var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950211", "Priority Import");
        var artifacts = EvidenceDirectory;
        var csvPath = Path.Combine(artifacts, "Synthetic35Items.csv");
        // Synthetic wording represents the requested section structure; these are not original source headers.
        var demographicLabels = new[] { "Role", "Age group", "Educational level", "Department", "Experience" };
        var headers = new[] { "Test data acknowledgement" }.Concat(Enumerable.Range(1, 35).Select(i => $"Q{i:D2}. " + (i <= 5 ? demographicLabels[i - 1] : i == 35 ? "Written recommendations" : i <= 20 ? $"Existing attendance practices item {i}" : $"Digital attendance requirements item {i}"))).ToArray();
        var rows = Enumerable.Range(0, 150).Select(i => string.Join(",", new[] { "SIMULATED" }.Concat(Enumerable.Range(1, 35).Select(q => q switch
        {
            1 => i < 120 ? "Student" : i < 140 ? "Lecturer" : "Administrator",
            2 => "18-24", 3 => "Undergraduate", 4 => "General", 5 => "1-3 years", 35 => $"Recommendation {i}",
            6 when i == 0 => "", _ => (i % 5 + 1).ToString()
        }))));
        await File.WriteAllLinesAsync(csvPath, new[] { string.Join(",", headers) }.Concat(rows));
        var importer = new TabularDatasetImportService(env.Scope.ContextFactory, env.CurrentUser, env.Workspaces, env.MemoryCache, env.Clock, NullLogger<TabularDatasetImportService>.Instance);
        var preview = await importer.InspectFileAsync(csvPath, headerRowIndex: 0);
        Assert.True(preview.Succeeded, preview.ErrorMessage); Assert.Equal(150, preview.TotalDataRowCount);
        var columns = preview.Columns.Select(c => new TabularColumnMappingDto(c.ColumnIndex, true, false, null, c.RawHeader,
            c.ColumnIndex <= 5 ? "Respondent characteristics" : c.ColumnIndex <= 20 ? "Existing practices" : c.ColumnIndex <= 34 ? "Requirements" : "Written recommendations",
            c.ColumnIndex == 0 || c.ColumnIndex == 35 ? QuestionnaireQuestionType.OpenEndedText : c.ColumnIndex <= 5 ? QuestionnaireQuestionType.SingleChoice : QuestionnaireQuestionType.Numeric, false, [])).ToArray();
        var request = new CommitTabularImportRequest(ws.Id, null, "Synthetic requirements", null, csvPath, null, 0, columns);
        var outcome = await importer.CommitImportAsync(request); Assert.True(outcome.Succeeded, outcome.ErrorMessage);
        var detail = (await env.Questionnaires.GetByIdAsync(ws.Id, outcome.QuestionnaireId!.Value))!;
        detail = await env.Questionnaires.ConfigureStudyAsync(ws.Id, detail.Id, detail.DatasetRevision, "Students, lecturers and administrators", "Requirements", true);
        Assert.Equal(150, detail.Respondents.Count); Assert.Equal(36, detail.Questions.Count); Assert.True(detail.IsSimulated);
        Assert.Equal("Q01", detail.Questions[1].VariableCode); Assert.Equal("Q01. Role", detail.Questions[1].DisplayQuestion);
        Assert.Equal("Q35", detail.Questions.Last().VariableCode); Assert.Equal(QuestionnaireFieldRole.Administrative, detail.Questions[0].FieldRole);
        var repeated = await importer.CommitImportAsync(request with { TargetQuestionnaireId = detail.Id });
        Assert.Equal(0, repeated.RespondentsImported);
        var batch = await env.Analysis.AnalyseQuestionnairesAsync(new(ws.Id, [detail.Id], IncludeSimulated: true));
        var analysed = Assert.Single(batch.Questionnaires); Assert.Equal(35, analysed.Results.Count);
        Assert.Equal(5, analysed.DemographicFields);
        Assert.All(analysed.Results, r => Assert.True(r.Succeeded, r.ErrorMessage));
        Assert.DoesNotContain(analysed.Results, r => r.QuestionIds.Contains(detail.Questions[0].Id));
        var roles = analysed.Results.Single(r => r.QuestionIds.Contains(detail.Questions[1].Id));
        Assert.Contains(roles.Tables.SelectMany(t => t.Rows), r => r.Contains("Student") && r.Contains("120"));
        var missing = analysed.Results.Single(r => r.QuestionIds.Contains(detail.Questions[6].Id)); Assert.Equal(149, missing.ValidCount); Assert.Equal(1, missing.MissingCount);
        var written = analysed.Results.Last(); Assert.Equal(AnalysisMethodKind.QualitativeThematicSummary, written.Method); Assert.Equal(150, written.ValidCount);
        var saved = await env.Analysis.SaveAnalysisRunAsync(new(ws.Id, detail.Id, "Simulated role distribution", roles, Status: AnalysisFindingStatus.ApprovedFinding));
        var restarted = new StatisticalAnalysisService(env.Scope.ContextFactory, env.CurrentUser, env.Workspaces, env.Clock, NullLogger<StatisticalAnalysisService>.Instance);
        var reloaded = Assert.Single(await restarted.ListSavedRunsAsync(ws.Id, detail.Id));
        Assert.Equal(saved.Id, reloaded.Id); Assert.Equal(roles.QuestionIds, reloaded.Result!.QuestionIds); Assert.True(reloaded.Result.IsSimulated);
        var chart = env.Charts.RenderChart(roles, new(roles.RecommendedChartType, Title: "Role distribution", AcademicCaption: "Custom caption"));
        Assert.Contains("SIMULATED TEST DATA", chart.SvgMarkup); Assert.Contains(QuestionnaireClassification.SimulatedLabel, chart.Caption);
        await File.WriteAllTextAsync(Path.Combine(artifacts, "ClassificationAndAnalysis.json"), JsonSerializer.Serialize(new { detail.Questions, analysed, saved }, new JsonSerializerOptions { WriteIndented = true }));
        await File.WriteAllTextAsync(Path.Combine(artifacts, "RoleDistribution.svg"), chart.SvgMarkup);
        await File.WriteAllBytesAsync(Path.Combine(artifacts, "RoleDistribution.png"), chart.PngBytes);
        await File.WriteAllTextAsync(Path.Combine(artifacts, "RoleDistribution.csv"), env.Charts.ExportResultsCsv(roles));
    }

    [Fact]
    public async Task PriorityMultipleQuestionnaires_IndependentIdsDenominators_StalenessAndApprovalContext()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950212", "Multiple Populations");
        var a = await env.Questionnaires.CreateAsync(ws.Id, new("Requirements")); var b = await env.Questionnaires.CreateAsync(ws.Id, new("Evaluation"));
        var aId = Guid.NewGuid(); var bId = Guid.NewGuid();
        foreach (var (q, id, population, purpose, count) in new[] { (a, aId, "Students", "Requirements", 4), (b, bId, "Lecturers", "Evaluation", 3) })
        {
            var updated = await env.Questionnaires.SaveQuestionsAsync(ws.Id, q.Id, [new(id, "Experience", "Q01", "Q01. Satisfaction", QuestionnaireQuestionType.Numeric, false, 0, [])]);
            await env.Questionnaires.ConfigureStudyAsync(ws.Id, q.Id, updated.DatasetRevision, population, purpose, false);
            await env.Questionnaires.BulkSaveRespondentsAsync(ws.Id, q.Id, Enumerable.Range(1, count).Select(i => new SaveRespondentRequest(null, $"R-{i}", null, [new(id, i.ToString())])).ToArray());
        }
        var batch = await env.Analysis.AnalyseQuestionnairesAsync(new(ws.Id, [])); Assert.Equal(2, batch.Questionnaires.Count); Assert.Equal(7, batch.TotalSubmissions);
        Assert.Contains("not unique", batch.ParticipantCountNote); Assert.Equal(4, batch.Questionnaires.Single(q => q.QuestionnaireId == a.Id).Results.Single().ValidCount);
        Assert.Equal(3, batch.Questionnaires.Single(q => q.QuestionnaireId == b.Id).Results.Single().ValidCount);
        Assert.Equal("Evaluation", batch.Questionnaires.Single(q => q.QuestionnaireId == b.Id).Purpose);
        var comparisonRequest = new QuestionnaireItemComparisonRequest(ws.Id, [new(a.Id, aId), new(b.Id, bId)], true, true, "Compare independent requirements and evaluation summaries without causal claims");
        var comparison = await env.Analysis.CompareQuestionnaireItemsAsync(comparisonRequest);
        Assert.Equal(2, comparison.Questionnaires.Count);
        Assert.Equal(4, comparison.Questionnaires.Single(q => q.QuestionnaireId == a.Id).Results.Single().ValidCount);
        Assert.Equal(3, comparison.Questionnaires.Single(q => q.QuestionnaireId == b.Id).Results.Single().ValidCount);
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Analysis.CompareQuestionnaireItemsAsync(comparisonRequest with { PoolRespondentSamples = true }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Analysis.CompareQuestionnaireItemsAsync(comparisonRequest with { QuestionsAndScalesReviewed = false }));
        foreach (var output in batch.Questionnaires) await env.Analysis.SaveAnalysisRunAsync(new(ws.Id, output.QuestionnaireId, output.QuestionnaireTitle, output.Results.Single(), Status: AnalysisFindingStatus.ApprovedFinding));
        var selected = await env.Analysis.AnalyseQuestionnairesAsync(new(ws.Id, [a.Id], QuestionnaireAnalysisScope.SelectedQuestions, [aId])); Assert.Single(selected.Questionnaires.Single().Results);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => env.Analysis.AnalyseQuestionnairesAsync(new(ws.Id, [a.Id], QuestionnaireAnalysisScope.SelectedQuestions, [bId])));
        var intelligence = new ResearchIntelligenceService(env.Scope.ContextFactory, env.CurrentUser, env.Workspaces, env.Clock);
        var summaries = await intelligence.BuildStatisticalContextSummariesAsync(ws.Id); Assert.Equal(2, summaries.Count); Assert.Equal(2, summaries.Select(s => s.QuestionnaireId).Distinct().Count());
        await env.Questionnaires.SaveRespondentAsync(ws.Id, a.Id, new(null, null, null, [new(aId, "5")]));
        var savedRuns = await env.Analysis.ListSavedRunsAsync(ws.Id); Assert.True(savedRuns.Single(r => r.QuestionnaireId == a.Id).IsPotentiallyStale); Assert.False(savedRuns.Single(r => r.QuestionnaireId == b.Id).IsPotentiallyStale);
        var currentB = (await env.Questionnaires.GetByIdAsync(ws.Id, b.Id))!;
        await env.Questionnaires.ConfigureStudyAsync(ws.Id, b.Id, currentB.DatasetRevision, "Lecturers", "Evaluation", true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Analysis.AnalyseQuestionnairesAsync(new(ws.Id, [], IncludeSimulated: true)));
        await env.Questionnaires.ArchiveQuestionnaireAsync(ws.Id, b.Id, true);
        Assert.Single((await env.Analysis.AnalyseQuestionnairesAsync(new(ws.Id, []))).Questionnaires);
        await env.Questionnaires.ArchiveQuestionnaireAsync(ws.Id, b.Id, false);
        Assert.Equal(2, (await env.Questionnaires.ListAsync(ws.Id)).Count);
        var changedScale = new SaveQuestionnaireQuestionRequest(bId, "Experience", "Q01", "A categorical scale", QuestionnaireQuestionType.SingleChoice, false, 0, ["Yes", "No"]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Questionnaires.SaveQuestionsAsync(ws.Id, b.Id, [changedScale]));
        var reviewedB = (await env.Questionnaires.GetByIdAsync(ws.Id, b.Id))!;
        var scaleAmendment = new AmendQuestionnaireStructureRequest(ws.Id, b.Id, reviewedB.DatasetRevision, [changedScale], "Synthetic scale amendment with historical response preservation", true);
        var scaleImpact = await env.Questionnaires.PreviewAmendmentAsync(scaleAmendment);
        Assert.Equal(3, scaleImpact.ResponseCount);
        await env.Questionnaires.AmendStructureAsync(scaleAmendment with { ImpactFingerprint = scaleImpact.Fingerprint });
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Analysis.CompareQuestionnaireItemsAsync(comparisonRequest with { IncludeSimulated = true }));
    }

    [Fact]
    public async Task PriorityBulkMapping_PreservedManualTargets_ChangedMeaningReview_ClassificationOverride()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950213", "Bulk Mapping");
        var objectiveId = Guid.NewGuid(); var rqId = Guid.NewGuid();
        await using (var db = await env.Scope.ContextFactory.CreateDbContextAsync())
        {
            var starter = new Domain.ResearchStarter.ResearchStarter { Id = Guid.NewGuid(), WorkspaceId = ws.Id, ProjectTitle = "Service quality", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow };
            starter.Objectives.Add(new() { Id = objectiveId, ResearchStarterId = starter.Id, Statement = "Assess service quality satisfaction" });
            starter.Questions.Add(new() { Id = rqId, ResearchStarterId = starter.Id, QuestionText = "What service quality satisfaction exists?" });
            db.ResearchStarters.Add(starter); await db.SaveChangesAsync();
        }
        var q = await env.Questionnaires.CreateAsync(ws.Id, new("Business survey")); var id = Guid.NewGuid(); var adminId = Guid.NewGuid();
        q = await env.Questionnaires.SaveQuestionsAsync(ws.Id, q.Id, [new(id, "Service", "Q01", "Rate service quality satisfaction", QuestionnaireQuestionType.Numeric, false, 0, []), new(adminId, "Metadata", "Field2", "Response ID", QuestionnaireQuestionType.OpenEndedText, false, 1, [])]);
        var suggestions = await env.Questionnaires.SuggestMappingsAsync(ws.Id, q.Id); var suggestion = suggestions.Single(s => s.QuestionId == id);
        Assert.Contains(objectiveId, suggestion.ObjectiveIds); Assert.Contains(rqId, suggestion.ResearchQuestionIds);
        q = await env.Questionnaires.ApplyMappingReviewAsync(new(ws.Id, q.Id, q.DatasetRevision, [id], MappingReviewAction.Approve, true));
        Assert.Equal(QuestionnaireMappingStatus.Approved, q.Questions.Single(i => i.Id == id).MappingStatus);
        q = await env.Questionnaires.SaveQuestionMappingsAsync(ws.Id, q.Id, id, new([objectiveId], [rqId], null, "Manual decision"));
        q = await env.Questionnaires.SaveQuestionMappingsAsync(ws.Id, q.Id, id, new([], [], null, "Deliberate contextual item without objective association"));
        await env.Questionnaires.SuggestMappingsAsync(ws.Id, q.Id);
        q = await env.Questionnaires.ApplyMappingReviewAsync(new(ws.Id, q.Id, q.DatasetRevision, [id], MappingReviewAction.Approve, true));
        Assert.Empty(q.Questions.Single(i => i.Id == id).Mappings);
        Assert.Equal(QuestionnaireMappingStatus.Manual, q.Questions.Single(i => i.Id == id).MappingStatus);
        q = await env.Questionnaires.SaveQuestionMappingsAsync(ws.Id, q.Id, id, new([objectiveId], [rqId], null, "Manual decision restored"));
        await env.Questionnaires.SuggestMappingsAsync(ws.Id, q.Id);
        q = (await env.Questionnaires.GetByIdAsync(ws.Id, q.Id))!;
        Assert.Equal(QuestionnaireMappingStatus.Manual, q.Questions.Single(i => i.Id == id).MappingStatus);
        Assert.Equal(2, q.Questions.Single(i => i.Id == id).Mappings.Count);
        q = await env.Questionnaires.SaveRespondentAsync(ws.Id, q.Id, new(null, "R1", null, [new(id, "4")]));
        var objectiveBatch = await env.Analysis.AnalyseQuestionnairesAsync(new(ws.Id, [q.Id], QuestionnaireAnalysisScope.Objective, ObjectiveId: objectiveId));
        Assert.Equal(id, Assert.Single(objectiveBatch.Questionnaires.Single().Results).QuestionIds.Single());
        var researchQuestionBatch = await env.Analysis.AnalyseQuestionnairesAsync(new(ws.Id, [q.Id], QuestionnaireAnalysisScope.ResearchQuestion, ResearchQuestionId: rqId));
        Assert.Single(researchQuestionBatch.Questionnaires.Single().Results);
        var second = await env.Questionnaires.CreateAsync(ws.Id, new("Employee survey")); var secondItem = Guid.NewGuid();
        await env.Questionnaires.SaveQuestionsAsync(ws.Id, second.Id, [new(secondItem, "Service", "Q01", "Service quality satisfaction", QuestionnaireQuestionType.Numeric, false, 0, [])]);
        await env.Questionnaires.SaveQuestionMappingsAsync(ws.Id, second.Id, secondItem, new([objectiveId], [], null));
        await env.Questionnaires.SaveRespondentAsync(ws.Id, second.Id, new(null, "R1", null, [new(secondItem, "3")]));
        var sharedObjective = await env.Analysis.AnalyseQuestionnairesAsync(new(ws.Id, [q.Id, second.Id], QuestionnaireAnalysisScope.Objective, ObjectiveId: objectiveId));
        Assert.Equal(2, sharedObjective.Questionnaires.Count);
        foreach (var dataset in sharedObjective.Questionnaires)
            await env.Analysis.SaveAnalysisRunAsync(new(ws.Id, dataset.QuestionnaireId, dataset.QuestionnaireTitle, dataset.Results.Single(), Status: AnalysisFindingStatus.ApprovedFinding));
        var synthesis = Assert.Single(await env.Analysis.SynthesizeObjectivesAcrossQuestionnairesAsync(ws.Id));
        Assert.Equal(2, synthesis.Populations.Count); Assert.All(synthesis.Populations, p => Assert.Single(p.ApprovedFindings));
        Assert.Contains(synthesis.CompatibilityWarnings, warning => warning.Contains("do not pool"));
        q = await env.Questionnaires.SetClassificationAsync(ws.Id, q.Id, adminId, q.DatasetRevision, QuestionnaireFieldRole.ResearchItem);
        Assert.True(q.Questions.Single(i => i.Id == adminId).ClassificationConfirmed);
        var changedMeaning = q.Questions.Select(i => new SaveQuestionnaireQuestionRequest(i.Id, i.SectionTitle, i.VariableCode, i.Id == id ? "A completely different measurement" : i.QuestionText, i.QuestionType, false, i.DisplayOrder, [])).ToArray();
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Questionnaires.SaveQuestionsAsync(ws.Id, q.Id, changedMeaning));
        var semanticAmendment = new AmendQuestionnaireStructureRequest(ws.Id, q.Id, q.DatasetRevision, changedMeaning, "Synthetic semantic amendment reviewed against existing responses", true);
        var semanticImpact = await env.Questionnaires.PreviewAmendmentAsync(semanticAmendment);
        Assert.True(semanticImpact.ChangedExistingQuestions > 0);
        q = await env.Questionnaires.AmendStructureAsync(semanticAmendment with { ImpactFingerprint = semanticImpact.Fingerprint });
        Assert.Equal(QuestionnaireMappingStatus.RequiresReview, q.Questions.Single(i => i.Id == id).MappingStatus);
        Assert.Equal(2, q.Questions.Single(i => i.Id == id).Mappings.Count);
        var restarted = new QuestionnaireWorkbenchService(env.Scope.ContextFactory, env.CurrentUser, env.Workspaces, env.MemoryCache, env.Clock, NullLogger<QuestionnaireWorkbenchService>.Instance);
        Assert.Equal(2, (await restarted.GetByIdAsync(ws.Id, q.Id))!.Questions.Single(i => i.Id == id).Mappings.Count);
    }

    [Theory]
    [InlineData(10)] [InlineData(35)] [InlineData(100)]
    public async Task PriorityQuestionnaireSizes_WholeSelectedWrittenAndCancellation(int count)
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950214", "Questionnaire sizes");
        var q = await env.Questionnaires.CreateAsync(ws.Id, new("Mixed methods"));
        var ids = Enumerable.Range(1, count).Select(_ => Guid.NewGuid()).ToArray();
        q = await env.Questionnaires.SaveQuestionsAsync(ws.Id, q.Id, ids.Select((id, index) => new SaveQuestionnaireQuestionRequest(id, "Measurement", $"Q{index + 1:D2}", $"Measurement {index + 1}", QuestionnaireQuestionType.Numeric, false, index, [])).ToArray());
        await env.Questionnaires.BulkSaveRespondentsAsync(ws.Id, q.Id, Enumerable.Range(1, 4).Select(i => new SaveRespondentRequest(null, $"R{i}", null, ids.Select(id => new SaveRespondentAnswerRequest(id, i.ToString())).ToArray())).ToArray());
        var all = await env.Analysis.RunAnalysisAsync(new(ws.Id, q.Id, AnalysisMethodKind.DescriptiveSummary, []));
        Assert.True(all.Succeeded); Assert.Equal(count, all.ItemResults.Count); Assert.All(all.ItemResults, r => Assert.Equal(2.5, r.PrimaryStatisticValue));
        var selected = await env.Analysis.RunAnalysisAsync(new(ws.Id, q.Id, AnalysisMethodKind.DescriptiveSummary, ids.Take(3).ToArray())); Assert.Equal(3, selected.ItemResults.Count);
        var reliability = await env.Analysis.RunAnalysisAsync(new(ws.Id, q.Id, AnalysisMethodKind.CronbachAlpha, ids.Take(3).ToArray())); Assert.True(reliability.Succeeded, reliability.ErrorMessage); Assert.Equal(1, reliability.PrimaryStatisticValue!.Value, 8);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => env.Analysis.AnalyseQuestionnairesAsync(new(ws.Id, [q.Id]), cancellationToken: cancellation.Token));
        using var duringProcessing = new CancellationTokenSource();
        var progress = new ImmediateQuestionnaireProgress(p => { if (p.CompletedItems >= 1) duringProcessing.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => env.Analysis.AnalyseQuestionnairesAsync(new(ws.Id, [q.Id]), progress, duringProcessing.Token));
        Assert.Empty(await env.Analysis.ListSavedRunsAsync(ws.Id, q.Id));
        Assert.Equal(count, (await env.Analysis.AnalyseQuestionnairesAsync(new(ws.Id, [q.Id]))).Questionnaires.Single().Results.Count);
    }

    [Fact]
    public async Task PriorityEligibility_MultipleResponseDenominator_RealQuotesAndIsolation()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950215", "Eligibility");
        var q = await env.Questionnaires.CreateAsync(ws.Id, new("Education mixed methods"));
        var consent = Guid.NewGuid(); var multi = Guid.NewGuid(); var written = Guid.NewGuid(); var role = Guid.NewGuid(); var likert = Guid.NewGuid(); var invalidNumeric = Guid.NewGuid();
        await env.Questionnaires.SaveQuestionsAsync(ws.Id, q.Id,
        [
            new(consent, "Admin", "Field1", "Consent acknowledgement", QuestionnaireQuestionType.YesNo, true, 0, []),
            new(multi, "Choices", "Q01", "Useful learning methods", QuestionnaireQuestionType.MultipleChoice, false, 1, ["A", "B"]),
            new(written, "Feedback", "Q02", "Written recommendations", QuestionnaireQuestionType.OpenEndedText, false, 2, []),
            new(role, "Profile", "Q03", "Role", QuestionnaireQuestionType.SingleChoice, false, 3, ["Student", "Teacher"]),
            new(likert, "Ratings", "Q04", "Rate clarity", QuestionnaireQuestionType.LikertScale, false, 4, ["1", "2", "3", "4", "5"]),
            new(invalidNumeric, "Measurements", "Q05", "Measured duration", QuestionnaireQuestionType.Numeric, false, 5, [])
        ]);
        q = await env.Questionnaires.BulkSaveRespondentsAsync(ws.Id, q.Id,
        [
            new(null, "R1", null, [new(consent, "Yes"), new(multi, "A; B"), new(written, "More examples"), new(role, "Student"), new(likert, "2"), new(invalidNumeric, "1")]),
            new(null, "R2", null, [new(consent, "Yes"), new(multi, "A"), new(written, "Clear explanations"), new(role, "Teacher"), new(likert, "4"), new(invalidNumeric, "not a number")]),
            new(null, "R3", null, [new(consent, "No"), new(multi, "B"), new(written, "PRIVATE NONCONSENTING SENTINEL"), new(role, "Student"), new(likert, "5")])
        ]);
        var batch = (await env.Analysis.AnalyseQuestionnairesAsync(new(ws.Id, [q.Id]))).Questionnaires.Single();
        var validation = await env.Analysis.ValidateDatasetAsync(ws.Id, q.Id);
        Assert.Equal(1, validation.Variables.Single(v => v.QuestionId == invalidNumeric).InvalidCount);
        Assert.Contains(validation.DatasetWarnings, warning => warning.Contains("invalid response"));
        Assert.False(batch.Results.Single(r => r.QuestionIds.Contains(invalidNumeric)).Succeeded);
        Assert.True(batch.Results.Single(r => r.QuestionIds.Contains(multi)).Succeeded);
        Assert.Equal(3, batch.ImportedResponses); Assert.Equal(2, batch.EligibleResponses); Assert.Equal(1, batch.ExcludedResponses);
        var multiResult = batch.Results.Single(r => r.QuestionIds.Contains(multi));
        Assert.Equal(2, multiResult.ValidCount); Assert.Equal(2, multiResult.ChartSeries.Single().Values[0]);
        Assert.Contains(multiResult.Tables.SelectMany(t => t.Rows), row => row.Contains("A") && row.Any(cell => cell.StartsWith("100.0")));
        var demographics = await env.Analysis.AnalyseQuestionnairesAsync(new(ws.Id, [q.Id], QuestionnaireAnalysisScope.Demographics));
        Assert.Equal(role, Assert.Single(demographics.Questionnaires.Single().Results).QuestionIds.Single());
        var likertResult = batch.Results.Single(r => r.QuestionIds.Contains(likert));
        Assert.Contains(likertResult.Tables.SelectMany(t => t.Rows), row => row.Contains("Median") && row.Contains("3.00"));
        var responses = await env.Analysis.GetOpenEndedResponsesAsync(ws.Id, q.Id, written); Assert.Equal(2, responses.Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Analysis.SaveQualitativeThemeAsync(new(ws.Id, q.Id, written, "Fabrication", null, false, true, [responses[0].RespondentId], ["An invented quotation"])));
        Assert.True((await env.Analysis.SaveQualitativeThemeAsync(new(ws.Id, q.Id, written, "Actual recommendation", null, false, true, [responses[0].RespondentId], [responses[0].ResponseText]))).IsApproved);
        var otherWorkspace = await env.Workspaces.CreateAsync(new("Other isolated workspace", "Isolation check", Domain.Workspaces.ResearchMode.Hybrid));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => env.Analysis.AnalyseQuestionnairesAsync(new(otherWorkspace.Id, [q.Id])));
        await env.RegisterAndCreateWorkspaceAsync("0549950216", "Other researcher");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => env.Questionnaires.SuggestMappingsAsync(ws.Id, q.Id));
    }
}
