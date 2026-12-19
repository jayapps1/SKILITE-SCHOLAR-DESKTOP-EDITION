using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddManuscriptVersionsReviewAndTraceability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ManuscriptReviewFindings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SectionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SectionHeading = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    Severity = table.Column<int>(type: "INTEGER", nullable: false),
                    DetectionMethod = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    Explanation = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    SupportingEvidence = table.Column<string>(type: "TEXT", nullable: true),
                    RecommendedCorrection = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    DismissalReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    SectionConcurrencyVersionAtDetection = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ManuscriptReviewFindings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ManuscriptReviewFindings_ResearchDocuments_ResearchDocumentId",
                        column: x => x.ResearchDocumentId,
                        principalTable: "ResearchDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ResearchDocumentVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SectionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SectionHeading = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    Scope = table.Column<int>(type: "INTEGER", nullable: false),
                    Reason = table.Column<int>(type: "INTEGER", nullable: false),
                    Label = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ChangeDescription = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    IsProtected = table.Column<bool>(type: "INTEGER", nullable: false),
                    WordCount = table.Column<int>(type: "INTEGER", nullable: false),
                    ContentSnapshotJson = table.Column<string>(type: "TEXT", nullable: false),
                    PlainTextSnapshot = table.Column<string>(type: "TEXT", nullable: false),
                    CitationAnchorsSnapshotJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchDocumentVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchDocumentVersions_ResearchDocuments_ResearchDocumentId",
                        column: x => x.ResearchDocumentId,
                        principalTable: "ResearchDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ResearchTraceabilityLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ObjectiveId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchQuestionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SectionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ReferenceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ProjectEvidenceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    RequirementLabel = table.Column<string>(type: "TEXT", maxLength: 250, nullable: true),
                    FindingOrConclusionSummary = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    DiagramArtifactId = table.Column<Guid>(type: "TEXT", nullable: true),
                    TestEvidenceArtifactId = table.Column<Guid>(type: "TEXT", nullable: true),
                    IsConfirmedByResearcher = table.Column<bool>(type: "INTEGER", nullable: false),
                    Notes = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchTraceabilityLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchTraceabilityLinks_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ManuscriptReviewFindings_ResearchDocumentId",
                table: "ManuscriptReviewFindings",
                column: "ResearchDocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_ManuscriptReviewFindings_WorkspaceId_Status",
                table: "ManuscriptReviewFindings",
                columns: new[] { "WorkspaceId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ResearchDocumentVersions_ResearchDocumentId_SectionId",
                table: "ResearchDocumentVersions",
                columns: new[] { "ResearchDocumentId", "SectionId" });

            migrationBuilder.CreateIndex(
                name: "IX_ResearchDocumentVersions_WorkspaceId_CreatedUtc",
                table: "ResearchDocumentVersions",
                columns: new[] { "WorkspaceId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ResearchTraceabilityLinks_WorkspaceId_ObjectiveId",
                table: "ResearchTraceabilityLinks",
                columns: new[] { "WorkspaceId", "ObjectiveId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ManuscriptReviewFindings");

            migrationBuilder.DropTable(
                name: "ResearchDocumentVersions");

            migrationBuilder.DropTable(
                name: "ResearchTraceabilityLinks");
        }
    }
}
