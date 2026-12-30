using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Literature;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Retrieval;
using SkiliteScholar.Domain.Settings;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Sync;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;

namespace SkiliteScholar.Infrastructure.Persistence;

/// <summary>
/// EF Core context for the local SQLite database. Create short-lived instances through
/// <see cref="IDbContextFactory{TContext}"/>; never share one instance across view models.
/// </summary>
public sealed class ScholarDbContext(DbContextOptions<ScholarDbContext> options) : DbContext(options)
{
    public DbSet<ApplicationSettings> ApplicationSettings => Set<ApplicationSettings>();

    public DbSet<ResearcherAccount> ResearcherAccounts => Set<ResearcherAccount>();

    public DbSet<ResearcherProfile> ResearcherProfiles => Set<ResearcherProfile>();

    public DbSet<TotpCredential> TotpCredentials => Set<TotpCredential>();

    public DbSet<RecoveryCode> RecoveryCodes => Set<RecoveryCode>();

    public DbSet<ResearcherSession> ResearcherSessions => Set<ResearcherSession>();

    public DbSet<ResearcherPreferences> ResearcherPreferences => Set<ResearcherPreferences>();

    public DbSet<AuthenticationEvent> AuthenticationEvents => Set<AuthenticationEvent>();

    public DbSet<Workspace> Workspaces => Set<Workspace>();

    public DbSet<Domain.ResearchStarter.ResearchStarter> ResearchStarters => Set<Domain.ResearchStarter.ResearchStarter>();

    public DbSet<ResearchObjective> ResearchObjectives => Set<ResearchObjective>();

    public DbSet<ResearchAlignmentEntry> ResearchAlignmentEntries => Set<ResearchAlignmentEntry>();
    public DbSet<ResearchAlignmentRevision> ResearchAlignmentRevisions => Set<ResearchAlignmentRevision>();
    public DbSet<ResearchSynchronizationReceipt> ResearchSynchronizationReceipts => Set<ResearchSynchronizationReceipt>();

    public DbSet<ResearchQuestion> ResearchQuestions => Set<ResearchQuestion>();

    public DbSet<ResearchCustomField> ResearchCustomFields => Set<ResearchCustomField>();

    public DbSet<ResearchCustomFieldOption> ResearchCustomFieldOptions => Set<ResearchCustomFieldOption>();

    public DbSet<ResearchTemplate> ResearchTemplates => Set<ResearchTemplate>();

    public DbSet<ResearchTemplateSection> ResearchTemplateSections => Set<ResearchTemplateSection>();

    public DbSet<SectionCustomField> SectionCustomFields => Set<SectionCustomField>();

    public DbSet<SectionCustomFieldOption> SectionCustomFieldOptions => Set<SectionCustomFieldOption>();

    public DbSet<TemplateRevision> TemplateRevisions => Set<TemplateRevision>();

    public DbSet<AcademicSource> AcademicSources => Set<AcademicSource>();

    public DbSet<ReferenceMetadataRevision> ReferenceMetadataRevisions => Set<ReferenceMetadataRevision>();

    public DbSet<AcademicAuthor> AcademicAuthors => Set<AcademicAuthor>();

    public DbSet<SourceTag> SourceTags => Set<SourceTag>();

    public DbSet<SourceAttachment> SourceAttachments => Set<SourceAttachment>();

    public DbSet<SourceRevision> SourceRevisions => Set<SourceRevision>();

    public DbSet<ExtractedDocument> ExtractedDocuments => Set<ExtractedDocument>();

    public DbSet<DocumentChunk> DocumentChunks => Set<DocumentChunk>();

    public DbSet<ResearchNote> ResearchNotes => Set<ResearchNote>();

    public DbSet<ProjectEvidence> ProjectEvidenceItems => Set<ProjectEvidence>();

    public DbSet<AiProviderConfiguration> AiProviderConfigurations => Set<AiProviderConfiguration>();

    public DbSet<AiUsageRecord> AiUsageRecords => Set<AiUsageRecord>();

    public DbSet<DocumentEmbedding> DocumentEmbeddings => Set<DocumentEmbedding>();

    public DbSet<EmbeddingIndexJob> EmbeddingIndexJobs => Set<EmbeddingIndexJob>();

    public DbSet<ResearchConversation> ResearchConversations => Set<ResearchConversation>();

