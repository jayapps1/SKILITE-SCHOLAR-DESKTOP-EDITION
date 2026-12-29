using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddQuestionnaireGenerationReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "GenerationOperationKey",
                table: "ResearchQuestionnaires",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "QuestionnaireGenerationReceipts",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RetryAttemptId = table.Column<Guid>(type: "TEXT", nullable: true),
                    State = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    DraftJson = table.Column<string>(type: "TEXT", nullable: true),
                    FailureMessage = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuestionnaireGenerationReceipts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuestionnaireGenerationReceipts_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ResearchQuestionnaires_WorkspaceId_ResearcherId_GenerationOperationKey",
                table: "ResearchQuestionnaires",
                columns: new[] { "WorkspaceId", "ResearcherId", "GenerationOperationKey" },
                unique: true,
                filter: "\"GenerationOperationKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_QuestionnaireGenerationReceipts_WorkspaceId_ResearcherId",
                table: "QuestionnaireGenerationReceipts",
                columns: new[] { "WorkspaceId", "ResearcherId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "QuestionnaireGenerationReceipts");

            migrationBuilder.DropIndex(
                name: "IX_ResearchQuestionnaires_WorkspaceId_ResearcherId_GenerationOperationKey",
                table: "ResearchQuestionnaires");

            migrationBuilder.DropColumn(
                name: "GenerationOperationKey",
                table: "ResearchQuestionnaires");
        }
    }
}
