using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Platform;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.Sync;
using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed record WorkspaceFilterOption<T>(T? Value, string Label) where T : struct;
public sealed record WorkspaceSortOption(WorkspaceSortBy Value, string Label);
public sealed record ResearchModeOption(ResearchMode Value, string Label);
public sealed record ResearchDisciplineOption(ResearchDiscipline Value, string Label);
public sealed record DocumentTypeOption(ResearchDocumentType Value, string Label, string Description);
public enum WorkspaceTemplateChoice
{
    BuiltIn = 0,
    UploadInstitutional = 1,
    Manual = 2
}
public sealed record TemplateChoiceOption(WorkspaceTemplateChoice Value, string Label, string Description);

public sealed record WorkspaceCardItem(
    WorkspaceDto Workspace,
    bool IsCurrentActive,
    WorkspaceSyncStateDto? SyncState = null)
{
    public Guid Id => Workspace.Id;
    public string Title => Workspace.Title;
    public string Description => string.IsNullOrWhiteSpace(Workspace.ShortDescription)
        ? "No description provided."
        : Workspace.ShortDescription;
    public string ModeLabel => Workspace.ResearchMode switch
    {
        ResearchMode.Manual => "Manual",
        ResearchMode.AiAssisted => "AI-Assisted",
        _ => "Hybrid"
    };
    public string DocumentTypeLabel => ResearchDocumentTypeMetadata.GetDisplayName(Workspace.DocumentType);
    public string DisciplineLabel => ResearchDisciplineMetadata.GetDisplayName(Workspace.ResearchDiscipline);
    public string StatusLabel => Workspace.Status == WorkspaceStatus.Active ? "Active" : "Archived";
    public bool IsActiveStatus => Workspace.Status == WorkspaceStatus.Active;
    public bool IsArchivedStatus => Workspace.Status == WorkspaceStatus.Archived;
    public string StorageText => DashboardViewModel.FormatBytes(Workspace.StorageBytes);
    public string UpdatedText => Workspace.UpdatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string LastOpenedText => Workspace.LastOpenedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "Never";
    public bool IsCloudSyncEnabled => SyncState?.IsSyncEnabled == true;
    public string CloudSyncStatusLabel => SyncState?.StatusLabel ?? "Local only";
    public string ToggleCloudSyncLabel => IsCloudSyncEnabled ? "Disable Cloud Sync" : "Enable Cloud Sync";
}

public sealed partial class WorkspacesViewModel : PageViewModel
{
    private readonly IWorkspaceService _workspaceService;
    private readonly IWorkspaceContext _workspaceContext;
    private readonly IDesktopWorkspaceSyncService _syncService;
    private readonly INavigationService _navigationService;
    private readonly IFolderLauncher _folderLauncher;
    private readonly IDialogService _dialogService;
    private readonly INotificationService _notifications;
    private readonly ILogger<WorkspacesViewModel> _logger;
    private readonly IResearchTemplateService? _templateService;
    private readonly ICurrentUserContext? _currentUser;

    private bool _isRefreshing;

