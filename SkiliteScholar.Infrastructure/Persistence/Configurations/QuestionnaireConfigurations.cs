using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Infrastructure.Persistence.Configurations;

public sealed class ResearchQuestionnaireConfiguration : IEntityTypeConfiguration<ResearchQuestionnaire>
{
    public void Configure(EntityTypeBuilder<ResearchQuestionnaire> builder)
    {
        builder.ToTable("ResearchQuestionnaires");
        builder.HasKey(q => q.Id);

        builder.Property(q => q.Title).HasMaxLength(ResearchQuestionnaire.MaxTitleLength).IsRequired();
        builder.Property(q => q.Description).HasMaxLength(ResearchQuestionnaire.MaxDescriptionLength);
        builder.Property(q => q.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(q => q.SourceType).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(q => q.DatasetRevision).IsConcurrencyToken();
        builder.Property(q => q.InstrumentApprovalState).HasMaxLength(40).HasDefaultValue("Draft").IsRequired();
        builder.Property(q => q.GenerationOperationKey).HasMaxLength(100);
        builder.HasIndex(q => new { q.WorkspaceId, q.ResearcherId, q.GenerationOperationKey }).IsUnique()
            .HasFilter("\"GenerationOperationKey\" IS NOT NULL");
        builder.Property(q => q.OriginalSourceFileName).HasMaxLength(260);
        builder.Property(q => q.OriginalSourceFileHash).HasMaxLength(128);
        builder.Property(q => q.SourceWorksheetName).HasMaxLength(160);
        builder.Property(q => q.ExternalResourceId).HasMaxLength(200);
        builder.Property(q => q.ExternalResourceUrl).HasMaxLength(500);
        builder.Property(q => q.ExternalWorksheetId).HasMaxLength(120);
        builder.Property(q => q.ExternalRange).HasMaxLength(120);
        builder.Property(q => q.ExternalRowIdentityColumn).HasMaxLength(200);
        builder.Property(q => q.ConnectedGoogleAccountEmail).HasMaxLength(200);
        builder.Property(q => q.LastSyncStatus).HasMaxLength(64);
        builder.Property(q => q.LastSyncError).HasMaxLength(600);

        builder.HasIndex(q => new { q.WorkspaceId, q.ResearcherId });
        builder.HasOne(q => q.Workspace)
            .WithMany()
            .HasForeignKey(q => q.WorkspaceId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class QuestionnaireQuestionConfiguration : IEntityTypeConfiguration<QuestionnaireQuestion>
{
    public void Configure(EntityTypeBuilder<QuestionnaireQuestion> builder)
    {
        builder.ToTable("QuestionnaireQuestions");
        builder.HasKey(q => q.Id);

        builder.Property(q => q.SectionTitle).HasMaxLength(QuestionnaireQuestion.MaxSectionTitleLength);
        builder.Property(q => q.VariableCode).HasMaxLength(QuestionnaireQuestion.MaxVariableCodeLength).IsRequired();
        builder.Property(q => q.QuestionText).HasMaxLength(QuestionnaireQuestion.MaxQuestionTextLength).IsRequired();
        builder.Property(q => q.QuestionType).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(q => q.ScaleMinLabel).HasMaxLength(120);
        builder.Property(q => q.ScaleMaxLabel).HasMaxLength(120);
        builder.Property(q => q.OriginalColumnHeader).HasMaxLength(300);
        builder.Property(q => q.ExternalQuestionId).HasMaxLength(160);
        builder.Property(q => q.ExternalGroupTitle).HasMaxLength(300);
        builder.Property(q => q.UnsupportedTypeNote).HasMaxLength(400);

        builder.HasIndex(q => new { q.QuestionnaireId, q.DisplayOrder });
        builder.HasOne(q => q.Questionnaire)
            .WithMany(p => p.Questions)
            .HasForeignKey(q => q.QuestionnaireId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class QuestionnaireQuestionOptionConfiguration : IEntityTypeConfiguration<QuestionnaireQuestionOption>
{
    public void Configure(EntityTypeBuilder<QuestionnaireQuestionOption> builder)
    {
        builder.ToTable("QuestionnaireQuestionOptions");
        builder.HasKey(o => o.Id);

        builder.Property(o => o.Label).HasMaxLength(QuestionnaireQuestionOption.MaxLabelLength).IsRequired();
        builder.HasIndex(o => new { o.QuestionId, o.DisplayOrder });
        builder.HasOne(o => o.Question)
            .WithMany(q => q.Options)
            .HasForeignKey(o => o.QuestionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class QuestionnaireRespondentConfiguration : IEntityTypeConfiguration<QuestionnaireRespondent>
{
    public void Configure(EntityTypeBuilder<QuestionnaireRespondent> builder)
    {
        builder.ToTable("QuestionnaireRespondents");
        builder.HasKey(r => r.Id);

        builder.Property(r => r.RespondentCode).HasMaxLength(QuestionnaireRespondent.MaxRespondentCodeLength).IsRequired();
        builder.Property(r => r.SourceMetadataJson).HasMaxLength(4000);
        builder.Property(r => r.ExternalResponseId).HasMaxLength(200);
        builder.Property(r => r.ExternalSourceResourceId).HasMaxLength(256);
        builder.Property(r => r.ContributorLabel).HasMaxLength(160);

        builder.HasIndex(r => new { r.QuestionnaireId, r.RespondentCode }).IsUnique();
        builder.HasIndex(r => new { r.QuestionnaireId, r.ExternalSourceResourceId, r.ExternalResponseId }).IsUnique();
        builder.HasOne(r => r.Questionnaire)
            .WithMany(q => q.Respondents)
            .HasForeignKey(r => r.QuestionnaireId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class QuestionnaireResponseValueConfiguration : IEntityTypeConfiguration<QuestionnaireResponseValue>
{
    public void Configure(EntityTypeBuilder<QuestionnaireResponseValue> builder)
    {
        builder.ToTable("QuestionnaireResponseValues");
        builder.HasKey(v => v.Id);

        builder.Property(v => v.RawValue).HasMaxLength(QuestionnaireResponseValue.MaxValueLength);
        builder.Property(v => v.CleanedValue).HasMaxLength(QuestionnaireResponseValue.MaxValueLength);
        builder.Property(v => v.ValidationWarning).HasMaxLength(400);
        builder.Property(v => v.SyncConflictNote).HasMaxLength(500);

        builder.HasIndex(v => new { v.RespondentId, v.QuestionId }).IsUnique();
        builder.HasOne(v => v.Respondent)
            .WithMany(r => r.Values)
            .HasForeignKey(v => v.RespondentId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(v => v.Question)
            .WithMany()
            .HasForeignKey(v => v.QuestionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class QuestionnaireQuestionMappingConfiguration : IEntityTypeConfiguration<QuestionnaireQuestionMapping>
{
    public void Configure(EntityTypeBuilder<QuestionnaireQuestionMapping> builder)
    {
        builder.ToTable("QuestionnaireQuestionMappings");
        builder.HasKey(m => m.Id);

        builder.Property(m => m.MappingNotes).HasMaxLength(600);
        builder.HasIndex(m => m.QuestionId);
        builder.HasOne(m => m.Question)
            .WithMany(q => q.Mappings)
            .HasForeignKey(m => m.QuestionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class QuestionnaireDatasetRevisionConfiguration : IEntityTypeConfiguration<QuestionnaireDatasetRevision>
{
    public void Configure(EntityTypeBuilder<QuestionnaireDatasetRevision> builder)
    {
        builder.ToTable("QuestionnaireDatasetRevisions");
        builder.HasKey(r => r.Id);

        builder.Property(r => r.SourceType).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(r => r.OriginalFileName).HasMaxLength(260);
        builder.Property(r => r.FileContentHash).HasMaxLength(128);
        builder.Property(r => r.WorksheetName).HasMaxLength(160);
        builder.Property(r => r.ContributorLabel).HasMaxLength(160);
        builder.Property(r => r.ExternalResourceId).HasMaxLength(200);
        builder.Property(r => r.Summary).HasMaxLength(500).IsRequired();

        builder.HasIndex(r => new { r.QuestionnaireId, r.RevisionNumber });
        builder.HasOne(r => r.Questionnaire)
            .WithMany(q => q.Revisions)
            .HasForeignKey(r => r.QuestionnaireId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
