using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class EditableObjectiveItem : ObservableObject
{
    public Guid Id { get; init; } = Guid.NewGuid();

    [ObservableProperty]
    public partial string Statement { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Category { get; set; }
}

public sealed partial class EditableQuestionItem : ObservableObject
{
    public Guid Id { get; init; } = Guid.NewGuid();

    [ObservableProperty]
    public partial string QuestionText { get; set; } = string.Empty;

    public List<Guid> RelatedObjectiveIds { get; set; } = [];
}

public sealed partial class EditableCustomFieldItem : ObservableObject
{
    public Guid Id { get; init; } = Guid.NewGuid();

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Description { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBooleanType), nameof(IsSingleChoiceType), nameof(IsMultilineType), nameof(IsStandardTextInput), nameof(TypeLabel), nameof(ValueHint))]
    public partial CustomFieldType FieldType { get; set; } = CustomFieldType.SingleLineText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BoolValue))]
    public partial string? Value { get; set; }

    [ObservableProperty]
    public partial string? DefaultValue { get; set; }

    [ObservableProperty]
    public partial bool IsRequired { get; set; }

    [ObservableProperty]
    public partial bool IncludeInAiContext { get; set; } = true;

    [ObservableProperty]
    public partial Guid? TargetTemplateSectionId { get; set; }

    [ObservableProperty]
    public partial string? TargetSectionLabel { get; set; }

    [ObservableProperty]
    public partial CustomFieldStatus Status { get; set; } = CustomFieldStatus.Active;

    public ObservableCollection<string> Options { get; } = [];

    public bool IsBooleanType => FieldType == CustomFieldType.Boolean;
    public bool IsSingleChoiceType => FieldType == CustomFieldType.SingleChoice;
    public bool IsMultilineType => FieldType == CustomFieldType.MultilineText;
    public bool IsStandardTextInput => !IsBooleanType && !IsSingleChoiceType && !IsMultilineType;

    public bool BoolValue
    {
        get => string.Equals(Value, "true", StringComparison.OrdinalIgnoreCase);
        set => Value = value ? "true" : "false";
    }

    public string TypeLabel => FieldType switch
    {
        CustomFieldType.SingleLineText => "Single-line text",
        CustomFieldType.MultilineText => "Multiline text",
        CustomFieldType.Integer => "Integer",
        CustomFieldType.Decimal => "Decimal",
        CustomFieldType.Date => "Date (YYYY-MM-DD)",
        CustomFieldType.Boolean => "Yes / No",
        CustomFieldType.SingleChoice => "Single choice",
        CustomFieldType.MultipleChoice => "Multiple choice (comma-separated)",
        CustomFieldType.List => "List (comma-separated)",
        _ => FieldType.ToString()
    };

    public string ValueHint => FieldType switch
    {
        CustomFieldType.Date => "Format: YYYY-MM-DD",
        CustomFieldType.MultipleChoice => Options.Count > 0 ? $"Options: {string.Join(", ", Options)}" : "Comma-separated choices",
        CustomFieldType.List => "Separate items with commas or new lines",
        _ => Description ?? string.Empty
    };
}

public sealed partial class ResearchStarterViewModel : PageViewModel, IDisposable
{
    private readonly IResearchStarterService _starterService;
    private readonly IResearchStarterContextService _contextService;
    private readonly IWorkspaceContext _workspaceContext;
    private readonly IUserProfileService _profileService;
    private readonly INavigationService _navigationService;
    private readonly IDialogService _dialogService;
    private readonly INotificationService _notifications;
    private readonly ILogger<ResearchStarterViewModel> _logger;
    private readonly DispatcherTimer _autosaveTimer;

    private Guid? _loadedWorkspaceId;
    private int _concurrencyVersion;
    private bool _isLoading;
    private bool _isSaving;
    private bool _disposed;

    public ResearchStarterViewModel(
        IResearchStarterService starterService,
        IResearchStarterContextService contextService,
        IWorkspaceContext workspaceContext,
        IUserProfileService profileService,
        INavigationService navigationService,
        IDialogService dialogService,
        INotificationService notifications,
        ILogger<ResearchStarterViewModel> logger)
        : base(AppRoutes.ResearchStarter)
    {
        _starterService = starterService;
        _contextService = contextService;
        _workspaceContext = workspaceContext;
        _profileService = profileService;
        _navigationService = navigationService;
        _dialogService = dialogService;
        _notifications = notifications;
        _logger = logger;

        _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _autosaveTimer.Tick += OnAutosaveTick;

        SuggestedFields = SuggestedResearchFieldsCatalog.All;
        CustomFieldTypes = Enum.GetValues<CustomFieldType>();
        WritingStyles = Enum.GetValues<WritingStylePreference>();
        SpellingConventions = Enum.GetValues<EnglishSpellingConvention>();
        ExplanationDepths = Enum.GetValues<ExplanationDepthPreference>();
        ImplementationStatuses = Enum.GetValues<ProjectImplementationStatus>();
        CitationStyleOptions = ["APA 7th", "IEEE", "Harvard (UK)", "Vancouver", "Custom / Institutional"];
    }