    public WorkspacesViewModel(
        IWorkspaceService workspaceService,
        IWorkspaceContext workspaceContext,
        IDesktopWorkspaceSyncService syncService,
        INavigationService navigationService,
        IFolderLauncher folderLauncher,
        IDialogService dialogService,
        INotificationService notifications,
        ILogger<WorkspacesViewModel> logger,
        IResearchTemplateService? templateService = null,
        ICurrentUserContext? currentUser = null)
        : base(AppRoutes.Workspaces)
    {
        _workspaceService = workspaceService;
        _workspaceContext = workspaceContext;
        _syncService = syncService;
        _navigationService = navigationService;
        _folderLauncher = folderLauncher;
        _dialogService = dialogService;
        _notifications = notifications;
        _logger = logger;
        _templateService = templateService;
        _currentUser = currentUser;

        StatusFilters =
        [
            new(null, "All statuses"),
            new(WorkspaceStatus.Active, "Active"),
            new(WorkspaceStatus.Archived, "Archived")
        ];
        SelectedStatusFilter = StatusFilters[0];

        ModeFilters =
        [
            new(null, "All modes"),
            new(ResearchMode.Manual, "Manual"),
            new(ResearchMode.AiAssisted, "AI-Assisted"),
            new(ResearchMode.Hybrid, "Hybrid")
        ];
        SelectedModeFilter = ModeFilters[0];

        SortOptions =
        [
            new(WorkspaceSortBy.LastOpenedDesc, "Recently opened"),
            new(WorkspaceSortBy.UpdatedDesc, "Last modified"),
            new(WorkspaceSortBy.CreatedDesc, "Newest created"),
            new(WorkspaceSortBy.TitleAsc, "Title (A–Z)")
        ];
        SelectedSort = SortOptions[0];

        ResearchModes =
        [
            new(ResearchMode.Hybrid, "Hybrid (Manual + AI-Assisted)"),
            new(ResearchMode.Manual, "Manual (Offline only)"),
            new(ResearchMode.AiAssisted, "AI-Assisted")
        ];
        EditorResearchMode = ResearchModes[0];

        DocumentTypes = Enum.GetValues<ResearchDocumentType>()
            .Select(dt => new DocumentTypeOption(dt, ResearchDocumentTypeMetadata.GetDisplayName(dt), ResearchDocumentTypeMetadata.GetShortDescription(dt)))
            .ToList();
        EditorDocumentType = DocumentTypes.First(d => d.Value == ResearchDocumentType.ResearchReport);

        TemplateChoices =
        [
            new(WorkspaceTemplateChoice.BuiltIn, "Skilite Built-In Template", "Creates an editable built-in template tailored to your selected document type (works 100% offline)."),
            new(WorkspaceTemplateChoice.UploadInstitutional, "Upload Institutional Template (PDF or DOCX)", "Opens Research Templates immediately after creation so you can import and review your institution's structure without adding default chapters."),
            new(WorkspaceTemplateChoice.Manual, "Create Manual Template", "Starts a blank manual template draft that you structure section-by-section.")
        ];
        EditorTemplateChoice = TemplateChoices[0];
    }

    public ObservableCollection<WorkspaceCardItem> Workspaces { get; } = [];

