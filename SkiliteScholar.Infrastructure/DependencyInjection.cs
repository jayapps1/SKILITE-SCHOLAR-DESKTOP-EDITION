using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Abstractions.Persistence;
using SkiliteScholar.Application.Abstractions.Platform;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Application.Dashboard;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.Settings;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Infrastructure.Diagrams;
using SkiliteScholar.Infrastructure.Export;
using SkiliteScholar.Infrastructure.Literature;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Infrastructure.AI;
using SkiliteScholar.Infrastructure.AI.Adapters;
using SkiliteScholar.Infrastructure.Analysis;
using SkiliteScholar.Infrastructure.Assistant;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Cloud;
using SkiliteScholar.Infrastructure.Dashboard;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Platform;
using SkiliteScholar.Infrastructure.Questionnaires;
using SkiliteScholar.Infrastructure.ResearchStarter;
using SkiliteScholar.Infrastructure.Retrieval;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Templates;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Infrastructure.Writer;

namespace SkiliteScholar.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Registers persistence, local storage, settings and platform services.
    /// </summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IApplicationPaths paths)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(paths);

        services.AddSingleton(paths);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<SkiliteScholar.Application.Workspaces.IWorkspaceContext, SkiliteScholar.Application.Workspaces.WorkspaceContext>();

        // A factory gives every operation its own short-lived DbContext.
        services.AddDbContextFactory<ScholarDbContext>(options =>
            ScholarDatabase.Configure(options, paths.DatabaseFilePath));

        services.AddSingleton<IApplicationDirectoryInitializer, ApplicationDirectoryInitializer>();
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<IMemoryCacheService, MemoryCacheService>();
        services.AddSingleton<IDiskCacheService, DiskCacheService>();
        services.AddSingleton<ICacheCleanupService, CacheCleanupService>();
        services.AddHostedService<BackgroundCacheCleanupHostedService>();
        services.AddSingleton<IStorageStatusService, StorageStatusService>();
        services.AddSingleton<IDashboardService, DashboardService>();
        services.AddSingleton<IFolderLauncher, FolderLauncher>();

        // Phase 1B: Passwordless authentication, security, sessions, locking & academic profiles
        services.AddSingleton<ICurrentUserContext, CurrentUserContext>();
        services.AddSingleton<IFeatureAccessPolicy, FeatureAccessPolicy>();
        services.AddSingleton<IGuestWorkspaceTransferService, GuestWorkspaceTransferService>();
        services.AddSingleton<IPhoneNumberNormalizer, PhoneNumberNormalizer>();
        services.AddSingleton<ITotpService, TotpService>();
        services.AddSingleton<IRecoveryCodeService, RecoveryCodeService>();
        services.AddSingleton<ISecureCredentialStore>(sp =>
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("Skilite Scholar Desktop Edition requires Windows DPAPI credential storage.");
            }

            return new DpapiCredentialStore(sp.GetRequiredService<IApplicationPaths>());
        });
        services.AddSingleton<IAiCredentialService, AiCredentialService>();
        services.AddSingleton<ITotpEnrollmentService, TotpEnrollmentService>();
        services.AddSingleton<IAuthenticationAuditService, AuthenticationAuditService>();
        services.AddSingleton<ISessionService, SessionService>();
        services.AddSingleton<IResearcherPreferencesService, ResearcherPreferencesService>();
        services.AddSingleton<IUserProfileService, UserProfileService>();
        services.AddSingleton<IAuthenticationService, AuthenticationService>();
        services.AddSingleton<IAccountLockService, AccountLockService>();

        // Phase 2: Researcher-owned workspace management & storage
        services.AddSingleton<IWorkspaceStorageService, WorkspaceStorageService>();
        services.AddSingleton<IWorkspaceService, WorkspaceService>();

        // Phase 3: Research Starter, dynamic custom fields & local context snapshot
        services.AddSingleton<IResearchStarterService, ResearchStarterService>();
        services.AddSingleton<IResearchContextChanges, ResearchContextChanges>();
        services.AddSingleton<ResearchAlignmentService>();
        services.AddSingleton<IResearchAlignmentService>(sp => sp.GetRequiredService<ResearchAlignmentService>());
        services.AddSingleton<IResearchComponentSynchronizationService>(sp => sp.GetRequiredService<ResearchAlignmentService>());
        services.AddSingleton<IResearchEvidenceLifecycleService, ResearchEvidenceLifecycleService>();
        services.AddSingleton<IResearchStarterContextService, ResearchStarterContextService>();

        // Phase 4 + PDF Extension: Dynamic Research Template Engine, Open XML DOCX & PDF Template Importers
        services.AddSingleton<IDocxTemplateImporter, DocxTemplateImporter>();
        services.AddSingleton<IPdfTemplateImporter, PdfTemplateImporter>();
        services.AddSingleton<ITemplateFileImporter, UnifiedTemplateFileImporter>();
        services.AddSingleton<IResearchTemplateService, ResearchTemplateService>();
        services.AddSingleton<IResearchTemplateContextService, ResearchTemplateContextService>();

        // Phase 7A: Native WPF Research Writer persistent document service & Phase 7B AI bridge
        services.AddSingleton<ResearchDocumentService>();
        services.AddSingleton<IResearchDocumentService>(sp => sp.GetRequiredService<ResearchDocumentService>());
        services.AddSingleton<IResearchWriterAiExtensionPoint>(sp => sp.GetRequiredService<ResearchDocumentService>());

        // Phase 5: Academic Source Library, Project Evidence, Document Processing & RAG Preparation
        services.AddSingleton<IDocumentTextExtractor, DocumentTextExtractor>();
        services.AddSingleton<IReferenceMetadataParser, ReferenceMetadataParser>();
        services.AddSingleton<AcademicSourceService>();
        services.AddSingleton<IAcademicSourceService>(sp => sp.GetRequiredService<AcademicSourceService>());
        services.AddSingleton<IRagPreparationService>(sp => sp.GetRequiredService<AcademicSourceService>());
        services.AddSingleton<IResearchNoteService, ResearchNoteService>();
        services.AddSingleton<IProjectEvidenceService, ProjectEvidenceService>();

        // Phase 6A: OpenAI API Connectivity, Protected Personal API Config, Usage & Request Policy
        services.AddSingleton<IAiProvider, OpenAiProvider>();
        // Phase 6D + 6F-B: Managed Skilite Cloud AI Gateway & Standards-Based OIDC PKCE Account Linking
        services.TryAddSingleton(_ => new CloudGatewayClientOptions
        {
            BaseUrl = Environment.GetEnvironmentVariable("SKILITE_CLOUD_BASE_URL") ?? "http://localhost:5280",
            OidcAuthority = Environment.GetEnvironmentVariable("SKILITE_CLOUD_OIDC_AUTHORITY") ?? "http://localhost:8085/realms/skilite-dev",
            OidcAuthorizationEndpoint = Environment.GetEnvironmentVariable("SKILITE_CLOUD_OIDC_AUTH_ENDPOINT") ?? "http://localhost:8085/realms/skilite-dev/protocol/openid-connect/auth",
            OidcTokenEndpoint = Environment.GetEnvironmentVariable("SKILITE_CLOUD_OIDC_TOKEN_ENDPOINT") ?? "http://localhost:8085/realms/skilite-dev/protocol/openid-connect/token",
            OidcClientId = Environment.GetEnvironmentVariable("SKILITE_CLOUD_OIDC_CLIENT_ID") ?? "skilite-scholar-desktop",
            OidcScope = Environment.GetEnvironmentVariable("SKILITE_CLOUD_OIDC_SCOPE") ?? "openid profile email",
            LoopbackCallbackPort = int.TryParse(Environment.GetEnvironmentVariable("SKILITE_CLOUD_OIDC_CALLBACK_PORT"), out var cbPort) ? cbPort : 48123
        });
        services.AddSingleton<IOidcPkceAuthenticator, OidcPkceAuthenticator>();
        services.AddSingleton<ICloudAiGatewayClient, CloudGatewayClient>();
        services.AddSingleton<CloudConnectionService>();
        services.AddSingleton<ICloudConnectionService>(sp => sp.GetRequiredService<CloudConnectionService>());
        services.AddSingleton<ICloudAccountService>(sp => sp.GetRequiredService<CloudConnectionService>());
        services.AddSingleton<ICloudEntitlementService>(sp => sp.GetRequiredService<CloudConnectionService>());
        services.AddSingleton<ICloudUsageService>(sp => sp.GetRequiredService<CloudConnectionService>());
        services.AddSingleton<ICloudBillingService, CloudBillingService>();
        services.AddSingleton<IDesktopWorkspaceSyncService, DesktopWorkspaceSyncService>();
        services.AddSingleton<IAiProvider, SkiliteCloudProvider>();

        // Phase 6F-A: Dynamic Multi-Provider AI Registry, Native/Compatible/Local Adapters & Routing
        services.AddSingleton<IAiProviderRegistry, AiProviderRegistry>();
        services.AddSingleton<IAiCapabilityValidator, AiCapabilityValidator>();
        services.AddSingleton<IAiProviderAdapter>(sp => new OpenAiCompatibleAdapter(AiAdapterKind.OpenAiNative, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IAiProviderAdapter>(sp => new OpenAiCompatibleAdapter(AiAdapterKind.OpenAiCompatible, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IAiProviderAdapter, GeminiNativeAdapter>();
        services.AddSingleton<IAiProviderAdapter, AnthropicNativeAdapter>();
        services.AddSingleton<IAiProviderAdapter, OllamaLocalAdapter>();
        services.AddSingleton<IAiProviderAdapter, SkiliteCloudManagedAdapter>();
        services.AddSingleton<IAiProviderFactory, AiProviderFactory>();
        services.AddSingleton<IAiConfigurationChangeNotifier, AiConfigurationChangeNotifier>();
        services.AddSingleton<AiProviderProfileAndRoutingService>();
        services.AddSingleton<IAiProviderProfileService>(sp => sp.GetRequiredService<AiProviderProfileAndRoutingService>());
        services.AddSingleton<IAiModelDiscoveryService>(sp => sp.GetRequiredService<AiProviderProfileAndRoutingService>());
        services.AddSingleton<IAiModelRoutingService>(sp => sp.GetRequiredService<AiProviderProfileAndRoutingService>());
        services.AddSingleton<IAiProviderHealthService, AiProviderHealthService>();
        services.AddSingleton<IAiImageGenerationAdapter, OpenAiImageGenerationAdapter>();
        services.AddSingleton<IAiImageGenerationAdapter, GeminiImageGenerationAdapter>();
        services.AddSingleton<IAiImageGenerationService, AiImageGenerationService>();
        services.AddSingleton<IAiProviderConfigurationService, AiProviderConfigurationService>();
        services.AddSingleton<IAiModelCatalogService, AiModelCatalogService>();
        services.AddSingleton<AiUsageAndPolicyService>();
        services.AddSingleton<IAiUsageService>(sp => sp.GetRequiredService<AiUsageAndPolicyService>());
        services.AddSingleton<IAiRequestPolicy>(sp => sp.GetRequiredService<AiUsageAndPolicyService>());
        services.AddSingleton<AiExecutionService>();
        services.AddSingleton<IAiGenerationService>(sp => sp.GetRequiredService<AiExecutionService>());
        services.AddSingleton<IAiEmbeddingService>(sp => sp.GetRequiredService<AiExecutionService>());
        services.AddSingleton<IAiConnectionTestService>(sp => sp.GetRequiredService<AiExecutionService>());

        // Phase 6B: Document Embeddings, Persistent SQLite Vectors & Semantic/Hybrid Retrieval
        services.AddSingleton<EmbeddingIndexService>();
        services.AddSingleton<IEmbeddingIndexService>(sp => sp.GetRequiredService<EmbeddingIndexService>());
        services.AddSingleton<IEmbeddingCompatibilityService>(sp => sp.GetRequiredService<EmbeddingIndexService>());
        services.AddSingleton<ISemanticRetrievalService, SemanticRetrievalService>();

        // Phase 6C: Research Context Engine, Grounded AI Assistant & Citation Validation
        services.AddSingleton<IContextBudgetService, ContextBudgetService>();
        services.AddSingleton<IResearchPromptBuilder, ResearchPromptBuilder>();
        services.AddSingleton<ICitationValidationService, CitationValidationService>();
        services.AddSingleton<IResearchContextEngine, ResearchContextEngine>();
        services.AddSingleton<IResearchContextService, ResearchContextService>();
        services.AddSingleton<ISavedResearchDraftService, SavedResearchDraftService>();
        services.AddSingleton<ResearchConversationAndGenerationService>();
        services.AddSingleton<IResearchConversationService>(sp => sp.GetRequiredService<ResearchConversationAndGenerationService>());
        services.AddSingleton<IResearchGenerationService>(sp => sp.GetRequiredService<ResearchConversationAndGenerationService>());

        // Phase 7B & 7C: Section-Specific AI Draft Assistant, Unified Citations, Version History, Review & Traceability
        services.AddSingleton<IBibliographicMetadataExtractor, BibliographicMetadataExtractor>();
        services.AddSingleton<IBibliographicIdentityService, BibliographicIdentityAndQualityService>();
        services.AddSingleton<ICitationFormattingEngine, CitationFormattingEngine>();
        services.AddSingleton<IScholarlyMetadataEnrichmentService, ScholarlyMetadataEnrichmentService>();
        services.AddSingleton<IUnifiedReferenceLibraryService, UnifiedReferenceLibraryService>();
        services.AddSingleton<IReferenceReconciliationService, ReferenceReconciliationService>();
        services.AddSingleton<ReferenceMetadataChanges>();
        services.AddSingleton<ReferenceReviewNavigation>();
        services.AddSingleton<IScholarlyCitationFinderService, ScholarlyCitationFinderService>();
        services.AddSingleton<IDocumentCitationService, DocumentCitationService>();
        services.AddSingleton<IDocumentVersionService, DocumentVersionService>();
        services.AddSingleton<IManuscriptReviewService, ManuscriptReviewService>();
        services.AddSingleton<IResearchTraceabilityService, ResearchTraceabilityService>();
        services.AddSingleton<IAcademicQuickCommandRegistry, AcademicQuickCommandRegistry>();
        services.AddSingleton<ISectionAiDraftService, SectionAiDraftService>();
        services.AddSingleton<IVisualAttachmentService, VisualAttachmentService>();

        // Phase 8: Intelligent Diagram Studio, Native Vector Rendering & Dynamic Document Figures
        services.AddSingleton<IDiagramRenderingEngine, NativeDiagramRenderingEngine>();
        services.AddSingleton<IDiagramStudioService, DiagramStudioService>();
        services.AddSingleton<IDocumentFigureService, DocumentFigureService>();

        // Phase 8A: Literature Review Matrix, Comparative Analysis, Research Gaps & Dynamic Academic Tables
        services.AddSingleton<ILiteratureMatrixService, LiteratureMatrixService>();
        services.AddSingleton<IDocumentTableService, DocumentTableService>();

        // Questionnaire & Data Analysis Workbench (Phase 1, 2, 2A & 2B: Shared Java Google OAuth + Direct Fallback)
        services.AddSingleton<IQuestionnaireWorkbenchService, QuestionnaireWorkbenchService>();
        services.AddSingleton<IQuestionnaireDraftGenerationService, QuestionnaireDraftGenerationService>();
        services.AddSingleton<IQuestionnaireBatchGenerationService, QuestionnaireBatchGenerationService>();
        services.AddSingleton<IQuestionnaireInstrumentExportService, QuestionnaireInstrumentExportService>();
        services.AddSingleton<ITabularDatasetImportService, TabularDatasetImportService>();
        services.AddSingleton<IQuestionnaireDocumentExtractorService, QuestionnaireDocumentExtractorService>();
        services.AddSingleton(_ => new GoogleOAuthOptions
        {
            ClientId = Environment.GetEnvironmentVariable("SKILITE_GOOGLE_OAUTH_CLIENT_ID"),
            ClientSecret = Environment.GetEnvironmentVariable("SKILITE_GOOGLE_OAUTH_CLIENT_SECRET")
        });
        services.AddSingleton(_ => new JavaIntegrationBackendOptions
        {
            BaseUrl = Environment.GetEnvironmentVariable("SKILITE_JAVA_BACKEND_URL") ?? JavaIntegrationBackendOptions.DefaultLocalDevelopmentUrl
        });
        services.AddSingleton<IJavaPlatformLinkService>(sp => new JavaPlatformLinkService(
            sp.GetRequiredService<JavaIntegrationBackendOptions>(),
            sp.GetRequiredService<ICurrentUserContext>(),
            sp.GetRequiredService<ISecureCredentialStore>(),
            new HttpClient { Timeout = TimeSpan.FromSeconds(30) },
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<JavaPlatformLinkService>>()));
        services.AddSingleton(sp => new GoogleOAuthService(
            sp.GetRequiredService<GoogleOAuthOptions>(),
            sp.GetRequiredService<ICurrentUserContext>(),
            sp.GetRequiredService<ISecureCredentialStore>(),
            new HttpClient { Timeout = TimeSpan.FromSeconds(45) },
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<GoogleOAuthService>>()));
        services.AddSingleton<IGoogleOAuthService>(sp => new JavaBackedGoogleOAuthService(
            sp.GetRequiredService<JavaIntegrationBackendOptions>(),
            sp.GetRequiredService<IJavaPlatformLinkService>(),
            sp.GetRequiredService<GoogleOAuthService>(),
            sp.GetRequiredService<GoogleOAuthOptions>(),
            new HttpClient { Timeout = TimeSpan.FromSeconds(45) },
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<JavaBackedGoogleOAuthService>>()));
        services.AddSingleton<GoogleFormsAndSheetsService>(sp => new GoogleFormsAndSheetsService(
            sp.GetRequiredService<IDbContextFactory<ScholarDbContext>>(),
            sp.GetRequiredService<ICurrentUserContext>(),
            sp.GetRequiredService<IWorkspaceService>(),
            sp.GetRequiredService<IGoogleOAuthService>(),
            sp.GetRequiredService<IMemoryCacheService>(),
            new HttpClient { Timeout = TimeSpan.FromSeconds(60) },
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<GoogleFormsAndSheetsService>>(),
            sp.GetRequiredService<JavaIntegrationBackendOptions>(),
            sp.GetRequiredService<GoogleOAuthOptions>()));

        services.AddSingleton<IGoogleFormsAndSheetsService>(sp => sp.GetRequiredService<GoogleFormsAndSheetsService>());
        services.AddSingleton<IGoogleQuestionnaireCollectionService>(sp => sp.GetRequiredService<GoogleFormsAndSheetsService>());
        services.AddSingleton<IGoogleResourceDiscoveryService>(sp => sp.GetRequiredService<GoogleFormsAndSheetsService>());

        // Research Analysis Workspace (Deterministic Statistical Engine, Visualization & Report Integration)
        services.AddSingleton<IResearchAnalysisNavigationContext, ResearchAnalysisNavigationContext>();
        services.AddSingleton<IStatisticalAnalysisService, StatisticalAnalysisService>();
        services.AddSingleton<IQuestionnaireWorkflowService, QuestionnaireWorkflowService>();
        services.AddSingleton<IQuestionnaireManagerService, QuestionnaireManagerService>();
        services.AddSingleton<IStatisticalChartRenderer, StatisticalChartRenderer>();
        services.AddSingleton<IResearchAnalysisReportService, ResearchAnalysisReportService>();
        services.AddSingleton<IResearchIntelligenceService, ResearchIntelligenceService>();

        // Phase 9A & 9B + Phase 5 & 6: Compilation, DOCX/PDF Export, Round-Trip Reimport, Three-Way Comparison & Supervisor Feedback
        services.AddSingleton<IDocumentExportProfileService, DocumentExportProfileService>();
        services.AddSingleton<IAcademicDocumentCompiler, AcademicDocumentCompiler>();
        services.AddSingleton<IDocxDocumentExporter, AcademicDocxExporter>();
        services.AddSingleton<IPdfDocumentExporter, AcademicPdfExporter>();
        services.AddSingleton<IDocumentExportOrchestrator, DocumentExportOrchestrator>();
        services.AddSingleton<IDocxRoundTripService, DocxRoundTripService>();
        services.AddSingleton<IDocumentComparisonService, DocumentComparisonService>();
        services.AddSingleton<IManuscriptCitationRepairService, ManuscriptCitationRepairService>();
        services.AddSingleton<IManuscriptRecoveryService, ManuscriptRecoveryService>();
        services.AddSingleton<IDraftGenerationCheckpointStore, FileDraftGenerationCheckpointStore>();

        return services;
    }
}
