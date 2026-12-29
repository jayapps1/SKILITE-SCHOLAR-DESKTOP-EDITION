using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Infrastructure.Persistence.Configurations;

/// <summary>Private, owner-scoped collection receipts are independent of instrument approval.</summary>
public sealed class GooglePublicationConfiguration : IEntityTypeConfiguration<GoogleQuestionnairePublication>
{
    public void Configure(EntityTypeBuilder<GoogleQuestionnairePublication> builder)
    {
        builder.ToTable("GoogleQuestionnairePublications");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Version).IsConcurrencyToken();
        builder.Property(p => p.StructureFingerprint).HasMaxLength(64).IsRequired();
        builder.Property(p => p.MeasurementFingerprint).HasMaxLength(64).IsRequired();
        builder.Property(p => p.DestinationAccount).HasMaxLength(320).IsRequired();
        builder.Property(p => p.ExternalFormId).HasMaxLength(256);
        builder.HasIndex(p => new { p.ResearcherId, p.WorkspaceId, p.QuestionnaireId });
        builder.HasIndex(p => new { p.ResearcherId, p.ExternalFormId });
        builder.HasIndex(p => p.QuestionnaireId).IsUnique().HasFilter("\"PublicationState\" IN (0, 1, 2)");
        builder.HasOne<ResearchQuestionnaire>().WithMany().HasForeignKey(p => p.QuestionnaireId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<QuestionnaireInstrumentRevision>().WithMany().HasForeignKey(p => p.InstrumentRevisionId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class GoogleCollectionOperationConfiguration : IEntityTypeConfiguration<GoogleCollectionOperation>
{
    public void Configure(EntityTypeBuilder<GoogleCollectionOperation> builder)
    {
        builder.ToTable("GoogleCollectionOperations");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Version).IsConcurrencyToken();
        builder.Property(p => p.OperationKey).HasMaxLength(160).IsRequired();
        builder.Property(p => p.Stage).HasMaxLength(100).IsRequired();
        builder.Property(p => p.SafeError).HasMaxLength(2000);
        builder.HasIndex(p => new { p.ResearcherId, p.OperationKey }).IsUnique();
        builder.HasIndex(p => new { p.ResearcherId, p.WorkspaceId, p.QuestionnaireId });
        builder.HasOne<GoogleQuestionnairePublication>().WithMany().HasForeignKey(p => p.PublicationId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class GoogleResponseRevisionConfiguration : IEntityTypeConfiguration<GoogleResponseRevision>
{
    public void Configure(EntityTypeBuilder<GoogleResponseRevision> builder)
    {
        builder.ToTable("GoogleResponseRevisions");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Reason).HasMaxLength(2000).IsRequired();
        builder.Property(p => p.SourceResourceId).HasMaxLength(256).IsRequired();
        builder.Property(p => p.ExternalResponseId).HasMaxLength(200);
        builder.HasIndex(p => new { p.ResearcherId, p.WorkspaceId, p.QuestionnaireId, p.RespondentId });
        builder.HasOne<GoogleCollectionOperation>().WithMany().HasForeignKey(p => p.OperationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<QuestionnaireRespondent>().WithMany().HasForeignKey(p => p.RespondentId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class GoogleCollectionConflictConfiguration : IEntityTypeConfiguration<GoogleCollectionConflict>
{
    public void Configure(EntityTypeBuilder<GoogleCollectionConflict> builder)
    {
        builder.ToTable("GoogleCollectionConflicts");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Summary).HasMaxLength(2000).IsRequired();
        builder.Property(p => p.Resolution).HasMaxLength(2000);
        builder.HasIndex(p => new { p.ResearcherId, p.WorkspaceId, p.PublicationId, p.Resolved });
        builder.HasOne<GoogleQuestionnairePublication>().WithMany().HasForeignKey(p => p.PublicationId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class GooglePublicationBatchReceiptConfiguration : IEntityTypeConfiguration<GooglePublicationBatchReceipt>
{
    public void Configure(EntityTypeBuilder<GooglePublicationBatchReceipt> builder)
    {
        builder.ToTable("GooglePublicationBatchReceipts");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.OperationKey).HasMaxLength(80).IsRequired();
        builder.Property(p => p.Version).IsConcurrencyToken();
        builder.HasIndex(p => new { p.ResearcherId, p.WorkspaceId, p.OperationKey }).IsUnique();
        builder.HasOne<Domain.Workspaces.Workspace>().WithMany().HasForeignKey(p => p.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
    }
}
