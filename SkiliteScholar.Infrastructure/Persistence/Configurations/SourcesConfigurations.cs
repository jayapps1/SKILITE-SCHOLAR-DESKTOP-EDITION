using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Infrastructure.Persistence.Configurations;

public sealed class ReferenceMetadataRevisionConfiguration : IEntityTypeConfiguration<ReferenceMetadataRevision>
{
    public void Configure(EntityTypeBuilder<ReferenceMetadataRevision> builder)
    {
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => new { x.ReferenceId, x.Revision }).IsUnique();
        builder.HasIndex(x => new { x.ReferenceId, x.OperationId }).IsUnique();
        builder.HasOne<AcademicSource>().WithMany().HasForeignKey(x => x.ReferenceId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class AcademicSourceConfiguration : IEntityTypeConfiguration<AcademicSource>
{
    public void Configure(EntityTypeBuilder<AcademicSource> builder)
    {
        builder.ToTable("AcademicSources");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Title).HasMaxLength(AcademicSource.MaxTitleLength).IsRequired();
        builder.Property(x => x.NormalizedTitle).HasMaxLength(AcademicSource.MaxTitleLength).IsRequired();
        builder.Property(x => x.PublicationDate).HasMaxLength(60);
        builder.Property(x => x.SourceType).HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.JournalOrConference).HasMaxLength(AcademicSource.MaxShortFieldLength);
        builder.Property(x => x.Publisher).HasMaxLength(AcademicSource.MaxShortFieldLength);
        builder.Property(x => x.Edition).HasMaxLength(80);
        builder.Property(x => x.Volume).HasMaxLength(60);
        builder.Property(x => x.Issue).HasMaxLength(60);
        builder.Property(x => x.PageRange).HasMaxLength(80);
        builder.Property(x => x.ArticleNumber).HasMaxLength(80);
        builder.Property(x => x.Doi).HasMaxLength(200);
        builder.Property(x => x.NormalizedDoi).HasMaxLength(200);
        builder.Property(x => x.Isbn).HasMaxLength(60);
        builder.Property(x => x.NormalizedIsbn).HasMaxLength(60);
        builder.Property(x => x.Issn).HasMaxLength(60);
        builder.Property(x => x.Url).HasMaxLength(1000);
        builder.Property(x => x.Abstract).HasMaxLength(AcademicSource.MaxAbstractLength);
        builder.Property(x => x.Keywords).HasMaxLength(1000);
        builder.Property(x => x.Language).HasMaxLength(80);
        builder.Property(x => x.Institution).HasMaxLength(AcademicSource.MaxShortFieldLength);
        builder.Property(x => x.AccessDate).HasMaxLength(60);
        builder.Property(x => x.UserNotes).HasMaxLength(AcademicSource.MaxNotesLength);

        builder.Property(x => x.MetadataProvenance).HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.ProcessingStatus).HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.ProcessingError).HasMaxLength(1000);
        builder.Property(x => x.SemanticIndexingStatus).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.LifecycleStatus).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.CitationKey).HasMaxLength(80);
        builder.Property(x => x.GroundsResearchDesign).HasDefaultValue(true);
        builder.Property(x => x.ActiveInReportCitations).HasDefaultValue(true);
        builder.Property(x => x.RelevanceStatus).HasDefaultValue(ReferenceRelevanceStatus.Unreviewed);
        builder.Property(x => x.ConcurrencyVersion).IsConcurrencyToken();

        builder.HasOne<Workspace>()
            .WithMany()
            .HasForeignKey(x => x.WorkspaceId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Authors).WithOne().HasForeignKey(x => x.AcademicSourceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.Tags).WithOne().HasForeignKey(x => x.AcademicSourceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.Attachments).WithOne().HasForeignKey(x => x.AcademicSourceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.Revisions).WithOne().HasForeignKey(x => x.AcademicSourceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.ExtractedDocuments).WithOne().HasForeignKey(x => x.AcademicSourceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.Chunks).WithOne().HasForeignKey(x => x.AcademicSourceId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.WorkspaceId, x.LifecycleStatus });
        builder.HasIndex(x => new { x.WorkspaceId, x.LifecycleStatus, x.GroundsResearchDesign, x.ActiveInReportCitations });
        builder.HasIndex(x => new { x.WorkspaceId, x.NormalizedDoi });
        builder.HasIndex(x => new { x.WorkspaceId, x.NormalizedTitle });
    }
}

public sealed class AcademicAuthorConfiguration : IEntityTypeConfiguration<AcademicAuthor>
{
    public void Configure(EntityTypeBuilder<AcademicAuthor> builder)
    {
        builder.ToTable("AcademicAuthors");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DisplayName).HasMaxLength(200).IsRequired();
        builder.Property(x => x.FamilyName).HasMaxLength(120);
        builder.Property(x => x.GivenName).HasMaxLength(120);
        builder.HasIndex(x => new { x.AcademicSourceId, x.DisplayOrder });
    }
}

public sealed class SourceTagConfiguration : IEntityTypeConfiguration<SourceTag>
{
    public void Configure(EntityTypeBuilder<SourceTag> builder)
    {
        builder.ToTable("SourceTags");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Name).HasMaxLength(80).IsRequired();
        builder.Property(x => x.NormalizedName).HasMaxLength(80).IsRequired();
        builder.HasIndex(x => new { x.AcademicSourceId, x.NormalizedName }).IsUnique();
    }
}

