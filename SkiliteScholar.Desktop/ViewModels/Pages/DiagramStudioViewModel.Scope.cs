using System.Windows.Threading;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class DiagramStudioViewModel
{
    private readonly Dispatcher _studioDispatcher = Dispatcher.CurrentDispatcher;
    private long _studioEpoch;
    private long _libraryLoad;
    private bool _studioActive = true;
    private readonly record struct StudioScope(Guid Workspace, Guid? Owner, Guid? Session, long Epoch);
    private StudioScope CaptureStudioScope() => new(_workspaceContext.Current?.Id ?? Guid.Empty,
        _currentUser.ResearcherId, _currentUser.ActiveSessionId, _studioEpoch);
    private bool IsStudioScopeCurrent(StudioScope scope) => !_disposed && _studioActive
        && scope.Epoch == _studioEpoch && scope.Workspace != Guid.Empty && scope.Workspace == _workspaceContext.Current?.Id
        && _currentUser.IsAuthenticated && !_currentUser.IsLocked && scope.Owner == _currentUser.ResearcherId
        && scope.Session == _currentUser.ActiveSessionId;

    /// <summary>Invalidate in-flight private results before loading another session or workspace.</summary>
    private void ClearStudioScope()
    {
        _studioEpoch++;
        GenerateAiDiagramAndOptionallyInsertCommand.Cancel(); UploadVisualFilesCommand.Cancel();
        _libraryLoad++;
        AuthorizeExternalTransmission = false;
        SelectedDiagram = null; TargetReportSection = null; SelectedProviderProfile = null; LinkedReference = null;
        Diagrams.Clear(); Revisions.Clear(); ReportSections.Clear(); WorkspaceReferences.Clear(); ConfiguredProviders.Clear();
        SelectedVisualEvidence = null; VisualEvidence.Clear(); PreviewImage = null; SvgPreviewPath = null; IsGeneratingAi = false;
        OriginalSourceEvidenceId = null; OriginalSourcePageNumber = null; ExternalVisualSourceLink = ""; VisualAccessibilityDescription = "";
        SelectedOriginalSource = null; OriginalSources.Clear();
        SuggestedReportSection = null;
        _diagramExplanations.Clear(); _hasAiProposal = false;
        EditDiagramId = null; EditTitle = ""; EditCaption = ""; EditDescription = ""; EditSourceAttribution = "";
        EditSourceSyntax = ""; AiInstructions = ""; GeneratedExplanationPreview = null; PreviewPngPath = null;
        WorkspaceTitle = ""; HasActiveWorkspace = false; ValidationStatusText = "Select a workspace to use visual evidence.";
        _workingDefinition = SkiliteScholar.Application.Diagrams.DiagramDefinitionModel.Empty(EditDiagramType);
    }

    public override void OnNavigatedFrom()
    {
        _studioActive = false;
        ClearStudioScope();
        base.OnNavigatedFrom();
    }
}
