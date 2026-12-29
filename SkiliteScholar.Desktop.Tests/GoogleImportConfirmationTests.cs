using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.ViewModels.Pages;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Desktop.Tests;

public sealed class GoogleImportConfirmationTests
{
    [Fact]
    public async Task FirstPreviewNotifiesConfirmationAfterBusyEndsWithoutCheckAllWorkaround()
    {
        var question = new GoogleFormQuestionPreviewDto("external-question", null, null, "Describe your experience.",
            QuestionnaireQuestionType.ShortText, true, [], null, null, null, null, false, null, false, true);
        var preview = new GoogleFormImportPreviewResult(true, "synthetic-form", null, "Synthetic form", null,
            1, 0, 0, 0, [question], [], null);
        var forms = DispatchProxy.Create<IGoogleFormsAndSheetsService, PreviewTransport>();
        ((PreviewTransport)(object)forms).Preview = preview;
        using var vm = new QuestionnairesDataViewModel(null!, null!, null!, null!, forms, null!, null!, new WorkspaceContext(), null!, null!,
            NullLogger<QuestionnairesDataViewModel>.Instance);
        vm.GoogleFormUrlInput = "synthetic-form";
        var enabledNotifications = 0;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.CanConfirmGoogleFormImport) && vm.CanConfirmGoogleFormImport)
                enabledNotifications++;
        };
        await vm.PreviewGoogleFormCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);
        Assert.False(vm.IsBusy);
        Assert.Equal(1, vm.SelectedGoogleQuestionCount);
        Assert.True(vm.CanConfirmGoogleFormImport);
        Assert.True(enabledNotifications > 0, "The initial preview must notify the binding after IsBusy becomes false.");
        Assert.True(vm.CommitGoogleFormImportCommand.CanExecute(null));
        vm.DeselectAllGoogleQuestionsCommand.Execute(null);
        Assert.Equal(0, vm.SelectedGoogleQuestionCount);
        Assert.False(vm.CommitGoogleFormImportCommand.CanExecute(null));
        vm.SelectAllGoogleQuestionsCommand.Execute(null);
        Assert.Equal(1, vm.SelectedGoogleQuestionCount);
        Assert.True(vm.CommitGoogleFormImportCommand.CanExecute(null));
        vm.IsBusy = true;
        Assert.False(vm.CommitGoogleFormImportCommand.CanExecute(null));
        vm.IsBusy = false;
        vm.IsWorkspaceArchived = true;
        Assert.False(vm.CommitGoogleFormImportCommand.CanExecute(null));
    }

    public class PreviewTransport : DispatchProxy
    {
        public GoogleFormImportPreviewResult Preview { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => targetMethod?.Name == nameof(IGoogleFormsAndSheetsService.InspectGoogleFormAsync)
                ? Task.FromResult(Preview) : throw new InvalidOperationException("Unexpected service call in preview fixture.");
    }
}
