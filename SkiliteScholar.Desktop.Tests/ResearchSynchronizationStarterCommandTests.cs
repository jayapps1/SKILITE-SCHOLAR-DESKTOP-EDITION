using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Desktop.ViewModels.Pages;
using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Desktop.Tests;

public sealed partial class QuestionnaireManagerWorkflowTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task D2_StarterRefreshesApprovedSharedComponentsAndPreservesAnUnsavedLocalDraft(bool dirty) => OnDispatcher(async () =>
    {
        var owner = Guid.NewGuid(); var workspace = Guid.NewGuid(); var context = new WorkspaceContext();
        context.SetAvailableForResearcher(owner, [new(workspace, "Synthetic Starter context", owner)]); context.Select(workspace);
        var changes = new ResearchContextChanges(); var reads = 0; var writes = 0;
        var data = Dto<ResearchStarterDto>(new { Id = Guid.NewGuid(), WorkspaceId = workspace, ProjectTitle = "Synthetic education research",
            ProjectDescription = "Saved initial description", LastCompletedStep = 1, ConcurrencyVersion = 1, ContextRevision = 1,
            WritingPreferences = WritingPreferencesDto.Default, Objectives = Array.Empty<ResearchObjectiveDto>(), Questions = Array.Empty<ResearchQuestionDto>(),
            CustomFields = Array.Empty<ResearchCustomFieldDto>(), Readiness = new ResearchStarterReadiness(false, ["Research objectives"]), ExtendedProfile = ResearchStarterExtendedProfileDto.Empty });
        var starter = Proxy<IResearchStarterService>((method, _) =>
        {
            if (method.Name is nameof(IResearchStarterService.GetForWorkspaceAsync) or nameof(IResearchStarterService.CreateOrGetDraftAsync)) { reads++; return Task.FromResult<ResearchStarterDto?>(data); }
            if (method.Name is nameof(IResearchStarterService.SaveDraftAsync) or nameof(IResearchStarterService.MarkReadyAsync)) writes++;
            return EmptyReturn(method);
        });
        var profile = Proxy<IUserProfileService>((method, _) => method.Name == nameof(IUserProfileService.GetAcademicContextForResearchAsync) ? ReturnData(method, new { }) : EmptyReturn(method));
        using var vm = new ResearchStarterViewModel(starter, Proxy<IResearchStarterContextService>(), context, profile,
            Proxy<INavigationService>(), Proxy<IDialogService>(), Proxy<INotificationService>(), NullLogger<ResearchStarterViewModel>.Instance, researchContextChanges: changes);
        await vm.ActivateAsync(); Assert.Empty(vm.Objectives); Assert.False(vm.HasUnsavedChanges);
        if (dirty) vm.ProjectDescription = "Unsaved local description that must be preserved";
        var objective = Guid.NewGuid(); var question = Guid.NewGuid();
        data = data with { ConcurrencyVersion = 2, ContextRevision = 2,
            Objectives = [new(objective, "Approved research objective from Writer", null, 0)], Questions = [new(question, "Approved Writer research question?", 0, [objective])] };
        changes.Publish(new(workspace, owner, 2));
        if (dirty)
        {
            await Eventually(() => vm.ResearchContextStatus.Contains("unsaved", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("Unsaved local description that must be preserved", vm.ProjectDescription); Assert.Empty(vm.Objectives); Assert.True(vm.HasUnsavedChanges);
            await vm.ReviewSharedResearchCommand.ExecuteAsync(null); // Default fake confirmation declines replacing local edits.
            Assert.True(vm.HasUnsavedChanges); Assert.Equal("Unsaved local description that must be preserved", vm.ProjectDescription);
        }
        else
        {
            await Eventually(() => vm.Objectives.Count == 1 && vm.Questions.Count == 1);
            Assert.Equal(objective, vm.Objectives.Single().Id); Assert.Equal(question, vm.Questions.Single().Id); Assert.False(vm.HasUnsavedChanges);
        }
        Assert.Equal(0, writes); Assert.True(reads > 0);
    });
}
