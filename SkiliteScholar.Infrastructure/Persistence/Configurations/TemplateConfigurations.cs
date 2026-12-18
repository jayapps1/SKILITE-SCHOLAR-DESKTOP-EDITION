using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Infrastructure.Persistence.Configurations;

public sealed class ResearchTemplateConfiguration : IEntityTypeConfiguration<ResearchTemplate>
{
    public void Configure(EntityTypeBuilder<ResearchTemplate> builder)
    {
        builder.ToTable("ResearchTemplates");
        builder.HasKey(t => t.Id);

        builder.Property(t => t.Name).HasMaxLength(ResearchTemplate.MaxNameLength).IsRequired();
        builder.Property(t => t.Description).HasMaxLength(ResearchTemplate.MaxDescriptionLength);
        builder.Property(t => t.Origin).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(t => t.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(t => t.OriginalFileName).HasMaxLength(260);
        builder.Property(t => t.StoredFileName).HasMaxLength(160);
        builder.Property(t => t.FileContentHash).HasMaxLength(128);
        builder.Property(t => t.ImportWarningsSummary).HasMaxLength(2000);
        builder.Property(t => t.ConcurrencyVersion).IsConcurrencyToken();
        builder.Property(t => t.CreatedUtc).IsRequired();
        builder.Property(t => t.UpdatedUtc).IsRequired();

        builder.HasIndex(t => new { t.WorkspaceId, t.Status });
        // Enforce at most ONE active template per workspace at the SQLite persistence layer!
        builder.HasIndex(t => t.WorkspaceId)
            .HasDatabaseName("UX_ResearchTemplates_OneActivePerWorkspace")
            .IsUnique()
            .HasFilter("\"Status\" = 'Active'");

        builder.OwnsOne(t => t.Formatting, f =>
        {
            f.Property(p => p.FontFamily).HasColumnName("FmtFontFamily").HasMaxLength(100).IsRequired();
            f.Property(p => p.BodyFontSizePt).HasColumnName("FmtBodyFontSizePt");
            f.Property(p => p.Heading1FontSizePt).HasColumnName("FmtHeading1FontSizePt");
            f.Property(p => p.Heading2FontSizePt).HasColumnName("FmtHeading2FontSizePt");
            f.Property(p => p.Heading3FontSizePt).HasColumnName("FmtHeading3FontSizePt");
            f.Property(p => p.LineSpacing).HasColumnName("FmtLineSpacing");
            f.Property(p => p.ParagraphSpacingAfterPt).HasColumnName("FmtParagraphSpacingAfterPt");
            f.Property(p => p.TextAlignment).HasColumnName("FmtTextAlignment").HasConversion<string>().HasMaxLength(24);
            f.Property(p => p.PageSize).HasColumnName("FmtPageSize").HasConversion<string>().HasMaxLength(24);
            f.Property(p => p.PageOrientation).HasColumnName("FmtPageOrientation").HasConversion<string>().HasMaxLength(24);
            f.Property(p => p.MarginTopCm).HasColumnName("FmtMarginTopCm");
            f.Property(p => p.MarginBottomCm).HasColumnName("FmtMarginBottomCm");
            f.Property(p => p.MarginLeftCm).HasColumnName("FmtMarginLeftCm");
            f.Property(p => p.MarginRightCm).HasColumnName("FmtMarginRightCm");
            f.Property(p => p.EnableChapterNumbering).HasColumnName("FmtEnableChapterNumbering");
            f.Property(p => p.EnableSectionNumbering).HasColumnName("FmtEnableSectionNumbering");
            f.Property(p => p.CitationStyle).HasColumnName("FmtCitationStyle").HasConversion<string>().HasMaxLength(24);
            f.Property(p => p.NumberFiguresByChapter).HasColumnName("FmtNumberFiguresByChapter");
            f.Property(p => p.NumberTablesByChapter).HasColumnName("FmtNumberTablesByChapter");
        });

        builder.HasOne(t => t.Workspace)
            .WithMany()
            .HasForeignKey(t => t.WorkspaceId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ResearchTemplateSectionConfiguration : IEntityTypeConfiguration<ResearchTemplateSection>
{
    public void Configure(EntityTypeBuilder<ResearchTemplateSection> builder)
    {
        builder.ToTable("ResearchTemplateSections");
        builder.HasKey(s => s.Id);

        builder.Property(s => s.Title).HasMaxLength(ResearchTemplateSection.MaxTitleLength).IsRequired();
        builder.Property(s => s.Classification).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(s => s.CustomNumberingPrefix).HasMaxLength(32);

        builder.HasIndex(s => new { s.ResearchTemplateId, s.ParentSectionId, s.DisplayOrder });

        builder.OwnsOne(s => s.Guidance, g =>
        {
            g.Property(p => p.Purpose).HasColumnName("GuidePurpose").HasMaxLength(1000);
            g.Property(p => p.Description).HasColumnName("GuideDescription").HasMaxLength(2000);
            g.Property(p => p.RequiredTopics).HasColumnName("GuideRequiredTopics").HasMaxLength(2000);
            g.Property(p => p.IncludeInformation).HasColumnName("GuideIncludeInfo").HasMaxLength(2000);
            g.Property(p => p.AvoidInformation).HasColumnName("GuideAvoidInfo").HasMaxLength(2000);
            g.Property(p => p.TargetWordCount).HasColumnName("GuideTargetWords");
            g.Property(p => p.MinWordCount).HasColumnName("GuideMinWords");
            g.Property(p => p.MaxWordCount).HasColumnName("GuideMaxWords");
            g.Property(p => p.WritingStyleOverride).HasColumnName("GuideWritingStyleOverride").HasConversion<string>().HasMaxLength(32);
            g.Property(p => p.ExplanationDepthOverride).HasColumnName("GuideDepthOverride").HasConversion<string>().HasMaxLength(24);
            g.Property(p => p.RequireCitations).HasColumnName("GuideRequireCitations");
            g.Property(p => p.RequireAcademicSources).HasColumnName("GuideRequireAcademicSources");
            g.Property(p => p.RequireProjectEvidence).HasColumnName("GuideRequireProjectEvidence");
            g.Property(p => p.IncludeResearchStarterContext).HasColumnName("GuideIncludeStarterContext");
            g.Property(p => p.DiagramOrTableExpectations).HasColumnName("GuideDiagramExpectations").HasMaxLength(1000);
            g.Property(p => p.AdditionalInstructions).HasColumnName("GuideAdditionalInstructions").HasMaxLength(2000);
            g.Property(p => p.LinkedObjectiveIdsCsv).HasColumnName("GuideLinkedObjectiveIds").HasMaxLength(1000);
            g.Property(p => p.LinkedQuestionIdsCsv).HasColumnName("GuideLinkedQuestionIds").HasMaxLength(1000);
        });

        builder.HasOne(s => s.Template)
            .WithMany(t => t.Sections)
            .HasForeignKey(s => s.ResearchTemplateId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class SectionCustomFieldConfiguration : IEntityTypeConfiguration<SectionCustomField>
{
    public void Configure(EntityTypeBuilder<SectionCustomField> builder)
    {
        builder.ToTable("SectionCustomFields");
        builder.HasKey(f => f.Id);

        builder.Property(f => f.Name).HasMaxLength(ResearchCustomField.MaxNameLength).IsRequired();
        builder.Property(f => f.NormalizedName).HasMaxLength(ResearchCustomField.MaxNameLength).IsRequired();
        builder.Property(f => f.Description).HasMaxLength(ResearchCustomField.MaxDescriptionLength);
        builder.Property(f => f.FieldType).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(f => f.SerializedValue).HasMaxLength(ResearchCustomField.MaxSerializedValueLength);
        builder.Property(f => f.DefaultValue).HasMaxLength(ResearchCustomField.MaxSerializedValueLength);
        builder.Property(f => f.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(f => f.MappedStarterPropertyName).HasMaxLength(80);

        builder.HasIndex(f => new { f.TemplateSectionId, f.NormalizedName }).IsUnique();
        builder.HasIndex(f => new { f.TemplateSectionId, f.DisplayOrder });

        builder.HasOne(f => f.Section)
            .WithMany(s => s.CustomFields)
            .HasForeignKey(f => f.TemplateSectionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class SectionCustomFieldOptionConfiguration : IEntityTypeConfiguration<SectionCustomFieldOption>
{
    public void Configure(EntityTypeBuilder<SectionCustomFieldOption> builder)
    {
        builder.ToTable("SectionCustomFieldOptions");
        builder.HasKey(o => o.Id);

        builder.Property(o => o.Label).HasMaxLength(ResearchCustomFieldOption.MaxLabelLength).IsRequired();
        builder.HasIndex(o => new { o.SectionCustomFieldId, o.DisplayOrder });

        builder.HasOne(o => o.SectionCustomField)
            .WithMany(f => f.Options)
            .HasForeignKey(o => o.SectionCustomFieldId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class TemplateRevisionConfiguration : IEntityTypeConfiguration<TemplateRevision>
{
    public void Configure(EntityTypeBuilder<TemplateRevision> builder)
    {
        builder.ToTable("TemplateRevisions");
        builder.HasKey(r => r.Id);

        builder.Property(r => r.Summary).HasMaxLength(400).IsRequired();
        builder.HasIndex(r => new { r.ResearchTemplateId, r.RevisionNumber }).IsUnique();

        builder.HasOne(r => r.Template)
            .WithMany(t => t.Revisions)
            .HasForeignKey(r => r.ResearchTemplateId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
