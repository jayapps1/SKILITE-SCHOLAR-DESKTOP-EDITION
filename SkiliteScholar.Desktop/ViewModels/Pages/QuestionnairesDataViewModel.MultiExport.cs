using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>Explicit export selection retains independent instruments and never combines response datasets.</summary>
public sealed partial class SelectableQuestionnaireExport : ObservableObject
{
    public Guid Id { get; init; }
    public string Label { get; init; } = "";
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

public sealed partial class QuestionnairesDataViewModel
{
    public ObservableCollection<SelectableQuestionnaireExport> QuestionnaireExportSelections { get; } = [];

    /// <summary>Offers only currently approved active instruments; export rechecks authorization and approval.</summary>
    [RelayCommand]
    private async Task RefreshQuestionnaireExportSelectionAsync()
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var workspace = _loadedWorkspaceId.Value;
        await RunBusyAsync(async () =>
        {
            var items = await _workbenchService.ListAsync(workspace);
            if (_loadedWorkspaceId != workspace) return;
            var selected = QuestionnaireExportSelections.Where(i => i.IsSelected).Select(i => i.Id).ToHashSet();
            QuestionnaireExportSelections.Clear();
            foreach (var item in items.Where(q => q.Status != QuestionnaireStatus.Archived && q.InstrumentReviewState is "Approved" or "ReadyForCollection"))
                QuestionnaireExportSelections.Add(new() { Id = item.Id, IsSelected = selected.Contains(item.Id),
                    Label = $"{item.Title} | {item.TargetPopulation ?? "Population not documented"}" + (item.IsSimulated ? " | " + QuestionnaireClassification.SimulatedLabel : "") });
        }, "Loading approved export instruments...", "Could not load export choices.", _logger);
    }

    /// <summary>Uses the same paginated exporter as single-instrument export after explicit selection.</summary>
    [RelayCommand]
    private async Task ExportSelectedQuestionnairesAsync(string? formatName)
    {
        if (!_loadedWorkspaceId.HasValue || _instrumentExport is null) return;
        var ids = QuestionnaireExportSelections.Where(i => i.IsSelected).Select(i => i.Id).ToArray();
        if (ids.Length == 0) { _notifications.ShowWarning("Choose questionnaires", "Select at least one approved instrument."); return; }
        var workspace = _loadedWorkspaceId.Value;
        var audience = ExportResearcherReviewCopy ? QuestionnaireExportAudience.ResearcherReview : QuestionnaireExportAudience.Respondent;
        var format = formatName == "pdf" ? ExportFormat.Pdf : ExportFormat.Docx;
        var dialog = new SaveFileDialog { Filter = format == ExportFormat.Pdf ? "PDF document|*.pdf" : "Word document|*.docx", FileName = "research-questionnaires" };
        if (dialog.ShowDialog() != true) return;
        await RunBusyAsync(async () =>
        {
            await _instrumentExport.ExportAsync(workspace, ids, audience, format, dialog.FileName);
            _notifications.ShowSuccess("Questionnaires exported", dialog.FileName);
        }, "Exporting independent instruments...", "Could not export the selected approved instruments.", _logger);
    }
}
