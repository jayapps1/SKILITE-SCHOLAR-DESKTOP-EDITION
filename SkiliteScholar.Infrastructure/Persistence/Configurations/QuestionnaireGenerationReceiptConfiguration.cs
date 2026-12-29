using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Infrastructure.Persistence.Configurations;

/// <summary>The request digest is a unique claim acquired before any billed provider invocation.</summary>
public sealed class QuestionnaireGenerationReceiptConfiguration : IEntityTypeConfiguration<QuestionnaireGenerationReceipt>
{
    public void Configure(EntityTypeBuilder<QuestionnaireGenerationReceipt> builder)
    {
        builder.ToTable("QuestionnaireGenerationReceipts");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasMaxLength(64);
        builder.Property(r => r.State).HasMaxLength(24).IsRequired();
        builder.Property(r => r.Version).IsConcurrencyToken();
        builder.Property(r => r.FailureMessage).HasMaxLength(2000);
        builder.HasIndex(r => new { r.WorkspaceId, r.ResearcherId });
        builder.HasOne<Domain.Workspaces.Workspace>().WithMany().HasForeignKey(r => r.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
    }
}
