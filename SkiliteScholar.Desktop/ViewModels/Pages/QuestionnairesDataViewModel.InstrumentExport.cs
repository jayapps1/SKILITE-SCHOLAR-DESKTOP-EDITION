using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Export;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class QuestionnairesDataViewModel
{
    [ObservableProperty] public partial string ApprovedInstrumentPreview { get; set; } = "";
    [ObservableProperty] public partial bool ExportResearcherReviewCopy { get; set; }

    /// <summary>Previews only saved approved structure and never adds a respondent record.</summary>
    [RelayCommand]
    private async Task PreviewApprovedInstrumentAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null || _instrumentExport is null) return;
        var workspace = _loadedWorkspaceId.Value; var id = ActiveQuestionnaire.Id;
        await RunBusyAsync(async () =>
        {
            var snapshot = await _instrumentExport.PreviewAsync(workspace, [id], QuestionnaireExportAudience.Respondent);
            if (_loadedWorkspaceId != workspace || ActiveQuestionnaire?.Id != id) return;
            ApprovedInstrumentPreview = string.Join("\n\n", snapshot.Sections.Select(s => s.Title + "\n" + s.PlainText));
        }, "Preparing approved questionnaire preview…", "Could not preview the saved instrument.", _logger);
    }

    /// <summary>Exports the selected instrument through the same paginated document services as the main application.</summary>
    [RelayCommand]
    private async Task ExportApprovedInstrumentAsync(string? formatName)
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null || _instrumentExport is null) return;
        var format = formatName == "pdf" ? ExportFormat.Pdf : ExportFormat.Docx;
        var dialog = new SaveFileDialog { Filter = format == ExportFormat.Pdf ? "PDF document|*.pdf" : "Word document|*.docx", FileName = "questionnaire" };
        if (dialog.ShowDialog() != true) return;
        var workspace = _loadedWorkspaceId.Value; var id = ActiveQuestionnaire.Id;
        var audience = ExportResearcherReviewCopy ? QuestionnaireExportAudience.ResearcherReview : QuestionnaireExportAudience.Respondent;
        await RunBusyAsync(async () =>
        {
            await _instrumentExport.ExportAsync(workspace, [id], audience, format, dialog.FileName);
            _notifications.ShowSuccess("Questionnaire exported", dialog.FileName);
        }, "Exporting approved questionnaire…", "Could not export this instrument.", _logger);
    }
}
