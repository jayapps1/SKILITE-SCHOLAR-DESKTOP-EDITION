using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Infrastructure.Persistence.Configurations;

public sealed class WorkspaceConfiguration : IEntityTypeConfiguration<Workspace>
{
    public void Configure(EntityTypeBuilder<Workspace> builder)
    {
        builder.ToTable("Workspaces");
        builder.HasKey(w => w.Id);

        builder.Property(w => w.Title).HasMaxLength(Workspace.MaxTitleLength).IsRequired();
        builder.Property(w => w.ShortDescription).HasMaxLength(Workspace.MaxDescriptionLength);
        builder.Property(w => w.ResearchDiscipline).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(w => w.ResearchMode).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(w => w.DocumentType)
            .HasConversion<string>()
            .HasMaxLength(32)
            .HasDefaultValue(ResearchDocumentType.FinalYearProjectReport)
            .IsRequired();
        builder.Property(w => w.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(w => w.CreatedUtc).IsRequired();
        builder.Property(w => w.UpdatedUtc).IsRequired();

        builder.HasIndex(w => new { w.OwnerResearcherId, w.Status });
        builder.HasIndex(w => new { w.OwnerResearcherId, w.LastOpenedUtc });
        builder.HasIndex(w => new { w.OwnerResearcherId, w.Title });

        builder.HasOne(w => w.Owner)
            .WithMany()
            .HasForeignKey(w => w.OwnerResearcherId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
