using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSourcesAndEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AcademicSources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    NormalizedTitle = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    PublicationYear = table.Column<int>(type: "INTEGER", nullable: true),
                    PublicationDate = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    SourceType = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    JournalOrConference = table.Column<string>(type: "TEXT", maxLength: 250, nullable: true),
                    Publisher = table.Column<string>(type: "TEXT", maxLength: 250, nullable: true),
                    Edition = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    Volume = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    Issue = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    PageRange = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    Doi = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    NormalizedDoi = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Isbn = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    NormalizedIsbn = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    Issn = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    Url = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    Abstract = table.Column<string>(type: "TEXT", maxLength: 12000, nullable: true),
                    Keywords = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    Language = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    Institution = table.Column<string>(type: "TEXT", maxLength: 250, nullable: true),
                    AccessDate = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    UserNotes = table.Column<string>(type: "TEXT", maxLength: 12000, nullable: true),
                    MetadataProvenance = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    ProcessingStatus = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    ProcessingError = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    SemanticIndexingStatus = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    LifecycleStatus = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    CurrentRevisionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    IsCitedInDocuments = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ConcurrencyVersion = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcademicSources", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AcademicSources_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProjectEvidenceItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 250, nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    TagsCsv = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    OriginalFileName = table.Column<string>(type: "TEXT", maxLength: 260, nullable: false),
                    StoredFileName = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    FileExtension = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    MimeType = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    ContentHash = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    CaptureOrCreationDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LinkedObjectiveId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LinkedTemplateSectionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    VerificationStatus = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    VerificationNotes = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    IncludeInAiContext = table.Column<bool>(type: "INTEGER", nullable: false),
                    ContainsLikelySecrets = table.Column<bool>(type: "INTEGER", nullable: false),
                    SecretWarningSummary = table.Column<string>(type: "TEXT", maxLength: 600, nullable: true),
                    ExtractedTextPreview = table.Column<string>(type: "TEXT", nullable: true),
                    ImageWidth = table.Column<int>(type: "INTEGER", nullable: true),
                    ImageHeight = table.Column<int>(type: "INTEGER", nullable: true),
                    LifecycleStatus = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ConcurrencyVersion = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectEvidenceItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProjectEvidenceItems_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AcademicAuthors",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AcademicSourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    FamilyName = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    GivenName = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    IsOrganization = table.Column<bool>(type: "INTEGER", nullable: false),
                    DisplayOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcademicAuthors", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AcademicAuthors_AcademicSources_AcademicSourceId",
                        column: x => x.AcademicSourceId,
                        principalTable: "AcademicSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DocumentChunks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AcademicSourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceRevisionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ChunkOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    Text = table.Column<string>(type: "TEXT", nullable: false),
                    PageNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    LocationLabel = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    RelevantHeading = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    ContentHash = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    EstimatedTokenCount = table.Column<int>(type: "INTEGER", nullable: false),
                    ChunkingConfigVersion = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    IsCurrent = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentChunks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentChunks_AcademicSources_AcademicSourceId",
                        column: x => x.AcademicSourceId,
                        principalTable: "AcademicSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ExtractedDocuments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AcademicSourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceRevisionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ExtractorName = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    FullText = table.Column<string>(type: "TEXT", nullable: false),
                    PageCount = table.Column<int>(type: "INTEGER", nullable: false),
                    CharacterCount = table.Column<int>(type: "INTEGER", nullable: false),
                    EstimatedTokenCount = table.Column<int>(type: "INTEGER", nullable: false),
                    HasReadableText = table.Column<bool>(type: "INTEGER", nullable: false),
                    StructureSummaryJson = table.Column<string>(type: "TEXT", nullable: true),
                    WarningsSummary = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    IsCurrent = table.Column<bool>(type: "INTEGER", nullable: false),
                    ExtractedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExtractedDocuments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExtractedDocuments_AcademicSources_AcademicSourceId",
                        column: x => x.AcademicSourceId,
                        principalTable: "AcademicSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ResearchNotes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AcademicSourceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 250, nullable: false),
                    Content = table.Column<string>(type: "TEXT", maxLength: 20000, nullable: false),
                    NoteKind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    QuotedPassage = table.Column<string>(type: "TEXT", maxLength: 20000, nullable: true),
                    PageOrLocation = table.Column<string>(type: "TEXT", maxLength: 160, nullable: true),
                    AttributionText = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    LinkedObjectiveId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LinkedTemplateSectionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchNotes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchNotes_AcademicSources_AcademicSourceId",
                        column: x => x.AcademicSourceId,
                        principalTable: "AcademicSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ResearchNotes_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SourceAttachments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AcademicSourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceRevisionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OriginalFileName = table.Column<string>(type: "TEXT", maxLength: 260, nullable: false),
                    StoredFileName = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    FileExtension = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    MimeType = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    ContentHash = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    IsCurrent = table.Column<bool>(type: "INTEGER", nullable: false),
                    UploadedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SourceAttachments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SourceAttachments_AcademicSources_AcademicSourceId",
                        column: x => x.AcademicSourceId,
                        principalTable: "AcademicSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SourceRevisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AcademicSourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RevisionNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    ContentHash = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    OriginalFileName = table.Column<string>(type: "TEXT", maxLength: 260, nullable: false),
                    StoredFileName = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    ChangeSummary = table.Column<string>(type: "TEXT", maxLength: 400, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SourceRevisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SourceRevisions_AcademicSources_AcademicSourceId",
                        column: x => x.AcademicSourceId,
                        principalTable: "AcademicSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SourceTags",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AcademicSourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    NormalizedName = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SourceTags", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SourceTags_AcademicSources_AcademicSourceId",
                        column: x => x.AcademicSourceId,
                        principalTable: "AcademicSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AcademicAuthors_AcademicSourceId_DisplayOrder",
                table: "AcademicAuthors",
                columns: new[] { "AcademicSourceId", "DisplayOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_AcademicSources_WorkspaceId_LifecycleStatus",
                table: "AcademicSources",
                columns: new[] { "WorkspaceId", "LifecycleStatus" });

            migrationBuilder.CreateIndex(
                name: "IX_AcademicSources_WorkspaceId_NormalizedDoi",
                table: "AcademicSources",
                columns: new[] { "WorkspaceId", "NormalizedDoi" });

            migrationBuilder.CreateIndex(
                name: "IX_AcademicSources_WorkspaceId_NormalizedTitle",
                table: "AcademicSources",
                columns: new[] { "WorkspaceId", "NormalizedTitle" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentChunks_AcademicSourceId_IsCurrent_ChunkOrder",
                table: "DocumentChunks",
                columns: new[] { "AcademicSourceId", "IsCurrent", "ChunkOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentChunks_SourceRevisionId_ChunkOrder",
                table: "DocumentChunks",
                columns: new[] { "SourceRevisionId", "ChunkOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_ExtractedDocuments_AcademicSourceId_IsCurrent",
                table: "ExtractedDocuments",
                columns: new[] { "AcademicSourceId", "IsCurrent" });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectEvidenceItems_WorkspaceId_LifecycleStatus_Category",
                table: "ProjectEvidenceItems",
                columns: new[] { "WorkspaceId", "LifecycleStatus", "Category" });

            migrationBuilder.CreateIndex(
                name: "IX_ResearchNotes_AcademicSourceId",
                table: "ResearchNotes",
                column: "AcademicSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_ResearchNotes_WorkspaceId_AcademicSourceId",
                table: "ResearchNotes",
                columns: new[] { "WorkspaceId", "AcademicSourceId" });

            migrationBuilder.CreateIndex(
                name: "IX_SourceAttachments_AcademicSourceId_IsCurrent",
                table: "SourceAttachments",
                columns: new[] { "AcademicSourceId", "IsCurrent" });

            migrationBuilder.CreateIndex(
                name: "IX_SourceAttachments_ContentHash",
                table: "SourceAttachments",
                column: "ContentHash");

            migrationBuilder.CreateIndex(
                name: "IX_SourceRevisions_AcademicSourceId_RevisionNumber",
                table: "SourceRevisions",
                columns: new[] { "AcademicSourceId", "RevisionNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SourceTags_AcademicSourceId_NormalizedName",
                table: "SourceTags",
                columns: new[] { "AcademicSourceId", "NormalizedName" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AcademicAuthors");

            migrationBuilder.DropTable(
                name: "DocumentChunks");

            migrationBuilder.DropTable(
                name: "ExtractedDocuments");

            migrationBuilder.DropTable(
                name: "ProjectEvidenceItems");

            migrationBuilder.DropTable(
                name: "ResearchNotes");

            migrationBuilder.DropTable(
                name: "SourceAttachments");

            migrationBuilder.DropTable(
                name: "SourceRevisions");

            migrationBuilder.DropTable(
                name: "SourceTags");

            migrationBuilder.DropTable(
                name: "AcademicSources");
        }
    }
}