    public DbSet<ResearchQuestionnaire> ResearchQuestionnaires => Set<ResearchQuestionnaire>();
    public DbSet<QuestionnaireInstrumentRevision> QuestionnaireInstrumentRevisions => Set<QuestionnaireInstrumentRevision>();
    public DbSet<QuestionnaireGenerationReceipt> QuestionnaireGenerationReceipts => Set<QuestionnaireGenerationReceipt>();
    public DbSet<GoogleQuestionnairePublication> GoogleQuestionnairePublications => Set<GoogleQuestionnairePublication>();
    public DbSet<GoogleCollectionOperation> GoogleCollectionOperations => Set<GoogleCollectionOperation>();
    public DbSet<GoogleResponseRevision> GoogleResponseRevisions => Set<GoogleResponseRevision>();
    public DbSet<GoogleCollectionConflict> GoogleCollectionConflicts => Set<GoogleCollectionConflict>();
    public DbSet<GooglePublicationBatchReceipt> GooglePublicationBatchReceipts => Set<GooglePublicationBatchReceipt>();
    public DbSet<QuestionnaireQuestion> QuestionnaireQuestions => Set<QuestionnaireQuestion>();
    public DbSet<QuestionnaireQuestionOption> QuestionnaireQuestionOptions => Set<QuestionnaireQuestionOption>();
    public DbSet<QuestionnaireRespondent> QuestionnaireRespondents => Set<QuestionnaireRespondent>();
    public DbSet<QuestionnaireResponseValue> QuestionnaireResponseValues => Set<QuestionnaireResponseValue>();
    public DbSet<QuestionnaireQuestionMapping> QuestionnaireQuestionMappings => Set<QuestionnaireQuestionMapping>();
    public DbSet<QuestionnaireDatasetRevision> QuestionnaireDatasetRevisions => Set<QuestionnaireDatasetRevision>();

    // Research Analysis Workspace: Saved deterministic statistical runs & qualitative theme codes
    public DbSet<ResearchAnalysisRun> ResearchAnalysisRuns => Set<ResearchAnalysisRun>();
    public DbSet<QualitativeThemeCode> QualitativeThemeCodes => Set<QualitativeThemeCode>();

    public DbSet<ResearchMessage> ResearchMessages => Set<ResearchMessage>();

    public DbSet<CitationAnchor> CitationAnchors => Set<CitationAnchor>();

    public DbSet<ResearchMessageEvidence> ResearchMessageEvidence => Set<ResearchMessageEvidence>();

    public DbSet<SavedResearchDraft> SavedResearchDrafts => Set<SavedResearchDraft>();

    // Phase 6F: Local workspace synchronization state & offline change queue
    public DbSet<WorkspaceSyncMapping> WorkspaceSyncMappings => Set<WorkspaceSyncMapping>();
    public DbSet<LocalSyncedItemState> LocalSyncedItemStates => Set<LocalSyncedItemState>();

    // Phase 6F-A: Dynamic Multi-Provider AI Registry & Routing
    public DbSet<AiProviderProfile> AiProviderProfiles => Set<AiProviderProfile>();
    public DbSet<AiModelDefinition> AiModelDefinitions => Set<AiModelDefinition>();
    public DbSet<AiModelAssignment> AiModelAssignments => Set<AiModelAssignment>();

    // Phase 7A, 7B & 7C: Native WPF Research Writer documents, sections, recovery snapshots, citations, versions, review & traceability
    public DbSet<ResearchDocument> ResearchDocuments => Set<ResearchDocument>();
    public DbSet<ResearchDocumentSection> ResearchDocumentSections => Set<ResearchDocumentSection>();
    public DbSet<ResearchDocumentRecoverySnapshot> ResearchDocumentRecoverySnapshots => Set<ResearchDocumentRecoverySnapshot>();
    public DbSet<DocumentCitationAnchor> DocumentCitationAnchors => Set<DocumentCitationAnchor>();
    public DbSet<ResearchDocumentVersion> ResearchDocumentVersions => Set<ResearchDocumentVersion>();
    public DbSet<ManuscriptReviewFinding> ManuscriptReviewFindings => Set<ManuscriptReviewFinding>();
    public DbSet<ResearchTraceabilityLink> ResearchTraceabilityLinks => Set<ResearchTraceabilityLink>();

    // Phase 8: Intelligent Diagram Studio visual artifacts, revisions & dynamic document figure anchors
    public DbSet<DiagramArtifact> DiagramArtifacts => Set<DiagramArtifact>();
    public DbSet<DiagramRevision> DiagramRevisions => Set<DiagramRevision>();
    public DbSet<DocumentFigureAnchor> DocumentFigureAnchors => Set<DocumentFigureAnchor>();

