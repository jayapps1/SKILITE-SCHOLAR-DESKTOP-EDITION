using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDocxRoundTripSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ExportMode",
                table: "DocumentExportHistoryRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "DocumentExportSnapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DocumentRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    ActiveTemplateId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ActiveTemplateRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    ExportMode = table.Column<int>(type: "INTEGER", nullable: false),
                    ExportScope = table.Column<int>(type: "INTEGER", nullable: false),
                    CitationStyle = table.Column<int>(type: "INTEGER", nullable: false),
                    SchemaVersion = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    ExportedFileName = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    ExportedFileSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    SectionsSnapshotJson = table.Column<string>(type: "TEXT", nullable: false),
                    CitationsSnapshotJson = table.Column<string>(type: "TEXT", nullable: false),
                    FiguresSnapshotJson = table.Column<string>(type: "TEXT", nullable: false),
                    TablesSnapshotJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentExportSnapshots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentExportSnapshots_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DocumentRoundTripImportRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    MatchedExportSnapshotId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SourceFileName = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    SourceFileSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    IsExternalDocument = table.Column<bool>(type: "INTEGER", nullable: false),
                    HadCrossWorkspaceMetadata = table.Column<bool>(type: "INTEGER", nullable: false),
                    ImportAction = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    TrackedChangesMode = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    PreImportVersionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    PostImportVersionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    UpdatedSectionCount = table.Column<int>(type: "INTEGER", nullable: false),
                    AddedSectionCount = table.Column<int>(type: "INTEGER", nullable: false),
                    CommentsDetectedCount = table.Column<int>(type: "INTEGER", nullable: false),
                    TrackedChangesDetectedCount = table.Column<int>(type: "INTEGER", nullable: false),
                    StatisticalDiscrepancyCount = table.Column<int>(type: "INTEGER", nullable: false),
                    ImportedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentRoundTripImportRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentRoundTripImportRecords_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentExportSnapshots_WorkspaceId_CreatedUtc",
                table: "DocumentExportSnapshots",
                columns: new[] { "WorkspaceId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentExportSnapshots_WorkspaceId_ExportedFileSha256",
                table: "DocumentExportSnapshots",
                columns: new[] { "WorkspaceId", "ExportedFileSha256" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentRoundTripImportRecords_WorkspaceId_ImportedUtc",
                table: "DocumentRoundTripImportRecords",
                columns: new[] { "WorkspaceId", "ImportedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentRoundTripImportRecords_WorkspaceId_SourceFileSha256",
                table: "DocumentRoundTripImportRecords",
                columns: new[] { "WorkspaceId", "SourceFileSha256" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DocumentExportSnapshots");

            migrationBuilder.DropTable(
                name: "DocumentRoundTripImportRecords");

            migrationBuilder.DropColumn(
                name: "ExportMode",
                table: "DocumentExportHistoryRecords");
        }
    }
}
