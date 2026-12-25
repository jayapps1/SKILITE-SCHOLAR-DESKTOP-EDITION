using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDocumentComparisonAndMergeSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BaselineFullContentJson",
                table: "DocumentExportSnapshots",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "DocumentComparisonSessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SessionTitle = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    ComparisonMode = table.Column<int>(type: "INTEGER", nullable: false),
                    BaselineExportSnapshotId = table.Column<Guid>(type: "TEXT", nullable: true),
                    BaselineVersionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ExternalFilePath = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    ExternalFileName = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    ExternalFileSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    DocumentConcurrencyVersionAtComparison = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    DecisionsJson = table.Column<string>(type: "TEXT", nullable: false),
                    SummaryJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentComparisonSessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentComparisonSessions_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DocumentMergeHistoryRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ComparisonSessionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    BaselineExportSnapshotId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ComparisonMode = table.Column<int>(type: "INTEGER", nullable: false),
                    ExternalFileName = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    ExternalFileSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    PreMergeDocumentRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    PostMergeDocumentRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    PreMergeVersionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    PostMergeVersionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    AcceptedCount = table.Column<int>(type: "INTEGER", nullable: false),
                    RejectedCount = table.Column<int>(type: "INTEGER", nullable: false),
                    ManualResolutionCount = table.Column<int>(type: "INTEGER", nullable: false),
                    DeferredCount = table.Column<int>(type: "INTEGER", nullable: false),
                    StatisticalWarningCount = table.Column<int>(type: "INTEGER", nullable: false),
                    CitationWarningCount = table.Column<int>(type: "INTEGER", nullable: false),
                    AuditSummaryJson = table.Column<string>(type: "TEXT", nullable: false),
                    MergedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentMergeHistoryRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentMergeHistoryRecords_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SupervisorFeedbackRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ComparisonSessionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    TargetSectionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LinkedObjectiveId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ExternalCommentId = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    Author = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    CommentDateUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    SectionHeading = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    ParagraphExcerpt = table.Column<string>(type: "TEXT", maxLength: 600, nullable: false),
                    CommentText = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    IsImportedSupervisorComment = table.Column<bool>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    ResolutionNotes = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    LinkedChangeKey = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupervisorFeedbackRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupervisorFeedbackRecords_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentComparisonSessions_WorkspaceId_UpdatedUtc",
                table: "DocumentComparisonSessions",
                columns: new[] { "WorkspaceId", "UpdatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentMergeHistoryRecords_WorkspaceId_MergedUtc",
                table: "DocumentMergeHistoryRecords",
                columns: new[] { "WorkspaceId", "MergedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SupervisorFeedbackRecords_WorkspaceId_Status",
                table: "SupervisorFeedbackRecords",
                columns: new[] { "WorkspaceId", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DocumentComparisonSessions");

            migrationBuilder.DropTable(
                name: "DocumentMergeHistoryRecords");

            migrationBuilder.DropTable(
                name: "SupervisorFeedbackRecords");

            migrationBuilder.DropColumn(
                name: "BaselineFullContentJson",
                table: "DocumentExportSnapshots");
        }
    }
}