    // Phase 8A: Literature Review Matrix, Comparative Analysis, Research Gaps & Dynamic Academic Tables
    public DbSet<LiteratureMatrix> LiteratureMatrices => Set<LiteratureMatrix>();
    public DbSet<LiteratureMatrixRow> LiteratureMatrixRows => Set<LiteratureMatrixRow>();
    public DbSet<ResearchGapRecord> ResearchGapRecords => Set<ResearchGapRecord>();
    public DbSet<DocumentTableAnchor> DocumentTableAnchors => Set<DocumentTableAnchor>();

    // Phase 9A & 9B: Academic Document Compilation, Cover/Formatting Profiles & Export History
    public DbSet<DocumentExportProfile> DocumentExportProfiles => Set<DocumentExportProfile>();
    public DbSet<DocumentExportHistoryRecord> DocumentExportHistoryRecords => Set<DocumentExportHistoryRecord>();

    // Phase 5: Editable DOCX Export Snapshots & Round-Trip Reimport Audit
    public DbSet<DocumentExportSnapshot> DocumentExportSnapshots => Set<DocumentExportSnapshot>();
    public DbSet<DocumentRoundTripImportRecord> DocumentRoundTripImportRecords => Set<DocumentRoundTripImportRecord>();

    // Phase 6: Document Comparison Sessions, Supervisor Feedback & Merge Audit Trail
    public DbSet<DocumentComparisonSession> DocumentComparisonSessions => Set<DocumentComparisonSession>();
    public DbSet<SupervisorFeedbackRecord> SupervisorFeedbackRecords => Set<SupervisorFeedbackRecord>();
    public DbSet<DocumentMergeHistoryRecord> DocumentMergeHistoryRecords => Set<DocumentMergeHistoryRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ScholarDbContext).Assembly);

        modelBuilder.Entity<WorkspaceSyncMapping>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.WorkspaceId).IsUnique();
            b.Property(x => x.LastSyncedMetadataHash).HasMaxLength(128);
            b.Property(x => x.LastErrorMessage).HasMaxLength(600);
        });

        modelBuilder.Entity<LocalSyncedItemState>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.WorkspaceId, x.StableItemId }).IsUnique();
            b.Property(x => x.RelativeLogicalName).HasMaxLength(400);
            b.Property(x => x.LastSyncedHash).HasMaxLength(128);
        });

        modelBuilder.Entity<AiProviderProfile>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.ConnectionName).IsRequired().HasMaxLength(160);
            b.Property(x => x.ProviderPresetId).IsRequired().HasMaxLength(64);
            b.Property(x => x.BaseUrl).IsRequired().HasMaxLength(500);
            b.Property(x => x.LastConnectionMessage).HasMaxLength(500);
            b.Property(x => x.MonthlyEstimatedSpendLimitUsd).HasPrecision(18, 4);
            b.HasIndex(x => new { x.ResearcherId, x.ConnectionName });
        });

        modelBuilder.Entity<AiModelDefinition>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.ModelId).IsRequired().HasMaxLength(200);
            b.Property(x => x.DisplayName).IsRequired().HasMaxLength(200);
            b.HasIndex(x => new { x.ProviderProfileId, x.ModelId }).IsUnique();
            b.HasOne(x => x.ProviderProfile).WithMany(p => p.Models).HasForeignKey(x => x.ProviderProfileId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AiModelAssignment>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.ModelId).IsRequired().HasMaxLength(200);
            b.HasIndex(x => new { x.ResearcherId, x.WorkspaceId, x.TaskRole }).IsUnique();
            b.HasOne(x => x.ProviderProfile).WithMany().HasForeignKey(x => x.ProviderProfileId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ResearchDocument>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Title).IsRequired().HasMaxLength(300);
            b.Property(x => x.Subtitle).HasMaxLength(500);
            b.Property(x => x.FormattingJson).IsRequired();
            b.HasIndex(x => x.WorkspaceId).IsUnique();
            b.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ResearchDocumentSection>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Title).IsRequired().HasMaxLength(300);
            b.Property(x => x.DisplayNumber).HasMaxLength(40);
            b.Property(x => x.StructuredContentJson).IsRequired();
            b.Property(x => x.PlainTextSnapshot).IsRequired();
            b.Property(x => x.CitationProvenanceJson).IsRequired();
            b.HasIndex(x => new { x.ResearchDocumentId, x.DisplayOrder });
            b.HasIndex(x => new { x.ResearchDocumentId, x.TemplateSectionId });
            b.HasOne(x => x.ResearchDocument).WithMany(d => d.Sections).HasForeignKey(x => x.ResearchDocumentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ResearchDocumentRecoverySnapshot>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.StructuredContentJson).IsRequired();
            b.Property(x => x.PlainTextSnapshot).IsRequired();
            b.HasIndex(x => new { x.ResearchDocumentId, x.SectionId }).IsUnique();
            b.HasOne<ResearchDocument>().WithMany().HasForeignKey(x => x.ResearchDocumentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DocumentCitationAnchor>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.CitationGroupKey).IsRequired().HasMaxLength(80);
            b.Property(x => x.Locator).HasMaxLength(120);
            b.Property(x => x.ClaimExcerpt).HasMaxLength(1000);
            b.HasIndex(x => new { x.ResearchDocumentId, x.ResearchDocumentSectionId, x.PositionOrder });
            b.HasIndex(x => new { x.WorkspaceId, x.ReferenceId });
            b.HasOne<ResearchDocument>().WithMany(d => d.CitationAnchors).HasForeignKey(x => x.ResearchDocumentId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<ResearchDocumentSection>().WithMany().HasForeignKey(x => x.ResearchDocumentSectionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ResearchDocumentVersion>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Label).IsRequired().HasMaxLength(200);
            b.Property(x => x.SectionHeading).HasMaxLength(300);
            b.Property(x => x.ChangeDescription).HasMaxLength(500);
            b.Property(x => x.ContentSnapshotJson).IsRequired();
            b.Property(x => x.PlainTextSnapshot).IsRequired();
            b.Property(x => x.CitationAnchorsSnapshotJson).IsRequired();
            b.HasIndex(x => new { x.WorkspaceId, x.CreatedUtc });
            b.HasIndex(x => new { x.ResearchDocumentId, x.SectionId });
            b.HasOne<ResearchDocument>().WithMany().HasForeignKey(x => x.ResearchDocumentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ManuscriptReviewFinding>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.SectionHeading).IsRequired().HasMaxLength(300);
            b.Property(x => x.Category).IsRequired().HasMaxLength(120);
            b.Property(x => x.Explanation).IsRequired().HasMaxLength(2000);
            b.Property(x => x.RecommendedCorrection).IsRequired().HasMaxLength(2000);
            b.Property(x => x.DismissalReason).HasMaxLength(500);
            b.HasIndex(x => new { x.WorkspaceId, x.Status });
            b.HasOne<ResearchDocument>().WithMany().HasForeignKey(x => x.ResearchDocumentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ResearchTraceabilityLink>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.RequirementLabel).HasMaxLength(250);
            b.Property(x => x.FindingOrConclusionSummary).HasMaxLength(1000);
            b.Property(x => x.Notes).HasMaxLength(1000);
            b.HasIndex(x => new { x.WorkspaceId, x.ObjectiveId });
            b.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DiagramArtifact>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Title).IsRequired().HasMaxLength(300);
            b.Property(x => x.Caption).IsRequired().HasMaxLength(500);
            b.Property(x => x.Description).HasMaxLength(2000);
            b.Property(x => x.SourceAttribution).HasMaxLength(500);
            b.Property(x => x.RendererVersion).IsRequired().HasMaxLength(80);
            b.Property(x => x.DefinitionJson).IsRequired();
            b.Property(x => x.SourceSyntax).IsRequired();
            b.HasIndex(x => new { x.WorkspaceId, x.UpdatedUtc });
            b.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DiagramRevision>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Label).IsRequired().HasMaxLength(200);
            b.Property(x => x.ChangeDescription).HasMaxLength(500);
            b.Property(x => x.DefinitionJson).IsRequired();
            b.Property(x => x.SourceSyntax).IsRequired();
            b.HasIndex(x => new { x.DiagramArtifactId, x.RevisionNumber });
            b.HasOne<DiagramArtifact>().WithMany(d => d.Revisions).HasForeignKey(x => x.DiagramArtifactId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DocumentFigureAnchor>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.CrossReferenceKey).IsRequired().HasMaxLength(100);
            b.Property(x => x.Caption).IsRequired().HasMaxLength(500);
            b.Property(x => x.AcademicExplanation).HasMaxLength(4000);
            b.Property(x => x.SourceAttribution).HasMaxLength(500);
            b.HasIndex(x => new { x.ResearchDocumentId, x.ResearchDocumentSectionId, x.PositionOrder });
            b.HasIndex(x => new { x.WorkspaceId, x.DiagramArtifactId });
            b.HasOne<ResearchDocument>().WithMany().HasForeignKey(x => x.ResearchDocumentId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<ResearchDocumentSection>().WithMany().HasForeignKey(x => x.ResearchDocumentSectionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<LiteratureMatrix>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Title).IsRequired().HasMaxLength(300);
            b.Property(x => x.Description).HasMaxLength(2000);
            b.Property(x => x.ColumnsJson).IsRequired();
            b.HasIndex(x => new { x.WorkspaceId, x.Kind, x.UpdatedUtc });
            b.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<LiteratureMatrixRow>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.TitleOrSystemName).IsRequired().HasMaxLength(500);
            b.Property(x => x.AuthorAndYear).HasMaxLength(300);
            b.Property(x => x.CellsJson).IsRequired();
            b.Property(x => x.LinkedObjectiveIdsJson).IsRequired();
            b.Property(x => x.SupportingEvidenceSummary).HasMaxLength(4000);
            b.Property(x => x.ResearcherNotes).HasMaxLength(4000);
            b.HasIndex(x => new { x.LiteratureMatrixId, x.RowOrder });
            b.HasIndex(x => new { x.WorkspaceId, x.ReferenceId });
            b.HasOne<LiteratureMatrix>().WithMany(m => m.Rows).HasForeignKey(x => x.LiteratureMatrixId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ResearchGapRecord>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Title).IsRequired().HasMaxLength(300);
            b.Property(x => x.Description).HasMaxLength(4000);
            b.Property(x => x.SupportingReferenceIdsJson).IsRequired();
            b.Property(x => x.LinkedObjectiveIdsJson).IsRequired();
            b.Property(x => x.EvidenceNotes).HasMaxLength(4000);
            b.HasIndex(x => new { x.WorkspaceId, x.Category, x.Status });
            b.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DocumentTableAnchor>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.CrossReferenceKey).IsRequired().HasMaxLength(100);
            b.Property(x => x.Caption).IsRequired().HasMaxLength(500);
            b.Property(x => x.SourceAttribution).HasMaxLength(500);
            b.Property(x => x.HeadersJson).IsRequired();
            b.Property(x => x.RowsJson).IsRequired();
            b.HasIndex(x => new { x.ResearchDocumentId, x.ResearchDocumentSectionId, x.PositionOrder });
            b.HasIndex(x => new { x.WorkspaceId, x.LiteratureMatrixId });
            b.HasOne<ResearchDocument>().WithMany().HasForeignKey(x => x.ResearchDocumentId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<ResearchDocumentSection>().WithMany().HasForeignKey(x => x.ResearchDocumentSectionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DocumentExportProfile>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.InstitutionName).HasMaxLength(300);
            b.Property(x => x.InstitutionLogoRelativePath).HasMaxLength(500);
            b.Property(x => x.Faculty).HasMaxLength(250);
            b.Property(x => x.Department).HasMaxLength(250);
            b.Property(x => x.Programme).HasMaxLength(250);
            b.Property(x => x.ResearchTitle).HasMaxLength(500);
            b.Property(x => x.StudentName).HasMaxLength(250);
            b.Property(x => x.IndexNumber).HasMaxLength(100);
            b.Property(x => x.SupervisorName).HasMaxLength(250);
            b.Property(x => x.AcademicYear).HasMaxLength(60);
            b.Property(x => x.Qualification).HasMaxLength(250);
            b.Property(x => x.SubmissionDate).HasMaxLength(100);
            b.Property(x => x.FontFamily).HasMaxLength(120);
            b.Property(x => x.PresetName).HasMaxLength(150);
            b.Property(x => x.HeaderText).HasMaxLength(300);
            b.Property(x => x.FooterText).HasMaxLength(300);
            b.Property(x => x.AbbreviationsJson).IsRequired();
            b.HasIndex(x => x.WorkspaceId).IsUnique();
            b.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DocumentExportHistoryRecord>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.ScopeDescription).IsRequired().HasMaxLength(300);
            b.Property(x => x.FilePath).IsRequired().HasMaxLength(1000);
            b.Property(x => x.FileName).IsRequired().HasMaxLength(300);
            b.Property(x => x.ErrorMessage).HasMaxLength(2000);
            b.HasIndex(x => new { x.WorkspaceId, x.CreatedUtc });
            b.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ResearchAnalysisRun>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Title).IsRequired().HasMaxLength(ResearchAnalysisRun.MaxTitleLength);
            b.Property(x => x.SelectedVariablesJson).IsRequired();
            b.Property(x => x.ParametersJson).IsRequired();
            b.Property(x => x.ResultsJson).IsRequired();
            b.Property(x => x.ChartConfigJson).IsRequired();
            b.Property(x => x.LinkedObjectiveIdsJson).IsRequired();
            b.Property(x => x.LinkedResearchQuestionIdsJson).IsRequired();
            b.HasIndex(x => new { x.WorkspaceId, x.ResearcherId, x.QuestionnaireId, x.CreatedUtc });
            b.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<QualitativeThemeCode>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.ThemeName).IsRequired().HasMaxLength(QualitativeThemeCode.MaxThemeNameLength);
            b.Property(x => x.Description).HasMaxLength(2000);
            b.Property(x => x.SupportingRespondentIdsJson).IsRequired();
            b.Property(x => x.SupportingQuotesJson).IsRequired();
            b.Property(x => x.LinkedObjectiveIdsJson).IsRequired();
            b.HasIndex(x => new { x.WorkspaceId, x.ResearcherId, x.QuestionnaireId, x.QuestionId });
            b.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DocumentExportSnapshot>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.SchemaVersion).IsRequired().HasMaxLength(24);
            b.Property(x => x.ExportedFileName).IsRequired().HasMaxLength(300);
            b.Property(x => x.ExportedFileSha256).IsRequired().HasMaxLength(128);
            b.Property(x => x.SectionsSnapshotJson).IsRequired();
            b.Property(x => x.CitationsSnapshotJson).IsRequired();
            b.Property(x => x.FiguresSnapshotJson).IsRequired();
            b.Property(x => x.TablesSnapshotJson).IsRequired();
            b.HasIndex(x => new { x.WorkspaceId, x.CreatedUtc });
            b.HasIndex(x => new { x.WorkspaceId, x.ExportedFileSha256 });
            b.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DocumentRoundTripImportRecord>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.SourceFileName).IsRequired().HasMaxLength(300);
            b.Property(x => x.SourceFileSha256).IsRequired().HasMaxLength(128);
            b.Property(x => x.ImportAction).IsRequired().HasMaxLength(40);
            b.Property(x => x.TrackedChangesMode).IsRequired().HasMaxLength(40);
            b.HasIndex(x => new { x.WorkspaceId, x.ImportedUtc });
            b.HasIndex(x => new { x.WorkspaceId, x.SourceFileSha256 });
            b.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DocumentComparisonSession>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.SessionTitle).IsRequired().HasMaxLength(300);
            b.Property(x => x.ExternalFilePath).IsRequired().HasMaxLength(1000);
            b.Property(x => x.ExternalFileName).IsRequired().HasMaxLength(300);
            b.Property(x => x.ExternalFileSha256).IsRequired().HasMaxLength(128);
            b.Property(x => x.DecisionsJson).IsRequired();
            b.Property(x => x.SummaryJson).IsRequired();
            b.HasIndex(x => new { x.WorkspaceId, x.UpdatedUtc });
            b.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SupervisorFeedbackRecord>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.ExternalCommentId).HasMaxLength(80);
            b.Property(x => x.Author).HasMaxLength(200);
            b.Property(x => x.SectionHeading).HasMaxLength(300);
            b.Property(x => x.ParagraphExcerpt).HasMaxLength(600);
            b.Property(x => x.CommentText).IsRequired().HasMaxLength(4000);
            b.Property(x => x.ResolutionNotes).HasMaxLength(4000);
            b.Property(x => x.LinkedChangeKey).HasMaxLength(120);
            b.HasIndex(x => new { x.WorkspaceId, x.Status });
            b.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DocumentMergeHistoryRecord>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.ExternalFileName).IsRequired().HasMaxLength(300);
            b.Property(x => x.ExternalFileSha256).IsRequired().HasMaxLength(128);
            b.Property(x => x.AuditSummaryJson).IsRequired();
            b.HasIndex(x => new { x.WorkspaceId, x.MergedUtc });
            b.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
