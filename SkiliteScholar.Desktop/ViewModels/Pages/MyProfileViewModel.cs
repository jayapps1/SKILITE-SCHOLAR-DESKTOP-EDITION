using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.Auth;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed record AcademicLevelOption(AcademicLevel? Value, string Label);

public sealed partial class MyProfileViewModel : PageViewModel
{
    private readonly IUserProfileService _profileService;
    private readonly INavigationService _navigationService;
    private readonly INotificationService _notifications;
    private readonly ILogger<MyProfileViewModel> _logger;

    private ResearcherProfileDto? _loaded;

    public MyProfileViewModel(
        IUserProfileService profileService,
        INavigationService navigationService,
        INotificationService notifications,
        ILogger<MyProfileViewModel> logger)
        : base(AppRoutes.MyProfile)
    {
        _profileService = profileService;
        _navigationService = navigationService;
        _notifications = notifications;
        _logger = logger;

        AcademicLevels =
        [
            new(null, "Not specified"),
            new(AcademicLevel.Level100, "Level 100"),
            new(AcademicLevel.Level200, "Level 200"),
            new(AcademicLevel.Level300, "Level 300"),
            new(AcademicLevel.Level400, "Level 400"),
            new(AcademicLevel.Level500, "Level 500"),
            new(AcademicLevel.Level600, "Level 600"),
            new(AcademicLevel.Postgraduate, "Postgraduate"),
            new(AcademicLevel.Other, "Other")
        ];
    }

    public IReadOnlyList<AcademicLevelOption> AcademicLevels { get; }

    [ObservableProperty]
    public partial string NormalizedPhoneNumber { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? FullName { get; set; }

    [ObservableProperty]
    public partial string? Email { get; set; }

    [ObservableProperty]
    public partial BitmapImage? AvatarImage { get; set; }

    [ObservableProperty]
    public partial bool HasAvatar { get; set; }

    [ObservableProperty]
    public partial string Initials { get; set; } = "RS";

    [ObservableProperty]
    public partial string? Institution { get; set; }

    [ObservableProperty]
    public partial string? Faculty { get; set; }

    [ObservableProperty]
    public partial string? Department { get; set; }

    [ObservableProperty]
    public partial string? ProgrammeOfStudy { get; set; }

    [ObservableProperty]
    public partial AcademicLevelOption? SelectedAcademicLevel { get; set; }

    [ObservableProperty]
    public partial string? StudentIndexNumber { get; set; }

    [ObservableProperty]
    public partial string? AcademicYear { get; set; }

    [ObservableProperty]
    public partial string? Semester { get; set; }

    [ObservableProperty]
    public partial string? SupervisorName { get; set; }

    [ObservableProperty]
    public partial string? ResearchInterests { get; set; }

    [ObservableProperty]
    public partial int CompletionPercent { get; set; }

    protected override Task OnNavigatedToAsync() => LoadAsync();

    [RelayCommand]
    private async Task SaveAsync()
    {
        var ok = await RunBusyAsync(async () =>
        {
            var updated = await _profileService.UpdateCurrentProfileAsync(new UpdateProfileRequest(
                FullName,
                Email,
                Institution,
                Faculty,
                Department,
                ProgrammeOfStudy,
                SelectedAcademicLevel?.Value,
                StudentIndexNumber,
                AcademicYear,
                Semester,
                SupervisorName,
                ResearchInterests));

            ApplyDto(updated);
        }, "Saving profile…", "Profile could not be saved. Check your entries and try again.", _logger);

        if (ok)
        {
            _notifications.ShowSuccess("Profile saved", "Your academic profile has been updated.");
        }
    }

    [RelayCommand]
    private void CancelChanges()
    {
        if (_loaded is not null)
        {
            ApplyDto(_loaded);
            ErrorMessage = null;
            _notifications.Show("Changes discarded", "Reverted to your last saved profile.");
        }
    }

    [RelayCommand]
    private async Task UploadAvatarAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose Profile Picture",
            Filter = "Images (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        AvatarUploadResult? result = null;
        await RunBusyAsync(async () =>
        {
            result = await _profileService.UploadAvatarAsync(dialog.FileName);
        }, "Uploading profile picture…", "Could not upload profile picture.", _logger);

        if (result is null)
        {
            return;
        }

        if (!result.Succeeded)
        {
            _notifications.ShowWarning("Invalid image", result.ErrorMessage ?? string.Empty);
            return;
        }

        await LoadAsync();
        _notifications.ShowSuccess("Profile picture updated", "Your picture is stored inside your local profile directory.");
    }

    [RelayCommand]
    private async Task RemoveAvatarAsync()
    {
        await RunBusyAsync(() => _profileService.RemoveAvatarAsync(),
            "Removing profile picture…", "Could not remove profile picture.", _logger);
        await LoadAsync();
    }

    [RelayCommand]
    private void OpenAccountSecurity() => _navigationService.NavigateTo(AppRoutes.AccountSecurity);

    private async Task LoadAsync()
    {
        await RunBusyAsync(async () =>
        {
            var dto = await _profileService.GetCurrentProfileAsync();
            ApplyDto(dto);
        }, "Loading profile…", "Profile could not be loaded.", _logger);
    }

    private void ApplyDto(ResearcherProfileDto dto)
    {
        _loaded = dto;
        NormalizedPhoneNumber = dto.NormalizedPhoneNumber;
        FullName = dto.FullName;
        Email = dto.Email;
        Institution = dto.Institution;
        Faculty = dto.Faculty;
        Department = dto.Department;
        ProgrammeOfStudy = dto.ProgrammeOfStudy;
        SelectedAcademicLevel = AcademicLevels.FirstOrDefault(l => l.Value == dto.AcademicLevel) ?? AcademicLevels[0];
        StudentIndexNumber = dto.StudentIndexNumber;
        AcademicYear = dto.AcademicYear;
        Semester = dto.Semester;
        SupervisorName = dto.SupervisorName;
        ResearchInterests = dto.ResearchInterests;
        CompletionPercent = dto.CompletionPercent;

        Initials = string.IsNullOrWhiteSpace(dto.FullName)
            ? "RS"
            : string.Concat(dto.FullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpperInvariant(p[0])));

        if (!string.IsNullOrWhiteSpace(dto.AvatarFilePath) && System.IO.File.Exists(dto.AvatarFilePath))
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(dto.AvatarFilePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            AvatarImage = bmp;
            HasAvatar = true;
        }
        else
        {
            AvatarImage = null;
            HasAvatar = false;
        }
    }
}
