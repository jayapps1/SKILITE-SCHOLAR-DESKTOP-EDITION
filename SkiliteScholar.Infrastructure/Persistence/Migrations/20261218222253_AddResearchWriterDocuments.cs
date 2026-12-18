using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddResearchWriterDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ResearchDocuments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    Subtitle = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    ActiveTemplateId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ActiveTemplateRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    FormattingJson = table.Column<string>(type: "TEXT", nullable: false),
                    TotalWordCount = table.Column<int>(type: "INTEGER", nullable: false),
                    TotalCharacterCount = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastSavedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ConcurrencyVersion = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchDocuments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchDocuments_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ResearchDocumentRecoverySnapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SectionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    StructuredContentJson = table.Column<string>(type: "TEXT", nullable: false),
                    PlainTextSnapshot = table.Column<string>(type: "TEXT", nullable: false),
                    WordCount = table.Column<int>(type: "INTEGER", nullable: false),
                    CapturedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchDocumentRecoverySnapshots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchDocumentRecoverySnapshots_ResearchDocuments_ResearchDocumentId",
                        column: x => x.ResearchDocumentId,
                        principalTable: "ResearchDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ResearchDocumentSections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TemplateSectionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ParentSectionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    DisplayNumber = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Classification = table.Column<int>(type: "INTEGER", nullable: false),
                    DisplayOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    NestingLevel = table.Column<int>(type: "INTEGER", nullable: false),
                    ContentFormatVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    StructuredContentJson = table.Column<string>(type: "TEXT", nullable: false),
                    PlainTextSnapshot = table.Column<string>(type: "TEXT", nullable: false),
                    WordCount = table.Column<int>(type: "INTEGER", nullable: false),
                    CharacterCount = table.Column<int>(type: "INTEGER", nullable: false),
                    CompletionStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    IsArchivedByTemplateSync = table.Column<bool>(type: "INTEGER", nullable: false),
                    CitationProvenanceJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastSavedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ConcurrencyVersion = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchDocumentSections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchDocumentSections_ResearchDocuments_ResearchDocumentId",
                        column: x => x.ResearchDocumentId,
                        principalTable: "ResearchDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ResearchDocumentRecoverySnapshots_ResearchDocumentId_SectionId",
                table: "ResearchDocumentRecoverySnapshots",
                columns: new[] { "ResearchDocumentId", "SectionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ResearchDocuments_WorkspaceId",
                table: "ResearchDocuments",
                column: "WorkspaceId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ResearchDocumentSections_ResearchDocumentId_DisplayOrder",
                table: "ResearchDocumentSections",
                columns: new[] { "ResearchDocumentId", "DisplayOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_ResearchDocumentSections_ResearchDocumentId_TemplateSectionId",
                table: "ResearchDocumentSections",
                columns: new[] { "ResearchDocumentId", "TemplateSectionId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ResearchDocumentRecoverySnapshots");

            migrationBuilder.DropTable(
                name: "ResearchDocumentSections");

            migrationBuilder.DropTable(
                name: "ResearchDocuments");
        }
    }
}