    public IReadOnlyList<SuggestedFieldDefinition> SuggestedFields { get; }
    public IReadOnlyList<CustomFieldType> CustomFieldTypes { get; }
    public IReadOnlyList<WritingStylePreference> WritingStyles { get; }
    public IReadOnlyList<EnglishSpellingConvention> SpellingConventions { get; }
    public IReadOnlyList<ExplanationDepthPreference> ExplanationDepths { get; }
    public IReadOnlyList<ProjectImplementationStatus> ImplementationStatuses { get; }
    public IReadOnlyList<string> CitationStyleOptions { get; }

    public ObservableCollection<EditableObjectiveItem> Objectives { get; } = [];
    public ObservableCollection<EditableQuestionItem> Questions { get; } = [];
    public ObservableCollection<EditableCustomFieldItem> CustomFields { get; } = [];
    public ObservableCollection<string> MissingRequirements { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveWorkspace))]
    public partial bool IsWorkspaceMissing { get; set; }

    public bool HasActiveWorkspace => !IsWorkspaceMissing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    public partial bool IsWorkspaceArchived { get; set; }

    public bool IsEditable => !IsWorkspaceArchived;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStep1), nameof(IsStep2), nameof(IsStep3), nameof(IsStep4), nameof(IsStep5), nameof(IsStep6), nameof(CanGoPrevious), nameof(CanGoNext))]
    public partial int CurrentStep { get; set; } = 1;

    public bool IsStep1 => CurrentStep == 1;
    public bool IsStep2 => CurrentStep == 2;
    public bool IsStep3 => CurrentStep == 3;
    public bool IsStep4 => CurrentStep == 4;
    public bool IsStep5 => CurrentStep == 5;
    public bool IsStep6 => CurrentStep == 6;
    public bool CanGoPrevious => CurrentStep > 1;
    public bool CanGoNext => CurrentStep < 6;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText), nameof(IsReadyStatus))]
    public partial ResearchStarterStatus StarterStatus { get; set; } = ResearchStarterStatus.NotStarted;

    public string StatusBadgeText => StarterStatus switch
    {
        ResearchStarterStatus.Ready => "Ready",
        ResearchStarterStatus.Draft => "Draft",
        _ => "Not Started"
    };

    public bool IsReadyStatus => StarterStatus == ResearchStarterStatus.Ready;

    [ObservableProperty]
    public partial int ContextRevision { get; set; } = 1;

    [ObservableProperty]
    public partial bool HasUnsavedChanges { get; set; }

    [ObservableProperty]
    public partial string SaveStatusText { get; set; } = "Not saved yet";

    // Step 1
    [ObservableProperty] public partial string ProjectTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string? ProjectDescription { get; set; }
    [ObservableProperty] public partial string? ProjectType { get; set; }
    [ObservableProperty] public partial string? TargetUsers { get; set; }
    [ObservableProperty] public partial string? ProposedSolution { get; set; }

    // Academic context preview (read-only from My Profile)
    [ObservableProperty] public partial string AcademicContextSummary { get; set; } = "No academic profile details provided yet (optional).";

    // Step 2
    [ObservableProperty] public partial string? ProblemDescription { get; set; }
    [ObservableProperty] public partial string? ExistingSituation { get; set; }
    [ObservableProperty] public partial string? CurrentChallenges { get; set; }
    [ObservableProperty] public partial string? AffectedStakeholders { get; set; }
    [ObservableProperty] public partial string? ProposedImprovement { get; set; }
    [ObservableProperty] public partial string? Significance { get; set; }

    // Step 3
    [ObservableProperty] public partial string? ResearchAim { get; set; }
    [ObservableProperty] public partial string NewObjectiveStatement { get; set; } = string.Empty;
    [ObservableProperty] public partial string? NewObjectiveCategory { get; set; }
    [ObservableProperty] public partial string NewQuestionText { get; set; } = string.Empty;

    // Step 4: Scope, Methodology, Software Engineering & Writing Preferences
    [ObservableProperty] public partial string? Scope { get; set; }
    [ObservableProperty] public partial string? Limitations { get; set; }
    [ObservableProperty] public partial string? Delimitations { get; set; }
    [ObservableProperty] public partial string? Assumptions { get; set; }
    [ObservableProperty] public partial string? ExpectedOutcomes { get; set; }

    // Expanded Structured Research & Software Engineering Fields
    [ObservableProperty] public partial string? BackgroundOfStudy { get; set; }
    [ObservableProperty] public partial string? StudyArea { get; set; }
    [ObservableProperty] public partial string? TargetPopulation { get; set; }
    [ObservableProperty] public partial string? ResearchMethodology { get; set; }
    [ObservableProperty] public partial string? DataCollectionMethods { get; set; }
    [ObservableProperty] public partial string? SoftwareDevelopmentMethodology { get; set; }
    [ObservableProperty] public partial string? TechnologyStack { get; set; }
    [ObservableProperty] public partial string? SystemArchitecture { get; set; }
    [ObservableProperty] public partial string? FunctionalRequirementsSummary { get; set; }
    [ObservableProperty] public partial string? NonFunctionalRequirementsSummary { get; set; }
    [ObservableProperty] public partial ProjectImplementationStatus ImplementationStatus { get; set; } = ProjectImplementationStatus.Proposed;
    [ObservableProperty] public partial string? ImplementationEvaluationNotes { get; set; }
    [ObservableProperty] public partial string? ProjectInstitution { get; set; }
    [ObservableProperty] public partial string? ProjectDepartment { get; set; }
    [ObservableProperty] public partial string? ProjectProgramme { get; set; }
    [ObservableProperty] public partial string? ProjectAcademicLevel { get; set; }
    [ObservableProperty] public partial string? PreferredCitationStyle { get; set; } = "APA 7th";

    [ObservableProperty] public partial string PreferredLanguage { get; set; } = "English";
    [ObservableProperty] public partial WritingStylePreference WritingStyle { get; set; } = WritingStylePreference.NaturalAcademic;
    [ObservableProperty] public partial EnglishSpellingConvention SpellingConvention { get; set; } = EnglishSpellingConvention.British;
    [ObservableProperty] public partial ExplanationDepthPreference ExplanationDepth { get; set; } = ExplanationDepthPreference.Balanced;
    [ObservableProperty] public partial string? AdditionalInstructions { get; set; }

    // Step 5: Add Custom Field form
    [ObservableProperty] public partial string NewFieldName { get; set; } = string.Empty;
    [ObservableProperty] public partial string? NewFieldDescription { get; set; }
    [ObservableProperty] public partial CustomFieldType NewFieldType { get; set; } = CustomFieldType.SingleLineText;
    [ObservableProperty] public partial string NewFieldOptionsCsv { get; set; } = string.Empty;
    [ObservableProperty] public partial bool NewFieldIsRequired { get; set; }
    [ObservableProperty] public partial bool NewFieldIncludeInAi { get; set; } = true;

    // Step 6: Context Preview
    [ObservableProperty] public partial string ContextPreviewText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsReadinessMet { get; set; }

    protected override async Task OnNavigatedToAsync()
    {
        _workspaceContext.Changed += OnWorkspaceContextChanged;
        await LoadForActiveWorkspaceAsync();
    }

    public override void OnNavigatedFrom()
    {
        _workspaceContext.Changed -= OnWorkspaceContextChanged;
        _autosaveTimer.Stop();
        if (HasUnsavedChanges && !IsWorkspaceArchived && _loadedWorkspaceId.HasValue)
        {
            _ = SaveDraftCoreAsync(silent: true);
        }
    }

    // Track dirty state on edits
    partial void OnProjectTitleChanged(string value) => MarkDirty();
    partial void OnProjectDescriptionChanged(string? value) => MarkDirty();
    partial void OnProjectTypeChanged(string? value) => MarkDirty();
    partial void OnTargetUsersChanged(string? value) => MarkDirty();
    partial void OnProposedSolutionChanged(string? value) => MarkDirty();
    partial void OnProblemDescriptionChanged(string? value) => MarkDirty();
    partial void OnExistingSituationChanged(string? value) => MarkDirty();
    partial void OnCurrentChallengesChanged(string? value) => MarkDirty();
    partial void OnAffectedStakeholdersChanged(string? value) => MarkDirty();
    partial void OnProposedImprovementChanged(string? value) => MarkDirty();
    partial void OnSignificanceChanged(string? value) => MarkDirty();
    partial void OnResearchAimChanged(string? value) => MarkDirty();
    partial void OnScopeChanged(string? value) => MarkDirty();
    partial void OnLimitationsChanged(string? value) => MarkDirty();
    partial void OnAssumptionsChanged(string? value) => MarkDirty();
    partial void OnExpectedOutcomesChanged(string? value) => MarkDirty();
    partial void OnPreferredLanguageChanged(string value) => MarkDirty();
    partial void OnWritingStyleChanged(WritingStylePreference value) => MarkDirty();
    partial void OnSpellingConventionChanged(EnglishSpellingConvention value) => MarkDirty();
    partial void OnExplanationDepthChanged(ExplanationDepthPreference value) => MarkDirty();
    partial void OnAdditionalInstructionsChanged(string? value) => MarkDirty();

    [RelayCommand]
    private async Task GoToStepAsync(string? stepParam)
    {
        if (int.TryParse(stepParam, out var step) && step is >= 1 and <= 6)
        {
            if (HasUnsavedChanges && IsEditable)
            {
                await SaveDraftCoreAsync(silent: true);
            }

            CurrentStep = step;
            if (step == 6)
            {
                await RefreshContextPreviewAsync();
            }
        }
    }

    [RelayCommand]
    private async Task NextStepAsync()
    {
        if (CurrentStep >= 6)
        {
            return;
        }

        if (HasUnsavedChanges && IsEditable)
        {
            await SaveDraftCoreAsync(silent: true);
        }

        CurrentStep++;
        if (CurrentStep == 6)
        {
            await RefreshContextPreviewAsync();
        }
    }

    [RelayCommand]
    private void PreviousStep()
    {
        if (CurrentStep > 1)
        {
            CurrentStep--;
        }
    }

    [RelayCommand]
    private void OpenWorkspaces() => _navigationService.NavigateTo(AppRoutes.Workspaces);

    [RelayCommand]
    private void OpenResearchTemplates() => _navigationService.NavigateTo(AppRoutes.ResearchTemplates);

    [RelayCommand]
    private void OpenMyProfile() => _navigationService.NavigateTo(AppRoutes.MyProfile);

    [RelayCommand]
    private Task SaveDraftAsync() => SaveDraftCoreAsync(silent: false);

    [RelayCommand]
    private async Task MarkReadyAsync()
    {
        if (!_loadedWorkspaceId.HasValue || IsWorkspaceArchived)
        {
            return;
        }

        var ok = await RunBusyAsync(async () =>
        {
            var saved = await _starterService.MarkReadyAsync(_loadedWorkspaceId.Value, BuildSaveRequest());
            ApplyDto(saved);
        }, "Marking Research Starter ready…", "Could not mark Research Starter as Ready.", _logger);

        if (ok)
        {
            _notifications.ShowSuccess("Research Starter Ready", "Your project brief is marked Ready for upcoming research phases.");
            await RefreshContextPreviewAsync();
        }
    }

    [RelayCommand]
    private async Task ReopenAsDraftAsync()
    {
        if (!_loadedWorkspaceId.HasValue || IsWorkspaceArchived)
        {
            return;
        }

        var ok = await RunBusyAsync(async () =>
        {
            var reopened = await _starterService.ReopenAsDraftAsync(_loadedWorkspaceId.Value);
            ApplyDto(reopened);
        }, "Reopening draft…", "Could not reopen Research Starter.", _logger);

        if (ok)
        {
            _notifications.Show("Draft reopened", "Research Starter status changed back to Draft.");
        }
    }

    // Objectives
    [RelayCommand]
    private void AddObjective()
    {
        if (string.IsNullOrWhiteSpace(NewObjectiveStatement) || IsWorkspaceArchived)
        {
            return;
        }

        var item = new EditableObjectiveItem
        {
            Statement = NewObjectiveStatement.Trim(),
            Category = string.IsNullOrWhiteSpace(NewObjectiveCategory) ? null : NewObjectiveCategory.Trim()
        };
        item.PropertyChanged += (_, _) => MarkDirty();
        Objectives.Add(item);
        NewObjectiveStatement = string.Empty;
        NewObjectiveCategory = string.Empty;
        MarkDirty();
    }

    [RelayCommand]
    private void RemoveObjective(EditableObjectiveItem? item)
    {
        if (item is not null && !IsWorkspaceArchived && Objectives.Remove(item))
        {
            MarkDirty();
        }
    }

    [RelayCommand]
    private void MoveObjectiveUp(EditableObjectiveItem? item)
    {
        if (item is null || IsWorkspaceArchived) return;
        var idx = Objectives.IndexOf(item);
        if (idx > 0)
        {
            Objectives.Move(idx, idx - 1);
            MarkDirty();
        }
    }

    [RelayCommand]
    private void MoveObjectiveDown(EditableObjectiveItem? item)
    {
        if (item is null || IsWorkspaceArchived) return;
        var idx = Objectives.IndexOf(item);
        if (idx >= 0 && idx < Objectives.Count - 1)
        {
            Objectives.Move(idx, idx + 1);
            MarkDirty();
        }
    }

    // Questions
    [RelayCommand]
    private void AddQuestion()
    {
        if (string.IsNullOrWhiteSpace(NewQuestionText) || IsWorkspaceArchived)
        {
            return;
        }

        var item = new EditableQuestionItem { QuestionText = NewQuestionText.Trim() };
        item.PropertyChanged += (_, _) => MarkDirty();
        Questions.Add(item);
        NewQuestionText = string.Empty;
        MarkDirty();
    }

    [RelayCommand]
    private void RemoveQuestion(EditableQuestionItem? item)
    {
        if (item is not null && !IsWorkspaceArchived && Questions.Remove(item))
        {
            MarkDirty();
        }
    }

    [RelayCommand]
    private void MoveQuestionUp(EditableQuestionItem? item)
    {
        if (item is null || IsWorkspaceArchived) return;
        var idx = Questions.IndexOf(item);
        if (idx > 0)
        {
            Questions.Move(idx, idx - 1);
            MarkDirty();
        }
    }

    [RelayCommand]
    private void MoveQuestionDown(EditableQuestionItem? item)
    {
        if (item is null || IsWorkspaceArchived) return;
        var idx = Questions.IndexOf(item);
        if (idx >= 0 && idx < Questions.Count - 1)
        {
            Questions.Move(idx, idx + 1);
            MarkDirty();
        }
    }

    // Custom fields
    [RelayCommand]
    private void AddSuggestedField(SuggestedFieldDefinition? suggestion)
    {
        if (suggestion is null || IsWorkspaceArchived)
        {
            return;
        }

        var normalized = ResearchCustomField.NormalizeFieldName(suggestion.Name);
        if (CustomFields.Any(f => ResearchCustomField.NormalizeFieldName(f.Name) == normalized))
        {
            _notifications.ShowWarning("Already added", $"\"{suggestion.Name}\" is already in your custom fields.");
            return;
        }

        var item = new EditableCustomFieldItem
        {
            Name = suggestion.Name,
            Description = suggestion.Description,
            FieldType = suggestion.FieldType,
            IncludeInAiContext = true
        };
        foreach (var opt in suggestion.SuggestedOptions)
        {
            item.Options.Add(opt);
        }

        item.PropertyChanged += (_, _) => MarkDirty();
        CustomFields.Add(item);
        MarkDirty();
        _notifications.ShowSuccess("Field added", $"Added \"{suggestion.Name}\" to Custom Fields (Step 5).");
    }

    [RelayCommand]
    private void AddCustomField()
    {
        if (IsWorkspaceArchived) return;
        if (string.IsNullOrWhiteSpace(NewFieldName))
        {
            ErrorMessage = "Enter a name for the custom field.";
            return;
        }

        var normalized = ResearchCustomField.NormalizeFieldName(NewFieldName);
        if (CustomFields.Any(f => ResearchCustomField.NormalizeFieldName(f.Name) == normalized))
        {
            ErrorMessage = $"A custom field named \"{NewFieldName.Trim()}\" already exists in this Research Starter.";
            return;
        }

        var options = CustomFieldValueValidator.ParseListItems(NewFieldOptionsCsv);
        if (NewFieldType is CustomFieldType.SingleChoice or CustomFieldType.MultipleChoice && options.Count == 0)
        {
            ErrorMessage = "Enter at least one comma-separated option for choice fields.";
            return;
        }

        ErrorMessage = null;
        var item = new EditableCustomFieldItem
        {
            Name = NewFieldName.Trim(),
            Description = string.IsNullOrWhiteSpace(NewFieldDescription) ? null : NewFieldDescription.Trim(),
            FieldType = NewFieldType,
            IsRequired = NewFieldIsRequired,
            IncludeInAiContext = NewFieldIncludeInAi
        };
        foreach (var opt in options)
        {
            item.Options.Add(opt);
        }

        item.PropertyChanged += (_, _) => MarkDirty();
        CustomFields.Add(item);

        NewFieldName = string.Empty;
        NewFieldDescription = string.Empty;
        NewFieldOptionsCsv = string.Empty;
        NewFieldIsRequired = false;
        NewFieldIncludeInAi = true;
        MarkDirty();
    }

    [RelayCommand]
    private void DuplicateCustomField(EditableCustomFieldItem? item)
    {
        if (item is null || IsWorkspaceArchived) return;
        var baseName = $"{item.Name} Copy";
        var candidate = baseName;
        var suffix = 2;
        while (CustomFields.Any(f => ResearchCustomField.NormalizeFieldName(f.Name) == ResearchCustomField.NormalizeFieldName(candidate)))
        {
            candidate = $"{baseName} {suffix++}";
        }

        var copy = new EditableCustomFieldItem
        {
            Name = candidate,
            Description = item.Description,
            FieldType = item.FieldType,
            Value = item.Value,
            DefaultValue = item.DefaultValue,
            IsRequired = item.IsRequired,
            IncludeInAiContext = item.IncludeInAiContext
        };
        foreach (var opt in item.Options)
        {
            copy.Options.Add(opt);
        }

        copy.PropertyChanged += (_, _) => MarkDirty();
        CustomFields.Add(copy);
        MarkDirty();
    }

    [RelayCommand]
    private void ClearCustomFieldValue(EditableCustomFieldItem? item)
    {
        if (item is not null && !IsWorkspaceArchived)
        {
            item.Value = null;
            MarkDirty();
        }
    }

    [RelayCommand]
    private void RemoveCustomField(EditableCustomFieldItem? item)
    {
        if (item is not null && !IsWorkspaceArchived && CustomFields.Remove(item))
        {
            MarkDirty();
        }
    }

    [RelayCommand]
    private void MoveCustomFieldUp(EditableCustomFieldItem? item)
    {
        if (item is null || IsWorkspaceArchived) return;
        var idx = CustomFields.IndexOf(item);
        if (idx > 0)
        {
            CustomFields.Move(idx, idx - 1);
            MarkDirty();
        }
    }

    [RelayCommand]
    private void MoveCustomFieldDown(EditableCustomFieldItem? item)
    {
        if (item is null || IsWorkspaceArchived) return;
        var idx = CustomFields.IndexOf(item);
        if (idx >= 0 && idx < CustomFields.Count - 1)
        {
            CustomFields.Move(idx, idx + 1);
            MarkDirty();
        }
    }

    // Context preview actions
    [RelayCommand]
    private async Task RefreshContextPreviewAsync()
    {
        if (!_loadedWorkspaceId.HasValue)
        {
            return;
        }

        if (HasUnsavedChanges && IsEditable)
        {
            await SaveDraftCoreAsync(silent: true);
        }

        var snapshot = await _contextService.BuildSnapshotAsync(_loadedWorkspaceId.Value);
        ContextPreviewText = snapshot is null
            ? "Save a draft first to preview your structured local research context."
            : _contextService.FormatAsReadableText(snapshot);
    }

    [RelayCommand]
    private async Task CopyContextAsTextAsync()
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var snapshot = await _contextService.BuildSnapshotAsync(_loadedWorkspaceId.Value);
        if (snapshot is null) return;

        Clipboard.SetText(_contextService.FormatAsReadableText(snapshot));
        _notifications.ShowSuccess("Context copied", "Local research context copied to clipboard.");
    }

    [RelayCommand]
    private async Task ExportContextAsJsonAsync()
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var snapshot = await _contextService.BuildSnapshotAsync(_loadedWorkspaceId.Value);
        if (snapshot is null) return;

        var dialog = new SaveFileDialog
        {
            Title = "Export Local Research Context (JSON)",
            FileName = "research-context.json",
            Filter = "JSON files (*.json)|*.json"
        };

        if (dialog.ShowDialog() == true)
        {
            await File.WriteAllTextAsync(dialog.FileName, _contextService.FormatAsJson(snapshot));
            _notifications.ShowSuccess("Exported", "Local research context exported to JSON.");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _autosaveTimer.Stop();
        _autosaveTimer.Tick -= OnAutosaveTick;
        _workspaceContext.Changed -= OnWorkspaceContextChanged;
    }

    private async Task LoadForActiveWorkspaceAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null)
        {
            _loadedWorkspaceId = null;
            IsWorkspaceMissing = true;
            return;
        }

        IsWorkspaceMissing = false;
        _loadedWorkspaceId = active.Id;
        _isLoading = true;
        try
        {
            await RunBusyAsync(async () =>
            {
                var academic = await _profileService.GetAcademicContextForResearchAsync();
                var parts = new[] { academic.Institution, academic.Department, academic.ProgrammeOfStudy, academic.AcademicLevel?.ToString(), academic.AcademicYear }
                    .Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
                AcademicContextSummary = parts.Count == 0
                    ? "No academic profile details provided yet (optional)."
                    : string.Join(" · ", parts);

                var dto = await _starterService.CreateOrGetDraftAsync(active.Id);
                ApplyDto(dto);
                CurrentStep = Math.Clamp(dto.LastCompletedStep, 1, 6);
                if (CurrentStep == 6)
                {
                    var snap = await _contextService.BuildSnapshotAsync(active.Id);
                    ContextPreviewText = snap is null ? string.Empty : _contextService.FormatAsReadableText(snap);
                }
            }, "Loading Research Starter…", "Could not load Research Starter for this workspace.", _logger);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async Task SaveDraftCoreAsync(bool silent)
    {
        if (_isSaving || _isLoading || !_loadedWorkspaceId.HasValue || IsWorkspaceArchived)
        {
            return;
        }

        _autosaveTimer.Stop();
        _isSaving = true;
        SaveStatusText = "Saving draft…";
        try
        {
            var saved = await _starterService.SaveDraftAsync(_loadedWorkspaceId.Value, BuildSaveRequest());
            ApplyDto(saved);
            if (!silent)
            {
                _notifications.ShowSuccess("Draft saved", $"Saved Research Starter (Context rev {saved.ContextRevision}).");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ResearchStarterConcurrencyException)
        {
            ErrorMessage = ex.Message;
            SaveStatusText = "Save failed — review validation errors";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save Research Starter draft");
            ErrorMessage = "Draft could not be saved. Check the log file for details.";
            SaveStatusText = "Save failed";
        }
        finally
        {
            _isSaving = false;
        }
    }

    private SaveResearchStarterRequest BuildSaveRequest() => new(
        ProjectTitle: ProjectTitle,
        ProjectDescription: ProjectDescription,
        ProjectType: ProjectType,
        TargetUsers: TargetUsers,
        ProposedSolution: ProposedSolution,
        ProblemDescription: ProblemDescription,
        ExistingSituation: ExistingSituation,
        CurrentChallenges: CurrentChallenges,
        AffectedStakeholders: AffectedStakeholders,
        ProposedImprovement: ProposedImprovement,
        Significance: Significance,
        ResearchAim: ResearchAim,
        Scope: Scope,
        Limitations: Limitations,
        Assumptions: Assumptions,
        ExpectedOutcomes: ExpectedOutcomes,
        LastCompletedStep: CurrentStep,
        ExpectedConcurrencyVersion: _concurrencyVersion,
        WritingPreferences: new WritingPreferencesDto(
            PreferredLanguage, WritingStyle, SpellingConvention, ExplanationDepth, AdditionalInstructions),
        Objectives: Objectives.Select((o, idx) => new ResearchObjectiveDto(o.Id, o.Statement, o.Category, idx)).ToList(),
        Questions: Questions.Select((q, idx) => new ResearchQuestionDto(q.Id, q.QuestionText, idx, q.RelatedObjectiveIds)).ToList(),
        CustomFields: CustomFields.Select((f, idx) => new ResearchCustomFieldDto(
            f.Id, f.Name, f.Description, f.FieldType, f.Value, f.DefaultValue, f.IsRequired, idx, f.IncludeInAiContext, f.Status,
            f.Options.Select((label, oIdx) => new ResearchCustomFieldOptionDto(Guid.NewGuid(), label, oIdx)).ToList(),
            f.TargetTemplateSectionId)).ToList(),
        ExtendedProfile: new ResearchStarterExtendedProfileDto(
            BackgroundOfStudy,
            Delimitations,
            StudyArea,
            TargetPopulation,
            ResearchMethodology,
            DataCollectionMethods,
            SoftwareDevelopmentMethodology,
            TechnologyStack,
            SystemArchitecture,
            FunctionalRequirementsSummary,
            NonFunctionalRequirementsSummary,
            ImplementationStatus,
            ImplementationEvaluationNotes,
            ProjectInstitution,
            ProjectDepartment,
            ProjectProgramme,
            ProjectAcademicLevel,
            PreferredCitationStyle));

    private void ApplyDto(ResearchStarterDto dto)
    {
        var prevLoading = _isLoading;
        _isLoading = true;
        try
        {
            _concurrencyVersion = dto.ConcurrencyVersion;
            IsWorkspaceArchived = dto.IsWorkspaceArchived;
            StarterStatus = dto.Status;
            ContextRevision = dto.ContextRevision;

            ProjectTitle = dto.ProjectTitle;
            ProjectDescription = dto.ProjectDescription;
            ProjectType = dto.ProjectType;
            TargetUsers = dto.TargetUsers;
            ProposedSolution = dto.ProposedSolution;

            ProblemDescription = dto.ProblemDescription;
            ExistingSituation = dto.ExistingSituation;
            CurrentChallenges = dto.CurrentChallenges;
            AffectedStakeholders = dto.AffectedStakeholders;
            ProposedImprovement = dto.ProposedImprovement;
            Significance = dto.Significance;

            ResearchAim = dto.ResearchAim;
            Scope = dto.Scope;
            Limitations = dto.Limitations;
            Assumptions = dto.Assumptions;
            ExpectedOutcomes = dto.ExpectedOutcomes;

            var ext = dto.ExtendedProfile ?? ResearchStarterExtendedProfileDto.Empty;
            BackgroundOfStudy = ext.BackgroundOfStudy;
            Delimitations = ext.Delimitations;
            StudyArea = ext.StudyArea;
            TargetPopulation = ext.TargetPopulation;
            ResearchMethodology = ext.ResearchMethodology;
            DataCollectionMethods = ext.DataCollectionMethods;
            SoftwareDevelopmentMethodology = ext.SoftwareDevelopmentMethodology;
            TechnologyStack = ext.TechnologyStack;
            SystemArchitecture = ext.SystemArchitecture;
            FunctionalRequirementsSummary = ext.FunctionalRequirementsSummary;
            NonFunctionalRequirementsSummary = ext.NonFunctionalRequirementsSummary;
            ImplementationStatus = ext.ImplementationStatus;
            ImplementationEvaluationNotes = ext.ImplementationEvaluationNotes;
            ProjectInstitution = ext.ProjectInstitution;
            ProjectDepartment = ext.ProjectDepartment;
            ProjectProgramme = ext.ProjectProgramme;
            ProjectAcademicLevel = ext.ProjectAcademicLevel;
            PreferredCitationStyle = ext.PreferredCitationStyle ?? "APA 7th";

            PreferredLanguage = dto.WritingPreferences.PreferredLanguage;
            WritingStyle = dto.WritingPreferences.WritingStyle;
            SpellingConvention = dto.WritingPreferences.SpellingConvention;
            ExplanationDepth = dto.WritingPreferences.ExplanationDepth;
            AdditionalInstructions = dto.WritingPreferences.AdditionalInstructions;

            Objectives.Clear();
            foreach (var obj in dto.Objectives)
            {
                var item = new EditableObjectiveItem { Id = obj.Id, Statement = obj.Statement, Category = obj.Category };
                item.PropertyChanged += (_, _) => MarkDirty();
                Objectives.Add(item);
            }

            Questions.Clear();
            foreach (var q in dto.Questions)
            {
                var item = new EditableQuestionItem { Id = q.Id, QuestionText = q.QuestionText, RelatedObjectiveIds = [.. q.RelatedObjectiveIds] };
                item.PropertyChanged += (_, _) => MarkDirty();
                Questions.Add(item);
            }

            CustomFields.Clear();
            foreach (var f in dto.CustomFields)
            {
                var item = new EditableCustomFieldItem
                {
                    Id = f.Id,
                    Name = f.Name,
                    Description = f.Description,
                    FieldType = f.FieldType,
                    Value = f.SerializedValue,
                    DefaultValue = f.DefaultValue,
                    IsRequired = f.IsRequired,
                    IncludeInAiContext = f.IncludeInAiContext,
                    Status = f.Status
                };
                foreach (var opt in f.Options)
                {
                    item.Options.Add(opt.Label);
                }

                item.PropertyChanged += (_, _) => MarkDirty();
                CustomFields.Add(item);
            }

            MissingRequirements.Clear();
            foreach (var m in dto.Readiness.MissingRequirements)
            {
                MissingRequirements.Add(m);
            }

            IsReadinessMet = dto.Readiness.IsReady;
            HasUnsavedChanges = false;
            SaveStatusText = $"Saved {dto.UpdatedUtc.ToLocalTime():HH:mm:ss} · Context rev {dto.ContextRevision}";
            ErrorMessage = null;
        }
        finally
        {
            _isLoading = prevLoading;
        }
    }

    private void MarkDirty()
    {
        if (_isLoading || IsWorkspaceArchived)
        {
            return;
        }

        HasUnsavedChanges = true;
        SaveStatusText = "Unsaved changes…";
        _autosaveTimer.Stop();
        _autosaveTimer.Start();
    }

    private async void OnAutosaveTick(object? sender, EventArgs e)
    {
        _autosaveTimer.Stop();
        if (HasUnsavedChanges && IsEditable)
        {
            await SaveDraftCoreAsync(silent: true);
        }
    }

    private void OnWorkspaceContextChanged(object? sender, EventArgs e)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        dispatcher?.BeginInvoke(async () =>
        {
            if (HasUnsavedChanges && IsEditable && _loadedWorkspaceId.HasValue)
            {
                await SaveDraftCoreAsync(silent: true);
            }

            await LoadForActiveWorkspaceAsync();
        });
    }
}
