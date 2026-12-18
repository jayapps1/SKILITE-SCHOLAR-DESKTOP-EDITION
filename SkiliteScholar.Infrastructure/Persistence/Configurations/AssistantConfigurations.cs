using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Infrastructure.Persistence.Configurations;

public sealed class ResearchConversationConfiguration : IEntityTypeConfiguration<ResearchConversation>
{
    public void Configure(EntityTypeBuilder<ResearchConversation> builder)
    {
        builder.ToTable("ResearchConversations");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Title).HasMaxLength(ResearchConversation.MaxTitleLength).IsRequired();
        builder.Property(x => x.DefaultMode).HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.LifecycleStatus).HasConversion<string>().HasMaxLength(24).IsRequired();

        builder.HasOne<Workspace>()
            .WithMany()
            .HasForeignKey(x => x.WorkspaceId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<ResearcherAccount>()
            .WithMany()
            .HasForeignKey(x => x.ResearcherId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Messages)
            .WithOne()
            .HasForeignKey(x => x.ConversationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.WorkspaceId, x.ResearcherId, x.UpdatedUtc });
    }
}

public sealed class ResearchMessageConfiguration : IEntityTypeConfiguration<ResearchMessage>
{
    public void Configure(EntityTypeBuilder<ResearchMessage> builder)
    {
        builder.ToTable("ResearchMessages");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Role).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.Content).IsRequired();
        builder.Property(x => x.RequestType).HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.ContextMode).HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.ResponseStatus).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.ModelUsed).HasMaxLength(120);
        builder.Property(x => x.EstimatedCostUsd).HasColumnType("TEXT");
        builder.Property(x => x.MissingInfoWarningsSummary).HasMaxLength(2000);
        builder.Property(x => x.UnsupportedClaimsSummary).HasMaxLength(2000);
        builder.Property(x => x.FollowUpSuggestionsSummary).HasMaxLength(2000);
        builder.Property(x => x.RetrievalModeUsed).HasMaxLength(40);

        builder.HasMany(x => x.Citations)
            .WithOne()
            .HasForeignKey(x => x.ResearchMessageId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.EvidenceLinks)
            .WithOne()
            .HasForeignKey(x => x.ResearchMessageId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.ConversationId, x.CreatedUtc });
    }
}

public sealed class CitationAnchorConfiguration : IEntityTypeConfiguration<CitationAnchor>
{
    public void Configure(EntityTypeBuilder<CitationAnchor> builder)
    {
        builder.ToTable("CitationAnchors");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.SourceTitle).HasMaxLength(500).IsRequired();
        builder.Property(x => x.LocationLabel).HasMaxLength(200).IsRequired();
        builder.Property(x => x.ClaimExcerpt).HasMaxLength(500);
        builder.Property(x => x.ReviewStatus).HasConversion<string>().HasMaxLength(40).IsRequired();

        builder.HasIndex(x => new { x.ResearchMessageId, x.DisplayOrder });
        builder.HasIndex(x => x.SourceId);
    }
}

public sealed class ResearchMessageEvidenceConfiguration : IEntityTypeConfiguration<ResearchMessageEvidence>
{
    public void Configure(EntityTypeBuilder<ResearchMessageEvidence> builder)
    {
        builder.ToTable("ResearchMessageEvidence");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.SourceTitle).HasMaxLength(500).IsRequired();
        builder.Property(x => x.LocationLabel).HasMaxLength(200).IsRequired();
        builder.Property(x => x.PassageExcerpt).HasMaxLength(1000).IsRequired();

        builder.HasIndex(x => x.ResearchMessageId);
    }
}

public sealed class SavedResearchDraftConfiguration : IEntityTypeConfiguration<SavedResearchDraft>
{
    public void Configure(EntityTypeBuilder<SavedResearchDraft> builder)
    {
        builder.ToTable("SavedResearchDrafts");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Title).HasMaxLength(SavedResearchDraft.MaxTitleLength).IsRequired();
        builder.Property(x => x.Content).IsRequired();
        builder.Property(x => x.ContextMode).HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.ModelUsed).HasMaxLength(120);
        builder.Property(x => x.ProvisionalCitationsSummary).HasMaxLength(2000);

        builder.HasOne<Workspace>()
            .WithMany()
            .HasForeignKey(x => x.WorkspaceId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<ResearcherAccount>()
            .WithMany()
            .HasForeignKey(x => x.ResearcherId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.WorkspaceId, x.ResearcherId, x.UpdatedUtc });
    }
}
