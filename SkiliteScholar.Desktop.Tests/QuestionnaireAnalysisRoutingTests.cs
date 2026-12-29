using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Desktop.ViewModels.Pages;
using SkiliteScholar.Domain.Analysis;

namespace SkiliteScholar.Desktop.Tests;

public sealed class QuestionnaireAnalysisRoutingTests
{
    [Fact]
    public void GuidedActionsSelectDistinctScopesAndAdvancedMethodsUseFriendlyLabels()
    {
        // No services are used or subscriptions opened by these configuration-only commands.
        var vm = new ResearchAnalysisViewModel(null!, null!, null!, null!, null!, null!, null!, null!, null!, null!);
        foreach (var intent in vm.GuidedIntents.Where(i => i.Scope.HasValue))
        {
            vm.ApplyGuidedIntentCommand.Execute(intent);
            Assert.Equal(intent.Scope!.Value, vm.GuidedScope);
            Assert.Equal(intent.DefaultMethod, vm.SelectedMethod);
            Assert.Equal(1, vm.ActiveTabIndex);
            Assert.False(vm.IsAdvancedAnalysisExpanded);
        }
        foreach (var intent in vm.GuidedIntents.Where(i => !i.Scope.HasValue))
        {
            vm.ApplyGuidedIntentCommand.Execute(intent);
            Assert.True(vm.IsAdvancedAnalysisExpanded);
            Assert.Equal(intent.DefaultMethod, vm.SelectedMethod);
        }
        Assert.Contains(vm.GuidedIntents, i => i.Scope == QuestionnaireAnalysisScope.EntireQuestionnaire);
        Assert.Contains(vm.GuidedIntents, i => i.Scope == QuestionnaireAnalysisScope.Demographics);
        Assert.Contains(vm.GuidedIntents, i => i.Scope == QuestionnaireAnalysisScope.Objective);
        Assert.Contains(vm.GuidedIntents, i => i.Scope == QuestionnaireAnalysisScope.ResearchQuestion);
        Assert.Contains(vm.GuidedIntents, i => i.Scope == QuestionnaireAnalysisScope.Sections);
        Assert.Contains(vm.GuidedIntents, i => i.Scope == QuestionnaireAnalysisScope.SelectedQuestions);
        Assert.Contains(vm.GuidedIntents, i => i.Scope == QuestionnaireAnalysisScope.WrittenResponses);
        Assert.All(vm.FriendlyAnalysisMethods, option => { Assert.NotEqual(option.Method.ToString(), option.Label); Assert.False(string.IsNullOrWhiteSpace(option.Guidance)); });
        vm.SelectedMethod = AnalysisMethodKind.DescriptiveSummary; Assert.False(vm.UsesSecondaryVariable);
        vm.SelectedMethod = AnalysisMethodKind.CronbachAlpha; Assert.False(vm.UsesSecondaryVariable);
        Assert.DoesNotContain(vm.QuestionSelections, i => i.IsSelected);
        vm.SelectedMethod = AnalysisMethodKind.IndependentTTest; Assert.True(vm.UsesSecondaryVariable);
    }

