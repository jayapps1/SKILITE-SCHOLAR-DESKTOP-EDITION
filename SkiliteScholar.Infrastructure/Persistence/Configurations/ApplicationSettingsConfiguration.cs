using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SkiliteScholar.Domain.Settings;

namespace SkiliteScholar.Infrastructure.Persistence.Configurations;

public sealed class ApplicationSettingsConfiguration : IEntityTypeConfiguration<ApplicationSettings>
{
    public void Configure(EntityTypeBuilder<ApplicationSettings> builder)
    {
        builder.ToTable("ApplicationSettings", table =>
            table.HasCheckConstraint("CK_ApplicationSettings_Singleton", $"\"Id\" = {ApplicationSettings.SingletonId}"));

        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();

        builder.Property(s => s.Theme)
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();

        builder.Property(s => s.InterfaceTextSize)
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();

        builder.Property(s => s.InterfaceFontFamily)
            .HasMaxLength(ApplicationSettings.MaxFontFamilyLength)
            .IsRequired();

        builder.Property(s => s.DocumentFontFamily)
            .HasMaxLength(ApplicationSettings.MaxFontFamilyLength)
            .IsRequired();

        builder.Property(s => s.DocumentFontSize).IsRequired();
        builder.Property(s => s.DocumentLineSpacing).IsRequired();
        builder.Property(s => s.DocumentPaperAppearance)
            .HasConversion<string>()
            .HasMaxLength(32)
            .HasDefaultValue(DocumentPaperAppearance.LightPaper)
            .IsRequired();
        builder.Property(s => s.IsSidebarCollapsed).IsRequired();

        builder.Property(s => s.MemoryCacheExpirationMinutes)
            .HasDefaultValue(ApplicationSettings.DefaultMemoryCacheExpirationMinutes)
            .IsRequired();
        builder.Property(s => s.MaxDiskCacheSizeMb)
            .HasDefaultValue(ApplicationSettings.DefaultMaxDiskCacheSizeMb)
            .IsRequired();
        builder.Property(s => s.DiskCacheRetentionDays)
            .HasDefaultValue(ApplicationSettings.DefaultDiskCacheRetentionDays)
            .IsRequired();
        builder.Property(s => s.AutomaticCacheCleanupEnabled)
            .HasDefaultValue(ApplicationSettings.DefaultAutomaticCacheCleanupEnabled)
            .IsRequired();
        builder.Property(s => s.CacheCleanupIntervalMinutes)
            .HasDefaultValue(ApplicationSettings.DefaultCacheCleanupIntervalMinutes)
            .IsRequired();
        builder.Property(s => s.StartupCacheCleanupEnabled)
            .HasDefaultValue(ApplicationSettings.DefaultStartupCacheCleanupEnabled)
            .IsRequired();
        builder.Property(s => s.LastCacheCleanupUtc);

        builder.Property(s => s.CreatedUtc).IsRequired();
        builder.Property(s => s.UpdatedUtc).IsRequired();
    }
}
