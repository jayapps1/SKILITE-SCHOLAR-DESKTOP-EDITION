using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Desktop.ViewModels;
using SkiliteScholar.Desktop.ViewModels.Auth;
using SkiliteScholar.Desktop.ViewModels.Pages;
using SkiliteScholar.Desktop.ViewModels.Shell;
using SkiliteScholar.Desktop.Views;
using SkiliteScholar.Desktop.Views.Pages;
using SkiliteScholar.Infrastructure;

namespace SkiliteScholar.Desktop.Hosting;

/// <summary>
/// Composition root: builds the generic host and registers every service, view and view model.
/// </summary>
internal static class AppHost
{
    public static IHost Build(IApplicationPaths paths, Serilog.ILogger logger, string[] args)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ApplicationName = "SkiliteScholar.Desktop",
            ContentRootPath = AppContext.BaseDirectory,
            // No appsettings/environment/console defaults are needed for a local desktop application.
            DisableDefaults = true
        });

        builder.Logging.ClearProviders();
        builder.Logging.AddSerilog(logger, dispose: false);

        builder.Services.Configure<ConsoleLifetimeOptions>(options => options.SuppressStatusMessages = true);
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        }));

        builder.Services.AddInfrastructure(paths);
        builder.Services.AddPresentation();

        return builder.Build();
    }

    public static ILoggerFactory CreateBootstrapLoggerFactory(Serilog.ILogger logger) => new SerilogLoggerFactory(logger);

    private static IServiceCollection AddPresentation(this IServiceCollection services)
    {
        // Application state and startup
        services.AddSingleton(ApplicationInfoFactory.Create());
        services.AddSingleton<StartupState>();
        services.AddSingleton<StartupCoordinator>();
        services.AddSingleton<IWorkspaceContext, WorkspaceContext>();

        // Presentation services
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<INotificationService, NotificationService>();
        services.AddSingleton<IDialogService, DialogService>();

        // Authentication window & Shell (transient so logout/account-switch starts with clean state)
        services.AddTransient<AuthWindowViewModel>();
        services.AddTransient<AuthWindow>();
        services.AddTransient<ShellViewModel>();
        services.AddTransient<MainWindow>();

        // Pages (transient: each navigation gets a fresh view and view model)
        services.AddPage<DashboardView, DashboardViewModel>(AppRoutes.Dashboard);
        services.AddPage<WorkspacesView, WorkspacesViewModel>(AppRoutes.Workspaces);
        services.AddPage<ResearchStarterView, ResearchStarterViewModel>(AppRoutes.ResearchStarter);
        services.AddPage<ResearchTemplatesView, ResearchTemplatesViewModel>(AppRoutes.ResearchTemplates);
        services.AddPage<SourcesEvidenceView, SourcesEvidenceViewModel>(AppRoutes.SourcesEvidence);
        services.AddPage<AiAssistantView, AiAssistantViewModel>(AppRoutes.AiAssistant);
        services.AddPage<ResearchWriterView, ResearchWriterViewModel>(AppRoutes.ResearchWriter);
        services.AddSingleton<VisualSectionSelection>();
        services.AddPage<DiagramStudioView, DiagramStudioViewModel>(AppRoutes.DiagramStudio);
        services.AddPage<LiteratureMatrixView, LiteratureMatrixViewModel>(AppRoutes.LiteratureMatrix);
        services.AddPage<QuestionnairesDataView, QuestionnairesDataViewModel>(AppRoutes.QuestionnairesData);
        services.AddPage<ResearchAnalysisView, ResearchAnalysisViewModel>(AppRoutes.ResearchAnalysis);
        services.AddPage<ReferencesCitationsView, ReferencesCitationsViewModel>(AppRoutes.ReferencesCitations);
        services.AddPage<ExportDocumentsView, ExportDocumentsViewModel>(AppRoutes.ExportDocuments);
        services.AddPage<SettingsView, SettingsViewModel>(AppRoutes.Settings);
        services.AddPage<AiProvidersView, AiProvidersViewModel>(AppRoutes.AiProviders);
        services.AddPage<PlansBillingView, PlansBillingViewModel>(AppRoutes.PlansBilling);
        services.AddPage<HelpAboutView, HelpAboutViewModel>(AppRoutes.HelpAbout);
        services.AddPage<MyProfileView, MyProfileViewModel>(AppRoutes.MyProfile);
        services.AddPage<AccountSecurityView, AccountSecurityViewModel>(AppRoutes.AccountSecurity);
        services.AddPage<WorkspaceOverviewView, WorkspaceOverviewViewModel>(AppRoutes.WorkspaceOverview);

        return services;
    }

    private static void AddPage<TView, TViewModel>(this IServiceCollection services, string routeKey)
        where TView : FrameworkElement
        where TViewModel : PageViewModel
    {
        services.AddTransient<TView>();
        services.AddTransient<TViewModel>();
        services.AddSingleton(new PageRegistration(routeKey, typeof(TView), typeof(TViewModel)));
    }
}
