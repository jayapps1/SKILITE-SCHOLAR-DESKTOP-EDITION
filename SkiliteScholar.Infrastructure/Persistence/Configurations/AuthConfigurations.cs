using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Settings;

namespace SkiliteScholar.Infrastructure.Persistence.Configurations;

public sealed class ResearcherAccountConfiguration : IEntityTypeConfiguration<ResearcherAccount>
{
    public void Configure(EntityTypeBuilder<ResearcherAccount> builder)
    {
        builder.ToTable("ResearcherAccounts");
        builder.HasKey(a => a.Id);

        builder.Property(a => a.NormalizedPhoneNumber).HasMaxLength(20).IsRequired();
        builder.HasIndex(a => a.NormalizedPhoneNumber).IsUnique();

        builder.Property(a => a.CountryIsoCode).HasMaxLength(8).IsRequired();
        builder.Property(a => a.CountryDialCode).HasMaxLength(8).IsRequired();
        builder.Property(a => a.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(a => a.CreatedUtc).IsRequired();
        builder.Property(a => a.UpdatedUtc).IsRequired();

        builder.HasOne(a => a.Profile)
            .WithOne(p => p.Account)
            .HasForeignKey<ResearcherProfile>(p => p.ResearcherId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(a => a.Preferences)
            .WithOne(p => p.Account)
            .HasForeignKey<ResearcherPreferences>(p => p.ResearcherId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ResearcherProfileConfiguration : IEntityTypeConfiguration<ResearcherProfile>
{
    public void Configure(EntityTypeBuilder<ResearcherProfile> builder)
    {
        builder.ToTable("ResearcherProfiles");
        builder.HasKey(p => p.ResearcherId);

        builder.Property(p => p.FullName).HasMaxLength(150);
        builder.Property(p => p.Email).HasMaxLength(200);
        builder.Property(p => p.AvatarFileName).HasMaxLength(120);
        builder.Property(p => p.Institution).HasMaxLength(200);
        builder.Property(p => p.Faculty).HasMaxLength(150);
        builder.Property(p => p.Department).HasMaxLength(150);
        builder.Property(p => p.ProgrammeOfStudy).HasMaxLength(180);
        builder.Property(p => p.AcademicLevel).HasConversion<string>().HasMaxLength(24);
        builder.Property(p => p.StudentIndexNumber).HasMaxLength(64);
        builder.Property(p => p.AcademicYear).HasMaxLength(32);
        builder.Property(p => p.Semester).HasMaxLength(32);
        builder.Property(p => p.SupervisorName).HasMaxLength(150);
        builder.Property(p => p.ResearchInterests).HasMaxLength(1000);
        builder.Property(p => p.CreatedUtc).IsRequired();
        builder.Property(p => p.UpdatedUtc).IsRequired();
    }
}

public sealed class TotpCredentialConfiguration : IEntityTypeConfiguration<TotpCredential>
{
    public void Configure(EntityTypeBuilder<TotpCredential> builder)
    {
        builder.ToTable("TotpCredentials");
        builder.HasKey(c => c.Id);

        builder.Property(c => c.CredentialStorageKey).HasMaxLength(128).IsRequired();
        builder.HasIndex(c => new { c.ResearcherId, c.IsActive });

        builder.HasOne(c => c.Account)
            .WithMany(a => a.TotpCredentials)
            .HasForeignKey(c => c.ResearcherId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class RecoveryCodeConfiguration : IEntityTypeConfiguration<RecoveryCode>
{
    public void Configure(EntityTypeBuilder<RecoveryCode> builder)
    {
        builder.ToTable("RecoveryCodes");
        builder.HasKey(r => r.Id);

        builder.Property(r => r.CodeHash).HasMaxLength(256).IsRequired();
        builder.HasIndex(r => new { r.ResearcherId, r.IsUsed, r.RevokedUtc });

        builder.HasOne(r => r.Account)
            .WithMany(a => a.RecoveryCodes)
            .HasForeignKey(r => r.ResearcherId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ResearcherSessionConfiguration : IEntityTypeConfiguration<ResearcherSession>
{
    public void Configure(EntityTypeBuilder<ResearcherSession> builder)
    {
        builder.ToTable("ResearcherSessions");
        builder.HasKey(s => s.Id);

        builder.Property(s => s.TokenHash).HasMaxLength(128).IsRequired();
        builder.HasIndex(s => s.TokenHash).IsUnique();
        builder.HasIndex(s => new { s.ResearcherId, s.RevokedUtc, s.ExpiresUtc });

        builder.HasOne(s => s.Account)
            .WithMany(a => a.Sessions)
            .HasForeignKey(s => s.ResearcherId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ResearcherPreferencesConfiguration : IEntityTypeConfiguration<ResearcherPreferences>
{
    public void Configure(EntityTypeBuilder<ResearcherPreferences> builder)
    {
        builder.ToTable("ResearcherPreferences");
        builder.HasKey(p => p.ResearcherId);

        builder.Property(p => p.Theme).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(p => p.InterfaceTextSize).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(p => p.InterfaceFontFamily).HasMaxLength(ApplicationSettings.MaxFontFamilyLength).IsRequired();
        builder.Property(p => p.DocumentFontFamily).HasMaxLength(ApplicationSettings.MaxFontFamilyLength).IsRequired();
        builder.Property(p => p.DocumentPaperAppearance).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(p => p.InactivityLockMinutes).HasDefaultValue(ResearcherPreferences.DefaultInactivityLockMinutes).IsRequired();
        builder.Property(p => p.CreatedUtc).IsRequired();
        builder.Property(p => p.UpdatedUtc).IsRequired();
    }
}

public sealed class AuthenticationEventConfiguration : IEntityTypeConfiguration<AuthenticationEvent>
{
    public void Configure(EntityTypeBuilder<AuthenticationEvent> builder)
    {
        builder.ToTable("AuthenticationEvents");
        builder.HasKey(e => e.Id);

        builder.Property(e => e.EventType).HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(e => e.Summary).HasMaxLength(300).IsRequired();
        builder.HasIndex(e => new { e.ResearcherId, e.OccurredUtc });
    }
}
