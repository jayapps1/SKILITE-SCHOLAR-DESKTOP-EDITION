using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Infrastructure.Persistence.Configurations;

public sealed class ResearchStarterConfiguration : IEntityTypeConfiguration<Domain.ResearchStarter.ResearchStarter>
{
    public void Configure(EntityTypeBuilder<Domain.ResearchStarter.ResearchStarter> builder)
    {
        builder.ToTable("ResearchStarters");
        builder.HasKey(s => s.Id);

        builder.HasIndex(s => s.WorkspaceId).IsUnique();

        builder.Property(s => s.ProjectTitle).HasMaxLength(Workspace.MaxTitleLength).IsRequired();
        builder.Property(s => s.ProjectDescription).HasMaxLength(4000);
        builder.Property(s => s.ProjectType).HasMaxLength(120);
        builder.Property(s => s.TargetUsers).HasMaxLength(1000);
        builder.Property(s => s.ProposedSolution).HasMaxLength(4000);

        builder.Property(s => s.ProblemDescription).HasMaxLength(4000);
        builder.Property(s => s.ExistingSituation).HasMaxLength(3000);
        builder.Property(s => s.CurrentChallenges).HasMaxLength(3000);
        builder.Property(s => s.AffectedStakeholders).HasMaxLength(1000);
        builder.Property(s => s.ProposedImprovement).HasMaxLength(3000);
        builder.Property(s => s.Significance).HasMaxLength(3000);

        builder.Property(s => s.ResearchAim).HasMaxLength(2000);
        builder.Property(s => s.Scope).HasMaxLength(3000);
        builder.Property(s => s.Limitations).HasMaxLength(3000);
        builder.Property(s => s.Delimitations).HasMaxLength(2500);
        builder.Property(s => s.Assumptions).HasMaxLength(3000);
        builder.Property(s => s.ExpectedOutcomes).HasMaxLength(3000);

        builder.Property(s => s.BackgroundOfStudy).HasMaxLength(4000);
        builder.Property(s => s.StudyArea).HasMaxLength(600);
        builder.Property(s => s.TargetPopulation).HasMaxLength(600);
        builder.Property(s => s.ResearchMethodology).HasMaxLength(2500);
        builder.Property(s => s.DataCollectionMethods).HasMaxLength(2000);
        builder.Property(s => s.SoftwareDevelopmentMethodology).HasMaxLength(1500);
        builder.Property(s => s.TechnologyStack).HasMaxLength(1500);
        builder.Property(s => s.SystemArchitecture).HasMaxLength(2500);
        builder.Property(s => s.FunctionalRequirementsSummary).HasMaxLength(3000);
        builder.Property(s => s.NonFunctionalRequirementsSummary).HasMaxLength(3000);
        builder.Property(s => s.ImplementationStatus)
            .HasConversion<string>()
            .HasMaxLength(32)
            .HasDefaultValue(ProjectImplementationStatus.Proposed)
            .IsRequired();
        builder.Property(s => s.ImplementationEvaluationNotes).HasMaxLength(3000);
        builder.Property(s => s.ProjectInstitution).HasMaxLength(240);
        builder.Property(s => s.ProjectDepartment).HasMaxLength(240);
        builder.Property(s => s.ProjectProgramme).HasMaxLength(240);
        builder.Property(s => s.ProjectAcademicLevel).HasMaxLength(120);
        builder.Property(s => s.PreferredCitationStyle).HasMaxLength(60);

        builder.Property(s => s.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(s => s.ConcurrencyVersion).IsConcurrencyToken();
        builder.Property(s => s.CreatedUtc).IsRequired();
        builder.Property(s => s.UpdatedUtc).IsRequired();

        builder.OwnsOne(s => s.WritingPreferences, wp =>
        {
            wp.Property(p => p.PreferredLanguage)
                .HasColumnName("WritingPreferredLanguage")
                .HasMaxLength(ResearchWritingPreferences.MaxLanguageLength)
                .HasDefaultValue("English")
                .IsRequired();
            wp.Property(p => p.WritingStyle)
                .HasColumnName("WritingStyle")
                .HasConversion<string>()
                .HasMaxLength(32)
                .HasDefaultValue(WritingStylePreference.NaturalAcademic)
                .IsRequired();
            wp.Property(p => p.SpellingConvention)
                .HasColumnName("WritingSpellingConvention")
                .HasConversion<string>()
                .HasMaxLength(24)
                .HasDefaultValue(EnglishSpellingConvention.British)
                .IsRequired();
            wp.Property(p => p.ExplanationDepth)
                .HasColumnName("WritingExplanationDepth")
                .HasConversion<string>()
                .HasMaxLength(24)
                .HasDefaultValue(ExplanationDepthPreference.Balanced)
                // Concise is a deliberate zero-valued choice, never an unset CLR default.
                // An out-of-range sentinel preserves it without changing the SQLite schema.
                .HasSentinel((ExplanationDepthPreference)(-1))
                .IsRequired();
            wp.Property(p => p.AdditionalInstructions)
                .HasColumnName("WritingAdditionalInstructions")
                .HasMaxLength(ResearchWritingPreferences.MaxInstructionsLength);
        });

        builder.HasOne(s => s.Workspace)
            .WithOne()
            .HasForeignKey<Domain.ResearchStarter.ResearchStarter>(s => s.WorkspaceId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ResearchObjectiveConfiguration : IEntityTypeConfiguration<ResearchObjective>
{
    public void Configure(EntityTypeBuilder<ResearchObjective> builder)
    {
        builder.ToTable("ResearchObjectives");
        builder.HasKey(o => o.Id);

        builder.Property(o => o.Statement).HasMaxLength(ResearchObjective.MaxStatementLength).IsRequired();
        builder.Property(o => o.Category).HasMaxLength(ResearchObjective.MaxCategoryLength);
        builder.HasIndex(o => new { o.ResearchStarterId, o.DisplayOrder });

        builder.HasOne(o => o.ResearchStarter)
            .WithMany(s => s.Objectives)
            .HasForeignKey(o => o.ResearchStarterId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ResearchQuestionConfiguration : IEntityTypeConfiguration<ResearchQuestion>
{
    public void Configure(EntityTypeBuilder<ResearchQuestion> builder)
    {
        builder.ToTable("ResearchQuestions");
        builder.HasKey(q => q.Id);

        builder.Property(q => q.QuestionText).HasMaxLength(ResearchQuestion.MaxQuestionLength).IsRequired();
        builder.Property(q => q.RelatedObjectiveIdsCsv).HasMaxLength(1000);
        builder.HasIndex(q => new { q.ResearchStarterId, q.DisplayOrder });

        builder.HasOne(q => q.ResearchStarter)
            .WithMany(s => s.Questions)
            .HasForeignKey(q => q.ResearchStarterId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ResearchCustomFieldConfiguration : IEntityTypeConfiguration<ResearchCustomField>
{
    public void Configure(EntityTypeBuilder<ResearchCustomField> builder)
    {
        builder.ToTable("ResearchCustomFields");
        builder.HasKey(f => f.Id);

        builder.Property(f => f.Name).HasMaxLength(ResearchCustomField.MaxNameLength).IsRequired();
        builder.Property(f => f.NormalizedName).HasMaxLength(ResearchCustomField.MaxNameLength).IsRequired();
        builder.Property(f => f.Description).HasMaxLength(ResearchCustomField.MaxDescriptionLength);
        builder.Property(f => f.FieldType).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(f => f.SerializedValue).HasMaxLength(ResearchCustomField.MaxSerializedValueLength);
        builder.Property(f => f.DefaultValue).HasMaxLength(ResearchCustomField.MaxSerializedValueLength);
        builder.Property(f => f.Status).HasConversion<string>().HasMaxLength(16).IsRequired();

        builder.HasIndex(f => new { f.ResearchStarterId, f.NormalizedName }).IsUnique();
        builder.HasIndex(f => new { f.ResearchStarterId, f.DisplayOrder });

        builder.HasOne(f => f.ResearchStarter)
            .WithMany(s => s.CustomFields)
            .HasForeignKey(f => f.ResearchStarterId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ResearchCustomFieldOptionConfiguration : IEntityTypeConfiguration<ResearchCustomFieldOption>
{
    public void Configure(EntityTypeBuilder<ResearchCustomFieldOption> builder)
    {
        builder.ToTable("ResearchCustomFieldOptions");
        builder.HasKey(o => o.Id);

        builder.Property(o => o.Label).HasMaxLength(ResearchCustomFieldOption.MaxLabelLength).IsRequired();
        builder.HasIndex(o => new { o.CustomFieldId, o.DisplayOrder });

        builder.HasOne(o => o.CustomField)
            .WithMany(f => f.Options)
            .HasForeignKey(o => o.CustomFieldId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
