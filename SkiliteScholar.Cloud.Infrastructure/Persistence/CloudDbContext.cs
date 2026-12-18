using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Domain.Billing;
using SkiliteScholar.Cloud.Domain.Storage;

namespace SkiliteScholar.Cloud.Infrastructure.Persistence;

/// <summary>
/// Isolated cloud database context (PostgreSQL in production, SQLite in isolated dev/test).
/// Completely separate from the local desktop SQLite research database.
/// </summary>
public sealed class CloudDbContext(DbContextOptions<CloudDbContext> options) : DbContext(options)
{
    public DbSet<CloudAccount> CloudAccounts => Set<CloudAccount>();
    public DbSet<PhoneVerificationChallenge> PhoneVerificationChallenges => Set<PhoneVerificationChallenge>();
    public DbSet<CloudTotpCredential> CloudTotpCredentials => Set<CloudTotpCredential>();
    public DbSet<DevicePopChallenge> DevicePopChallenges => Set<DevicePopChallenge>();
    public DbSet<CloudEntitlement> CloudEntitlements => Set<CloudEntitlement>();
    public DbSet<DesktopDeviceConnection> DesktopDeviceConnections => Set<DesktopDeviceConnection>();
    public DbSet<ManagedAiUsageRecord> ManagedAiUsageRecords => Set<ManagedAiUsageRecord>();
    public DbSet<UsageReservation> UsageReservations => Set<UsageReservation>();

    // Phase 6E: Subscriptions, Paystack Payments, Taxes, Invoices & AI Credit Ledger
    public DbSet<SubscriptionPlanDefinition> SubscriptionPlanDefinitions => Set<SubscriptionPlanDefinition>();
    public DbSet<AccountSubscription> AccountSubscriptions => Set<AccountSubscription>();
    public DbSet<TaxRuleDefinition> TaxRuleDefinitions => Set<TaxRuleDefinition>();
    public DbSet<CreditPackageDefinition> CreditPackageDefinitions => Set<CreditPackageDefinition>();
    public DbSet<ModelCreditRate> ModelCreditRates => Set<ModelCreditRate>();
    public DbSet<PaymentTransaction> PaymentTransactions => Set<PaymentTransaction>();
    public DbSet<PaymentWebhookEvent> PaymentWebhookEvents => Set<PaymentWebhookEvent>();
    public DbSet<InvoiceSnapshot> InvoiceSnapshots => Set<InvoiceSnapshot>();
    public DbSet<CreditLedgerEntry> CreditLedgerEntries => Set<CreditLedgerEntry>();

