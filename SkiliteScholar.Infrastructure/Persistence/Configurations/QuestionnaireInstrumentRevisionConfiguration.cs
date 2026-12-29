using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Infrastructure.Persistence.Configurations;

/// <summary>Indexes immutable instrument history separately from dataset import provenance.</summary>
public sealed class QuestionnaireInstrumentRevisionConfiguration : IEntityTypeConfiguration<QuestionnaireInstrumentRevision>
{
    public void Configure(EntityTypeBuilder<QuestionnaireInstrumentRevision> builder)
    {
        builder.ToTable("QuestionnaireInstrumentRevisions");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Reason).HasMaxLength(2000).IsRequired();
        builder.Property(r => r.SnapshotJson).IsRequired();
        builder.HasIndex(r => new { r.QuestionnaireId, r.RevisionNumber }).IsUnique();
        builder.HasOne(r => r.Questionnaire).WithMany(q => q.InstrumentRevisions).HasForeignKey(r => r.QuestionnaireId).OnDelete(DeleteBehavior.Cascade);
    }
}
