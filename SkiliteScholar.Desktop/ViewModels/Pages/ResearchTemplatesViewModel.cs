using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class SelectableObjectiveLink : ObservableObject
{
    public Guid ObjectiveId { get; init; }
    public string Statement { get; init; } = string.Empty;

    [ObservableProperty]
    public partial bool IsLinked { get; set; }
}

public sealed record StarterMappingChoice(string Label, Guid? StarterFieldId, string? StarterPropertyName);

public sealed partial class EditableImportCandidate : ObservableObject
{
    public Guid TempId { get; init; } = Guid.NewGuid();
    public Guid? ParentTempId { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IndentMargin))]
    public partial int Level { get; set; }

    [ObservableProperty]
    public partial SectionClassification Classification { get; set; } = SectionClassification.Custom;

    [ObservableProperty]
    public partial HeadingDetectionConfidence Confidence { get; set; } = HeadingDetectionConfidence.Medium;

    [ObservableProperty]
    public partial string DetectionSource { get; set; } = "Manual";

    [ObservableProperty]
    public partial string? OriginalExtractedText { get; set; }

    [ObservableProperty]
    public partial string PreviewNumber { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ParentPreviewTitle { get; set; } = "Top level";

    [ObservableProperty]
    public partial string? CandidateInstruction { get; set; }

    [ObservableProperty]
    public partial bool IncludeInstruction { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = true;

    public bool HasInstruction => !string.IsNullOrWhiteSpace(CandidateInstruction);
    public bool HasOriginalText => !string.IsNullOrWhiteSpace(OriginalExtractedText) &&
        !string.Equals(OriginalExtractedText.Trim(), Title.Trim(), StringComparison.OrdinalIgnoreCase);

    public string ConfidenceLabel => Confidence switch
    {
        HeadingDetectionConfidence.High => "High",
        HeadingDetectionConfidence.Medium => "Review",
        _ => "Uncertain"
    };

    public Thickness IndentMargin => new(Math.Clamp(Level, 0, 4) * 18, 0, 0, 0);
}

public sealed partial class EditableSectionCustomField : ObservableObject
{
    public Guid Id { get; init; } = Guid.NewGuid();

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? Description { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBooleanType), nameof(IsSingleChoiceType), nameof(IsMultilineType), nameof(IsStandardTextInput))]
    public partial CustomFieldType FieldType { get; set; } = CustomFieldType.SingleLineText;

    [ObservableProperty]
    public partial string? Value { get; set; }

    [ObservableProperty]
    public partial string? DefaultValue { get; set; }

    [ObservableProperty]
    public partial bool IsRequired { get; set; }

    [ObservableProperty]
    public partial bool IncludeInAiContext { get; set; } = true;

    [ObservableProperty]
    public partial Guid? MappedStarterFieldId { get; set; }

    [ObservableProperty]
    public partial string? MappedStarterPropertyName { get; set; }

    [ObservableProperty]
    public partial bool OverrideMappedValue { get; set; }

    public ObservableCollection<string> Options { get; } = [];

    public bool IsMapped => MappedStarterFieldId.HasValue || !string.IsNullOrWhiteSpace(MappedStarterPropertyName);

    public string MappingLabel => !IsMapped
        ? "Section-local value"
        : OverrideMappedValue
            ? $"Mapped (local override): {MappedStarterPropertyName ?? "Starter Field"}"
            : $"Inherited from Research Starter: {MappedStarterPropertyName ?? "Starter Field"}";

    public bool IsBooleanType => FieldType == CustomFieldType.Boolean;
    public bool IsSingleChoiceType => FieldType == CustomFieldType.SingleChoice;
    public bool IsMultilineType => FieldType == CustomFieldType.MultilineText;
    public bool IsStandardTextInput => !IsBooleanType && !IsSingleChoiceType && !IsMultilineType;

    public bool BoolValue
    {
        get => bool.TryParse(Value, out var b) && b;
        set
        {
            Value = value ? "true" : "false";
            OnPropertyChanged();
        }
    }
}

public sealed partial class EditableTemplateSection : ObservableObject
{
    public Guid Id { get; init; } = Guid.NewGuid();

    [ObservableProperty]
    public partial Guid? ParentSectionId { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DisplayNumber { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DisplayTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial SectionClassification Classification { get; set; } = SectionClassification.Custom;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IndentMargin))]
    public partial int NestingLevel { get; set; }

    [ObservableProperty]
    public partial bool IsOptional { get; set; }

    [ObservableProperty]
    public partial bool IsNumbered { get; set; } = true;

    [ObservableProperty]
    public partial string? CustomNumberingPrefix { get; set; }

    // Guidance fields
    [ObservableProperty]
    public partial string? Purpose { get; set; }

    [ObservableProperty]
    public partial string? GuidanceDescription { get; set; }

    [ObservableProperty]
    public partial string? RequiredTopics { get; set; }

    [ObservableProperty]
    public partial string? IncludeInformation { get; set; }

    [ObservableProperty]
    public partial string? AvoidInformation { get; set; }

    [ObservableProperty]
    public partial int? TargetWordCount { get; set; }

    [ObservableProperty]
    public partial int? MinWordCount { get; set; }

    [ObservableProperty]
    public partial int? MaxWordCount { get; set; }

    [ObservableProperty]
    public partial WritingStylePreference? WritingStyleOverride { get; set; }

    [ObservableProperty]
    public partial ExplanationDepthPreference? ExplanationDepthOverride { get; set; }

    [ObservableProperty]
    public partial bool RequireCitations { get; set; }

    [ObservableProperty]
    public partial bool RequireAcademicSources { get; set; }

    [ObservableProperty]
    public partial bool RequireProjectEvidence { get; set; }

    [ObservableProperty]
    public partial bool IncludeResearchStarterContext { get; set; } = true;

    [ObservableProperty]
    public partial string? DiagramOrTableExpectations { get; set; }

    [ObservableProperty]
    public partial string? AdditionalInstructions { get; set; }

    public List<Guid> LinkedObjectiveIds { get; set; } = [];
    public List<Guid> LinkedQuestionIds { get; set; } = [];

    public ObservableCollection<EditableSectionCustomField> CustomFields { get; } = [];

    public Thickness IndentMargin => new(Math.Clamp(NestingLevel, 0, 4) * 16, 0, 0, 0);
}

public sealed record NullableEnumChoice<T>(string Label, T? Value) where T : struct;

public sealed partial class ResearchTemplatesViewModel : PageViewModel
{
    private readonly IResearchTemplateService _templateService;
    private readonly ITemplateFileImporter _templateFileImporter;
    private readonly IResearchTemplateContextService _contextService;
    private readonly IResearchStarterService _starterService;
    private readonly IWorkspaceService _workspaceService;
    private readonly IWorkspaceContext _workspaceContext;
    private readonly INavigationService _navigationService;
    private readonly IDialogService _dialogService;
    private readonly INotificationService _notifications;
    private readonly ILogger<ResearchTemplatesViewModel> _logger;

    private bool _isLoading;
    private int _concurrencyVersion;
    private Guid? _loadedWorkspaceId;
    private DocxImportPreviewResult? _pendingImport;

    public ResearchTemplatesViewModel(
        IResearchTemplateService templateService,
        ITemplateFileImporter templateFileImporter,
        IResearchTemplateContextService contextService,
        IResearchStarterService starterService,
        IWorkspaceService workspaceService,
        IWorkspaceContext workspaceContext,
        INavigationService navigationService,
        IDialogService dialogService,
        INotificationService notifications,
        ILogger<ResearchTemplatesViewModel> logger)
        : base(AppRoutes.ResearchTemplates)
    {
        _templateService = templateService;
        _templateFileImporter = templateFileImporter;
        _contextService = contextService;
        _starterService = starterService;
        _workspaceService = workspaceService;
        _workspaceContext = workspaceContext;
        _navigationService = navigationService;
        _dialogService = dialogService;
        _notifications = notifications;
        _logger = logger;
    }

    public IReadOnlyList<SectionClassification> ClassificationOptions { get; } = Enum.GetValues<SectionClassification>();
    public IReadOnlyList<CustomFieldType> CustomFieldTypeOptions { get; } = Enum.GetValues<CustomFieldType>();
    public IReadOnlyList<PageSizeOption> PageSizeOptions { get; } = Enum.GetValues<PageSizeOption>();
    public IReadOnlyList<PageOrientationOption> OrientationOptions { get; } = Enum.GetValues<PageOrientationOption>();
    public IReadOnlyList<TextAlignmentOption> AlignmentOptions { get; } = Enum.GetValues<TextAlignmentOption>();
    public IReadOnlyList<CitationStyleOption> CitationStyleOptions { get; } = Enum.GetValues<CitationStyleOption>();

