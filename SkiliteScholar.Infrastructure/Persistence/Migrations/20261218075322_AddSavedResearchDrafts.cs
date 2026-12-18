using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSavedResearchDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SavedResearchDrafts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceConversationId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SourceMessageId = table.Column<Guid>(type: "TEXT", nullable: true),
                    TargetTemplateSectionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 250, nullable: false),
                    Content = table.Column<string>(type: "TEXT", nullable: false),
                    ContextMode = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    ModelUsed = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    StarterContextRevision = table.Column<int>(type: "INTEGER", nullable: true),
                    ActiveTemplateRevision = table.Column<int>(type: "INTEGER", nullable: true),
                    ProvisionalCitationsSummary = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SavedResearchDrafts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SavedResearchDrafts_ResearcherAccounts_ResearcherId",
                        column: x => x.ResearcherId,
                        principalTable: "ResearcherAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SavedResearchDrafts_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SavedResearchDrafts_ResearcherId",
                table: "SavedResearchDrafts",
                column: "ResearcherId");

            migrationBuilder.CreateIndex(
                name: "IX_SavedResearchDrafts_WorkspaceId_ResearcherId_UpdatedUtc",
                table: "SavedResearchDrafts",
                columns: new[] { "WorkspaceId", "ResearcherId", "UpdatedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SavedResearchDrafts");
        }
    }
}
