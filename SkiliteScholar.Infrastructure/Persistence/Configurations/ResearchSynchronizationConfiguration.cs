using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Infrastructure.Persistence.Configurations;

public sealed class ResearchSynchronizationConfiguration : IEntityTypeConfiguration<ResearchSynchronizationReceipt>
{
    public void Configure(EntityTypeBuilder<ResearchSynchronizationReceipt> b)
    {
        b.ToTable("ResearchSynchronizationReceipts"); b.HasKey(r => r.Id);
        b.Property(r => r.Version).IsConcurrencyToken();
        b.Property(r => r.InputFingerprint).HasMaxLength(64); b.Property(r => r.ContentHash).HasMaxLength(64);
        b.Property(r => r.Status).HasMaxLength(32);
        b.Property(r => r.OperationPurpose).HasMaxLength(32).HasDefaultValue("ComponentReview");
        b.HasIndex(r => new { r.WorkspaceId, r.ResearcherId, r.SectionId, r.CreatedUtc });
        b.HasOne<SkiliteScholar.Domain.Workspaces.Workspace>().WithMany().HasForeignKey(r => r.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<SkiliteScholar.Domain.Writer.ResearchDocumentSection>().WithMany().HasForeignKey(r => r.SectionId).OnDelete(DeleteBehavior.Restrict);
    }
}