    public IReadOnlyList<NullableEnumChoice<WritingStylePreference>> WritingStyleOverrideOptions { get; } =
    [
        new("Inherit from Workspace", null),
        new("Natural Academic", WritingStylePreference.NaturalAcademic),
        new("Formal Academic", WritingStylePreference.FormalAcademic),
        new("Simple Academic", WritingStylePreference.SimpleAcademic),
        new("Technical", WritingStylePreference.Technical)
    ];

    public IReadOnlyList<NullableEnumChoice<ExplanationDepthPreference>> ExplanationDepthOverrideOptions { get; } =
    [
        new("Inherit from Workspace", null),
        new("Concise", ExplanationDepthPreference.Concise),
        new("Balanced", ExplanationDepthPreference.Balanced),
        new("Comprehensive", ExplanationDepthPreference.Comprehensive)
    ];

    public ObservableCollection<ResearchTemplateSummaryDto> Templates { get; } = [];
    public ObservableCollection<EditableTemplateSection> Sections { get; } = [];
    public ObservableCollection<TemplateRevisionDto> Revisions { get; } = [];
    public ObservableCollection<SelectableObjectiveLink> AvailableObjectives { get; } = [];
    public ObservableCollection<StarterMappingChoice> StarterMappingChoices { get; } = [];
    public ObservableCollection<EditableImportCandidate> ImportCandidates { get; } = [];
    public ObservableCollection<string> ImportWarnings { get; } = [];
    public ObservableCollection<FormattingRequirementDto> ImportFormattingRequirements { get; } = [];
    public ObservableCollection<FormattingRequirementDto> CurrentFormattingRequirements { get; } = [];
    [ObservableProperty] public partial bool ImportFormattingReviewed { get; set; }
    [ObservableProperty] public partial bool ApproveCurrentFormattingRequirements { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable), nameof(CanCreateTemplate), nameof(ShowEmptyTemplateState), nameof(ShowEditor), nameof(ActiveWorkspaceBannerText))]
    public partial bool HasWorkspace { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable), nameof(CanCreateTemplate))]
    public partial bool IsWorkspaceArchived { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveWorkspaceBannerText))]
    public partial string WorkspaceTitle { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentTemplate), nameof(IsEditable), nameof(ShowEmptyTemplateState), nameof(ShowEditor), nameof(CanActivate), nameof(CanArchive), nameof(CanRestore), nameof(CanDelete), nameof(CurrentStatusBadge), nameof(CurrentOriginBadge))]
    public partial ResearchTemplateDto? CurrentTemplate { get; set; }

    [ObservableProperty]
    public partial ResearchTemplateSummaryDto? SelectedTemplateSummary { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedSection))]
    public partial EditableTemplateSection? SelectedSection { get; set; }

    [ObservableProperty]
    public partial string TemplateName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? TemplateDescription { get; set; }

    [ObservableProperty]
    public partial bool HasUnsavedChanges { get; set; }

    [ObservableProperty]
    public partial string SaveStatusText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTabGeneral), nameof(IsTabGuidance), nameof(IsTabCustomFields), nameof(IsTabFormatting))]
    public partial int ActiveEditorTab { get; set; } = 0;

    public bool IsTabGeneral => ActiveEditorTab == 0;
    public bool IsTabGuidance => ActiveEditorTab == 1;
    public bool IsTabCustomFields => ActiveEditorTab == 2;
    public bool IsTabFormatting => ActiveEditorTab == 3;

    // Formatting properties
    [ObservableProperty] public partial string FontFamily { get; set; } = "Times New Roman";
    [ObservableProperty] public partial double BodyFontSizePt { get; set; } = 12;
    [ObservableProperty] public partial double Heading1FontSizePt { get; set; } = 14;
    [ObservableProperty] public partial double Heading2FontSizePt { get; set; } = 13;
    [ObservableProperty] public partial double Heading3FontSizePt { get; set; } = 12;
    [ObservableProperty] public partial double LineSpacing { get; set; } = 1.5;
    [ObservableProperty] public partial double ParagraphSpacingAfterPt { get; set; } = 6;
    [ObservableProperty] public partial TextAlignmentOption TextAlignment { get; set; } = TextAlignmentOption.Justified;
    [ObservableProperty] public partial PageSizeOption PageSize { get; set; } = PageSizeOption.A4;
    [ObservableProperty] public partial PageOrientationOption PageOrientation { get; set; } = PageOrientationOption.Portrait;
    [ObservableProperty] public partial double MarginTopCm { get; set; } = 2.54;
    [ObservableProperty] public partial double MarginBottomCm { get; set; } = 2.54;
    [ObservableProperty] public partial double MarginLeftCm { get; set; } = 3.81;
    [ObservableProperty] public partial double MarginRightCm { get; set; } = 2.54;
    [ObservableProperty] public partial bool EnableChapterNumbering { get; set; } = true;
    [ObservableProperty] public partial bool EnableSectionNumbering { get; set; } = true;
    [ObservableProperty] public partial CitationStyleOption CitationStyle { get; set; } = CitationStyleOption.Numbered;
    [ObservableProperty] public partial bool NumberFiguresByChapter { get; set; } = true;
    [ObservableProperty] public partial bool NumberTablesByChapter { get; set; } = true;

    // New section custom field form
    [ObservableProperty] public partial string NewFieldName { get; set; } = string.Empty;
    [ObservableProperty] public partial string NewFieldDescription { get; set; } = string.Empty;
    [ObservableProperty] public partial CustomFieldType NewFieldType { get; set; } = CustomFieldType.SingleLineText;
    [ObservableProperty] public partial string NewFieldOptionsCsv { get; set; } = string.Empty;
    [ObservableProperty] public partial bool NewFieldIsRequired { get; set; }
    [ObservableProperty] public partial bool NewFieldIncludeInAi { get; set; } = true;
    [ObservableProperty] public partial StarterMappingChoice? NewFieldMapping { get; set; }

    // DOCX Import review state
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyTemplateState), nameof(ShowEditor))]
    public partial bool IsImportReviewOpen { get; set; }

    [ObservableProperty] public partial string ImportFileName { get; set; } = string.Empty;
    [ObservableProperty] public partial string ImportTemplateName { get; set; } = string.Empty;
    [ObservableProperty] public partial string ImportTemplateDescription { get; set; } = string.Empty;
    [ObservableProperty] public partial int ImportDetectedHeadingCount { get; set; }
    [ObservableProperty] public partial int ImportDetectedChapterCount { get; set; }
    [ObservableProperty] public partial bool ImportHasSubstantialBodyText { get; set; }
    [ObservableProperty] public partial string NewImportHeadingTitle { get; set; } = string.Empty;

    // Context preview
    [ObservableProperty] public partial string SectionContextPreviewText { get; set; } = string.Empty;

    public bool HasCurrentTemplate => CurrentTemplate is not null;
    public bool HasSelectedSection => SelectedSection is not null;
    public bool CanCreateTemplate => HasWorkspace && !IsWorkspaceArchived;
    public bool IsEditable => HasWorkspace && !IsWorkspaceArchived && CurrentTemplate is not null && CurrentTemplate.Status != TemplateStatus.Archived;
    public string ActiveWorkspaceBannerText => HasWorkspace ? $"Active workspace: {WorkspaceTitle}" : "No active workspace selected";
    public bool ShowEmptyTemplateState => HasWorkspace && !IsImportReviewOpen && CurrentTemplate is null;
    public bool ShowEditor => HasWorkspace && !IsImportReviewOpen && CurrentTemplate is not null;
    public bool CanActivate => HasWorkspace && !IsWorkspaceArchived && CurrentTemplate is not null && CurrentTemplate.Status == TemplateStatus.Draft;
    public bool CanArchive => HasWorkspace && !IsWorkspaceArchived && CurrentTemplate is not null && CurrentTemplate.Status != TemplateStatus.Archived;
    public bool CanRestore => HasWorkspace && !IsWorkspaceArchived && CurrentTemplate is not null && CurrentTemplate.Status == TemplateStatus.Archived;
    public bool CanDelete => HasWorkspace && !IsWorkspaceArchived && CurrentTemplate is not null && CurrentTemplate.Status != TemplateStatus.Active;

    public string CurrentStatusBadge => CurrentTemplate?.Status switch
    {
        TemplateStatus.Active => "Active Template",
        TemplateStatus.Draft => "Draft",
        TemplateStatus.Archived => "Archived",
        _ => "No Template"
    };

    public string CurrentOriginBadge => CurrentTemplate?.Origin switch
    {
        TemplateOrigin.BuiltIn => "Built-In Copy",
        TemplateOrigin.ImportedDocx => $"Imported DOCX ({CurrentTemplate.OriginalFileName ?? "file"})",
        TemplateOrigin.ImportedPdf => $"Imported PDF ({CurrentTemplate.OriginalFileName ?? "file"})",
        TemplateOrigin.Manual => "Manual Template",
        _ => string.Empty
    };

    partial void OnSelectedTemplateSummaryChanged(ResearchTemplateSummaryDto? value)
    {
        if (_isLoading || value is null || CurrentTemplate?.Id == value.Id)
        {
            return;
        }

        _ = LoadTemplateByIdAsync(value.Id);
    }

    partial void OnSelectedSectionChanged(EditableTemplateSection? value)
    {
        SyncObjectiveCheckboxesForSelectedSection();
        SectionContextPreviewText = string.Empty;
    }

    partial void OnTemplateNameChanged(string value) => MarkDirty();
    partial void OnTemplateDescriptionChanged(string? value) => MarkDirty();
    partial void OnFontFamilyChanged(string value) => MarkDirty();
    partial void OnBodyFontSizePtChanged(double value) => MarkDirty();
    partial void OnHeading1FontSizePtChanged(double value) => MarkDirty();
    partial void OnHeading2FontSizePtChanged(double value) => MarkDirty();
    partial void OnHeading3FontSizePtChanged(double value) => MarkDirty();
    partial void OnLineSpacingChanged(double value) => MarkDirty();
    partial void OnParagraphSpacingAfterPtChanged(double value) => MarkDirty();
    partial void OnTextAlignmentChanged(TextAlignmentOption value) => MarkDirty();
    partial void OnPageSizeChanged(PageSizeOption value) => MarkDirty();
    partial void OnPageOrientationChanged(PageOrientationOption value) => MarkDirty();
    partial void OnMarginTopCmChanged(double value) => MarkDirty();
    partial void OnMarginBottomCmChanged(double value) => MarkDirty();
    partial void OnMarginLeftCmChanged(double value) => MarkDirty();
    partial void OnMarginRightCmChanged(double value) => MarkDirty();
    partial void OnEnableChapterNumberingChanged(bool value) { MarkDirty(); RecomputeDisplayNumbering(); }
    partial void OnEnableSectionNumberingChanged(bool value) { MarkDirty(); RecomputeDisplayNumbering(); }
    partial void OnCitationStyleChanged(CitationStyleOption value) => MarkDirty();
    partial void OnNumberFiguresByChapterChanged(bool value) => MarkDirty();
    partial void OnNumberTablesByChapterChanged(bool value) => MarkDirty();

    protected override async Task OnNavigatedToAsync()
    {
        _workspaceContext.Changed += OnWorkspaceContextChanged;
        await LoadForActiveWorkspaceAsync();
    }

    public override void OnNavigatedFrom()
    {
        _workspaceContext.Changed -= OnWorkspaceContextChanged;
    }

    [RelayCommand]
    private void SelectEditorTab(string? tabIndex)
    {
        if (int.TryParse(tabIndex, out var idx) && idx is >= 0 and <= 3)
        {
            ActiveEditorTab = idx;
            if (idx == 3 && SelectedSection is not null)
            {
                _ = RefreshSectionContextPreviewAsync();
            }
        }
    }

    [RelayCommand]
    private void OpenWorkspaces() => _navigationService.NavigateTo(AppRoutes.Workspaces);

    [RelayCommand]
    private async Task UseBuiltInTemplateAsync()
    {
        if (!_loadedWorkspaceId.HasValue || IsWorkspaceArchived) return;

        var activateNow = !Templates.Any(t => t.Status == TemplateStatus.Active);
        await RunBusyAsync(async () =>
        {
            var created = await _templateService.CreateFromBuiltInAsync(_loadedWorkspaceId.Value, activateNow);
            await RefreshTemplatesListAsync(created.Id);
            _notifications.ShowSuccess(
                "Built-in template created",
                activateNow
                    ? "An editable workspace copy of the built-in software development template has been activated."
                    : "An editable workspace copy was saved as a Draft. Activate it when ready.");
        }, "Creating built-in template copy…", "Could not create built-in template.", _logger);
    }

    [RelayCommand]
    private async Task CreateManualTemplateAsync()
    {
        if (!_loadedWorkspaceId.HasValue || IsWorkspaceArchived) return;

        var name = $"Custom Research Template {Templates.Count + 1}";
        await RunBusyAsync(async () =>
        {
            var created = await _templateService.CreateManualDraftAsync(
                _loadedWorkspaceId.Value,
                name,
                "Manually constructed research template.");
            await RefreshTemplatesListAsync(created.Id);
            _notifications.ShowSuccess("Manual template created", $"Created draft template \"{created.Name}\".");
        }, "Creating manual template…", "Could not create manual template.", _logger);
    }

    [RelayCommand]
    private async Task ImportDocxAsync()
    {
        if (!_loadedWorkspaceId.HasValue || IsWorkspaceArchived) return;

        var dialog = new OpenFileDialog
        {
            Title = "Select Institutional Template (PDF or DOCX)",
            Filter = "Institutional Templates (*.pdf;*.docx)|*.pdf;*.docx|PDF Documents (*.pdf)|*.pdf|Microsoft Word Documents (*.docx)|*.docx|All Files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var preview = await _templateFileImporter.InspectFileAsync(dialog.FileName);
            if (!preview.Succeeded)
            {
                ErrorMessage = preview.ErrorMessage ?? "Could not inspect the selected template file.";
                if (preview.IsScannedOrUnreadablePdf)
                {
                    var createManual = await _dialogService.ConfirmAsync(
                        "Scanned or unreadable PDF detected",
                        "No machine-readable text was found in this PDF. Skilite Scholar will not fabricate a template structure from scanned pages. Would you like to create a new Manual Template instead?",
                        "Create Manual Template",
                        "Close");
                    if (createManual)
                    {
                        await CreateManualTemplateAsync();
                    }
                }
                else
                {
                    _notifications.ShowError("Template import rejected", ErrorMessage);
                }
                return;
            }

            _pendingImport = preview;
            ImportFormattingReviewed = false;
            ImportFormattingRequirements.Clear();
            foreach (var requirement in preview.ExtractedFormatting.Requirements) ImportFormattingRequirements.Add(requirement);
            ImportFileName = preview.OriginalFileName ?? System.IO.Path.GetFileName(dialog.FileName);
            ImportTemplateName = System.IO.Path.GetFileNameWithoutExtension(ImportFileName);
            ImportTemplateDescription = $"Imported from {ImportFileName}. Review headings and institutional instructions before activating.";
            ImportHasSubstantialBodyText = preview.HasSubstantialBodyText;
            ImportDetectedHeadingCount = preview.DetectedHeadings.Count;
            ImportDetectedChapterCount = preview.DetectedHeadings.Count(h => h.Level == 0);

            ImportWarnings.Clear();
            foreach (var w in preview.Warnings)
            {
                ImportWarnings.Add(w);
            }

            ImportCandidates.Clear();
            foreach (var h in preview.DetectedHeadings)
            {
                ImportCandidates.Add(new EditableImportCandidate
                {
                    TempId = h.TempId,
                    ParentTempId = h.ParentTempId,
                    Title = h.Title,
                    OriginalExtractedText = h.OriginalExtractedText,
                    PreviewNumber = h.PreviewNumber ?? string.Empty,
                    Level = h.Level,
                    Classification = h.Classification,
                    Confidence = h.Confidence,
                    DetectionSource = h.DetectionSource,
                    CandidateInstruction = h.CandidateInstruction,
                    IncludeInstruction = h.IncludeInstruction,
                    IsSelected = h.IsSelected
                });
            }

            UpdateImportCounts();
            ErrorMessage = null;
            IsImportReviewOpen = true;
        }, "Inspecting Word template…", "Failed to inspect Word document.", _logger);
    }

    [RelayCommand]
    private void AddManualImportCandidate()
    {
        if (string.IsNullOrWhiteSpace(NewImportHeadingTitle)) return;

        var title = NewImportHeadingTitle.Trim();
        ImportCandidates.Add(new EditableImportCandidate
        {
            Title = title,
            Level = 0,
            Classification = TemplateHierarchyEngine.InferClassification(title),
            Confidence = HeadingDetectionConfidence.High,
            DetectionSource = "Added manually",
            IsSelected = true
        });
        NewImportHeadingTitle = string.Empty;
        UpdateImportCounts();
    }

    [RelayCommand]
    private void IndentImportCandidate(EditableImportCandidate? item)
    {
        if (item is null) return;
        item.Level = Math.Min(ResearchTemplateSection.MaxNestingDepth, item.Level + 1);
        UpdateImportCounts();
    }

    [RelayCommand]
    private void OutdentImportCandidate(EditableImportCandidate? item)
    {
        if (item is null) return;
        item.Level = Math.Max(0, item.Level - 1);
        UpdateImportCounts();
    }

    [RelayCommand]
    private void MoveImportCandidateUp(EditableImportCandidate? item)
    {
        if (item is null) return;
        var idx = ImportCandidates.IndexOf(item);
        if (idx > 0)
        {
            ImportCandidates.Move(idx, idx - 1);
            UpdateImportCounts();
        }
    }

    [RelayCommand]
    private void MoveImportCandidateDown(EditableImportCandidate? item)
    {
        if (item is null) return;
        var idx = ImportCandidates.IndexOf(item);
        if (idx >= 0 && idx < ImportCandidates.Count - 1)
        {
            ImportCandidates.Move(idx, idx + 1);
            UpdateImportCounts();
        }
    }

    [RelayCommand]
    private void RemoveImportCandidate(EditableImportCandidate? item)
    {
        if (item is not null && ImportCandidates.Remove(item))
        {
            UpdateImportCounts();
        }
    }

    [RelayCommand]
    private void CancelImport()
    {
        _pendingImport = null;
        ImportCandidates.Clear();
        ImportWarnings.Clear();
        ImportFormattingRequirements.Clear();
        ImportFormattingReviewed = false;
        IsImportReviewOpen = false;
        _notifications.Show("Import cancelled", "Your existing workspace template configuration was not changed.");
    }

    [RelayCommand]
    private async Task CommitImportAsDraftAsync() => await CommitImportCoreAsync(activateImmediately: false);

    [RelayCommand]
    private async Task CommitImportAndActivateAsync()
    {
        var hasActive = Templates.Any(t => t.Status == TemplateStatus.Active);
        if (hasActive)
        {
            var confirmed = await _dialogService.ConfirmAsync(
                "Replace active template?",
                "Activating this imported template will archive the current active template for this workspace. Existing templates remain archived and can be restored later.",
                "Activate Imported Template",
                "Cancel");
            if (!confirmed)
            {
                return;
            }
        }

        await CommitImportCoreAsync(activateImmediately: true);
    }

    private async Task CommitImportCoreAsync(bool activateImmediately)
    {
        if (activateImmediately && ImportFormattingRequirements.Count > 0 && !ImportFormattingReviewed)
        {
            _notifications.ShowWarning("Formatting review required", "Review the formatting evidence first, or save a draft and resolve it in the formatting editor.");
            return;
        }
        if (_pendingImport is null || !_loadedWorkspaceId.HasValue || string.IsNullOrWhiteSpace(_pendingImport.SourceFilePath))
        {
            return;
        }

        var selected = ImportCandidates.Where(c => c.IsSelected && !string.IsNullOrWhiteSpace(c.Title)).ToList();
        if (selected.Count == 0)
        {
            ErrorMessage = "Select or add at least one heading before saving the imported template.";
            return;
        }

        // Recompute ParentTempId from sequential Level stack
        var stack = new Stack<(int Level, Guid TempId)>();
        var approved = new List<DocxImportCandidateHeading>(selected.Count);
        foreach (var item in selected)
        {
            while (stack.Count > 0 && stack.Peek().Level >= item.Level)
            {
                stack.Pop();
            }

            var parentId = stack.Count > 0 ? stack.Peek().TempId : (Guid?)null;
            stack.Push((item.Level, item.TempId));

            approved.Add(new DocxImportCandidateHeading(
                item.TempId,
                parentId,
                item.Title.Trim(),
                item.Level,
                item.Confidence,
                item.DetectionSource,
                item.Classification,
                item.CandidateInstruction,
                item.IncludeInstruction,
                true, item.OriginalExtractedText, item.PreviewNumber));
        }

        var request = new CommitDocxImportRequest(
            _pendingImport.SourceFilePath,
            string.IsNullOrWhiteSpace(ImportTemplateName) ? ImportFileName : ImportTemplateName.Trim(),
            ImportTemplateDescription,
            activateImmediately,
            _pendingImport.ExtractedFormatting with { Requirements = ImportFormattingRequirements.Select(r => r with
                { ResearcherApproved = ImportFormattingReviewed && r.Origin != FormattingRequirementOrigin.Ambiguous }).ToArray() },
            approved,
            ImportWarnings.ToList(),
            _pendingImport.SourceOrigin);

        await RunBusyAsync(async () =>
        {
            var saved = await _templateService.SaveImportedTemplateAsync(_loadedWorkspaceId.Value, request);
            _pendingImport = null;
            IsImportReviewOpen = false;
            await RefreshTemplatesListAsync(saved.Id);
            _notifications.ShowSuccess(
                activateImmediately ? "Institutional template activated" : "Imported template saved as draft",
                $"Saved \"{saved.Name}\" with {saved.Sections.Count} section(s).");
        }, "Saving imported template…", "Could not save imported template.", _logger);
    }

    [RelayCommand]
    private async Task SaveTemplateAsync()
    {
        if (!IsEditable || CurrentTemplate is null || !_loadedWorkspaceId.HasValue) return;

        await RunBusyAsync(async () =>
        {
            var request = BuildSaveRequest("Updated template structure and section guidance");
            var saved = await _templateService.SaveTemplateAsync(_loadedWorkspaceId.Value, CurrentTemplate.Id, request);
            ApplyTemplateDto(saved);
            await RefreshSummariesOnlyAsync(saved.Id);
            _notifications.ShowSuccess("Template saved", $"Saved revision {saved.Revision} of \"{saved.Name}\".");
        }, "Saving template…", "Could not save template.", _logger);
    }

    [RelayCommand]
    private async Task ActivateTemplateAsync()
    {
        if (!CanActivate || CurrentTemplate is null || !_loadedWorkspaceId.HasValue) return;

        if (HasUnsavedChanges)
        {
            await SaveTemplateAsync();
            if (HasUnsavedChanges) return;
        }

        var hasOtherActive = Templates.Any(t => t.Status == TemplateStatus.Active && t.Id != CurrentTemplate.Id);
        if (hasOtherActive)
        {
            var confirmed = await _dialogService.ConfirmAsync(
                "Switch active template?",
                $"Activating \"{CurrentTemplate.Name}\" will archive the currently active template in this workspace.",
                "Activate Template",
                "Cancel");
            if (!confirmed) return;
        }

        await RunBusyAsync(async () =>
        {
            var activated = await _templateService.ActivateTemplateAsync(_loadedWorkspaceId.Value, CurrentTemplate.Id);
            await RefreshTemplatesListAsync(activated.Id);
            _notifications.ShowSuccess("Template activated", $"\"{activated.Name}\" is now the active template for this workspace.");
        }, "Activating template…", "Could not activate template.", _logger);
    }

    [RelayCommand]
    private async Task DuplicateTemplateAsync()
    {
        if (CurrentTemplate is null || !_loadedWorkspaceId.HasValue || IsWorkspaceArchived) return;

        await RunBusyAsync(async () =>
        {
            var copy = await _templateService.DuplicateTemplateAsync(_loadedWorkspaceId.Value, CurrentTemplate.Id);
            await RefreshTemplatesListAsync(copy.Id);
            _notifications.ShowSuccess("Template duplicated", $"Created editable draft copy \"{copy.Name}\".");
        }, "Duplicating template…", "Could not duplicate template.", _logger);
    }

    [RelayCommand]
    private async Task ArchiveTemplateAsync()
    {
        if (!CanArchive || CurrentTemplate is null || !_loadedWorkspaceId.HasValue) return;

        var confirmed = await _dialogService.ConfirmAsync(
            "Archive template?",
            $"Archive \"{CurrentTemplate.Name}\"? Archived templates become read-only until restored to Draft.",
            "Archive",
            "Cancel");
        if (!confirmed) return;

        await RunBusyAsync(async () =>
        {
            var archived = await _templateService.ArchiveTemplateAsync(_loadedWorkspaceId.Value, CurrentTemplate.Id);
            await RefreshTemplatesListAsync(archived.Id);
            _notifications.Show("Template archived", $"\"{archived.Name}\" was archived.");
        }, "Archiving template…", "Could not archive template.", _logger);
    }

    [RelayCommand]
    private async Task RestoreTemplateAsync()
    {
        if (!CanRestore || CurrentTemplate is null || !_loadedWorkspaceId.HasValue) return;

        await RunBusyAsync(async () =>
        {
            var restored = await _templateService.RestoreArchivedToDraftAsync(_loadedWorkspaceId.Value, CurrentTemplate.Id);
            await RefreshTemplatesListAsync(restored.Id);
            _notifications.ShowSuccess("Template restored", $"\"{restored.Name}\" was restored as an editable Draft.");
        }, "Restoring template…", "Could not restore template.", _logger);
    }

    [RelayCommand]
    private async Task DeleteTemplateAsync()
    {
        if (!CanDelete || CurrentTemplate is null || !_loadedWorkspaceId.HasValue) return;

        var confirmed = await _dialogService.ConfirmAsync(
            "Delete inactive template?",
            $"Permanently delete \"{CurrentTemplate.Name}\"? This removes its sections, guidance, revisions, and any stored imported DOCX copy.",
            "Delete Permanently",
            "Cancel",
            isDestructive: true);
        if (!confirmed) return;

        var targetName = CurrentTemplate.Name;
        var targetId = CurrentTemplate.Id;
        await RunBusyAsync(async () =>
        {
            await _templateService.DeleteInactiveTemplateAsync(_loadedWorkspaceId.Value, targetId);
            await RefreshTemplatesListAsync(null);
            _notifications.Show("Template deleted", $"Deleted \"{targetName}\".");
        }, "Deleting template…", "Could not delete template.", _logger);
    }

    // Section outline manipulation
    [RelayCommand]
    private void AddChapter()
    {
        if (!IsEditable) return;

        var section = CreateEditableSection("New Chapter", null, SectionClassification.Chapter, 0, isNumbered: true);
        Sections.Add(section);
        SelectedSection = section;
        RecomputeDisplayNumbering();
        MarkDirty();
    }

    [RelayCommand]
    private void AddSubsection()
    {
        if (!IsEditable) return;

        if (SelectedSection is null)
        {
            AddChapter();
            return;
        }

        var parent = SelectedSection;
        if (parent.NestingLevel >= ResearchTemplateSection.MaxNestingDepth)
        {
            _notifications.ShowWarning("Maximum nesting depth reached", $"Sections can be nested up to {ResearchTemplateSection.MaxNestingDepth} levels deep.");
            return;
        }

        var child = CreateEditableSection(
            "New Subsection",
            parent.Id,
            SectionClassification.Custom,
            parent.NestingLevel + 1,
            isNumbered: true);

        var insertIndex = FindSubtreeEndIndex(Sections.IndexOf(parent)) + 1;
        Sections.Insert(insertIndex, child);
        SelectedSection = child;
        RecomputeDisplayNumbering();
        MarkDirty();
    }

    [RelayCommand]
    private void DuplicateSection()
    {
        if (!IsEditable || SelectedSection is null) return;

        var src = SelectedSection;
        var copy = CreateEditableSection(
            $"{src.Title} (Copy)",
            src.ParentSectionId,
            src.Classification,
            src.NestingLevel,
            src.IsNumbered);
        copy.IsOptional = src.IsOptional;
        copy.CustomNumberingPrefix = src.CustomNumberingPrefix;
        copy.Purpose = src.Purpose;
        copy.GuidanceDescription = src.GuidanceDescription;
        copy.RequiredTopics = src.RequiredTopics;
        copy.IncludeInformation = src.IncludeInformation;
        copy.AvoidInformation = src.AvoidInformation;
        copy.TargetWordCount = src.TargetWordCount;
        copy.MinWordCount = src.MinWordCount;
        copy.MaxWordCount = src.MaxWordCount;
        copy.WritingStyleOverride = src.WritingStyleOverride;
        copy.ExplanationDepthOverride = src.ExplanationDepthOverride;
        copy.RequireCitations = src.RequireCitations;
        copy.RequireAcademicSources = src.RequireAcademicSources;
        copy.RequireProjectEvidence = src.RequireProjectEvidence;
        copy.IncludeResearchStarterContext = src.IncludeResearchStarterContext;
        copy.DiagramOrTableExpectations = src.DiagramOrTableExpectations;
        copy.AdditionalInstructions = src.AdditionalInstructions;
        copy.LinkedObjectiveIds = [.. src.LinkedObjectiveIds];
        copy.LinkedQuestionIds = [.. src.LinkedQuestionIds];

        foreach (var f in src.CustomFields)
        {
            var fc = new EditableSectionCustomField
            {
                Name = f.Name,
                Description = f.Description,
                FieldType = f.FieldType,
                Value = f.Value,
                DefaultValue = f.DefaultValue,
                IsRequired = f.IsRequired,
                IncludeInAiContext = f.IncludeInAiContext,
                MappedStarterFieldId = f.MappedStarterFieldId,
                MappedStarterPropertyName = f.MappedStarterPropertyName,
                OverrideMappedValue = f.OverrideMappedValue
            };
            foreach (var o in f.Options) fc.Options.Add(o);
            fc.PropertyChanged += (_, _) => MarkDirty();
            copy.CustomFields.Add(fc);
        }

        var insertIndex = FindSubtreeEndIndex(Sections.IndexOf(src)) + 1;
        Sections.Insert(insertIndex, copy);
        SelectedSection = copy;
        RecomputeDisplayNumbering();
        MarkDirty();
    }

    [RelayCommand]
    private void DeleteSection()
    {
        if (!IsEditable || SelectedSection is null) return;

        var startIndex = Sections.IndexOf(SelectedSection);
        if (startIndex < 0) return;
        var endIndex = FindSubtreeEndIndex(startIndex);
        for (var i = endIndex; i >= startIndex; i--)
        {
            Sections.RemoveAt(i);
        }

        SelectedSection = Sections.Count > 0 ? Sections[Math.Min(startIndex, Sections.Count - 1)] : null;
        RecomputeDisplayNumbering();
        MarkDirty();
    }

    [RelayCommand]
    private void MoveSectionUp()
    {
        if (!IsEditable || SelectedSection is null) return;

        var idx = Sections.IndexOf(SelectedSection);
        if (idx <= 0) return;

        // Find previous sibling with the same parent
        var prevSiblingIdx = -1;
        for (var i = idx - 1; i >= 0; i--)
        {
            if (Sections[i].ParentSectionId == SelectedSection.ParentSectionId)
            {
                prevSiblingIdx = i;
                break;
            }
            if (Sections[i].NestingLevel < SelectedSection.NestingLevel)
            {
                break;
            }
        }

        if (prevSiblingIdx < 0) return;

        MoveSubtree(idx, prevSiblingIdx);
        RecomputeDisplayNumbering();
        MarkDirty();
    }

    [RelayCommand]
    private void MoveSectionDown()
    {
        if (!IsEditable || SelectedSection is null) return;

        var idx = Sections.IndexOf(SelectedSection);
        if (idx < 0) return;
        var subtreeEnd = FindSubtreeEndIndex(idx);
        var nextSiblingIdx = subtreeEnd + 1;
        if (nextSiblingIdx >= Sections.Count || Sections[nextSiblingIdx].ParentSectionId != SelectedSection.ParentSectionId)
        {
            return;
        }

        var nextEnd = FindSubtreeEndIndex(nextSiblingIdx);
        MoveSubtree(nextSiblingIdx, idx);
        SelectedSection = Sections.FirstOrDefault(s => s.Id == SelectedSection.Id);
        _ = nextEnd;
        RecomputeDisplayNumbering();
        MarkDirty();
    }

    [RelayCommand]
    private void IndentSection()
    {
        if (!IsEditable || SelectedSection is null) return;

        var idx = Sections.IndexOf(SelectedSection);
        if (idx <= 0) return;

        // Find previous sibling to become the new parent
        EditableTemplateSection? newParent = null;
        for (var i = idx - 1; i >= 0; i--)
        {
            if (Sections[i].ParentSectionId == SelectedSection.ParentSectionId)
            {
                newParent = Sections[i];
                break;
            }
            if (Sections[i].NestingLevel < SelectedSection.NestingLevel)
            {
                break;
            }
        }

        if (newParent is null) return;

        var subtreeEnd = FindSubtreeEndIndex(idx);
        var maxDepthInSubtree = Sections.Skip(idx).Take(subtreeEnd - idx + 1).Max(s => s.NestingLevel);
        if (maxDepthInSubtree + 1 > ResearchTemplateSection.MaxNestingDepth)
        {
            _notifications.ShowWarning("Cannot indent further", $"Maximum section nesting depth is {ResearchTemplateSection.MaxNestingDepth}.");
            return;
        }

        SelectedSection.ParentSectionId = newParent.Id;
        for (var i = idx; i <= subtreeEnd; i++)
        {
            Sections[i].NestingLevel += 1;
        }

        RecomputeDisplayNumbering();
        MarkDirty();
    }

    [RelayCommand]
    private void OutdentSection()
    {
        if (!IsEditable || SelectedSection is null || !SelectedSection.ParentSectionId.HasValue) return;

        var parent = Sections.FirstOrDefault(s => s.Id == SelectedSection.ParentSectionId.Value);
        if (parent is null) return;

        var idx = Sections.IndexOf(SelectedSection);
        var subtreeEnd = FindSubtreeEndIndex(idx);
        SelectedSection.ParentSectionId = parent.ParentSectionId;
        for (var i = idx; i <= subtreeEnd; i++)
        {
            Sections[i].NestingLevel = Math.Max(0, Sections[i].NestingLevel - 1);
        }

        RecomputeDisplayNumbering();
        MarkDirty();
    }

    // Section custom fields
    [RelayCommand]
    private void AddSectionCustomField()
    {
        if (!IsEditable || SelectedSection is null) return;

        if (string.IsNullOrWhiteSpace(NewFieldName))
        {
            ErrorMessage = "Enter a name for the section custom field.";
            return;
        }

        var normalized = ResearchCustomField.NormalizeFieldName(NewFieldName);
        if (SelectedSection.CustomFields.Any(f => ResearchCustomField.NormalizeFieldName(f.Name) == normalized))
        {
            ErrorMessage = $"A custom field named \"{NewFieldName.Trim()}\" already exists in this section.";
            return;
        }

        var options = CustomFieldValueValidator.ParseListItems(NewFieldOptionsCsv);
        if (NewFieldType is CustomFieldType.SingleChoice or CustomFieldType.MultipleChoice && options.Count == 0)
        {
            ErrorMessage = "Enter at least one comma-separated option for choice fields.";
            return;
        }

        ErrorMessage = null;
        var field = new EditableSectionCustomField
        {
            Name = NewFieldName.Trim(),
            Description = string.IsNullOrWhiteSpace(NewFieldDescription) ? null : NewFieldDescription.Trim(),
            FieldType = NewFieldType,
            IsRequired = NewFieldIsRequired,
            IncludeInAiContext = NewFieldIncludeInAi,
            MappedStarterFieldId = NewFieldMapping?.StarterFieldId,
            MappedStarterPropertyName = NewFieldMapping?.StarterPropertyName
        };
        foreach (var opt in options) field.Options.Add(opt);
        field.PropertyChanged += (_, _) => MarkDirty();
        SelectedSection.CustomFields.Add(field);

        NewFieldName = string.Empty;
        NewFieldDescription = string.Empty;
        NewFieldOptionsCsv = string.Empty;
        NewFieldIsRequired = false;
        NewFieldIncludeInAi = true;
        NewFieldMapping = StarterMappingChoices.FirstOrDefault();
        MarkDirty();
    }

    [RelayCommand]
    private void RemoveSectionCustomField(EditableSectionCustomField? field)
    {
        if (!IsEditable || SelectedSection is null || field is null) return;
        if (SelectedSection.CustomFields.Remove(field))
        {
            MarkDirty();
        }
    }

    [RelayCommand]
    private async Task RefreshSectionContextPreviewAsync()
    {
        if (!_loadedWorkspaceId.HasValue || SelectedSection is null || CurrentTemplate is null)
        {
            SectionContextPreviewText = "Select a section to inspect its local AI context preview.";
            return;
        }

        if (CurrentTemplate.Status != TemplateStatus.Active)
        {
            SectionContextPreviewText = "Activate this template (and save any pending edits) to generate the live active-template section context snapshot.";
            return;
        }

        try
        {
            var snapshot = await _contextService.BuildSectionContextAsync(_loadedWorkspaceId.Value, SelectedSection.Id);
            SectionContextPreviewText = snapshot is null
                ? "Save your changes first so the selected section exists in the active template."
                : _contextService.FormatAsReadableText(snapshot);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to build section context preview.");
            SectionContextPreviewText = $"Unable to generate context preview: {ex.Message}";
        }
    }

    [RelayCommand]
    private void CopySectionContext()
    {
        if (string.IsNullOrWhiteSpace(SectionContextPreviewText)) return;
        Clipboard.SetText(SectionContextPreviewText);
        _notifications.ShowSuccess("Copied", "Section context preview copied to clipboard.");
    }

    private async Task LoadForActiveWorkspaceAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null)
        {
            _loadedWorkspaceId = null;
            HasWorkspace = false;
            IsWorkspaceArchived = false;
            WorkspaceTitle = string.Empty;
            CurrentTemplate = null;
            Templates.Clear();
            Sections.Clear();
            Revisions.Clear();
            AvailableObjectives.Clear();
            StarterMappingChoices.Clear();
            IsImportReviewOpen = false;
            return;
        }

        _loadedWorkspaceId = active.Id;
        HasWorkspace = true;
        WorkspaceTitle = active.Name;
        IsWorkspaceArchived = false;
        IsImportReviewOpen = false;

        await RunBusyAsync(async () =>
        {
            var workspace = await _workspaceService.GetByIdAsync(active.Id);
            if (workspace is null)
            {
                _loadedWorkspaceId = null;
                HasWorkspace = false;
                IsWorkspaceArchived = false;
                WorkspaceTitle = string.Empty;
                CurrentTemplate = null;
                Templates.Clear();
                Sections.Clear();
                Revisions.Clear();
                return;
            }

            WorkspaceTitle = workspace.Title;
            IsWorkspaceArchived = workspace.Status == WorkspaceStatus.Archived;

            await LoadStarterMetadataAsync(active.Id);
            await RefreshTemplatesListAsync(null);
        }, "Loading research templates…", "Could not load research templates.", _logger);
    }

    private async Task LoadStarterMetadataAsync(Guid workspaceId)
    {
        AvailableObjectives.Clear();
        StarterMappingChoices.Clear();
        StarterMappingChoices.Add(new StarterMappingChoice("None (Section-local value)", null, null));
        StarterMappingChoices.Add(new StarterMappingChoice("Starter: Project Title", null, "ProjectTitle"));
        StarterMappingChoices.Add(new StarterMappingChoice("Starter: Project Description", null, "ProjectDescription"));
        StarterMappingChoices.Add(new StarterMappingChoice("Starter: Problem Description", null, "ProblemDescription"));
        StarterMappingChoices.Add(new StarterMappingChoice("Starter: Proposed Solution", null, "ProposedSolution"));
        StarterMappingChoices.Add(new StarterMappingChoice("Starter: Research Aim", null, "ResearchAim"));
        StarterMappingChoices.Add(new StarterMappingChoice("Starter: Scope", null, "Scope"));
        StarterMappingChoices.Add(new StarterMappingChoice("Starter: Limitations", null, "Limitations"));
        StarterMappingChoices.Add(new StarterMappingChoice("Starter: Expected Outcomes", null, "ExpectedOutcomes"));
        StarterMappingChoices.Add(new StarterMappingChoice("Starter: Target Users", null, "TargetUsers"));

        try
        {
            var starter = await _starterService.GetForWorkspaceAsync(workspaceId);
            if (starter is not null)
            {
                IsWorkspaceArchived = starter.IsWorkspaceArchived;

                foreach (var obj in starter.Objectives)
                {
                    var link = new SelectableObjectiveLink { ObjectiveId = obj.Id, Statement = obj.Statement };
                    link.PropertyChanged += (_, args) =>
                    {
                        if (_isLoading || args.PropertyName != nameof(SelectableObjectiveLink.IsLinked) || SelectedSection is null)
                        {
                            return;
                        }

                        if (link.IsLinked)
                        {
                            if (!SelectedSection.LinkedObjectiveIds.Contains(link.ObjectiveId))
                            {
                                SelectedSection.LinkedObjectiveIds.Add(link.ObjectiveId);
                                MarkDirty();
                            }
                        }
                        else if (SelectedSection.LinkedObjectiveIds.Remove(link.ObjectiveId))
                        {
                            MarkDirty();
                        }
                    };
                    AvailableObjectives.Add(link);
                }

                foreach (var cf in starter.CustomFields.Where(f => f.Status == CustomFieldStatus.Active))
                {
                    StarterMappingChoices.Add(new StarterMappingChoice($"Starter Field: {cf.Name}", cf.Id, cf.Name));
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not load Research Starter metadata for template linking.");
        }

        NewFieldMapping = StarterMappingChoices.FirstOrDefault();
    }

    private async Task RefreshTemplatesListAsync(Guid? selectTemplateId)
    {
        if (!_loadedWorkspaceId.HasValue) return;

        var list = await _templateService.ListForWorkspaceAsync(_loadedWorkspaceId.Value);
        _isLoading = true;
        try
        {
            Templates.Clear();
            foreach (var item in list) Templates.Add(item);

            var targetSummary = selectTemplateId.HasValue
                ? Templates.FirstOrDefault(t => t.Id == selectTemplateId.Value)
                : Templates.FirstOrDefault(t => t.Status == TemplateStatus.Active) ?? Templates.FirstOrDefault();

            SelectedTemplateSummary = targetSummary;
            if (targetSummary is null)
            {
                CurrentTemplate = null;
                Sections.Clear();
                Revisions.Clear();
                SelectedSection = null;
                HasUnsavedChanges = false;
                SaveStatusText = "No template configured yet.";
                return;
            }
        }
        finally
        {
            _isLoading = false;
        }

        if (SelectedTemplateSummary is not null)
        {
            await LoadTemplateByIdAsync(SelectedTemplateSummary.Id);
        }
    }

    private async Task RefreshSummariesOnlyAsync(Guid selectedId)
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var list = await _templateService.ListForWorkspaceAsync(_loadedWorkspaceId.Value);
        _isLoading = true;
        try
        {
            Templates.Clear();
            foreach (var item in list) Templates.Add(item);
            SelectedTemplateSummary = Templates.FirstOrDefault(t => t.Id == selectedId);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async Task LoadTemplateByIdAsync(Guid templateId)
    {
        if (!_loadedWorkspaceId.HasValue) return;

        var dto = await _templateService.GetByIdAsync(_loadedWorkspaceId.Value, templateId);
        if (dto is not null)
        {
            ApplyTemplateDto(dto);
        }
    }

    private void ApplyTemplateDto(ResearchTemplateDto dto)
    {
        ApproveCurrentFormattingRequirements = false;
        CurrentFormattingRequirements.Clear();
        foreach (var requirement in dto.Formatting.Requirements) CurrentFormattingRequirements.Add(requirement);
        var prev = _isLoading;
        _isLoading = true;
        try
        {
            CurrentTemplate = dto;
            _concurrencyVersion = dto.ConcurrencyVersion;
            IsWorkspaceArchived = dto.IsWorkspaceArchived;
            TemplateName = dto.Name;
            TemplateDescription = dto.Description;

            var f = dto.Formatting;
            FontFamily = f.FontFamily;
            BodyFontSizePt = f.BodyFontSizePt;
            Heading1FontSizePt = f.Heading1FontSizePt;
            Heading2FontSizePt = f.Heading2FontSizePt;
            Heading3FontSizePt = f.Heading3FontSizePt;
            LineSpacing = f.LineSpacing;
            ParagraphSpacingAfterPt = f.ParagraphSpacingAfterPt;
            TextAlignment = f.TextAlignment;
            PageSize = f.PageSize;
            PageOrientation = f.PageOrientation;
            MarginTopCm = f.MarginTopCm;
            MarginBottomCm = f.MarginBottomCm;
            MarginLeftCm = f.MarginLeftCm;
            MarginRightCm = f.MarginRightCm;
            EnableChapterNumbering = f.EnableChapterNumbering;
            EnableSectionNumbering = f.EnableSectionNumbering;
            CitationStyle = f.CitationStyle;
            NumberFiguresByChapter = f.NumberFiguresByChapter;
            NumberTablesByChapter = f.NumberTablesByChapter;

            var previouslySelectedId = SelectedSection?.Id;
            Sections.Clear();
            foreach (var s in dto.Sections)
            {
                var item = new EditableTemplateSection
                {
                    Id = s.Id,
                    ParentSectionId = s.ParentSectionId,
                    Title = s.Title,
                    DisplayNumber = s.DisplayNumber,
                    DisplayTitle = s.DisplayTitle,
                    Classification = s.Classification,
                    NestingLevel = s.NestingLevel,
                    IsOptional = s.IsOptional,
                    IsNumbered = s.IsNumbered,
                    CustomNumberingPrefix = s.CustomNumberingPrefix,
                    Purpose = s.Guidance.Purpose,
                    GuidanceDescription = s.Guidance.Description,
                    RequiredTopics = s.Guidance.RequiredTopics,
                    IncludeInformation = s.Guidance.IncludeInformation,
                    AvoidInformation = s.Guidance.AvoidInformation,
                    TargetWordCount = s.Guidance.TargetWordCount,
                    MinWordCount = s.Guidance.MinWordCount,
                    MaxWordCount = s.Guidance.MaxWordCount,
                    WritingStyleOverride = s.Guidance.WritingStyleOverride,
                    ExplanationDepthOverride = s.Guidance.ExplanationDepthOverride,
                    RequireCitations = s.Guidance.RequireCitations,
                    RequireAcademicSources = s.Guidance.RequireAcademicSources,
                    RequireProjectEvidence = s.Guidance.RequireProjectEvidence,
                    IncludeResearchStarterContext = s.Guidance.IncludeResearchStarterContext,
                    DiagramOrTableExpectations = s.Guidance.DiagramOrTableExpectations,
                    AdditionalInstructions = s.Guidance.AdditionalInstructions,
                    LinkedObjectiveIds = [.. s.Guidance.LinkedObjectiveIds],
                    LinkedQuestionIds = [.. s.Guidance.LinkedQuestionIds]
                };

                foreach (var cf in s.CustomFields)
                {
                    var field = new EditableSectionCustomField
                    {
                        Id = cf.Id,
                        Name = cf.Name,
                        Description = cf.Description,
                        FieldType = cf.FieldType,
                        Value = cf.SerializedValue,
                        DefaultValue = cf.DefaultValue,
                        IsRequired = cf.IsRequired,
                        IncludeInAiContext = cf.IncludeInAiContext,
                        MappedStarterFieldId = cf.MappedStarterFieldId,
                        MappedStarterPropertyName = cf.MappedStarterPropertyName,
                        OverrideMappedValue = cf.OverrideMappedValue
                    };
                    foreach (var opt in cf.Options) field.Options.Add(opt.Label);
                    field.PropertyChanged += (_, _) => MarkDirty();
                    item.CustomFields.Add(field);
                }

                item.PropertyChanged += OnSectionItemPropertyChanged;
                Sections.Add(item);
            }

            Revisions.Clear();
            foreach (var r in dto.Revisions) Revisions.Add(r);

            SelectedSection = (previouslySelectedId.HasValue ? Sections.FirstOrDefault(s => s.Id == previouslySelectedId.Value) : null)
                ?? Sections.FirstOrDefault();

            HasUnsavedChanges = false;
            SaveStatusText = $"Rev {dto.Revision} · Saved {dto.UpdatedUtc.ToLocalTime():HH:mm:ss} · {dto.Sections.Count} sections";
            ErrorMessage = null;
        }
        finally
        {
            _isLoading = prev;
        }

        SyncObjectiveCheckboxesForSelectedSection();
    }

    private void OnSectionItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_isLoading) return;
        if (e.PropertyName is nameof(EditableTemplateSection.DisplayNumber) or nameof(EditableTemplateSection.DisplayTitle))
        {
            return;
        }

        if (e.PropertyName is nameof(EditableTemplateSection.Title)
            or nameof(EditableTemplateSection.IsNumbered)
            or nameof(EditableTemplateSection.Classification)
            or nameof(EditableTemplateSection.CustomNumberingPrefix))
        {
            RecomputeDisplayNumbering();
        }

        MarkDirty();
    }

    private void SyncObjectiveCheckboxesForSelectedSection()
    {
        var prev = _isLoading;
        _isLoading = true;
        try
        {
            var linked = SelectedSection?.LinkedObjectiveIds ?? [];
            foreach (var obj in AvailableObjectives)
            {
                obj.IsLinked = linked.Contains(obj.ObjectiveId);
            }
        }
        finally
        {
            _isLoading = prev;
        }
    }

    private SaveResearchTemplateRequest BuildSaveRequest(string summary)
    {
        var formatting = new TemplateFormattingDto(
            FontFamily, BodyFontSizePt, Heading1FontSizePt, Heading2FontSizePt, Heading3FontSizePt,
            LineSpacing, ParagraphSpacingAfterPt, TextAlignment, PageSize, PageOrientation,
            MarginTopCm, MarginBottomCm, MarginLeftCm, MarginRightCm,
            EnableChapterNumbering, EnableSectionNumbering, CitationStyle,
            NumberFiguresByChapter, NumberTablesByChapter)
            { Requirements = CurrentTemplate?.Formatting.Requirements ?? [] };
        formatting = formatting with { Requirements = formatting.Requirements.Select(requirement =>
        {
            var property = typeof(TemplateFormattingDto).GetProperty(requirement.Field);
            var value = property?.GetValue(formatting);
            var text = value is IFormattable number ? number.ToString(null, System.Globalization.CultureInfo.InvariantCulture) : value?.ToString();
            var previous = CurrentTemplate is null ? null : property?.GetValue(CurrentTemplate.Formatting);
            var changed = value is not null && !Equals(value, previous);
            return text is not null && (changed || ApproveCurrentFormattingRequirements)
                ? requirement with { Value = text, Origin = FormattingRequirementOrigin.ResearcherEdited, ResearcherApproved = true }
                : requirement;
        }).ToArray() };

        var sections = Sections.Select((s, idx) => new TemplateSectionDto(
            s.Id,
            s.ParentSectionId,
            s.Title,
            s.DisplayNumber,
            s.DisplayTitle,
            s.Classification,
            idx,
            s.NestingLevel,
            s.IsOptional,
            s.IsNumbered,
            s.CustomNumberingPrefix,
            new SectionGuidanceDto(
                s.Purpose, s.GuidanceDescription, s.RequiredTopics, s.IncludeInformation, s.AvoidInformation,
                s.TargetWordCount, s.MinWordCount, s.MaxWordCount,
                s.WritingStyleOverride, s.ExplanationDepthOverride,
                s.RequireCitations, s.RequireAcademicSources, s.RequireProjectEvidence, s.IncludeResearchStarterContext,
                s.DiagramOrTableExpectations, s.AdditionalInstructions,
                [.. s.LinkedObjectiveIds], [.. s.LinkedQuestionIds]),
            s.CustomFields.Select((f, fIdx) => new SectionCustomFieldDto(
                f.Id, f.Name, f.Description, f.FieldType, f.Value, f.DefaultValue,
                f.IsRequired, f.IncludeInAiContext, fIdx, CustomFieldStatus.Active,
                f.MappedStarterFieldId, f.MappedStarterPropertyName, f.OverrideMappedValue,
                f.Options.Select((label, oIdx) => new SectionCustomFieldOptionDto(Guid.NewGuid(), label, oIdx)).ToList())).ToList())).ToList();

        return new SaveResearchTemplateRequest(
            TemplateName,
            TemplateDescription,
            _concurrencyVersion,
            summary,
            formatting,
            sections);
    }

    private EditableTemplateSection CreateEditableSection(
        string title,
        Guid? parentId,
        SectionClassification classification,
        int nestingLevel,
        bool isNumbered)
    {
        var section = new EditableTemplateSection
        {
            Title = title,
            DisplayTitle = title,
            ParentSectionId = parentId,
            Classification = classification,
            NestingLevel = nestingLevel,
            IsNumbered = isNumbered
        };
        section.PropertyChanged += OnSectionItemPropertyChanged;
        return section;
    }

    private int FindSubtreeEndIndex(int startIndex)
    {
        if (startIndex < 0 || startIndex >= Sections.Count) return startIndex;
        var baseLevel = Sections[startIndex].NestingLevel;
        var end = startIndex;
        for (var i = startIndex + 1; i < Sections.Count; i++)
        {
            if (Sections[i].NestingLevel <= baseLevel) break;
            end = i;
        }
        return end;
    }

    private void MoveSubtree(int sourceStart, int targetIndex)
    {
        var sourceEnd = FindSubtreeEndIndex(sourceStart);
        var count = sourceEnd - sourceStart + 1;
        var block = Sections.Skip(sourceStart).Take(count).ToList();

        for (var i = sourceEnd; i >= sourceStart; i--)
        {
            Sections.RemoveAt(i);
        }

        var adjustedTarget = targetIndex > sourceStart ? targetIndex - count : targetIndex;
        adjustedTarget = Math.Clamp(adjustedTarget, 0, Sections.Count);
        for (var i = 0; i < block.Count; i++)
        {
            Sections.Insert(adjustedTarget + i, block[i]);
        }
    }

    private void RecomputeDisplayNumbering()
    {
        if (Sections.Count == 0) return;

        var tempEntities = Sections.Select((s, idx) => new ResearchTemplateSection
        {
            Id = s.Id,
            ParentSectionId = s.ParentSectionId,
            Title = s.Title,
            Classification = s.Classification,
            DisplayOrder = idx,
            NestingLevel = s.NestingLevel,
            IsNumbered = s.IsNumbered,
            CustomNumberingPrefix = s.CustomNumberingPrefix
        }).ToList();

        var computed = TemplateHierarchyEngine.ComputeDisplayNumbering(
            tempEntities,
            new TemplateFormattingOptions
            {
                EnableChapterNumbering = EnableChapterNumbering,
                EnableSectionNumbering = EnableSectionNumbering
            });

        var prev = _isLoading;
        _isLoading = true;
        try
        {
            foreach (var s in Sections)
            {
                if (computed.TryGetValue(s.Id, out var pair))
                {
                    s.DisplayNumber = pair.DisplayNumber;
                    s.DisplayTitle = pair.DisplayTitle;
                }
            }
        }
        finally
        {
            _isLoading = prev;
        }
    }

    private void UpdateImportCounts()
    {
        ImportDetectedHeadingCount = ImportCandidates.Count(c => c.IsSelected);
        ImportDetectedChapterCount = ImportCandidates.Count(c => c.IsSelected && c.Level == 0);

        var stack = new Stack<(EditableImportCandidate Node, string Prefix)>();
        var chapterCounter = 0;
        var childCounters = new Dictionary<Guid, int>();

        foreach (var c in ImportCandidates)
        {
            if (!c.IsSelected)
            {
                c.PreviewNumber = "—";
                c.ParentPreviewTitle = "Excluded";
                continue;
            }

            while (stack.Count > 0 && stack.Peek().Node.Level >= c.Level)
            {
                stack.Pop();
            }

            if (stack.Count == 0)
            {
                c.ParentTempId = null;
                c.ParentPreviewTitle = "Top level";
                if (c.Classification is SectionClassification.PreliminaryPage or SectionClassification.References or SectionClassification.Appendix)
                {
                    c.PreviewNumber = "—";
                }
                else
                {
                    chapterCounter++;
                    c.PreviewNumber = chapterCounter.ToString();
                }
            }
            else
            {
                var parent = stack.Peek();
                c.ParentTempId = parent.Node.TempId;
                c.ParentPreviewTitle = string.IsNullOrWhiteSpace(parent.Prefix) || parent.Prefix == "—"
                    ? parent.Node.Title
                    : $"{parent.Prefix} {parent.Node.Title}";
                var next = childCounters.GetValueOrDefault(parent.Node.TempId) + 1;
                childCounters[parent.Node.TempId] = next;
                c.PreviewNumber = string.IsNullOrWhiteSpace(parent.Prefix) || parent.Prefix == "—"
                    ? next.ToString()
                    : $"{parent.Prefix}.{next}";
            }

            stack.Push((c, c.PreviewNumber));
        }
    }

    private void MarkDirty()
    {
        if (_isLoading || !IsEditable) return;
        HasUnsavedChanges = true;
        SaveStatusText = "Unsaved template changes…";
    }

    private void OnWorkspaceContextChanged(object? sender, EventArgs e)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        dispatcher?.BeginInvoke(async () => await LoadForActiveWorkspaceAsync());
    }
}