public sealed class SourceAttachmentConfiguration : IEntityTypeConfiguration<SourceAttachment>
{
    public void Configure(EntityTypeBuilder<SourceAttachment> builder)
    {
        builder.ToTable("SourceAttachments");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.OriginalFileName).HasMaxLength(260).IsRequired();
        builder.Property(x => x.StoredFileName).HasMaxLength(160).IsRequired();
        builder.Property(x => x.FileExtension).HasMaxLength(20).IsRequired();
        builder.Property(x => x.MimeType).HasMaxLength(120).IsRequired();
        builder.Property(x => x.ContentHash).HasMaxLength(80).IsRequired();
        builder.HasIndex(x => new { x.AcademicSourceId, x.IsCurrent });
        builder.HasIndex(x => x.ContentHash);
    }
}

public sealed class SourceRevisionConfiguration : IEntityTypeConfiguration<SourceRevision>
{
    public void Configure(EntityTypeBuilder<SourceRevision> builder)
    {
        builder.ToTable("SourceRevisions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ContentHash).HasMaxLength(80).IsRequired();
        builder.Property(x => x.OriginalFileName).HasMaxLength(260).IsRequired();
        builder.Property(x => x.StoredFileName).HasMaxLength(160).IsRequired();
        builder.Property(x => x.ChangeSummary).HasMaxLength(400);
        builder.HasIndex(x => new { x.AcademicSourceId, x.RevisionNumber }).IsUnique();
    }
}

public sealed class ExtractedDocumentConfiguration : IEntityTypeConfiguration<ExtractedDocument>
{
    public void Configure(EntityTypeBuilder<ExtractedDocument> builder)
    {
        builder.ToTable("ExtractedDocuments");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ExtractorName).HasMaxLength(60).IsRequired();
        builder.Property(x => x.FullText).IsRequired();
        builder.Property(x => x.WarningsSummary).HasMaxLength(2000);
        builder.HasIndex(x => new { x.AcademicSourceId, x.IsCurrent });
    }
}

public sealed class DocumentChunkConfiguration : IEntityTypeConfiguration<DocumentChunk>
{
    public void Configure(EntityTypeBuilder<DocumentChunk> builder)
    {
        builder.ToTable("DocumentChunks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Text).IsRequired();
        builder.Property(x => x.LocationLabel).HasMaxLength(200).IsRequired();
        builder.Property(x => x.RelevantHeading).HasMaxLength(200);
        builder.Property(x => x.ContentHash).HasMaxLength(80).IsRequired();
        builder.Property(x => x.ChunkingConfigVersion).HasMaxLength(60).IsRequired();
        builder.HasIndex(x => new { x.AcademicSourceId, x.IsCurrent, x.ChunkOrder });
        builder.HasIndex(x => new { x.SourceRevisionId, x.ChunkOrder });
    }
}

public sealed class ResearchNoteConfiguration : IEntityTypeConfiguration<ResearchNote>
{
    public void Configure(EntityTypeBuilder<ResearchNote> builder)
    {
        builder.ToTable("ResearchNotes");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Title).HasMaxLength(ResearchNote.MaxTitleLength).IsRequired();
        builder.Property(x => x.Content).HasMaxLength(ResearchNote.MaxContentLength).IsRequired();
        builder.Property(x => x.NoteKind).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.QuotedPassage).HasMaxLength(ResearchNote.MaxContentLength);
        builder.Property(x => x.PageOrLocation).HasMaxLength(160);
        builder.Property(x => x.AttributionText).HasMaxLength(300);

        builder.HasOne<Workspace>()
            .WithMany()
            .HasForeignKey(x => x.WorkspaceId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<AcademicSource>()
            .WithMany(s => s.Notes)
            .HasForeignKey(x => x.AcademicSourceId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.WorkspaceId, x.AcademicSourceId });
    }
}

public sealed class ProjectEvidenceConfiguration : IEntityTypeConfiguration<ProjectEvidence>
{
    public void Configure(EntityTypeBuilder<ProjectEvidence> builder)
    {
        builder.ToTable("ProjectEvidenceItems");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Title).HasMaxLength(ProjectEvidence.MaxTitleLength).IsRequired();
        builder.Property(x => x.Category).HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(ProjectEvidence.MaxDescriptionLength);
        builder.Property(x => x.TagsCsv).HasMaxLength(500);
        builder.Property(x => x.OriginalFileName).HasMaxLength(260).IsRequired();
        builder.Property(x => x.StoredFileName).HasMaxLength(160).IsRequired();
        builder.Property(x => x.FileExtension).HasMaxLength(20).IsRequired();
        builder.Property(x => x.MimeType).HasMaxLength(120).IsRequired();
        builder.Property(x => x.ContentHash).HasMaxLength(80).IsRequired();
        builder.Property(x => x.VerificationStatus).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.VerificationNotes).HasMaxLength(1000);
        builder.Property(x => x.SecretWarningSummary).HasMaxLength(600);
        builder.Property(x => x.LifecycleStatus).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.ConcurrencyVersion).IsConcurrencyToken();

        builder.HasOne<Workspace>()
            .WithMany()
            .HasForeignKey(x => x.WorkspaceId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.WorkspaceId, x.LifecycleStatus, x.Category });
    }
}
