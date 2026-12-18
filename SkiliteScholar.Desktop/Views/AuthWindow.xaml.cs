using System.Windows;
using SkiliteScholar.Desktop.ViewModels.Auth;

namespace SkiliteScholar.Desktop.Views;

public partial class AuthWindow : Window
{
    private readonly AuthWindowViewModel _viewModel;
    private bool _initialized;

    public AuthWindow(AuthWindowViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        Loaded += OnLoaded;
        Closed += (_, _) => _viewModel.Dispose();
    }

    public bool Authenticated { get; private set; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        _viewModel.AuthenticationSucceeded += OnAuthenticationSucceeded;
        await _viewModel.InitializeAsync();
    }

    private void OnAuthenticationSucceeded(object? sender, EventArgs e)
    {
        Authenticated = true;
        _viewModel.AuthenticationSucceeded -= OnAuthenticationSucceeded;
        Close();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