    [Fact]
    public async Task WrittenResponseReviewUsesSelectedResultIdentityAndVerbatimSupportingRespondents()
    {
        var workspace = new WorkspaceReference(Guid.NewGuid(), "Questionnaire UI transport", Guid.NewGuid());
        var context = new WorkspaceContext(); context.SetAvailableForResearcher(workspace.OwnerResearcherId, [workspace]); context.Select(workspace.Id);
        var activeDataset = Guid.NewGuid(); var resultDataset = Guid.NewGuid(); var item = Guid.NewGuid(); var respondent = Guid.NewGuid();
        var savedThemes = new List<SaveQualitativeThemeRequest>();
        (Guid Questionnaire, Guid Item)? loadedSource = null;
        T Dto<T>(object value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
        var dataset = Dto<QuestionnaireSummaryDto>(new { Id = activeDataset, WorkspaceId = workspace.Id, Title = "First questionnaire" });
        var validation = Dto<DatasetValidationReportDto>(new { WorkspaceId = workspace.Id, QuestionnaireId = activeDataset, Variables = Array.Empty<object>(), DatasetWarnings = Array.Empty<string>(), RecommendedIntents = Array.Empty<string>() });
        var detail = Dto<QuestionnaireDetailDto>(new { Id = activeDataset, WorkspaceId = workspace.Id, Questions = Array.Empty<object>(), Respondents = Array.Empty<object>(), Revisions = Array.Empty<object>() });
        var document = Dto<ResearchDocumentDto>(new { Id = Guid.NewGuid(), WorkspaceId = workspace.Id, Sections = Array.Empty<object>() });
        var analysis = Proxy<IStatisticalAnalysisService>((method, args) => method.Name switch
        {
            nameof(IStatisticalAnalysisService.ValidateDatasetAsync) => Task.FromResult(validation),
            nameof(IStatisticalAnalysisService.ListSavedRunsAsync) => Task.FromResult<IReadOnlyList<SavedAnalysisRunDto>>([]),
            nameof(IStatisticalAnalysisService.SynthesizeObjectivesAcrossQuestionnairesAsync) => Task.FromResult<IReadOnlyList<MultiQuestionnaireObjectiveSynthesisDto>>([]),
            nameof(IStatisticalAnalysisService.GetOpenEndedResponsesAsync) => LoadResponses(args),
            nameof(IStatisticalAnalysisService.ListQualitativeThemesAsync) => Task.FromResult<IReadOnlyList<QualitativeThemeCodeDto>>([]),
            nameof(IStatisticalAnalysisService.SaveQualitativeThemeAsync) => SaveTheme(args),
            _ => DefaultReturn(method)
        });
        Task<IReadOnlyList<QualitativeResponseItemDto>> LoadResponses(object?[] args)
        {
            loadedSource = ((Guid)args[1]!, (Guid)args[2]!);
            return Task.FromResult<IReadOnlyList<QualitativeResponseItemDto>>([new(respondent, "R1", "More practical examples", null)]);
        }
        Task<QualitativeThemeCodeDto> SaveTheme(object?[] args)
        {
            var request = (SaveQualitativeThemeRequest)args[0]!; savedThemes.Add(request);
            return Task.FromResult(new QualitativeThemeCodeDto(Guid.NewGuid(), request.QuestionnaireId, request.QuestionId,
                request.ThemeName, null, false, true, 1, request.SupportingQuotes, [], DateTime.UtcNow));
        }
        var questionnaires = Proxy<IQuestionnaireWorkbenchService>((method, _) => method.Name switch
        {
            nameof(IQuestionnaireWorkbenchService.ListAsync) => Task.FromResult<IReadOnlyList<QuestionnaireSummaryDto>>([dataset]),
            nameof(IQuestionnaireWorkbenchService.GetByIdAsync) => Task.FromResult<QuestionnaireDetailDto?>(detail),
            _ => DefaultReturn(method)
        });
        var documents = Proxy<IResearchDocumentService>((method, _) => method.Name == nameof(IResearchDocumentService.GetOrInitializeForWorkspaceAsync) ? Task.FromResult(document) : DefaultReturn(method));
        using var vm = new ResearchAnalysisViewModel(analysis, null!, null!, Proxy<IResearchAnalysisNavigationContext>(), questionnaires,
            documents, context, null!, Proxy<INotificationService>(), NullLogger<ResearchAnalysisViewModel>.Instance);
        await vm.ActivateAsync(); Assert.Null(vm.ErrorMessage);
        vm.SelectedQuestionResult = Dto<StatisticalAnalysisResultDto>(new
        {
            Succeeded = true, WorkspaceId = workspace.Id, QuestionnaireId = resultDataset,
            Method = AnalysisMethodKind.QualitativeThematicSummary, QuestionIds = new[] { item },
            ChartSeries = Array.Empty<object>(), Tables = Array.Empty<object>(), EligibleChartTypes = Array.Empty<object>(),
            AssumptionsAndLimitations = Array.Empty<string>(), AlternativeRecommendations = Array.Empty<string>()
        });
        await vm.LoadOpenEndedResponsesAndThemesCommand.ExecuteAsync(null);
        Assert.Equal((resultDataset, item), loadedSource!.Value);
        Assert.Equal(activeDataset, vm.SelectedDataset!.Id);
        vm.NewThemeName = "Examples"; vm.NewThemeQuote = "practical examples";
        await vm.SaveQualitativeThemeCommand.ExecuteAsync(null);
        var saved = Assert.Single(savedThemes);
        Assert.Equal(resultDataset, saved.QuestionnaireId); Assert.Equal(item, saved.QuestionId);
        Assert.Equal(respondent, Assert.Single(saved.SupportingRespondentIds)); Assert.Equal("practical examples", Assert.Single(saved.SupportingQuotes));
        vm.NewThemeName = "Unsupported quote"; vm.NewThemeQuote = "Invented response";
        await vm.SaveQualitativeThemeCommand.ExecuteAsync(null);
        Assert.Single(savedThemes); Assert.Equal("Invented response", vm.NewThemeQuote); Assert.NotNull(vm.ErrorMessage);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[], object?>? handler = null) where T : class
    {
        var instance = DispatchProxy.Create<T, QuestionnaireTransport>();
        ((QuestionnaireTransport)(object)instance).Handler = handler ?? ((method, _) => DefaultReturn(method));
        return instance;
    }
    private static object? DefaultReturn(MethodInfo method) => method.ReturnType == typeof(void) ? null
        : method.ReturnType == typeof(Task) ? Task.CompletedTask : method.ReturnType.IsValueType ? Activator.CreateInstance(method.ReturnType) : null;
    public class QuestionnaireTransport : DispatchProxy
    {
        public Func<MethodInfo, object?[], object?> Handler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args ?? []);
    }

}
