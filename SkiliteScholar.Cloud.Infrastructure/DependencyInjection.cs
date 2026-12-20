using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application;
using SkiliteScholar.Cloud.Application.Auth;
using SkiliteScholar.Cloud.Application.Billing;
using SkiliteScholar.Cloud.Application.Storage;
using SkiliteScholar.Cloud.Domain.Billing;
using SkiliteScholar.Cloud.Infrastructure.Auth;
using SkiliteScholar.Cloud.Infrastructure.Billing;
using SkiliteScholar.Cloud.Infrastructure.Persistence;
using SkiliteScholar.Cloud.Infrastructure.Providers;
using SkiliteScholar.Cloud.Infrastructure.Services;
using SkiliteScholar.Cloud.Infrastructure.Storage;

namespace SkiliteScholar.Cloud.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddCloudInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<CloudGatewayOptions>(opts =>
        {
            var sec = configuration.GetSection(CloudGatewayOptions.SectionName);
            if (sec["UpstreamProvider"] is { Length: > 0 } prov) opts.UpstreamProvider = prov;
            if (sec["OpenAiApiKey"] is { } key) opts.OpenAiApiKey = key;
            if (sec["DeepSeekApiKey"] is { } dsKey) opts.DeepSeekApiKey = dsKey;
            if (sec["DeepSeekEndpoint"] is { Length: > 0 } dsEp) opts.DeepSeekEndpoint = dsEp;
            if (sec["GeminiApiKey"] is { } gkey) opts.GeminiApiKey = gkey;
            if (sec["AnthropicApiKey"] is { } akey) opts.AnthropicApiKey = akey;
            if (bool.TryParse(sec["AllowFakeUpstreamInProduction"], out var allowFakeProd)) opts.AllowFakeUpstreamInProduction = allowFakeProd;
            var envName = configuration["ASPNETCORE_ENVIRONMENT"] ?? configuration["DOTNET_ENVIRONMENT"];
            opts.IsProductionEnvironment = string.Equals(envName, "Production", StringComparison.OrdinalIgnoreCase);

            var genModels = sec.GetSection("AllowedGenerationModels").GetChildren().Select(c => c.Value).Where(v => !string.IsNullOrWhiteSpace(v)).Cast<string>().ToList();
            if (genModels.Count > 0) opts.AllowedGenerationModels = genModels;
            var embModels = sec.GetSection("AllowedEmbeddingModels").GetChildren().Select(c => c.Value).Where(v => !string.IsNullOrWhiteSpace(v)).Cast<string>().ToList();
            if (embModels.Count > 0) opts.AllowedEmbeddingModels = embModels;

            foreach (var tr in sec.GetSection("TaskRoutes").GetChildren())
            {
                var rule = new ManagedTaskRouteRule
                {
                    DisplayName = tr["DisplayName"] ?? tr.Key,
                    Provider = tr["Provider"] ?? "OpenAI",
                    CompanionModelId = tr["CompanionModelId"] ?? "gpt-4o-mini",
                    PlatinumModelId = tr["PlatinumModelId"] ?? "gpt-4.1-mini",
                    CreditMultiplier = double.TryParse(tr["CreditMultiplier"], out var cm) ? cm : 1.0
                };
                opts.TaskRoutes[tr.Key] = rule;
            }

            foreach (var mult in sec.GetSection("ModelCreditMultipliers").GetChildren())
            {
                if (double.TryParse(mult.Value, out var mVal))
                {
                    opts.ModelCreditMultipliers[mult.Key] = mVal;
                }
            }

            if (int.TryParse(sec["MaxRequestCharacters"], out var maxChars)) opts.MaxRequestCharacters = maxChars;
            if (int.TryParse(sec["MaxEmbeddingBatchSize"], out var maxBatch)) opts.MaxEmbeddingBatchSize = maxBatch;
            if (int.TryParse(sec["UpstreamTimeoutSeconds"], out var timeout)) opts.UpstreamTimeoutSeconds = timeout;
            if (int.TryParse(sec["DeviceSessionLifetimeDays"], out var days)) opts.DeviceSessionLifetimeDays = days;
            if (int.TryParse(sec["RateLimitRequestsPerMinute"], out var rpm)) opts.RateLimitRequestsPerMinute = rpm;
            if (bool.TryParse(sec["GrantDevTestManagedAiEntitlement"], out var grantDev)) opts.GrantDevTestManagedAiEntitlement = grantDev;
        });
        services.TryAddSingleton(TimeProvider.System);

        var dbProvider = configuration["CloudDatabase:Provider"] ?? "Sqlite";
        var connectionString = configuration.GetConnectionString("CloudDatabase")
            ?? "Data Source=skilite_cloud_dev.db";

        services.AddDbContext<CloudDbContext>(options =>
        {
            if (string.Equals(dbProvider, "PostgreSQL", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(dbProvider, "Postgres", StringComparison.OrdinalIgnoreCase))
            {
                options.UseNpgsql(connectionString);
            }
            else
            {
                options.UseSqlite(connectionString);
            }
        });

        services.AddScoped<CloudIdentityAndLinkingService>();
        services.AddScoped<ICloudIdentityService>(sp => sp.GetRequiredService<CloudIdentityAndLinkingService>());
        services.AddScoped<ICloudDeviceConnectionService>(sp => sp.GetRequiredService<CloudIdentityAndLinkingService>());
        services.AddScoped<ICloudEntitlementEvaluator, CloudEntitlementService>();
        services.Configure<PhoneVerificationOptions>(opts =>
        {
            var sec = configuration.GetSection(PhoneVerificationOptions.SectionName);
            if (sec["SmsProvider"] is { Length: > 0 } sp) opts.SmsProvider = sp;
            if (bool.TryParse(sec["AllowDevelopmentCodeInspection"], out var allowDev)) opts.AllowDevelopmentCodeInspection = allowDev;
            if (bool.TryParse(sec["AuthorizeLiveSmsDelivery"], out var authLive)) opts.AuthorizeLiveSmsDelivery = authLive;
            if (sec["SmsGatewayEndpoint"] is { Length: > 0 } ep) opts.SmsGatewayEndpoint = ep;
            if (sec["SmsGatewayApiKey"] is { } apiKey) opts.SmsGatewayApiKey = apiKey;
            if (sec["SmsSenderId"] is { Length: > 0 } sid) opts.SmsSenderId = sid;
            if (sec["InternalAuthSecret"] is { Length: > 0 } ias) opts.InternalAuthSecret = ias;
            if (int.TryParse(sec["CodeLifetimeSeconds"], out var ttl)) opts.CodeLifetimeSeconds = ttl;
            if (int.TryParse(sec["ResendCooldownSeconds"], out var cd)) opts.ResendCooldownSeconds = cd;
            if (int.TryParse(sec["MaxVerificationAttempts"], out var maxAtt)) opts.MaxVerificationAttempts = maxAtt;
            if (int.TryParse(sec["MaxChallengesPerWindow"], out var maxCh)) opts.MaxChallengesPerWindow = maxCh;
            if (int.TryParse(sec["RateLimitWindowMinutes"], out var winMin)) opts.RateLimitWindowMinutes = winMin;
            var envName = configuration["ASPNETCORE_ENVIRONMENT"] ?? configuration["DOTNET_ENVIRONMENT"] ?? "Production";
            opts.IsProductionEnvironment = !string.Equals(envName, "Development", StringComparison.OrdinalIgnoreCase) &&
                                           !string.Equals(envName, "Testing", StringComparison.OrdinalIgnoreCase);
        });
        services.AddSingleton<ICloudPhoneNumberNormalizer, CloudPhoneNumberNormalizer>();
        services.AddSingleton<IDevelopmentSmsInbox, DevelopmentSmsInbox>();
        services.AddScoped<ISmsDeliveryProvider, ConfigurableSmsDeliveryProvider>();
        services.AddScoped<IPhoneVerificationService, PhoneVerificationService>();
        services.AddScoped<ICloudTotpService, CloudTotpService>();
        services.AddScoped<IDeviceProofOfPossessionService, DeviceProofOfPossessionService>();
        services.AddScoped<UsageReservationAndLedgerService>();
        services.AddScoped<IUsageReservationService>(sp => sp.GetRequiredService<UsageReservationAndLedgerService>());
        services.AddScoped<ICloudUsageLedgerService>(sp => sp.GetRequiredService<UsageReservationAndLedgerService>());
        services.AddScoped<IManagedAiGatewayService, ManagedAiGatewayService>();

        // Phase 6E: Subscriptions, Paystack Payments, Taxes, Invoices & AI Credit Ledger
        services.Configure<PaystackOptions>(opts =>
        {
            var sec = configuration.GetSection(PaystackOptions.SectionName);
            if (sec["SecretKey"] is { } sk) opts.SecretKey = sk;
            if (sec["BaseUrl"] is { Length: > 0 } bu) opts.BaseUrl = bu;
            if (sec["Currency"] is { Length: > 0 } cur) opts.Currency = cur;
            if (sec["CallbackUrl"] is { Length: > 0 } cb) opts.CallbackUrl = cb;
            if (bool.TryParse(sec["IsTestMode"], out var tm)) opts.IsTestMode = tm;
            if (bool.TryParse(sec["UseMockGateway"], out var mg)) opts.UseMockGateway = mg;
            if (int.TryParse(sec["GracePeriodDays"], out var gd)) opts.GracePeriodDays = gd;
            if (bool.TryParse(sec["RolloverUnusedMonthlyCredits"], out var ro)) opts.RolloverUnusedMonthlyCredits = ro;
            if (bool.TryParse(sec["ApplyGhanaStandardTaxes"], out var gh)) opts.ApplyGhanaStandardTaxes = gh;
            if (Enum.TryParse<TaxPricingMode>(sec["DefaultTaxMode"], true, out var dtm)) opts.DefaultTaxMode = dtm;
        });

        services.AddSingleton<MockPaystackPaymentGateway>();
        services.AddSingleton<PaystackPaymentGateway>();
        services.AddSingleton<IPaymentGateway>(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<PaystackOptions>>().Value;
            return !opts.UseMockGateway && !string.IsNullOrWhiteSpace(opts.SecretKey)
                ? sp.GetRequiredService<PaystackPaymentGateway>()
                : sp.GetRequiredService<MockPaystackPaymentGateway>();
        });

        services.AddScoped<ITaxCalculationService, TaxCalculationService>();
        services.AddScoped<ICreditLedgerService, CreditLedgerService>();
        services.AddScoped<SubscriptionAndBillingService>();
        services.AddScoped<ISubscriptionService>(sp => sp.GetRequiredService<SubscriptionAndBillingService>());
        services.AddScoped<ICheckoutService>(sp => sp.GetRequiredService<SubscriptionAndBillingService>());
        services.AddScoped<IPaymentVerificationService>(sp => sp.GetRequiredService<SubscriptionAndBillingService>());
        services.AddScoped<IInvoiceService>(sp => sp.GetRequiredService<SubscriptionAndBillingService>());
        services.AddScoped<IAdminCommercialPolicyContract>(sp => sp.GetRequiredService<SubscriptionAndBillingService>());

        // Phase 6F: Cloud Object Storage, Quotas, Workspace Sync, Conflicts & Backups
        services.Configure<CloudStorageOptions>(opts =>
        {
            var sec = configuration.GetSection(CloudStorageOptions.SectionName);
            if (sec["Provider"] is { Length: > 0 } p) opts.Provider = p;
            if (sec["LocalRootPath"] is { Length: > 0 } lp) opts.LocalRootPath = lp;
            if (sec["S3EndpointUrl"] is { } ep) opts.S3EndpointUrl = ep;
            if (sec["S3BucketName"] is { } bk) opts.S3BucketName = bk;
            if (sec["S3Region"] is { Length: > 0 } rg) opts.S3Region = rg;
            if (sec["S3AccessKey"] is { } ak) opts.S3AccessKey = ak;
            if (sec["S3SecretKey"] is { } sk) opts.S3SecretKey = sk;
            if (bool.TryParse(sec["S3UseServerSideEncryption"], out var sse)) opts.S3UseServerSideEncryption = sse;
            if (long.TryParse(sec["MaxSingleFileBytes"], out var mfb)) opts.MaxSingleFileBytes = mfb;
            if (int.TryParse(sec["CompanionStorageGb"], out var cgb)) opts.CompanionStorageGb = cgb;
            if (int.TryParse(sec["PlatinumStorageGb"], out var pgb)) opts.PlatinumStorageGb = pgb;
            if (int.TryParse(sec["CompanionBackupRetentionDays"], out var cr)) opts.CompanionBackupRetentionDays = cr;
            if (int.TryParse(sec["PlatinumBackupRetentionDays"], out var pr)) opts.PlatinumBackupRetentionDays = pr;
        });

        services.AddSingleton<LocalFilesystemObjectStorageService>();
        services.AddSingleton<TemporaryObjectStorageService>();
        services.AddSingleton<S3CompatibleObjectStorageService>();
        services.AddSingleton<ICloudObjectStorageService>(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<CloudStorageOptions>>().Value;
            return opts.Provider.ToLowerInvariant() switch
            {
                "s3compatible" => sp.GetRequiredService<S3CompatibleObjectStorageService>(),
                "temporary" => sp.GetRequiredService<TemporaryObjectStorageService>(),
                _ => sp.GetRequiredService<LocalFilesystemObjectStorageService>()
            };
        });
        services.AddSingleton<IMalwareScannerService, UnconfiguredMalwareScannerService>();

        services.AddScoped<ICloudStorageQuotaService, CloudStorageQuotaService>();
        services.AddScoped<CloudWorkspaceSyncAndBackupService>();
        services.AddScoped<ICloudWorkspaceService>(sp => sp.GetRequiredService<CloudWorkspaceSyncAndBackupService>());
        services.AddScoped<IWorkspaceSyncService>(sp => sp.GetRequiredService<CloudWorkspaceSyncAndBackupService>());
        services.AddScoped<ISyncConflictService>(sp => sp.GetRequiredService<CloudWorkspaceSyncAndBackupService>());
        services.AddScoped<ICloudBackupService>(sp => sp.GetRequiredService<CloudWorkspaceSyncAndBackupService>());
        services.AddScoped<ICloudRestoreService>(sp => sp.GetRequiredService<CloudWorkspaceSyncAndBackupService>());

        services.AddSingleton<FakeManagedUpstreamAiProvider>();
        services.AddSingleton<ManagedOpenAiUpstreamProvider>();
        services.AddSingleton<ManagedDeepSeekUpstreamProvider>();
        services.AddSingleton<ManagedGeminiUpstreamProvider>();
        services.AddSingleton<ManagedAnthropicUpstreamProvider>();
        services.AddSingleton<CompositeManagedUpstreamAiProvider>();
        services.AddSingleton<IManagedUpstreamAiProvider>(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<CloudGatewayOptions>>().Value;
            var mode = opts.UpstreamProvider.ToLowerInvariant();
            if (mode == "fake" && opts.IsProductionEnvironment && !opts.AllowFakeUpstreamInProduction)
            {
                // Production safety guard: never accidentally serve Fake AI responses in production.
                return sp.GetRequiredService<CompositeManagedUpstreamAiProvider>();
            }

            return mode switch
            {
                "openai" => sp.GetRequiredService<ManagedOpenAiUpstreamProvider>(),
                "deepseek" => sp.GetRequiredService<ManagedDeepSeekUpstreamProvider>(),
                "gemini" => sp.GetRequiredService<ManagedGeminiUpstreamProvider>(),
                "anthropic" => sp.GetRequiredService<ManagedAnthropicUpstreamProvider>(),
                "multi" or "auto" => sp.GetRequiredService<CompositeManagedUpstreamAiProvider>(),
                _ => sp.GetRequiredService<FakeManagedUpstreamAiProvider>()
            };
        });

        return services;
    }
}
