using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Infrastructure.Persistence.Configurations;

public sealed class ResearchAlignmentEntryConfiguration : IEntityTypeConfiguration<ResearchAlignmentEntry>
{
    public void Configure(EntityTypeBuilder<ResearchAlignmentEntry> b)
    {
        b.ToTable("ResearchAlignmentEntries"); b.HasKey(e => e.Id);
        b.Property(e => e.Version).IsConcurrencyToken();
        b.Property(e => e.Text).HasMaxLength(4000);
        b.Property(e => e.DecisionKey).HasMaxLength(64);
        b.Property(e => e.InputFingerprint).HasMaxLength(64);
        b.HasIndex(e => new { e.WorkspaceId, e.ResearcherId, e.DecisionKey }).IsUnique();
        b.HasOne<SkiliteScholar.Domain.Workspaces.Workspace>().WithMany().HasForeignKey(e => e.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
    }
}
public sealed class ResearchAlignmentRevisionConfiguration : IEntityTypeConfiguration<ResearchAlignmentRevision>
{
    public void Configure(EntityTypeBuilder<ResearchAlignmentRevision> b)
    {
        b.ToTable("ResearchAlignmentRevisions"); b.HasKey(e => e.Id);
        b.HasIndex(e => new { e.WorkspaceId, e.ResearcherId, e.CreatedUtc });
        b.HasOne<SkiliteScholar.Domain.Workspaces.Workspace>().WithMany().HasForeignKey(e => e.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
    }
}
