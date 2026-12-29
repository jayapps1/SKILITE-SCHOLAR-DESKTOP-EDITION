using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    [Fact]
    public async Task PartB_RoutedSkips_AreStoredSeparatelyFromMissingAndExcludedFromItemDenominators()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950283", "Synthetic routing dispositions");
        var q = await env.Questionnaires.CreateAsync(workspace.Id, new("Conditional local questionnaire"));
        var role = Guid.NewGuid(); var score = Guid.NewGuid();
        q = await env.Questionnaires.SaveQuestionsAsync(workspace.Id, q.Id,
            [new(role, "Role", "Q01", "Role", QuestionnaireQuestionType.SingleChoice, true, 0, ["Continue", "Finish"]),
             new(score, "Experience", "Q02", "Rate your experience", QuestionnaireQuestionType.Numeric, true, 1, [])]);
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var design = QuestionnaireInstrumentDesign.Empty with { Sections = [new(first, "Role", null, 0), new(second, "Experience", null, 1)],
            Items = [new(role, first, QuestionnaireItemOrigin.ResearcherCreated), new(score, second, QuestionnaireItemOrigin.ResearcherCreated)],
            Branches = [new(role, "Finish", null, true)] };
        q = await env.Questionnaires.SaveInstrumentDesignAsync(workspace.Id, q.Id, q.DatasetRevision, design, "Initial routing design");
        q = await env.Questionnaires.BulkSaveRespondentsAsync(workspace.Id, q.Id,
            [new(null, "SYNTHETIC-A", null, [new(role, "Continue"), new(score, "2")]),
             new(null, "SYNTHETIC-B", null, [new(role, "Finish")]),
             new(null, "SYNTHETIC-C", null, [new(role, "Continue"), new(score, null)])]);
        Assert.Equal(1, q.Validation.MissingRequiredCellCount);
        Assert.Equal(QuestionnaireResponseDisposition.SkippedByBranching,
            q.Respondents.Single(r => r.RespondentCode == "SYNTHETIC-B").Values.Single(v => v.QuestionId == score).Disposition);
        Assert.True(q.Respondents.Single(r => r.RespondentCode == "SYNTHETIC-C").Values.Single(v => v.QuestionId == score).IsMissing);
        var result = await env.Analysis.RunAnalysisAsync(new(workspace.Id, q.Id, AnalysisMethodKind.DescriptiveSummary, [score]));
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(2, result.SampleSize); Assert.Equal(1, result.ValidCount); Assert.Equal(1, result.MissingCount); Assert.Equal(1, result.ExcludedCount);
        Assert.Equal(1, result.NonApplicableCellCount);
        await using var db = env.Scope.ContextFactory.CreateDbContext();
        Assert.Single(await db.QuestionnaireResponseValues.Where(v => v.Disposition == QuestionnaireResponseDisposition.SkippedByBranching).ToListAsync());
    }

    [Fact]
    public async Task PartB_HistoricalProjection_PreservesRawRowsAndDoesNotReinterpretChangedOrNewMeasurements()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950284", "Synthetic historical measurement protection");
        var q = await env.Questionnaires.CreateAsync(workspace.Id, new("Versioned numeric instrument"));
        var original = Guid.NewGuid(); var added = Guid.NewGuid();
        var originalItem = new SaveQuestionnaireQuestionRequest(original, "Experience", "Q01", "Rate current service experience", QuestionnaireQuestionType.Numeric, true, 0, []);
        q = await env.Questionnaires.SaveQuestionsAsync(workspace.Id, q.Id, [originalItem]);
        q = await env.Questionnaires.BulkSaveRespondentsAsync(workspace.Id, q.Id,
            [new(null, "SYNTHETIC-V1", null, [new(original, "1")]), new(null, "SYNTHETIC-V2", null, [new(original, "2")])]);
        var append = new AmendQuestionnaireStructureRequest(workspace.Id, q.Id, q.DatasetRevision,
            [originalItem, new(added, "New construct", "Q02", "Rate an additional construct", QuestionnaireQuestionType.Numeric, true, 1, [])], "Introduce a prospective new item", true);
        var impact = await env.Questionnaires.PreviewAmendmentAsync(append);
        q = await env.Questionnaires.AmendStructureAsync(append with { ImpactFingerprint = impact.Fingerprint });
        Assert.All(q.Respondents, r => Assert.Equal(QuestionnaireResponseDisposition.NotAskedInInstrumentRevision, r.Values.Single(v => v.QuestionId == added).Disposition));
        var compatible = await env.Analysis.RunAnalysisAsync(new(workspace.Id, q.Id, AnalysisMethodKind.DescriptiveSummary, [original]));
        Assert.True(compatible.Succeeded); Assert.Equal(2, compatible.ValidCount);
        var notAsked = await env.Analysis.RunAnalysisAsync(new(workspace.Id, q.Id, AnalysisMethodKind.DescriptiveSummary, [added]));
        Assert.False(notAsked.Succeeded); Assert.Equal(0, notAsked.MissingCount); Assert.Equal(2, notAsked.ExcludedCount);
        var change = append with { ExpectedRevision = q.DatasetRevision,
            Questions = [originalItem with { QuestionText = "Rate a different measurement" }, append.Questions[1]] };
        impact = await env.Questionnaires.PreviewAmendmentAsync(change);
        q = await env.Questionnaires.AmendStructureAsync(change with { ImpactFingerprint = impact.Fingerprint });
        Assert.All(q.Respondents, r => Assert.Equal(QuestionnaireResponseDisposition.HistoricalInstrumentReviewRequired, r.Values.Single(v => v.QuestionId == original).Disposition));
        var incompatible = await env.Analysis.RunAnalysisAsync(new(workspace.Id, q.Id, AnalysisMethodKind.DescriptiveSummary, [original]));
        Assert.False(incompatible.Succeeded); Assert.Equal(0, incompatible.MissingCount); Assert.Equal(2, incompatible.ExcludedCount);
        await using var db = env.Scope.ContextFactory.CreateDbContext();
        var stored = await db.QuestionnaireResponseValues.ToListAsync();
        Assert.Equal(2, stored.Count);
        Assert.Equal(new[] { "1", "2" }, stored.Select(v => v.RawValue).Order());
        Assert.All(stored, v => Assert.Equal(QuestionnaireResponseDisposition.Applicable, v.Disposition));
    }
    [Fact]
    public async Task PartB_ChangingDocumentedStudyContext_PreservesRowsAndRequiresRenewedInstrumentAndHistoricalReview()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950296", "Synthetic study context history");
        var q = await env.Questionnaires.CreateAsync(workspace.Id, new("Documented context")); var item = Guid.NewGuid();
        q = await env.Questionnaires.SaveQuestionsAsync(workspace.Id, q.Id,
            [new(item, "Experience", "Q01", "Rate current service experience", QuestionnaireQuestionType.Numeric, true, 0, [])]);
        q = await env.Questionnaires.ConfigureStudyAsync(workspace.Id, q.Id, q.DatasetRevision, "Population A", "Original practice assessment", false);
        q = await env.Questionnaires.SetInstrumentApprovalAsync(workspace.Id, q.Id, q.DatasetRevision, InstrumentApprovalState.Approved);
        q = await env.Questionnaires.SaveRespondentAsync(workspace.Id, q.Id, new(null, "SYNTHETIC-CONTEXT", null, [new(item, "3")]));
        var originalRevision = q.DatasetRevision;
        q = await env.Questionnaires.ConfigureStudyAsync(workspace.Id, q.Id, q.DatasetRevision, "Population B", "Different assessment scope", false);
        Assert.Equal(InstrumentApprovalState.Draft, q.InstrumentApproval);
        Assert.Equal("3", q.Respondents.Single().Values.Single().RawValue);
        Assert.Equal(QuestionnaireResponseDisposition.HistoricalInstrumentReviewRequired, q.Respondents.Single().Values.Single().Disposition);
        var history = await env.Questionnaires.GetInstrumentHistoryAsync(workspace.Id, q.Id);
        Assert.Contains(history, revision => revision.RevisionNumber == originalRevision && revision.SnapshotJson.Contains("Population A"));
        var analysis = await env.Analysis.RunAnalysisAsync(new(workspace.Id, q.Id, AnalysisMethodKind.DescriptiveSummary, [item]));
        Assert.False(analysis.Succeeded); Assert.Equal(1, analysis.ExcludedCount); Assert.Equal(0, analysis.MissingCount);
        await using var db = env.Scope.ContextFactory.CreateDbContext();
        Assert.Equal("3", (await db.QuestionnaireResponseValues.SingleAsync()).RawValue);
    }

}
