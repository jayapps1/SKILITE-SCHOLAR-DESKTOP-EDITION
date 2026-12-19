using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDiagramStudioAndFigureAnchors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DiagramArtifacts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    DiagramType = table.Column<int>(type: "INTEGER", nullable: false),
                    Origin = table.Column<int>(type: "INTEGER", nullable: false),
                    LayoutDirection = table.Column<int>(type: "INTEGER", nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    Caption = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    SourceAttribution = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    LinkedReferenceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LinkedObjectiveId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LinkedRequirementLabel = table.Column<string>(type: "TEXT", nullable: true),
                    DefinitionJson = table.Column<string>(type: "TEXT", nullable: false),
                    SourceSyntax = table.Column<string>(type: "TEXT", nullable: false),
                    RenderedSvgRelativePath = table.Column<string>(type: "TEXT", nullable: true),
                    RenderedPngRelativePath = table.Column<string>(type: "TEXT", nullable: true),
                    RendererVersion = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    CurrentRevisionNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    ConcurrencyVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiagramArtifacts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DiagramArtifacts_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DocumentFigureAnchors",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchDocumentSectionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DiagramArtifactId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SyncedDiagramRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    PositionOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    CrossReferenceKey = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Caption = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    AcademicExplanation = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    SourceAttribution = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    SupportingReferenceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentFigureAnchors", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentFigureAnchors_ResearchDocumentSections_ResearchDocumentSectionId",
                        column: x => x.ResearchDocumentSectionId,
                        principalTable: "ResearchDocumentSections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DocumentFigureAnchors_ResearchDocuments_ResearchDocumentId",
                        column: x => x.ResearchDocumentId,
                        principalTable: "ResearchDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DiagramRevisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    DiagramArtifactId = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RevisionNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    Label = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ChangeDescription = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    IsProtected = table.Column<bool>(type: "INTEGER", nullable: false),
                    DefinitionJson = table.Column<string>(type: "TEXT", nullable: false),
                    SourceSyntax = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiagramRevisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DiagramRevisions_DiagramArtifacts_DiagramArtifactId",
                        column: x => x.DiagramArtifactId,
                        principalTable: "DiagramArtifacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DiagramArtifacts_WorkspaceId_UpdatedUtc",
                table: "DiagramArtifacts",
                columns: new[] { "WorkspaceId", "UpdatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_DiagramRevisions_DiagramArtifactId_RevisionNumber",
                table: "DiagramRevisions",
                columns: new[] { "DiagramArtifactId", "RevisionNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentFigureAnchors_ResearchDocumentId_ResearchDocumentSectionId_PositionOrder",
                table: "DocumentFigureAnchors",
                columns: new[] { "ResearchDocumentId", "ResearchDocumentSectionId", "PositionOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentFigureAnchors_ResearchDocumentSectionId",
                table: "DocumentFigureAnchors",
                column: "ResearchDocumentSectionId");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentFigureAnchors_WorkspaceId_DiagramArtifactId",
                table: "DocumentFigureAnchors",
                columns: new[] { "WorkspaceId", "DiagramArtifactId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DiagramRevisions");

            migrationBuilder.DropTable(
                name: "DocumentFigureAnchors");

            migrationBuilder.DropTable(
                name: "DiagramArtifacts");
        }
    }
}
