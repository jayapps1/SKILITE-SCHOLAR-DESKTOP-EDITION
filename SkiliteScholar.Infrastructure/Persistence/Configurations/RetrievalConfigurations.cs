using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Retrieval;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Infrastructure.Persistence.Configurations;

public sealed class DocumentEmbeddingConfiguration : IEntityTypeConfiguration<DocumentEmbedding>
{
    public void Configure(EntityTypeBuilder<DocumentEmbedding> builder)
    {
        builder.ToTable("DocumentEmbeddings");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ChunkContentHash).HasMaxLength(80).IsRequired();
        builder.Property(x => x.ChunkingConfigVersion).HasMaxLength(60).IsRequired();
        builder.Property(x => x.ProviderKind).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.EmbeddingModelId).HasMaxLength(120).IsRequired();
        builder.Property(x => x.VectorBytes).IsRequired();

        builder.HasOne<Workspace>()
            .WithMany()
            .HasForeignKey(x => x.WorkspaceId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<AcademicSource>()
            .WithMany()
            .HasForeignKey(x => x.AcademicSourceId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<DocumentChunk>()
            .WithMany()
            .HasForeignKey(x => x.DocumentChunkId)
            .OnDelete(DeleteBehavior.Cascade);

        // Prevent duplicate local vectors for the same chunk + provider + model + revision.
        builder.HasIndex(x => new { x.DocumentChunkId, x.ProviderKind, x.EmbeddingModelId, x.EmbeddingModelRevision })
            .IsUnique()
            .HasDatabaseName("UX_DocumentEmbeddings_ChunkModelIdentity");

        builder.HasIndex(x => new { x.WorkspaceId, x.IsActive, x.ProviderKind, x.EmbeddingModelId, x.EmbeddingModelRevision });
        builder.HasIndex(x => new { x.WorkspaceId, x.AcademicSourceId, x.SourceRevisionId });
    }
}

public sealed class EmbeddingIndexJobConfiguration : IEntityTypeConfiguration<EmbeddingIndexJob>
{
    public void Configure(EntityTypeBuilder<EmbeddingIndexJob> builder)
    {
        builder.ToTable("EmbeddingIndexJobs");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ProviderKind).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.EmbeddingModelId).HasMaxLength(120).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.ErrorSummary).HasMaxLength(1000);

        builder.HasOne<Workspace>()
            .WithMany()
            .HasForeignKey(x => x.WorkspaceId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<ResearcherAccount>()
            .WithMany()
            .HasForeignKey(x => x.ResearcherId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.WorkspaceId, x.StartedUtc });
    }
}
