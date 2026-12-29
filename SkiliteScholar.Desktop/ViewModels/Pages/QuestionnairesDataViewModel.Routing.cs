using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Questionnaires;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>Stable section identities are retained when headings, instructions or order change.</summary>
public sealed partial class EditableQuestionnaireSection : ObservableObject
{
    public Guid Id { get; init; }
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string Instructions { get; set; } = "";
    [ObservableProperty] public partial int Order { get; set; }
}

/// <summary>Shows the saved respondent route without storing a respondent or consuming AI credits.</summary>
public sealed partial class QuestionnaireRouteAnswer : ObservableObject
{
    public Guid QuestionId { get; init; }
    public string Wording { get; init; } = "";
    public IReadOnlyList<string> Options { get; init; } = [];
    [ObservableProperty] public partial string Answer { get; set; } = "";
    [ObservableProperty] public partial string Availability { get; set; } = "Not evaluated";
}

/// <summary>Human labels keep routing controls free of internal identifiers.</summary>
public sealed record QuestionnaireBranchEditorRow(QuestionnaireBranch Value, string Source, string Destination);

public sealed partial class QuestionnairesDataViewModel
{
    public ObservableCollection<EditableQuestionnaireSection> InstrumentSections { get; } = [];
    public ObservableCollection<QuestionnaireBranchEditorRow> InstrumentBranches { get; } = [];
    public ObservableCollection<QuestionnaireRouteAnswer> InstrumentRouteAnswers { get; } = [];
    [ObservableProperty] public partial string NewInstrumentSectionTitle { get; set; } = "";
    [ObservableProperty] public partial EditableQuestionnaireQuestionItem? BranchSource { get; set; }
    [ObservableProperty] public partial string BranchAnswer { get; set; } = "";
    [ObservableProperty] public partial EditableQuestionnaireSection? BranchDestination { get; set; }
    [ObservableProperty] public partial bool BranchEndsParticipation { get; set; }
    [ObservableProperty] public partial string RoutingPreviewStatus { get; set; } = "Load the saved instrument design to preview its route.";

    private void LoadRoutingEditor(QuestionnaireInstrumentDesign design)
    {
        InstrumentSections.Clear();
        foreach (var section in design.Sections.OrderBy(s => s.DisplayOrder)) InstrumentSections.Add(new()
            { Id = section.Id, Title = section.Title, Instructions = section.Instructions ?? "", Order = section.DisplayOrder });
        InstrumentBranches.Clear(); foreach (var branch in design.Branches) AddBranchToEditor(branch);
        InstrumentRouteAnswers.Clear();
        if (ActiveQuestionnaire is not null)
            foreach (var question in ActiveQuestionnaire.Questions.OrderBy(q => q.DisplayOrder))
                InstrumentRouteAnswers.Add(new() { QuestionId = question.Id, Wording = question.DisplayQuestion,
                    Options = question.Options.OrderBy(o => o.DisplayOrder).Select(o => o.Label).ToArray() });
        SelectedContentReviewSection = null; NewInstrumentSectionTitle = ""; BranchSource = null; BranchDestination = null; BranchAnswer = ""; BranchEndsParticipation = false;
        RoutingPreviewStatus = "Preview answers remain in memory. Save edits and reload before previewing their effect.";
    }

    private QuestionnaireInstrumentDesign ReadRoutingDesign(QuestionnaireInstrumentDesign design) => design with
    {
        Sections = InstrumentSections.Select(s => new QuestionnaireDesignSection(s.Id, s.Title, string.IsNullOrWhiteSpace(s.Instructions) ? null : s.Instructions, s.Order)).ToArray(),
        Branches = InstrumentBranches.Select(b => b.Value).ToArray()
    };

    private bool HasRoutingEdits() => !ReadRoutingDesign(_loadedDesign).Sections.SequenceEqual(_loadedDesign.Sections)
        || !InstrumentBranches.Select(b => b.Value).SequenceEqual(_loadedDesign.Branches);

    /// <summary>Adds a stable draft section without prescribing a discipline-specific questionnaire outline.</summary>
    [RelayCommand]
    private void AddInstrumentSection()
    {
        var title = NewInstrumentSectionTitle.Trim();
        if (IsWorkspaceArchived || ActiveQuestionnaire?.Id != _designQuestionnaireId) return;
        if (title.Length is < 1 or > 160 || InstrumentSections.Any(s => s.Title.Equals(title, StringComparison.OrdinalIgnoreCase)))
        { _notifications.ShowWarning("Section heading", "Enter a distinct heading of 1 to 160 characters."); return; }
        InstrumentSections.Add(new() { Id = Guid.NewGuid(), Title = title, Order = InstrumentSections.Count == 0 ? 0 : InstrumentSections.Max(s => s.Order) + 1 });
        NewQuestionSection = title; NewInstrumentSectionTitle = "";
    }

    private void AddBranchToEditor(QuestionnaireBranch branch) => InstrumentBranches.Add(new(branch,
        Questions.SingleOrDefault(q => q.Id == branch.QuestionId)?.QuestionText ?? "Missing source question",
        branch.EndParticipation ? "End participation" : InstrumentSections.SingleOrDefault(s => s.Id == branch.DestinationSectionId)?.Title ?? "Missing destination"));

    [RelayCommand]
    private void AddInstrumentBranch()
    {
        if (BranchSource is null || IsWorkspaceArchived || ActiveQuestionnaire?.Id != _designQuestionnaireId) return;
        if (string.IsNullOrWhiteSpace(BranchAnswer) || !BranchEndsParticipation && BranchDestination is null)
        { _notifications.ShowWarning("Branch details", "Choose an exact response option and a later destination, or end participation."); return; }
        AddBranchToEditor(new(BranchSource.Id, BranchAnswer, BranchEndsParticipation ? null : BranchDestination?.Id, BranchEndsParticipation));
    }

    [RelayCommand]
    private void RemoveInstrumentBranch(QuestionnaireBranchEditorRow? branch)
    { if (branch is not null && !IsWorkspaceArchived) InstrumentBranches.Remove(branch); }

    [RelayCommand]
    private void EvaluateInstrumentRoute()
    {
        if (ActiveQuestionnaire is null || ActiveQuestionnaire.Id != _designQuestionnaireId) return;
        if (ActiveQuestionnaire.DatasetRevision != _designRevision || HasRoutingEdits() || HasStagedQuestionEdits())
        { _notifications.ShowWarning("Saved route preview", "Save or reload staged structure and routing edits before previewing the saved instrument."); return; }
        try
        {
            var answers = InstrumentRouteAnswers.ToDictionary(a => a.QuestionId, a => a.Answer);
            var route = QuestionnaireBranching.Evaluate(ActiveQuestionnaire, _loadedDesign, answers);
            foreach (var row in InstrumentRouteAnswers)
                row.Availability = route.DeliberatelySkippedQuestionIds.Contains(row.QuestionId) ? "Skipped by route"
                    : route.PendingQuestionIds?.Contains(row.QuestionId) == true ? "Pending consent or earlier navigation"
                    : route.MissingRequiredQuestionIds.Contains(row.QuestionId) ? "Visible: required answer missing" : "Visible";
            RoutingPreviewStatus = $"Visible sections: {route.VisibleSectionIds.Count}. Skipped items: {route.DeliberatelySkippedQuestionIds.Count}. Required answers missing: {route.MissingRequiredQuestionIds.Count}. No responses were saved.";
        }
        catch (InvalidOperationException error) { RoutingPreviewStatus = error.Message; }
    }
}
