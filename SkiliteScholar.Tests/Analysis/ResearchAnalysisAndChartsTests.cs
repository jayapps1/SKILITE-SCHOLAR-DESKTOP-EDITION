using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Analysis;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Questionnaires;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Analysis;

/// <summary>
/// Targeted regression tests covering deterministic statistical calculations, assumption validation,
/// multiple-response percentages, PII protection, saved run staleness detection, qualitative coding,
/// workspace isolation, and all 13 deterministic SVG/PNG chart types + CSV export.
/// </summary>
public sealed partial class ResearchAnalysisAndChartsTests
{
    private sealed class FixedClock(DateTimeOffset initial) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => initial;
    }

    private sealed class InMemoryCredStore : ISecureCredentialStore
    {
        private readonly ConcurrentDictionary<(Guid, string), byte[]> _s = new();
        private string? _t;
        public Task SaveSecretAsync(Guid o, string k, byte[] b, CancellationToken ct = default) { _s[(o, k)] = (byte[])b.Clone(); return Task.CompletedTask; }
        public Task<byte[]?> TryReadSecretAsync(Guid o, string k, CancellationToken ct = default) => Task.FromResult(_s.TryGetValue((o, k), out var b) ? (byte[])b.Clone() : null);
        public Task<bool> ExistsAsync(Guid o, string k, CancellationToken ct = default) => Task.FromResult(_s.ContainsKey((o, k)));
        public Task DeleteSecretAsync(Guid o, string k, CancellationToken ct = default) { _s.TryRemove((o, k), out _); return Task.CompletedTask; }
        public Task DeleteAllForOwnerAsync(Guid o, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveRememberedSessionTokenAsync(string t, CancellationToken ct = default) { _t = t; return Task.CompletedTask; }
        public Task<string?> TryReadRememberedSessionTokenAsync(CancellationToken ct = default) => Task.FromResult(_t);
        public Task ClearRememberedSessionTokenAsync(CancellationToken ct = default) { _t = null; return Task.CompletedTask; }
    }

    private sealed class TestEnv : IDisposable
    {
        public IsolatedStorageScope Scope { get; } = new();
        public FixedClock Clock { get; } = new(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero));
        public InMemoryCredStore CredStore { get; } = new();
        public CurrentUserContext CurrentUser { get; } = new();
        public WorkspaceContext WorkspaceContext { get; } = new();
        public SettingsService Settings { get; }
        public MemoryCacheService MemoryCache { get; }
        public DiskCacheService DiskCache { get; }
        public TotpService Totp { get; } = new();
        public TotpEnrollmentService Enrollment { get; }
        public AuthenticationService Auth { get; }
        public WorkspaceService Workspaces { get; }
        public QuestionnaireWorkbenchService Questionnaires { get; }
        public StatisticalAnalysisService Analysis { get; }
        public StatisticalChartRenderer Charts { get; } = new();

        public TestEnv()
        {
            new ApplicationDirectoryInitializer(Scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance).EnsureDirectories();
            new DatabaseInitializer(Scope.Paths, Scope.ContextFactory, Clock, NullLogger<DatabaseInitializer>.Instance).InitializeAsync().GetAwaiter().GetResult();

            Settings = new SettingsService(Scope.ContextFactory, Clock, NullLogger<SettingsService>.Instance);
            Settings.LoadAsync().GetAwaiter().GetResult();
            MemoryCache = new MemoryCacheService(Settings, NullLogger<MemoryCacheService>.Instance);
            DiskCache = new DiskCacheService(Scope.Paths, Settings, Clock, NullLogger<DiskCacheService>.Instance);
            Enrollment = new TotpEnrollmentService(Totp, Clock);
            var sessions = new SessionService(Scope.ContextFactory, CredStore, Scope.Paths, CurrentUser, Clock);
            var audit = new AuthenticationAuditService(Scope.ContextFactory, CurrentUser, Clock, NullLogger<AuthenticationAuditService>.Instance);
            var rPrefs = new ResearcherPreferencesService(Scope.ContextFactory, CurrentUser, Clock);
            var wsStorage = new WorkspaceStorageService(Scope.Paths, NullLogger<WorkspaceStorageService>.Instance);

            Auth = new AuthenticationService(
                Scope.ContextFactory, new PhoneNumberNormalizer(), Totp, Enrollment, new RecoveryCodeService(),
                CredStore, sessions, audit, CurrentUser, WorkspaceContext, rPrefs, MemoryCache, DiskCache, Scope.Paths, Clock);
            Workspaces = new WorkspaceService(
                Scope.ContextFactory, CurrentUser, WorkspaceContext, wsStorage, Auth, MemoryCache, DiskCache, Clock,
                NullLogger<WorkspaceService>.Instance);
            Questionnaires = new QuestionnaireWorkbenchService(
                Scope.ContextFactory, CurrentUser, Workspaces, MemoryCache, Clock, NullLogger<QuestionnaireWorkbenchService>.Instance);
            Analysis = new StatisticalAnalysisService(
                Scope.ContextFactory, CurrentUser, Workspaces, Clock, NullLogger<StatisticalAnalysisService>.Instance);
        }

        public async Task<(Guid ResearcherId, WorkspaceDto Workspace)> RegisterAndCreateWorkspaceAsync(string phone, string name)
        {
            var check = await Auth.CheckPhoneForRegistrationAsync("GH", phone);
            var pending = Enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
            var secret = Totp.FromBase32(pending.ManualSetupKey);
            Enrollment.VerifyEnrollmentCode(pending.EnrollmentId, Totp.ComputeCode(secret, Clock.GetUtcNow().UtcDateTime));
            var completed = await Auth.CompleteRegistrationAsync(pending.EnrollmentId, false);
            Assert.True(completed.Succeeded);
            var ws = await Workspaces.CreateAsync(new CreateWorkspaceRequest($"WS-{name}", "Desc", ResearchMode.Hybrid));
            return (completed.ResearcherId!.Value, ws);
        }

        public void Dispose()
        {
            MemoryCache.Dispose();
            Settings.Dispose();
            Scope.Dispose();
        }
    }

    [Fact]
    public void StatisticalMathEngine_MatchesIndependentTextbookValues()
    {
        var summary = StatisticalMathEngine.ComputeNumericSummary([2, 4, 4, 4, 5, 5, 7, 9]);
        Assert.Equal(8, summary.ValidCount);
        Assert.Equal(5.0, summary.Mean, 4);
        Assert.Equal(4.5, summary.Median, 4);
        Assert.Equal(4.0, summary.Mode, 4);
        Assert.Equal(4.5714, summary.Variance, 3);
        Assert.Equal(2.1381, summary.StandardDeviation, 3);

        var pearson = StatisticalMathEngine.PearsonCorrelation([1, 2, 3, 4, 5], [2, 4, 6, 8, 10]);
        Assert.Equal(1.0, pearson.R, 5);
        Assert.True(pearson.PValue < 0.001);

        var spearman = StatisticalMathEngine.SpearmanCorrelation([10, 20, 30, 40], [1, 2, 3, 4]);
        Assert.Equal(1.0, spearman.Rho, 5);

        var ttest = StatisticalMathEngine.WelchIndependentTTest([10, 12, 14, 16], [2, 4, 6, 8]);
        Assert.True(ttest.TStat > 4.0);
        Assert.True(ttest.PValue < 0.01);

        var anova = StatisticalMathEngine.OneWayAnova([[1, 2, 3], [10, 11, 12], [20, 21, 22]]);
        Assert.True(anova.FStat > 100);
        Assert.True(anova.PValue < 0.001);
        Assert.True(anova.EtaSquared > 0.95);

        var mw = StatisticalMathEngine.MannWhitneyU([1, 2, 3, 4], [10, 11, 12, 13]);
        Assert.Equal(0.0, mw.UStat, 5);
        Assert.True(mw.PValue < 0.05);

        var kw = StatisticalMathEngine.KruskalWallis([[1, 2, 3], [10, 11, 12], [20, 21, 22]]);
        Assert.True(kw.HStat > 6.0);
        Assert.True(kw.PValue < 0.05);

        var chi = StatisticalMathEngine.ChiSquareContingency(new[,] { { 12, 2 }, { 1, 15 } });
        Assert.True(chi.ChiSquare > 15);
        Assert.True(chi.PValue < 0.001);
        Assert.NotNull(chi.FisherExactTwoTailedP);
        Assert.True(chi.FisherExactTwoTailedP!.Value < 0.001);

        var reg = StatisticalMathEngine.SimpleLinearRegression([1, 2, 3, 4, 5], [3, 5, 7, 9, 11]);
        Assert.Equal(1.0, reg.Intercept, 4);
        Assert.Equal(2.0, reg.Slope, 4);
        Assert.Equal(1.0, reg.RSquared, 4);

        var alpha = StatisticalMathEngine.CronbachAlpha([[1, 1, 2], [2, 2, 3], [4, 4, 5], [5, 5, 5]]);
        Assert.True(alpha.Alpha > 0.95);
    }

    [Fact]
    public async Task EndToEndAnalysis_EnforcesPiiExclusion_MultipleResponse_SavedRunStaleness_AndRendersAll13Charts()
    {
        using var env = new TestEnv();
        var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950201", "Stats Researcher");

        var qn = await env.Questionnaires.CreateAsync(ws.Id, new CreateQuestionnaireRequest("System Usability Study"));
        var qPhone = Guid.NewGuid();
        var qGroup = Guid.NewGuid();
        var qScore = Guid.NewGuid();
        var qMulti = Guid.NewGuid();
        var qOpen = Guid.NewGuid();

        await env.Questionnaires.SaveQuestionsAsync(ws.Id, qn.Id,
        [
            new(qPhone, "Meta", "Q1", "Phone Number", QuestionnaireQuestionType.Numeric, false, 0, []),
            new(qGroup, "Demo", "Q2", "User Role", QuestionnaireQuestionType.SingleChoice, true, 1, ["Student", "Lecturer"]),
            new(qScore, "Eval", "Q3", "Usability Rating (1-5)", QuestionnaireQuestionType.LikertScale, true, 2, ["1", "2", "3", "4", "5"]),
            new(qMulti, "Eval", "Q4", "Features Used", QuestionnaireQuestionType.MultipleChoice, false, 3, ["Search", "Writer", "Charts"]),
            new(qOpen, "Qual", "Q5", "Additional Feedback", QuestionnaireQuestionType.OpenEndedText, false, 4, [])
        ]);

        var sampleRows = new (string Role, string Score, string Multi, string Open)[]
        {
            ("Student", "4", "Search; Writer", "Very intuitive layout"),
            ("Student", "5", "Search; Charts", "Fast offline analysis"),
            ("Student", "4", "Writer", "Helpful citation tools"),
            ("Lecturer", "2", "Charts", "Needs more export presets"),
            ("Lecturer", "3", "Search; Writer; Charts", "Good statistical rigor"),
            ("Lecturer", "", "Search", "Missing score test")
        };

        for (var i = 0; i < sampleRows.Length; i++)
        {
            var r = sampleRows[i];
            await env.Questionnaires.SaveRespondentAsync(ws.Id, qn.Id, new SaveRespondentRequest(null, $"R-{i + 1:D3}", null,
            [
                new(qPhone, $"024000000{i}"),
                new(qGroup, r.Role),
                new(qScore, string.IsNullOrEmpty(r.Score) ? null : r.Score),
                new(qMulti, r.Multi),
                new(qOpen, r.Open)
            ]));
        }

        // 1. Validation identifies PII field & missing values cleanly
        var valReport = await env.Analysis.ValidateDatasetAsync(ws.Id, qn.Id);
        Assert.Equal(6, valReport.TotalRespondents);
        Assert.Equal(1, valReport.PiiOrIdentifierVariables);
        Assert.Equal(1, valReport.OpenEndedVariables);

        // 2. PII phone number rejected for numeric descriptive stats
        var piiBlocked = await env.Analysis.RunAnalysisAsync(new RunStatisticalAnalysisRequest(ws.Id, qn.Id, AnalysisMethodKind.DescriptiveSummary, [qPhone]));
        Assert.False(piiBlocked.Succeeded);

        // 3. Multiple-response distinguishes % of Respondents vs % of Selections
        var multiRes = await env.Analysis.RunAnalysisAsync(new RunStatisticalAnalysisRequest(ws.Id, qn.Id, AnalysisMethodKind.MultipleResponseSummary, [qMulti]));
        Assert.True(multiRes.Succeeded);
        Assert.Contains("% of Respondents", multiRes.Tables[0].Headers);
        Assert.Contains("% of Selections", multiRes.Tables[0].Headers);

        // 4. Independent t-test compares Student vs Lecturer with missing value handled cleanly (valid=5, missing=1)
        var tRes = await env.Analysis.RunAnalysisAsync(new RunStatisticalAnalysisRequest(ws.Id, qn.Id, AnalysisMethodKind.IndependentTTest, [qScore], GroupingQuestionId: qGroup));
        Assert.True(tRes.Succeeded);
        Assert.Equal(5, tRes.ValidCount);
        Assert.Equal(1, tRes.MissingCount);

        // 5. Render ALL 13 chart types + PNG + SVG + CSV export
        foreach (var chartType in Enum.GetValues<StatisticalChartType>())
        {
            var rendered = env.Charts.RenderChart(tRes, new ChartCustomizationOptions(chartType, Title: $"Test {chartType}"));
            Assert.Contains("<svg", rendered.SvgMarkup);
            Assert.DoesNotContain("<script", rendered.SvgMarkup, StringComparison.OrdinalIgnoreCase);
            Assert.True(rendered.PngBytes.Length > 100);
            Assert.Equal(0x89, rendered.PngBytes[0]);
            Assert.Equal(0x50, rendered.PngBytes[1]);
        }
        var csv = env.Charts.ExportResultsCsv(tRes);
        Assert.Contains("Independent-Samples", csv);

        // 6. Save run -> mutate dataset -> verify staleness flag activates automatically!
        var saved = await env.Analysis.SaveAnalysisRunAsync(new SaveAnalysisRunRequest(ws.Id, qn.Id, "Role Usability Comparison", tRes));
        Assert.False(saved.IsPotentiallyStale);

        await env.Questionnaires.SaveRespondentAsync(ws.Id, qn.Id, new SaveRespondentRequest(null, "R-007", null, [new(qGroup, "Lecturer"), new(qScore, "3")]));
        var runsAfter = await env.Analysis.ListSavedRunsAsync(ws.Id, qn.Id);
        Assert.Single(runsAfter);
        Assert.True(runsAfter[0].IsPotentiallyStale);

        // 7. Qualitative open-ended search & theme coding
        var openMatches = await env.Analysis.GetOpenEndedResponsesAsync(ws.Id, qn.Id, qOpen, "offline");
        Assert.Single(openMatches);
        var theme = await env.Analysis.SaveQualitativeThemeAsync(new SaveQualitativeThemeRequest(
            ws.Id, qn.Id, qOpen, "Offline Usability", "Users appreciate offline analysis", false, true, [openMatches[0].RespondentId], [openMatches[0].ResponseText]));
        Assert.True(theme.IsApproved);
    }

    [Fact]
    public async Task Phase4ResearchIntelligence_GroundsResearchQuestions_TracksObjectiveStaleness_AndBuildsStatisticalContext()
    {
        using var env = new TestEnv();
        var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950205", "Phase4 Researcher");
        var intel = new ResearchIntelligenceService(env.Scope.ContextFactory, env.CurrentUser, env.Workspaces, env.Clock);

        // Seed Research Starter with 1 empirical objective and 1 software-architecture objective
        var objEmpiricalId = Guid.NewGuid();
        var objSoftwareId = Guid.NewGuid();
        await using (var db = await env.Scope.ContextFactory.CreateDbContextAsync())
        {
            var starter = new Domain.ResearchStarter.ResearchStarter
            {
                Id = Guid.NewGuid(),
                WorkspaceId = ws.Id,
                ProjectTitle = "Offline Academic Platform",
                CreatedUtc = env.Clock.GetUtcNow().UtcDateTime,
                UpdatedUtc = env.Clock.GetUtcNow().UtcDateTime
            };
            starter.Objectives.Add(new Domain.ResearchStarter.ResearchObjective { Id = objEmpiricalId, ResearchStarterId = starter.Id, Statement = "Evaluate user satisfaction with offline survey analysis", DisplayOrder = 0, CreatedUtc = env.Clock.GetUtcNow().UtcDateTime, UpdatedUtc = env.Clock.GetUtcNow().UtcDateTime });
            starter.Objectives.Add(new Domain.ResearchStarter.ResearchObjective { Id = objSoftwareId, ResearchStarterId = starter.Id, Statement = "Design and implement the modular SQLite architecture", DisplayOrder = 1, CreatedUtc = env.Clock.GetUtcNow().UtcDateTime, UpdatedUtc = env.Clock.GetUtcNow().UtcDateTime });
            db.ResearchStarters.Add(starter);
            await db.SaveChangesAsync();
        }

        // Create questionnaire with 2 items in "User Satisfaction" section + 1 PII item
        var qn = await env.Questionnaires.CreateAsync(ws.Id, new CreateQuestionnaireRequest("Satisfaction Survey"));
        var qEmail = Guid.NewGuid();
        var qEase = Guid.NewGuid();
        var qSpeed = Guid.NewGuid();
        await env.Questionnaires.SaveQuestionsAsync(ws.Id, qn.Id,
        [
            new(qEmail, "Meta", "Q1", "Your Email Address", QuestionnaireQuestionType.OpenEndedText, false, 0, []),
            new(qEase, "User Satisfaction", "Q2", "Ease of navigation", QuestionnaireQuestionType.LikertScale, true, 1, ["1", "2", "3", "4", "5"]),
            new(qSpeed, "User Satisfaction", "Q3", "Response speed", QuestionnaireQuestionType.LikertScale, true, 2, ["1", "2", "3", "4", "5"])
        ]);
        await env.Questionnaires.SaveQuestionMappingsAsync(ws.Id, qn.Id, qEase, new SaveQuestionMappingsRequest([objEmpiricalId], [], null, null));
        await env.Questionnaires.SaveRespondentAsync(ws.Id, qn.Id, new SaveRespondentRequest(null, "R-001", null, [new(qEase, "4"), new(qSpeed, "5")]));
        await env.Questionnaires.SaveRespondentAsync(ws.Id, qn.Id, new SaveRespondentRequest(null, "R-002", null, [new(qEase, "5"), new(qSpeed, "4")]));

        // 1. Questionnaire-grounded RQ suggestions synthesize the 2 section items (excluding PII email) and require approval
        var suggestions = await intel.SuggestQuestionnaireGroundedResearchQuestionsAsync(ws.Id);
        Assert.Single(suggestions);
        Assert.False(suggestions[0].IsExactItemPromotion);
        Assert.Equal(2, suggestions[0].SupportingQuestionIds.Count);
        Assert.Equal(objEmpiricalId, suggestions[0].RelatedObjectiveId);

        var approvedCount = await intel.ApproveResearchQuestionSuggestionsAsync(ws.Id, [suggestions[0].ProposedResearchQuestion]);
        Assert.Equal(1, approvedCount);

        // 2. Run & save statistical analysis, then mutate dataset -> traceability detects Outdated status!
        var statRes = await env.Analysis.RunAnalysisAsync(new RunStatisticalAnalysisRequest(ws.Id, qn.Id, AnalysisMethodKind.DescriptiveSummary, [qEase]));
        Assert.True(statRes.Succeeded);
        await env.Analysis.SaveAnalysisRunAsync(new SaveAnalysisRunRequest(ws.Id, qn.Id, "Ease of Navigation Summary", statRes, LinkedObjectiveIds: [objEmpiricalId]));

        await env.Questionnaires.SaveRespondentAsync(ws.Id, qn.Id, new SaveRespondentRequest(null, "R-003", null, [new(qEase, "3"), new(qSpeed, "4")]));

        var trace = await intel.BuildComprehensiveTraceabilityAsync(ws.Id);
        Assert.Equal(2, trace.Count);
        var empTrace = trace.Single(t => t.ObjectiveId == objEmpiricalId);
        Assert.Equal(EvidenceMappingStatus.Outdated, empTrace.Status);
        Assert.True(empTrace.HasStaleStatisticalEvidence);

        var swTrace = trace.Single(t => t.ObjectiveId == objSoftwareId);
        Assert.Equal(EvidenceMappingStatus.Missing, swTrace.Status);
        Assert.Contains("implementation", swTrace.StatusExplanation, StringComparison.OrdinalIgnoreCase);

        // 3. Context summaries expose exact computed values & staleness flag for ResearchContextEngine
        var ctxSummaries = await intel.BuildStatisticalContextSummariesAsync(ws.Id);
        Assert.Single(ctxSummaries);
        Assert.True(ctxSummaries[0].IsPotentiallyStale);
        Assert.Equal(2, ctxSummaries[0].ValidSampleSize);
    }
}