    public IReadOnlyList<WorkspaceFilterOption<WorkspaceStatus>> StatusFilters { get; }
    public IReadOnlyList<WorkspaceFilterOption<ResearchMode>> ModeFilters { get; }
    public IReadOnlyList<WorkspaceSortOption> SortOptions { get; }
    public IReadOnlyList<ResearchModeOption> ResearchModes { get; }
    public IReadOnlyList<ResearchDisciplineOption> Disciplines { get; } = Enum.GetValues<ResearchDiscipline>()
        .OrderBy(d => d == ResearchDiscipline.GeneralAcademicResearch ? 0 : 1)
        .Select(d => new ResearchDisciplineOption(d, ResearchDisciplineMetadata.GetDisplayName(d))).ToArray();
    [ObservableProperty]
    public partial ResearchDisciplineOption EditorDiscipline { get; set; } = new(ResearchDiscipline.GeneralAcademicResearch, "General academic research");
    public IReadOnlyList<DocumentTypeOption> DocumentTypes { get; }
    public IReadOnlyList<TemplateChoiceOption> TemplateChoices { get; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial WorkspaceFilterOption<WorkspaceStatus> SelectedStatusFilter { get; set; }

    [ObservableProperty]
    public partial WorkspaceFilterOption<ResearchMode> SelectedModeFilter { get; set; }

    [ObservableProperty]
    public partial WorkspaceSortOption SelectedSort { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListView))]
    public partial bool IsGridView { get; set; } = true;

    public bool IsListView => !IsGridView;

    [ObservableProperty]
    public partial bool HasAnyWorkspaces { get; set; }

    [ObservableProperty]
    public partial bool HasFilteredWorkspaces { get; set; }

    public bool ShowEmptyState => !IsBusy && !HasAnyWorkspaces;

    public bool ShowSearchEmptyState => !IsBusy && HasAnyWorkspaces && !HasFilteredWorkspaces;

    // Create / Edit workspace panel
    [ObservableProperty]
    public partial bool IsEditorOpen { get; set; }

    [ObservableProperty]
    public partial Guid? EditingWorkspaceId { get; set; }

    [ObservableProperty]
    public partial string EditorHeading { get; set; } = "Create Workspace";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditorReviewSummary))]
    public partial string EditorTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? EditorDescription { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditorReviewSummary))]
    public partial ResearchModeOption EditorResearchMode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditorReviewSummary))]
    public partial DocumentTypeOption EditorDocumentType { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditorReviewSummary))]
    public partial TemplateChoiceOption EditorTemplateChoice { get; set; }

    public bool IsCreatingNewWorkspace => EditingWorkspaceId is null;

    public string EditorReviewSummary =>
        $"{(string.IsNullOrWhiteSpace(EditorTitle) ? "Untitled Workspace" : EditorTitle.Trim())} · {EditorDocumentType?.Label} · {EditorResearchMode?.Label}";

    [ObservableProperty]
    public partial string? EditorError { get; set; }

    // Post-creation Research Starter offer
    [ObservableProperty]
    public partial string? RecentlyCreatedTitle { get; set; }

    // Permanent delete modal (fresh TOTP for registered users, explicit DELETE confirmation for Guest)
    [ObservableProperty]
    public partial bool IsDeletePanelOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirmPermanentDelete))]
    public partial WorkspaceCardItem? DeletingWorkspace { get; set; }

    [ObservableProperty]
    public partial bool KeepWorkspaceFilesOnDelete { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirmPermanentDelete))]
    public partial bool ConfirmPermanentDeletionChecked { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirmPermanentDelete))]
    public partial string DeleteTotpInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? DeleteError { get; set; }

    [ObservableProperty]
    public partial string? DeletionImpactSummary { get; set; }

    public bool IsGuestSession => _currentUser?.IsGuest == true;

    /// <summary>
    /// Enables the Permanently Delete button only when the confirmation checkbox is checked
    /// AND the verification input has valid formatting (6 digits for registered users, or "DELETE" for Guest).
    /// Actual cryptographic TOTP verification is always performed server/service-side in AuthenticationService.
    /// </summary>
    public bool CanConfirmPermanentDelete
    {
        get
        {
            if (DeletingWorkspace is null || IsBusy || !ConfirmPermanentDeletionChecked)
            {
                return false;
            }

            var raw = DeleteTotpInput?.Trim() ?? string.Empty;
            if (IsGuestSession)
            {
                return string.Equals(raw, "DELETE", StringComparison.OrdinalIgnoreCase);
            }

            var cleaned = raw.Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);
            return cleaned.Length == 6 && cleaned.All(char.IsAsciiDigit);
        }
    }

    partial void OnDeleteTotpInputChanged(string value)
    {
        if (!string.IsNullOrEmpty(DeleteError))
        {
            DeleteError = null;
        }
    }

    [RelayCommand]
    private void DismissPageError() => ErrorMessage = null;

    public string DeleteVerificationLabel => IsGuestSession
        ? "Type DELETE to confirm permanent Guest workspace removal *"
        : "Fresh 6-digit authenticator code *";

    public string DeleteVerificationHint => IsGuestSession
        ? "Guest workspaces have no registered authenticator account. Type DELETE to confirm."
        : "Enter the current 6-digit code from your local Skilite Scholar authenticator entry (no SMS or cloud sign-in required).";

    protected override async Task OnNavigatedToAsync()
    {
        _workspaceContext.Changed += OnWorkspaceContextChanged;
        await LoadAsync();
    }

    public override void OnNavigatedFrom()
    {
        _workspaceContext.Changed -= OnWorkspaceContextChanged;
    }

    partial void OnSearchTextChanged(string value) => _ = LoadAsync();
    partial void OnSelectedStatusFilterChanged(WorkspaceFilterOption<WorkspaceStatus> value) => _ = LoadAsync();
    partial void OnSelectedModeFilterChanged(WorkspaceFilterOption<ResearchMode> value) => _ = LoadAsync();
    partial void OnSelectedSortChanged(WorkspaceSortOption value) => _ = LoadAsync();

    [RelayCommand]
    private void SetGridView() => IsGridView = true;

    [RelayCommand]
    private void SetListView() => IsGridView = false;

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private void OpenCreatePanel()
    {
        IsDeletePanelOpen = false;
        EditingWorkspaceId = null;
        OnPropertyChanged(nameof(IsCreatingNewWorkspace));
        EditorHeading = "Create New Workspace";
        EditorTitle = string.Empty;
        EditorDiscipline = Disciplines.First(d => d.Value == ResearchDiscipline.GeneralAcademicResearch);
        EditorDescription = string.Empty;
        EditorResearchMode = ResearchModes[0];
        EditorDocumentType = DocumentTypes.First(d => d.Value == ResearchDocumentType.ResearchReport);
        EditorTemplateChoice = TemplateChoices[0];
        EditorError = null;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void OpenEditPanel(WorkspaceCardItem? item)
    {
        if (item is null)
        {
            return;
        }

        if (item.IsArchivedStatus)
        {
            _notifications.ShowWarning("Workspace is archived", "Restore this workspace before editing its title or description.");
            return;
        }

        IsDeletePanelOpen = false;
        EditingWorkspaceId = item.Id;
        OnPropertyChanged(nameof(IsCreatingNewWorkspace));
        EditorHeading = "Edit Workspace";
        EditorTitle = item.Title;
        EditorDiscipline = Disciplines.First(d => d.Value == item.Workspace.ResearchDiscipline);
        EditorDescription = item.Workspace.ShortDescription;
        EditorResearchMode = ResearchModes.FirstOrDefault(m => m.Value == item.Workspace.ResearchMode) ?? ResearchModes[0];
        EditorDocumentType = DocumentTypes.FirstOrDefault(d => d.Value == item.Workspace.DocumentType) ?? DocumentTypes[0];
        EditorError = null;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void CancelEditor()
    {
        IsEditorOpen = false;
        EditorError = null;
    }

    [RelayCommand]
    private async Task SaveEditorAsync()
    {
        EditorError = null;
        try
        {
            if (EditingWorkspaceId is null)
            {
                // Allow creating a workspace without requiring a template upfront; guide user to Templates and Research Starter afterwards.
                var created = await _workspaceService.CreateAsync(new CreateWorkspaceRequest(
                    EditorTitle,
                    EditorDescription,
                    EditorResearchMode.Value,
                    EditorDocumentType.Value, EditorDiscipline.Value));

                IsEditorOpen = false;
                RecentlyCreatedTitle = created.Title;
                _notifications.ShowSuccess("Workspace created", $"\"{created.Title}\" ({EditorDocumentType.Label}) is now active. Next: import or choose a template, then complete Research Starter.");

                await LoadAsync();
                return;
            }
            else
            {
                var updated = await _workspaceService.UpdateAsync(EditingWorkspaceId.Value, new UpdateWorkspaceRequest(
                    EditorTitle,
                    EditorDescription,
                    EditorResearchMode.Value,
                    EditorDocumentType.Value));

                IsEditorOpen = false;
                _notifications.ShowSuccess("Workspace updated", $"Saved changes to \"{updated.Title}\".");
            }

            await LoadAsync();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            EditorError = ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save workspace");
            EditorError = "Workspace could not be saved. Check the log files for details.";
        }
    }

    [RelayCommand]
    private void GoToResearchTemplates()
    {
        RecentlyCreatedTitle = null;
        _navigationService.NavigateTo(AppRoutes.ResearchTemplates);
    }

    [RelayCommand]
    private void GoToResearchStarter()
    {
        RecentlyCreatedTitle = null;
        _navigationService.NavigateTo(AppRoutes.ResearchStarter);
    }

    [RelayCommand]
    private void DismissCreatedBanner() => RecentlyCreatedTitle = null;

    [RelayCommand]
    private async Task OpenWorkspaceAsync(WorkspaceCardItem? item)
    {
        if (item is null || item.IsArchivedStatus)
        {
            return;
        }

        var ok = await RunBusyAsync(
            () => _workspaceService.OpenAsync(item.Id),
            "Opening workspace…",
            "Could not open the selected workspace.",
            _logger);

        if (ok)
        {
            _navigationService.NavigateTo(AppRoutes.WorkspaceOverview);
        }
    }

    [RelayCommand]
    private async Task CloseActiveWorkspaceAsync()
    {
        await _workspaceService.CloseActiveAsync();
        await LoadAsync();
        _notifications.Show("Workspace closed", "No workspace is currently active.");
    }

    [RelayCommand]
    private async Task ArchiveWorkspaceAsync(WorkspaceCardItem? item)
    {
        if (item is null || item.IsArchivedStatus)
        {
            return;
        }

        var confirmed = await _dialogService.ConfirmAsync(
            "Archive workspace?",
            $"\"{item.Title}\" will be moved to Archived status and closed if active. No files are deleted, and you can restore it anytime.",
            "Archive");

        if (!confirmed)
        {
            return;
        }

        var ok = await RunBusyAsync(
            () => _workspaceService.ArchiveAsync(item.Id),
            "Archiving workspace…",
            "Could not archive the workspace.",
            _logger);

        if (ok)
        {
            _notifications.ShowSuccess("Workspace archived", $"\"{item.Title}\" has been archived.");
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task RestoreWorkspaceAsync(WorkspaceCardItem? item)
    {
        if (item is null || item.IsActiveStatus)
        {
            return;
        }

        var ok = await RunBusyAsync(
            () => _workspaceService.RestoreAsync(item.Id),
            "Restoring workspace…",
            "Could not restore the workspace.",
            _logger);

        if (ok)
        {
            _notifications.ShowSuccess("Workspace restored", $"\"{item.Title}\" is active again.");
            await LoadAsync();
        }
    }

    [RelayCommand]
    private void OpenWorkspaceFolder(WorkspaceCardItem? item)
    {
        if (item is null)
        {
            return;
        }

        if (!_folderLauncher.TryOpenFolder(item.Workspace.StorageDirectoryPath, out var error))
        {
            _notifications.ShowError("Unable to open folder", error ?? string.Empty);
        }
    }

    [RelayCommand]
    private void OpenDeletePanel(WorkspaceCardItem? item)
    {
        if (item is null)
        {
            return;
        }

        IsEditorOpen = false;
        DeletingWorkspace = item;
        KeepWorkspaceFilesOnDelete = false;
        ConfirmPermanentDeletionChecked = false;
        DeleteTotpInput = string.Empty;
        DeleteError = null;
        DeletionImpactSummary = "Loading workspace contents…";
        OnPropertyChanged(nameof(IsGuestSession));
        OnPropertyChanged(nameof(DeleteVerificationLabel));
        OnPropertyChanged(nameof(DeleteVerificationHint));
        OnPropertyChanged(nameof(CanConfirmPermanentDelete));
        IsDeletePanelOpen = true;
        _ = LoadDeletionImpactAsync(item.Id);
    }

    private async Task LoadDeletionImpactAsync(Guid workspaceId)
    {
        try
        {
            var impact = await _workspaceService.GetDeletionImpactAsync(workspaceId);
            if (DeletingWorkspace?.Id != workspaceId) return;
            if (impact is null)
            {
                DeletionImpactSummary = null;
                return;
            }

            var sizeMb = impact.LocalStorageBytes / (1024.0 * 1024.0);
            var sizeLabel = impact.LocalStorageBytes < 1024 * 1024
                ? $"{Math.Max(0, impact.LocalStorageBytes / 1024.0):F1} KB"
                : $"{sizeMb:F2} MB";
            var cloudLabel = impact.IsCloudSyncEnabled
                ? "Cloud-synced (local removal disconnects sync; remote cloud backups remain untouched)"
                : "Local only (no cloud connectivity required)";

            DeletionImpactSummary =
                $"• {impact.DocumentSectionCount} manuscript section(s) ({impact.DocumentWordCount:N0} words)\n" +
                $"• {impact.AcademicSourceCount} academic source(s) · {impact.QuestionnaireCount} questionnaire(s) ({impact.RespondentCount} responses)\n" +
                $"• {impact.FigureCount} figure(s) · {impact.TableCount} table(s) · {impact.VersionCount} saved version(s)\n" +
                $"• Local storage: {sizeLabel} · {cloudLabel}";
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not load deletion impact summary for workspace {WorkspaceId}", workspaceId);
            if (DeletingWorkspace?.Id == workspaceId)
            {
                DeletionImpactSummary = null;
            }
        }
    }

    [RelayCommand]
    private void CancelDelete()
    {
        IsDeletePanelOpen = false;
        DeletingWorkspace = null;
        ConfirmPermanentDeletionChecked = false;
        DeleteTotpInput = string.Empty;
        DeleteError = null;
        DeletionImpactSummary = null;
    }

    [RelayCommand]
    private async Task ArchiveInsteadOfDeleteAsync()
    {
        var target = DeletingWorkspace;
        CancelDelete();
        if (target is not null && target.IsActiveStatus)
        {
            await ArchiveWorkspaceAsync(target);
        }
    }

    [RelayCommand]
    private async Task BackupBeforeDeleteAsync()
    {
        if (DeletingWorkspace is null) return;
        await SyncWorkspaceNowAsync(DeletingWorkspace);
    }

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        if (DeletingWorkspace is null)
        {
            return;
        }

        DeleteError = null;
        if (!ConfirmPermanentDeletionChecked)
        {
            DeleteError = "Confirm that you understand permanent local deletion cannot be undone.";
            return;
        }

        var rawInput = DeleteTotpInput?.Trim() ?? string.Empty;
        if (IsGuestSession)
        {
            if (!string.Equals(rawInput, "DELETE", StringComparison.OrdinalIgnoreCase))
            {
                DeleteError = "Type DELETE to confirm permanent removal of this Guest workspace.";
                return;
            }
        }
        else
        {
            var cleaned = rawInput.Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);
            if (cleaned.Length != 6 || !cleaned.All(char.IsAsciiDigit))
            {
                DeleteError = "Enter a valid 6-digit code from your authenticator app.";
                return;
            }
        }

        WorkspaceDeletionResult? result = null;
        var target = DeletingWorkspace;

        await RunBusyAsync(async () =>
        {
            result = await _workspaceService.DeletePermanentlyAsync(target.Id, rawInput, KeepWorkspaceFilesOnDelete);
        }, "Deleting workspace…", "Could not delete the workspace. Your workspace data was preserved; check the message below or archive the workspace instead.", _logger);

        DeleteTotpInput = string.Empty;
        if (result is null)
        {
            DeleteError ??= ErrorMessage ?? "Could not delete the workspace. Your workspace data was preserved; you can archive it instead or retry.";
            return;
        }

        if (!result.Succeeded)
        {
            DeleteError = result.ErrorMessage;
            return;
        }

        IsDeletePanelOpen = false;
        DeletingWorkspace = null;
        ConfirmPermanentDeletionChecked = false;

        if (result.FilesPreservedByUser)
        {
            _notifications.ShowSuccess("Workspace deleted", $"Removed \"{target.Title}\" from the database. Workspace files were preserved on disk.");
        }
        else if (!result.FilesDeletedCompletely)
        {
            _notifications.ShowWarning("Workspace deleted (partial file cleanup)", result.ErrorMessage ?? "Some locked files remained on disk.");
        }
        else
        {
            _notifications.ShowSuccess("Workspace permanently deleted", $"Removed \"{target.Title}\" and its local storage folder.");
        }

        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_isRefreshing)
        {
            return;
        }

        _isRefreshing = true;
        try
        {
            await RunBusyAsync(async () =>
            {
                var all = await _workspaceService.ListAsync(new WorkspaceQuery());
                HasAnyWorkspaces = all.Count > 0;

                var filtered = await _workspaceService.ListAsync(new WorkspaceQuery(
                    SearchText: SearchText,
                    StatusFilter: SelectedStatusFilter?.Value,
                    ModeFilter: SelectedModeFilter?.Value,
                    SortBy: SelectedSort?.Value ?? WorkspaceSortBy.LastOpenedDesc));

                var activeId = _workspaceContext.Current?.Id;
                var syncStates = await _syncService.GetWorkspaceSyncStatesAsync(filtered.Select(w => w.Id));
                Workspaces.Clear();
                foreach (var ws in filtered)
                {
                    var state = syncStates.GetValueOrDefault(ws.Id);
                    if (SelectedCloudFilter == "Local only" && state?.IsSyncEnabled == true) continue;
                    if (SelectedCloudFilter == "Cloud-connected" && state?.IsSyncEnabled != true) continue;
                    Workspaces.Add(new WorkspaceCardItem(ws, activeId == ws.Id, state));
                }

                HasFilteredWorkspaces = Workspaces.Count > 0;
            }, "Loading workspaces…", "Workspaces could not be loaded.", _logger);

            OnPropertyChanged(nameof(ShowEmptyState));
            OnPropertyChanged(nameof(ShowSearchEmptyState));
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    public IReadOnlyList<string> CloudFilters { get; } = ["All storage", "Local only", "Cloud-connected"];

    [ObservableProperty]
    public partial string SelectedCloudFilter { get; set; } = "All storage";

    partial void OnSelectedCloudFilterChanged(string value) => _ = LoadAsync();

    [RelayCommand]
    private async Task ToggleWorkspaceCloudSyncAsync(WorkspaceCardItem? item)
    {
        if (item is null) return;
        if (item.IsCloudSyncEnabled)
        {
            await _syncService.DisableWorkspaceSyncAsync(item.Id);
            _notifications.Show("Cloud sync disabled", $"\"{item.Title}\" is now local only. Existing local files are untouched.");
        }
        else
        {
            await _syncService.EnableWorkspaceSyncAsync(item.Id);
            var outcome = await _syncService.SyncWorkspaceNowAsync(item.Id);
            _notifications.Show("Cloud sync enabled", outcome.Message);
        }
        await LoadAsync();
    }

    [RelayCommand]
    private async Task SyncWorkspaceNowAsync(WorkspaceCardItem? item)
    {
        if (item is null) return;
        var outcome = await _syncService.SyncWorkspaceNowAsync(item.Id);
        if (outcome.Succeeded) _notifications.ShowSuccess("Workspace synced", outcome.Message);
        else _notifications.ShowWarning("Sync notice", outcome.Message);
        await LoadAsync();
    }

    private void OnWorkspaceContextChanged(object? sender, EventArgs e)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        dispatcher?.BeginInvoke(async () => await LoadAsync());
    }
}
