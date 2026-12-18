using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Infrastructure.Persistence.Configurations;

public sealed class AiProviderConfigurationEntityConfig : IEntityTypeConfiguration<AiProviderConfiguration>
{
    public void Configure(EntityTypeBuilder<AiProviderConfiguration> builder)
    {
        builder.ToTable("AiProviderConfigurations");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ProviderKind).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.GenerationModelId).HasMaxLength(120).IsRequired();
        builder.Property(x => x.EmbeddingModelId).HasMaxLength(120).IsRequired();
        builder.Property(x => x.LastConnectionStatus).HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.LastConnectionMessage).HasMaxLength(500);
        builder.Property(x => x.MonthlyEstimatedSpendLimitUsd).HasColumnType("TEXT");
        builder.Property(x => x.ConcurrencyVersion).IsConcurrencyToken();

        builder.HasOne<ResearcherAccount>()
            .WithMany()
            .HasForeignKey(x => x.ResearcherId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.ResearcherId, x.ProviderKind }).IsUnique();
    }
}

public sealed class AiUsageRecordEntityConfig : IEntityTypeConfiguration<AiUsageRecord>
{
    public void Configure(EntityTypeBuilder<AiUsageRecord> builder)
    {
        builder.ToTable("AiUsageRecords");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ProviderKind).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.OperationType).HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.RequestedModelId).HasMaxLength(120).IsRequired();
        builder.Property(x => x.ReturnedModelId).HasMaxLength(120);
        builder.Property(x => x.ProviderRequestId).HasMaxLength(120);
        builder.Property(x => x.MeasurementKind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.EstimatedCostUsd).HasColumnType("TEXT");
        builder.Property(x => x.PricingNote).HasMaxLength(300);
        builder.Property(x => x.ErrorCategory).HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.ErrorSummary).HasMaxLength(600);

        builder.HasOne<ResearcherAccount>()
            .WithMany()
            .HasForeignKey(x => x.ResearcherId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<Workspace>()
            .WithMany()
            .HasForeignKey(x => x.WorkspaceId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.ResearcherId, x.CreatedUtc });
        builder.HasIndex(x => new { x.ResearcherId, x.WorkspaceId, x.CreatedUtc });
    }
}