    // Phase 6F: Cloud Storage, Workspace Synchronization, Conflicts & Backups
    public DbSet<CloudStorageAccountState> CloudStorageAccountStates => Set<CloudStorageAccountState>();
    public DbSet<StorageQuotaReservation> StorageQuotaReservations => Set<StorageQuotaReservation>();
    public DbSet<CloudWorkspaceRecord> CloudWorkspaces => Set<CloudWorkspaceRecord>();
    public DbSet<CloudWorkspaceFile> CloudWorkspaceFiles => Set<CloudWorkspaceFile>();
    public DbSet<CloudFileRevision> CloudFileRevisions => Set<CloudFileRevision>();
    public DbSet<SyncConflictRecord> SyncConflictRecords => Set<SyncConflictRecord>();
    public DbSet<CloudBackupRecord> CloudBackupRecords => Set<CloudBackupRecord>();
    public DbSet<CloudSyncOperationLog> CloudSyncOperationLogs => Set<CloudSyncOperationLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<CloudAccount>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.IdentityIssuer).IsRequired().HasMaxLength(300);
            b.Property(x => x.ExternalSubjectId).IsRequired().HasMaxLength(200);
            b.Property(x => x.NormalizedPhoneNumber).HasMaxLength(32);
            b.Property(x => x.UnverifiedProfilePhone).HasMaxLength(32);
            b.Property(x => x.FirstName).HasMaxLength(100);
            b.Property(x => x.LastName).HasMaxLength(100);
            b.Property(x => x.Email).HasMaxLength(256);
            b.Property(x => x.DisplayName).HasMaxLength(200);
            b.HasIndex(x => new { x.IdentityIssuer, x.ExternalSubjectId }).IsUnique();
            b.HasIndex(x => x.NormalizedPhoneNumber).IsUnique().HasFilter("\"NormalizedPhoneNumber\" IS NOT NULL");
        });

        modelBuilder.Entity<PhoneVerificationChallenge>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.NormalizedPhoneNumber).IsRequired().HasMaxLength(32);
            b.Property(x => x.CodeHash).IsRequired().HasMaxLength(128);
            b.Property(x => x.Salt).IsRequired().HasMaxLength(64);
            b.Property(x => x.DeliveryProvider).HasMaxLength(64);
            b.Property(x => x.ClientContextHash).HasMaxLength(128);
            b.HasIndex(x => new { x.NormalizedPhoneNumber, x.CreatedUtc });
            b.HasIndex(x => new { x.NormalizedPhoneNumber, x.Status });
        });

        modelBuilder.Entity<CloudTotpCredential>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.NormalizedPhoneNumber).IsRequired().HasMaxLength(32);
            b.Property(x => x.ExternalSubjectId).HasMaxLength(200);
            b.Property(x => x.SecretProtected).IsRequired().HasMaxLength(512);
            b.Property(x => x.Issuer).IsRequired().HasMaxLength(120);
            b.Property(x => x.AccountLabel).IsRequired().HasMaxLength(120);
            b.HasIndex(x => new { x.NormalizedPhoneNumber, x.Status });
        });

        modelBuilder.Entity<DevicePopChallenge>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Nonce).IsRequired().HasMaxLength(128);
            b.Property(x => x.DeviceFingerprintHash).IsRequired().HasMaxLength(128);
            b.Property(x => x.PublicKeyThumbprint).IsRequired().HasMaxLength(128);
            b.HasIndex(x => new { x.PublicKeyThumbprint, x.CreatedUtc });
        });

        modelBuilder.Entity<CloudEntitlement>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.AllowedModelsCsv).HasMaxLength(1000);
            b.HasIndex(x => x.CloudAccountId).IsUnique();
            b.HasOne(x => x.CloudAccount)
                .WithOne(a => a.Entitlement)
                .HasForeignKey<CloudEntitlement>(x => x.CloudAccountId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DesktopDeviceConnection>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.DeviceName).IsRequired().HasMaxLength(160);
            b.Property(x => x.DeviceFingerprintHash).IsRequired().HasMaxLength(128);
            b.Property(x => x.AccessTokenHash).IsRequired().HasMaxLength(128);
            b.Property(x => x.PublicKeySpkiBase64).HasMaxLength(512);
            b.Property(x => x.PublicKeyThumbprint).HasMaxLength(128);
            b.HasIndex(x => x.AccessTokenHash).IsUnique();
            b.HasIndex(x => x.PublicKeyThumbprint).IsUnique().HasFilter("\"PublicKeyThumbprint\" IS NOT NULL");
            b.HasIndex(x => new { x.CloudAccountId, x.Status });
            b.HasOne(x => x.CloudAccount)
                .WithMany(a => a.DeviceConnections)
                .HasForeignKey(x => x.CloudAccountId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ManagedAiUsageRecord>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.IdempotencyKey).IsRequired().HasMaxLength(128);
            b.Property(x => x.CorrelationId).IsRequired().HasMaxLength(128);
            b.Property(x => x.UpstreamProvider).IsRequired().HasMaxLength(64);
            b.Property(x => x.RequestedModelId).IsRequired().HasMaxLength(128);
            b.Property(x => x.ExecutedModelId).HasMaxLength(128);
            b.Property(x => x.ErrorCode).HasMaxLength(100);
            b.Property(x => x.EstimatedProviderCostUsd).HasPrecision(18, 6);
            b.HasIndex(x => new { x.CloudAccountId, x.IdempotencyKey }).IsUnique();
            b.HasIndex(x => new { x.CloudAccountId, x.CreatedUtc });
            b.HasOne(x => x.CloudAccount)
                .WithMany(a => a.UsageRecords)
                .HasForeignKey(x => x.CloudAccountId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UsageReservation>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.IdempotencyKey).IsRequired().HasMaxLength(128);
            b.HasIndex(x => new { x.CloudAccountId, x.IdempotencyKey }).IsUnique();
        });

        modelBuilder.Entity<SubscriptionPlanDefinition>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.PlanCode).IsRequired().HasMaxLength(64);
            b.Property(x => x.Name).IsRequired().HasMaxLength(120);
            b.Property(x => x.Currency).IsRequired().HasMaxLength(8);
            b.HasIndex(x => new { x.PlanCode, x.Version }).IsUnique();
        });

        modelBuilder.Entity<AccountSubscription>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.CloudAccountId).IsUnique();
            b.HasOne(x => x.CloudAccount).WithMany().HasForeignKey(x => x.CloudAccountId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.PlanDefinition).WithMany().HasForeignKey(x => x.PlanDefinitionId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TaxRuleDefinition>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Code).IsRequired().HasMaxLength(32);
            b.Property(x => x.Name).IsRequired().HasMaxLength(160);
            b.Property(x => x.RatePercent).HasPrecision(8, 4);
        });

        modelBuilder.Entity<CreditPackageDefinition>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.PackageCode).IsRequired().HasMaxLength(64);
            b.Property(x => x.Name).IsRequired().HasMaxLength(160);
            b.Property(x => x.Currency).IsRequired().HasMaxLength(8);
            b.HasIndex(x => x.PackageCode).IsUnique();
        });

        modelBuilder.Entity<ModelCreditRate>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.ModelId).IsRequired().HasMaxLength(128);
            b.Property(x => x.CreditsPer1KInputTokens).HasPrecision(10, 4);
            b.Property(x => x.CreditsPer1KOutputTokens).HasPrecision(10, 4);
            b.HasIndex(x => new { x.ModelId, x.OperationType }).IsUnique();
        });

        modelBuilder.Entity<PaymentTransaction>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Reference).IsRequired().HasMaxLength(128);
            b.Property(x => x.BillingEmail).IsRequired().HasMaxLength(256);
            b.Property(x => x.Currency).IsRequired().HasMaxLength(8);
            b.Property(x => x.EnvironmentMode).IsRequired().HasMaxLength(16);
            b.HasIndex(x => x.Reference).IsUnique();
            b.HasIndex(x => new { x.CloudAccountId, x.CreatedUtc });
            b.HasOne(x => x.CloudAccount).WithMany().HasForeignKey(x => x.CloudAccountId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PaymentWebhookEvent>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Provider).IsRequired().HasMaxLength(32);
            b.Property(x => x.EventId).IsRequired().HasMaxLength(200);
            b.HasIndex(x => new { x.Provider, x.EventId }).IsUnique();
        });

        modelBuilder.Entity<InvoiceSnapshot>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.InvoiceNumber).IsRequired().HasMaxLength(64);
            b.Property(x => x.PaymentReference).IsRequired().HasMaxLength(128);
            b.HasIndex(x => x.InvoiceNumber).IsUnique();
            b.HasIndex(x => x.PaymentTransactionId).IsUnique();
            b.HasOne(x => x.CloudAccount).WithMany().HasForeignKey(x => x.CloudAccountId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CreditLedgerEntry>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.ReferenceKey).IsRequired().HasMaxLength(160);
            b.Property(x => x.Description).HasMaxLength(400);
            b.HasIndex(x => new { x.CloudAccountId, x.EntryType, x.ReferenceKey }).IsUnique();
            b.HasIndex(x => new { x.CloudAccountId, x.CreatedUtc });
            b.HasOne(x => x.CloudAccount).WithMany().HasForeignKey(x => x.CloudAccountId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CloudStorageAccountState>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.CloudAccountId).IsUnique();
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasOne(x => x.CloudAccount).WithMany().HasForeignKey(x => x.CloudAccountId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StorageQuotaReservation>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.ReservationKey).IsRequired().HasMaxLength(160);
            b.HasIndex(x => new { x.CloudAccountId, x.ReservationKey }).IsUnique();
        });

        modelBuilder.Entity<CloudWorkspaceRecord>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Title).IsRequired().HasMaxLength(240);
            b.Property(x => x.MetadataSha256).HasMaxLength(128);
            b.HasIndex(x => new { x.CloudAccountId, x.OriginLocalWorkspaceId }).IsUnique();
            b.HasOne(x => x.CloudAccount).WithMany().HasForeignKey(x => x.CloudAccountId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CloudWorkspaceFile>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.RelativeLogicalName).IsRequired().HasMaxLength(400);
            b.Property(x => x.CurrentObjectKey).IsRequired().HasMaxLength(400);
            b.Property(x => x.ContentSha256).IsRequired().HasMaxLength(128);
            b.HasIndex(x => new { x.CloudWorkspaceId, x.StableItemId }).IsUnique();
            b.HasIndex(x => new { x.CloudAccountId, x.CurrentObjectKey });
            b.HasOne(x => x.Workspace).WithMany(w => w.Files).HasForeignKey(x => x.CloudWorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CloudFileRevision>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.ObjectKey).IsRequired().HasMaxLength(400);
            b.HasIndex(x => new { x.CloudWorkspaceFileId, x.RevisionNumber }).IsUnique();
            b.HasOne(x => x.File).WithMany(f => f.Revisions).HasForeignKey(x => x.CloudWorkspaceFileId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SyncConflictRecord>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.ItemLabel).IsRequired().HasMaxLength(260);
            b.HasIndex(x => new { x.CloudAccountId, x.CloudWorkspaceId, x.Resolution });
        });

        modelBuilder.Entity<CloudBackupRecord>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.SchemaVersion).IsRequired().HasMaxLength(32);
            b.Property(x => x.ArchiveObjectKey).IsRequired().HasMaxLength(400);
            b.HasIndex(x => new { x.CloudAccountId, x.CloudWorkspaceId, x.CreatedUtc });
            b.HasOne(x => x.Workspace).WithMany(w => w.Backups).HasForeignKey(x => x.CloudWorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CloudSyncOperationLog>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Direction).IsRequired().HasMaxLength(64);
            b.HasIndex(x => new { x.CloudAccountId, x.CompletedUtc });
        });
    }
}

public sealed class CloudDbContextDesignTimeFactory : IDesignTimeDbContextFactory<CloudDbContext>
{
    public CloudDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<CloudDbContext>();
        var pg = Environment.GetEnvironmentVariable("SKILITE_CLOUD_POSTGRES_DESIGN");
        if (!string.IsNullOrWhiteSpace(pg))
        {
            optionsBuilder.UseNpgsql(pg);
        }
        else
        {
            optionsBuilder.UseSqlite("Data Source=skilite_cloud_design.db");
        }
        return new CloudDbContext(optionsBuilder.Options);
    }
}
