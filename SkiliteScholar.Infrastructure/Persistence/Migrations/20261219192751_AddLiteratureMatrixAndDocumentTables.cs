using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLiteratureMatrixAndDocumentTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DocumentTableAnchors",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchDocumentSectionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    LiteratureMatrixId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SyncedMatrixRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    PositionOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    CrossReferenceKey = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Caption = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    SourceAttribution = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    SupportingReferenceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    HeadersJson = table.Column<string>(type: "TEXT", nullable: false),
                    RowsJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentTableAnchors", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentTableAnchors_ResearchDocumentSections_ResearchDocumentSectionId",
                        column: x => x.ResearchDocumentSectionId,
                        principalTable: "ResearchDocumentSections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DocumentTableAnchors_ResearchDocuments_ResearchDocumentId",
                        column: x => x.ResearchDocumentId,
                        principalTable: "ResearchDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LiteratureMatrices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    ColumnsJson = table.Column<string>(type: "TEXT", nullable: false),
                    CurrentRevisionNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    ConcurrencyVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LiteratureMatrices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LiteratureMatrices_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ResearchGapRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    Category = table.Column<int>(type: "INTEGER", nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    SupportingReferenceIdsJson = table.Column<string>(type: "TEXT", nullable: false),
                    LinkedObjectiveIdsJson = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    IsAiSuggested = table.Column<bool>(type: "INTEGER", nullable: false),
                    EvidenceNotes = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchGapRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchGapRecords_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LiteratureMatrixRows",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    LiteratureMatrixId = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ReferenceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    RowOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    TitleOrSystemName = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    AuthorAndYear = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    CellsJson = table.Column<string>(type: "TEXT", nullable: false),
                    LinkedObjectiveIdsJson = table.Column<string>(type: "TEXT", nullable: false),
                    SupportingEvidenceSummary = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    ResearcherNotes = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    ReviewStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    IsAiExtracted = table.Column<bool>(type: "INTEGER", nullable: false),
                    HasVerifiedSourceContent = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LiteratureMatrixRows", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LiteratureMatrixRows_LiteratureMatrices_LiteratureMatrixId",
                        column: x => x.LiteratureMatrixId,
                        principalTable: "LiteratureMatrices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentTableAnchors_ResearchDocumentId_ResearchDocumentSectionId_PositionOrder",
                table: "DocumentTableAnchors",
                columns: new[] { "ResearchDocumentId", "ResearchDocumentSectionId", "PositionOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentTableAnchors_ResearchDocumentSectionId",
                table: "DocumentTableAnchors",
                column: "ResearchDocumentSectionId");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentTableAnchors_WorkspaceId_LiteratureMatrixId",
                table: "DocumentTableAnchors",
                columns: new[] { "WorkspaceId", "LiteratureMatrixId" });

            migrationBuilder.CreateIndex(
                name: "IX_LiteratureMatrices_WorkspaceId_Kind_UpdatedUtc",
                table: "LiteratureMatrices",
                columns: new[] { "WorkspaceId", "Kind", "UpdatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_LiteratureMatrixRows_LiteratureMatrixId_RowOrder",
                table: "LiteratureMatrixRows",
                columns: new[] { "LiteratureMatrixId", "RowOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_LiteratureMatrixRows_WorkspaceId_ReferenceId",
                table: "LiteratureMatrixRows",
                columns: new[] { "WorkspaceId", "ReferenceId" });

            migrationBuilder.CreateIndex(
                name: "IX_ResearchGapRecords_WorkspaceId_Category_Status",
                table: "ResearchGapRecords",
                columns: new[] { "WorkspaceId", "Category", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DocumentTableAnchors");

            migrationBuilder.DropTable(
                name: "LiteratureMatrixRows");

            migrationBuilder.DropTable(
                name: "ResearchGapRecords");

            migrationBuilder.DropTable(
                name: "LiteratureMatrices");
        }
    }
}
