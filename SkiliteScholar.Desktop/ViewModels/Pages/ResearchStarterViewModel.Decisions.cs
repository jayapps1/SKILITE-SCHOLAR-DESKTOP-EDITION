using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Writer;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class ResearchStarterViewModel
{
    private List<ResearchDecisionRecordDto> _allGovernedDecisions = [];

    public ObservableCollection<ResearchDecisionRecordDto> FilteredGovernedDecisions { get; } = [];

    public IReadOnlyList<string> DecisionFilterOptions { get; } =
        ["All", "Approved", "Pending AI", "Researcher Supplied", "Rejected", "Deferred"];

    public IReadOnlyList<ResearchDecisionCategory> DecisionCategories { get; } =
        Enum.GetValues<ResearchDecisionCategory>();

    [ObservableProperty] public partial string SelectedDecisionFilter { get; set; } = "All";
    [ObservableProperty] public partial ResearchDecisionRecordDto? SelectedGovernedDecision { get; set; }
    [ObservableProperty] public partial ResearchDecisionCategory NewDecisionCategory { get; set; } = ResearchDecisionCategory.Database;
    [ObservableProperty] public partial string NewDecisionLabel { get; set; } = string.Empty;
    [ObservableProperty] public partial string NewDecisionValue { get; set; } = string.Empty;
    [ObservableProperty] public partial string NewDecisionReasoning { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditDecisionValue { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditDecisionReasoning { get; set; } = string.Empty;
    [ObservableProperty] public partial DecisionImpactAssessmentDto? PendingDecisionImpactPreview { get; set; }
    [ObservableProperty] public partial string DecisionManagerStatusText { get; set; } = "No governed decisions recorded yet.";

    public bool HasPendingDecisionImpact => PendingDecisionImpactPreview is not null;

    partial void OnSelectedDecisionFilterChanged(string value) => ApplyDecisionFilter();

    partial void OnSelectedGovernedDecisionChanged(ResearchDecisionRecordDto? value)
    {
        EditDecisionValue = value?.Value ?? string.Empty;
        EditDecisionReasoning = value?.SupportingReasoning ?? string.Empty;
        PendingDecisionImpactPreview = null;
        OnPropertyChanged(nameof(HasPendingDecisionImpact));
    }

    [RelayCommand]
    private async Task LoadGovernedDecisionsAsync()
    {
        var wsId = _workspaceContext.Current?.Id;
        if (!wsId.HasValue) return;
        try
        {
            var list = await _starterService.GetGovernedDecisionsAsync(wsId.Value);
            _allGovernedDecisions = list.ToList();
            ApplyDecisionFilter();
            DecisionManagerStatusText = $"{_allGovernedDecisions.Count} decision(s) tracked ({_allGovernedDecisions.Count(d => d.State == ResearchDecisionState.ResearcherApproved)} approved, {_allGovernedDecisions.Count(d => d.State == ResearchDecisionState.ProposedByAi)} pending AI).";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load governed decisions.");
        }
    }

    [RelayCommand]
    private async Task AddResearcherDecisionAsync()
    {
        var wsId = _workspaceContext.Current?.Id;
        if (!wsId.HasValue || string.IsNullOrWhiteSpace(NewDecisionValue)) return;

        var now = DateTime.UtcNow;
        var label = string.IsNullOrWhiteSpace(NewDecisionLabel) ? NewDecisionCategory.ToString() : NewDecisionLabel.Trim();
        var rec = new ResearchDecisionRecordDto(
            Guid.NewGuid(),
            wsId.Value,
            NewDecisionCategory,
            label,
            NewDecisionValue.Trim(),
            ResearchDecisionState.ResearcherApproved,
            "Researcher Decision Manager",
            now,
            now,
            string.IsNullOrWhiteSpace(NewDecisionReasoning) ? null : NewDecisionReasoning.Trim());

        _allGovernedDecisions.Add(rec);
        await PersistGovernedDecisionsAsync(wsId.Value, "Decision added and approved.");
        NewDecisionLabel = string.Empty;
        NewDecisionValue = string.Empty;
        NewDecisionReasoning = string.Empty;
    }

    [RelayCommand]
    private async Task ApproveSelectedDecisionAsync()
    {
        var wsId = _workspaceContext.Current?.Id;
        if (!wsId.HasValue || SelectedGovernedDecision is null) return;

        var updated = ResearchDecisionGovernor.ApproveDecision(
            SelectedGovernedDecision,
            string.IsNullOrWhiteSpace(EditDecisionValue) ? null : EditDecisionValue.Trim(),
            DateTime.UtcNow);
        if (!string.IsNullOrWhiteSpace(EditDecisionReasoning))
        {
            updated = updated with { SupportingReasoning = EditDecisionReasoning.Trim() };
        }

        ReplaceDecisionInMemory(SelectedGovernedDecision.DecisionId, updated);
        await PersistGovernedDecisionsAsync(wsId.Value, $"Approved decision: {updated.Label} = {updated.Value}.");
    }

    [RelayCommand]
    private async Task RejectSelectedDecisionAsync()
    {
        var wsId = _workspaceContext.Current?.Id;
        if (!wsId.HasValue || SelectedGovernedDecision is null) return;

        var updated = ResearchDecisionGovernor.RejectDecision(
            SelectedGovernedDecision,
            DateTime.UtcNow) with
        {
            SupportingReasoning = string.IsNullOrWhiteSpace(EditDecisionReasoning) ? "Rejected by researcher" : EditDecisionReasoning.Trim()
        };

        ReplaceDecisionInMemory(SelectedGovernedDecision.DecisionId, updated);
        await PersistGovernedDecisionsAsync(wsId.Value, $"Rejected decision: {updated.Label}.");
    }

    [RelayCommand]
    private async Task DeferSelectedDecisionAsync()
    {
        var wsId = _workspaceContext.Current?.Id;
        if (!wsId.HasValue || SelectedGovernedDecision is null) return;

        var updated = ResearchDecisionGovernor.DeferDecision(
            SelectedGovernedDecision,
            DateTime.UtcNow) with
        {
            SupportingReasoning = string.IsNullOrWhiteSpace(EditDecisionReasoning) ? "Deferred for supervisor review" : EditDecisionReasoning.Trim()
        };

        ReplaceDecisionInMemory(SelectedGovernedDecision.DecisionId, updated);
        await PersistGovernedDecisionsAsync(wsId.Value, $"Deferred decision: {updated.Label}.");
    }

    [RelayCommand]
    private async Task ReconsiderSelectedDecisionAsync()
    {
        var wsId = _workspaceContext.Current?.Id;
        if (!wsId.HasValue || SelectedGovernedDecision is null) return;

        var updated = ResearchDecisionGovernor.ReconsiderDecision(
            SelectedGovernedDecision,
            DateTime.UtcNow,
            "Reopened for reconsideration");

        ReplaceDecisionInMemory(SelectedGovernedDecision.DecisionId, updated);
        await PersistGovernedDecisionsAsync(wsId.Value, $"Reopened decision '{updated.Label}' for review.");
    }

    [RelayCommand]
    private async Task PreviewDecisionChangeImpactAsync()
    {
        var wsId = _workspaceContext.Current?.Id;
        if (!wsId.HasValue || SelectedGovernedDecision is null || string.IsNullOrWhiteSpace(EditDecisionValue)) return;

        try
        {
            PendingDecisionImpactPreview = await _starterService.AssessDecisionChangeImpactAsync(
                wsId.Value,
                SelectedGovernedDecision,
                EditDecisionValue.Trim(),
                string.IsNullOrWhiteSpace(EditDecisionReasoning) ? null : EditDecisionReasoning.Trim());
            OnPropertyChanged(nameof(HasPendingDecisionImpact));
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Impact preview failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ConfirmDecisionChangeAsync()
    {
        var wsId = _workspaceContext.Current?.Id;
        if (!wsId.HasValue || PendingDecisionImpactPreview is null) return;

        var updated = PendingDecisionImpactPreview.UpdatedDecision;
        ReplaceDecisionInMemory(updated.DecisionId, updated);
        PendingDecisionImpactPreview = null;
        OnPropertyChanged(nameof(HasPendingDecisionImpact));
        await PersistGovernedDecisionsAsync(wsId.Value, $"Updated approved decision '{updated.Label}' to '{updated.Value}' (Rev {updated.RevisionNumber}).");
    }

    private void ReplaceDecisionInMemory(Guid decisionId, ResearchDecisionRecordDto updated)
    {
        var idx = _allGovernedDecisions.FindIndex(d => d.DecisionId == decisionId);
        if (idx >= 0) _allGovernedDecisions[idx] = updated;
        else _allGovernedDecisions.Add(updated);
    }

    private async Task PersistGovernedDecisionsAsync(Guid workspaceId, string successMessage)
    {
        try
        {
            var saved = await _starterService.SaveGovernedDecisionsAsync(workspaceId, _allGovernedDecisions);
            _allGovernedDecisions = saved.ToList();
            ApplyDecisionFilter();
            DecisionManagerStatusText = successMessage;
            _notifications.ShowSuccess("Research Decision Saved", successMessage);
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not save decision", ex.Message);
        }
    }

    private void ApplyDecisionFilter()
    {
        FilteredGovernedDecisions.Clear();
        IEnumerable<ResearchDecisionRecordDto> q = _allGovernedDecisions;
        q = SelectedDecisionFilter switch
        {
            "Approved" => q.Where(d => d.State == ResearchDecisionState.ResearcherApproved),
            "Pending AI" => q.Where(d => d.State == ResearchDecisionState.ProposedByAi),
            "Researcher Supplied" => q.Where(d => d.State == ResearchDecisionState.ResearcherSupplied),
            "Rejected" => q.Where(d => d.State == ResearchDecisionState.Rejected),
            "Deferred" => q.Where(d => d.State == ResearchDecisionState.Deferred),
            _ => q
        };
        foreach (var d in q) FilteredGovernedDecisions.Add(d);
    }
}
