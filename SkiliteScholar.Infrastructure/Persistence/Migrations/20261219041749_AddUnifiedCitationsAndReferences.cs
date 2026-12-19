using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUnifiedCitationsAndReferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CitationStyle",
                table: "ResearchDocuments",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "VerificationStatus",
                table: "AcademicSources",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "IsEditor",
                table: "AcademicAuthors",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "DocumentCitationAnchors",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchDocumentSectionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ReferenceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CitationGroupKey = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    Locator = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    IsNarrative = table.Column<bool>(type: "INTEGER", nullable: false),
                    PositionOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    EvidenceRefId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ClaimExcerpt = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    IsAiGenerated = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentCitationAnchors", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentCitationAnchors_ResearchDocumentSections_ResearchDocumentSectionId",
                        column: x => x.ResearchDocumentSectionId,
                        principalTable: "ResearchDocumentSections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DocumentCitationAnchors_ResearchDocuments_ResearchDocumentId",
                        column: x => x.ResearchDocumentId,
                        principalTable: "ResearchDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentCitationAnchors_ResearchDocumentId_ResearchDocumentSectionId_PositionOrder",
                table: "DocumentCitationAnchors",
                columns: new[] { "ResearchDocumentId", "ResearchDocumentSectionId", "PositionOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentCitationAnchors_ResearchDocumentSectionId",
                table: "DocumentCitationAnchors",
                column: "ResearchDocumentSectionId");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentCitationAnchors_WorkspaceId_ReferenceId",
                table: "DocumentCitationAnchors",
                columns: new[] { "WorkspaceId", "ReferenceId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DocumentCitationAnchors");

            migrationBuilder.DropColumn(
                name: "CitationStyle",
                table: "ResearchDocuments");

            migrationBuilder.DropColumn(
                name: "VerificationStatus",
                table: "AcademicSources");

            migrationBuilder.DropColumn(
                name: "IsEditor",
                table: "AcademicAuthors");
        }
    }
}
