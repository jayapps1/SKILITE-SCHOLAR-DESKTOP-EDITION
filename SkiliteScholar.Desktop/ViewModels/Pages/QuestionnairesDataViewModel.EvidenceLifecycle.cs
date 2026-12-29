using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.ResearchStarter;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>Selectable references retain source identities; selecting an asset does not itself approve achievement.</summary>
public sealed partial class SelectableObjectiveEvidence : ObservableObject
{
    public required ResearchEvidenceReference Evidence { get; init; }
    [ObservableProperty] public partial bool IsSelected { get; set; }
    public string Label => $"{Evidence.Title} — {Evidence.Kind}; {(Evidence.Available ? "available" : "unavailable")}; "
        + (Evidence.Reviewed ? "reviewed" : "review required") + (Evidence.IsSimulated ? "; SIMULATED — not genuine empirical achievement" : "");
}

public sealed partial class QuestionnairesDataViewModel
{
    private ResearchEvidenceLifecycleSnapshot? _evidenceSnapshot;
    public ObservableCollection<ObjectiveEvidenceLifecycle> EvidenceLifecycleRows { get; } = [];
    public ObservableCollection<SelectableObjectiveEvidence> ObjectiveEvidenceChoices { get; } = [];
    public IReadOnlyList<PlanningChoice<ObjectiveSupportDecisionKind>> ObjectiveSupportChoices { get; } =
    [new(ObjectiveSupportDecisionKind.InsufficientEvidence, "Insufficient evidence"), new(ObjectiveSupportDecisionKind.PartiallySupported, "Partially supported"),
     new(ObjectiveSupportDecisionKind.Supported, "Supported"), new(ObjectiveSupportDecisionKind.NotSupported, "Not supported"),
     new(ObjectiveSupportDecisionKind.ReviewRequired, "Review required"), new(ObjectiveSupportDecisionKind.SimulationOnly, "Simulation review only — no empirical achievement")];
    [ObservableProperty] public partial ObjectiveEvidenceLifecycle? SelectedSupportObjective { get; set; }
    [ObservableProperty] public partial PlanningChoice<ObjectiveSupportDecisionKind>? SelectedSupportDecision { get; set; }
    [ObservableProperty] public partial string SupportJustification { get; set; } = "";
    [ObservableProperty] public partial bool SupportEvidenceReviewed { get; set; }
    [ObservableProperty] public partial string EvidenceLifecycleSummary { get; set; } = "Refresh to inspect actual linked evidence. Availability is not objective achievement.";

    partial void OnSelectedSupportObjectiveChanged(ObjectiveEvidenceLifecycle? value)
    {
        ObjectiveEvidenceChoices.Clear();
        foreach (var evidence in _evidenceSnapshot?.Evidence ?? [])
            ObjectiveEvidenceChoices.Add(new() { Evidence = evidence, IsSelected = value?.SupportReview?.EvidenceIds.Contains(evidence.Id) == true });
        SupportJustification = value?.SupportReview?.Justification ?? "";
        SelectedSupportDecision = ObjectiveSupportChoices.FirstOrDefault(c => c.Value == value?.SupportReview?.Decision) ?? ObjectiveSupportChoices[0];
        SupportEvidenceReviewed = false;
    }

    private void DisplayEvidenceLifecycle(ResearchEvidenceLifecycleSnapshot snapshot)
    {
        var selected = SelectedSupportObjective?.ObjectiveId;
        _evidenceSnapshot = snapshot; EvidenceLifecycleSummary = snapshot.Summary;
        EvidenceLifecycleRows.Clear(); foreach (var row in snapshot.Objectives) EvidenceLifecycleRows.Add(row);
        SelectedSupportObjective = EvidenceLifecycleRows.FirstOrDefault(o => o.ObjectiveId == selected);
    }

    [RelayCommand]
    private async Task RefreshEvidenceLifecycleAsync()
    {
        if (!_loadedWorkspaceId.HasValue || _evidenceLifecycle is null) return;
        var workspace = _loadedWorkspaceId.Value;
        await RunBusyAsync(async () =>
        {
            var snapshot = await _evidenceLifecycle.ReadAsync(workspace);
            if (_loadedWorkspaceId == workspace) DisplayEvidenceLifecycle(snapshot);
        }, "Reading linked evidence lifecycle…", "Could not read the evidence lifecycle.", _logger);
    }

    /// <summary>Records a researcher decision against a current evidence fingerprint; no support is inferred from counts.</summary>
    [RelayCommand]
    private async Task RecordObjectiveSupportAsync()
    {
        if (!_loadedWorkspaceId.HasValue || _evidenceLifecycle is null || _evidenceSnapshot is null || SelectedSupportObjective is null || SelectedSupportDecision is null) return;
        var workspace = _loadedWorkspaceId.Value; var objective = SelectedSupportObjective.ObjectiveId; var justification = SupportJustification;
        var request = new ReviewObjectiveSupportRequest(workspace, objective, _evidenceSnapshot.Fingerprint, SelectedSupportDecision.Value,
            ObjectiveEvidenceChoices.Where(e => e.IsSelected).Select(e => e.Evidence.Id).ToArray(), justification, SupportEvidenceReviewed);
        await RunBusyAsync(async () =>
        {
            var snapshot = await _evidenceLifecycle.RecordSupportAsync(request);
            if (_loadedWorkspaceId != workspace) return;
            if (SelectedSupportObjective?.ObjectiveId == objective && SupportJustification == justification) DisplayEvidenceLifecycle(snapshot);
            else { _evidenceSnapshot = snapshot; EvidenceLifecycleSummary = snapshot.Summary; }
            _notifications.ShowSuccess("Objective evidence review saved", "The reviewed support decision was persisted. No manuscript section was rewritten.");
        }, "Saving researcher objective-support decision…", "Could not save this support decision. Refresh if evidence changed.", _logger);
    }
}
