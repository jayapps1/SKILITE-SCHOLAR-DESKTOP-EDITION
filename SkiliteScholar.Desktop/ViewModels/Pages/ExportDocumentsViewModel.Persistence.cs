using CommunityToolkit.Mvvm.ComponentModel;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class ExportDocumentsViewModel
{
    private readonly SemaphoreSlim _documentEditSaveGate = new(1, 1);
    private Func<Task<bool>>? _editorFlushProvider;
    private Task<bool>? _editorFlushTask;
    private long _structureEditorRevision;
    private long _finalEditorRevision;
    private long _savedStructureEditorRevision;
    private long _savedFinalEditorRevision;
    private Guid? _structureEditorWorkspaceId;
    private Guid? _finalEditorWorkspaceId;
    private long _structureLoadGeneration;

    [ObservableProperty] public partial bool HasUnsavedStructureChanges { get; set; }

    public void RegisterEditorFlushProvider(Func<Task<bool>> provider) => _editorFlushProvider = provider;

    public void NotifyStructureEditorModified()
    {
        _structureEditorRevision++;
        HasUnsavedStructureChanges = true;
        ActiveSectionSaveStatus = "Unsaved changes — automatic saving pending";
    }

    public void NotifyFinalEditorModified()
    {
        _finalEditorRevision++;
        HasUnsavedFinalDocumentChanges = true;
        FinalEditorSaveStatusText = "Unsaved changes — automatic saving pending";
    }

    public async Task<bool> FlushPendingEditorChangesAsync()
    {
        if (_editorFlushTask is not null) return await _editorFlushTask;
        if (!HasUnsavedStructureChanges && !HasUnsavedFinalDocumentChanges) return true;
        if (_editorFlushProvider is null) return false;
        var task = _editorFlushTask = _editorFlushProvider();
        try { return await task && !HasUnsavedStructureChanges && !HasUnsavedFinalDocumentChanges; }
        finally { if (ReferenceEquals(_editorFlushTask, task)) _editorFlushTask = null; }
    }

    public override void OnNavigatedFrom()
    {
        // Capture and persist while the departing view still owns its editor buffers.
        _ = FlushPendingEditorChangesAsync();
    }

    public override Task<bool> PrepareToLeaveAsync() => FlushPendingEditorChangesAsync();
}
