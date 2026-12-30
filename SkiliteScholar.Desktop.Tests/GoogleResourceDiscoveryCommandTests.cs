using SkiliteScholar.Application.Questionnaires;

namespace SkiliteScholar.Desktop.Tests;

public sealed partial class QuestionnaireManagerWorkflowTests
{
    [Theory]
    [InlineData(GoogleResourceKind.Form)]
    [InlineData(GoogleResourceKind.Spreadsheet)]
    public Task ResourceSelectionSetsImportLinkWithoutPublishingOrImporting(GoogleResourceKind kind) => OnDispatcher(async () =>
    {
        var resource = new GoogleResourceChoice("synthetic_resource_001", "Synthetic instrument title", kind);
        var discovery = new CommandDiscovery((_, _, _) => Task.FromResult(new GoogleResourceDiscoveryResult([resource], "Limited app-authorized list", true)));
        using var f = new ManagerFixture(discovery: discovery);
        await f.Vm.ActivateAsync();
        if (kind == GoogleResourceKind.Form)
        {
            await f.Vm.FindGoogleFormsCommand.ExecuteAsync(null);
            Assert.Equal(resource, Assert.Single(f.Vm.GoogleFormChoices));
            f.Vm.SelectedGoogleFormChoice = resource;
            Assert.Equal(resource.ImportLink, f.Vm.GoogleFormUrlInput);
        }
        else
        {
            await f.Vm.FindGoogleSheetsCommand.ExecuteAsync(null);
            Assert.Equal(resource, Assert.Single(f.Vm.GoogleSheetChoices));
            f.Vm.SelectedGoogleSheetChoice = resource;
            Assert.Equal(resource.ImportLink, f.Vm.GoogleSheetUrlInput);
        }
        Assert.Null(f.Vm.PendingGoogleFormPreview); Assert.Null(f.Vm.PendingGoogleSheetPreview);
        Assert.Equal(0, f.CreatedCalls); Assert.Equal(0, f.ExternalWriteCalls); Assert.Equal(0, f.GeneratedCalls);
        Assert.False(f.Vm.IsBusy); Assert.Null(f.Vm.ErrorMessage);
        var next = Guid.NewGuid(); var owner = Guid.NewGuid(); f.WorkspaceOwners[next] = owner;
        f.Context.SetAvailableForResearcher(owner, [new(next, "Other isolated workspace", owner)]); f.Context.Select(next);
        await Eventually(() => f.Vm.WorkspaceTitle == "Other isolated workspace");
        Assert.Empty(f.Vm.GoogleFormChoices); Assert.Empty(f.Vm.GoogleSheetChoices);
        Assert.Empty(f.Vm.GoogleFormUrlInput); Assert.Empty(f.Vm.GoogleSheetUrlInput);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CancelledOrDifferentProfileDiscoveryCannotRestoreResourceTitles(bool changeProfile) => OnDispatcher(async () =>
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var discovery = new CommandDiscovery(async (_, _, _) =>
        {
            entered.SetResult(); await release.Task; // Ignore cancellation to exercise the VM's late-result guard.
            return new([new("synthetic_resource_001", "Private old profile title", GoogleResourceKind.Form)], "Old profile result", true);
        });
        using var f = new ManagerFixture(discovery: discovery); await f.Vm.ActivateAsync();
        var search = f.Vm.FindGoogleFormsCommand.ExecuteAsync(null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        if (changeProfile)
        {
            var other = Guid.NewGuid(); var owner = Guid.NewGuid(); f.WorkspaceOwners[other] = owner;
            f.Context.SetAvailableForResearcher(owner, [new(other, "Other isolated workspace", owner)]); f.Context.Select(other);
            await Eventually(() => f.Vm.WorkspaceTitle == "Other isolated workspace");
        }
        else f.Vm.CancelGoogleResourceDiscoveryCommand.Execute(null);
        release.SetResult(); await search;
        Assert.Empty(f.Vm.GoogleFormChoices); Assert.Empty(f.Vm.GoogleSheetChoices);
        Assert.Null(f.Vm.SelectedGoogleFormChoice); Assert.DoesNotContain("Old profile result", f.Vm.GoogleResourceDiscoveryMessage);
        Assert.Equal(0, f.ExternalWriteCalls);
    });

    private sealed class CommandDiscovery(Func<Guid, GoogleResourceKind, CancellationToken, Task<GoogleResourceDiscoveryResult>> find) : IGoogleResourceDiscoveryService
    {
        public Task<GoogleResourceDiscoveryResult> FindResourcesAsync(Guid workspaceId, GoogleResourceKind kind, CancellationToken cancellationToken = default) =>
            find(workspaceId, kind, cancellationToken);
    }
}
