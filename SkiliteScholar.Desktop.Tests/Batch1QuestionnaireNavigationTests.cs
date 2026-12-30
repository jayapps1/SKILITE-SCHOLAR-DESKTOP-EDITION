using SkiliteScholar.Application.Analysis;

namespace SkiliteScholar.Desktop.Tests;

public sealed partial class QuestionnaireManagerWorkflowTests
{
    [Fact]
    public Task Batch1_PrimaryAnalysisNavigationUsesSavedWholeWorkflowWithoutSpecialistConfiguration() => OnDispatcher(async () =>
    {
        using var t = new WholeWorkflowTransport();
        await t.F.Vm.ActivateAsync();
        await t.F.Vm.OpenManagerAnalysisCommand.ExecuteAsync(t.F.Vm.ManagerCards.Single());
        t.F.Vm.SelectedManagerAnalysisScope = t.F.Vm.ManagerAnalysisScopes.Single(c => c.Value == QuestionnaireAnalysisScope.Objective);
        foreach (var area in new[] { "0", "1", "2" }) t.F.Vm.SelectManagerAreaCommand.Execute(area);
        Assert.True(t.F.Vm.IsManagerAnalyse);
        Assert.Null(t.F.Vm.ManagerAnalysisObjective);
        Assert.True(t.F.Vm.AnalyseWholeActiveQuestionnaireCommand.CanExecute(null));
        await t.F.Vm.AnalyseWholeActiveQuestionnaireCommand.ExecuteAsync(null);
        Assert.Single(t.Requests);
        Assert.True(t.F.Vm.IsManagerFindings);
        Assert.NotNull(t.F.Vm.CompleteQuestionnaireAnalysis);
        Assert.Empty(t.F.AnalysisRequests);
        Assert.Equal(0, t.F.GeneratedCalls);
        t.Saved = t.Saved! with { Findings = t.Saved.Findings.Select(f => f with { SectionTitle = "Research experiences" }).ToArray() };
        await t.F.Vm.ReloadCompleteFindingsCommand.ExecuteAsync(null);
        Assert.Equal("Research experiences", Assert.Single(t.F.Vm.WholeWorkflowFindings).SectionGroup);
        Assert.Equal("Research experiences", Assert.Single(t.F.Vm.WholeWorkflowFindingsView!.Groups!.Cast<System.Windows.Data.CollectionViewGroup>()).Name);
    });
}
