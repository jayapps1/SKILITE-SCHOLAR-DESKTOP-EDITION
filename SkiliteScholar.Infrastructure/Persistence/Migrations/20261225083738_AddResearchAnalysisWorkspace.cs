using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddResearchAnalysisWorkspace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "QualitativeThemeCodes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    QuestionnaireId = table.Column<Guid>(type: "TEXT", nullable: false),
                    QuestionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ThemeName = table.Column<string>(type: "TEXT", maxLength: 180, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    IsAiSuggested = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsApproved = table.Column<bool>(type: "INTEGER", nullable: false),
                    SupportingRespondentIdsJson = table.Column<string>(type: "TEXT", nullable: false),
                    SupportingQuotesJson = table.Column<string>(type: "TEXT", nullable: false),
                    LinkedObjectiveIdsJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualitativeThemeCodes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QualitativeThemeCodes_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ResearchAnalysisRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    QuestionnaireId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DatasetRevisionAtRun = table.Column<int>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 260, nullable: false),
                    Method = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    SelectedVariablesJson = table.Column<string>(type: "TEXT", nullable: false),
                    ParametersJson = table.Column<string>(type: "TEXT", nullable: false),
                    ResultsJson = table.Column<string>(type: "TEXT", nullable: false),
                    ChartConfigJson = table.Column<string>(type: "TEXT", nullable: false),
                    AcademicInterpretation = table.Column<string>(type: "TEXT", nullable: true),
                    LinkedObjectiveIdsJson = table.Column<string>(type: "TEXT", nullable: false),
                    LinkedResearchQuestionIdsJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchAnalysisRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchAnalysisRuns_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_QualitativeThemeCodes_WorkspaceId_ResearcherId_QuestionnaireId_QuestionId",
                table: "QualitativeThemeCodes",
                columns: new[] { "WorkspaceId", "ResearcherId", "QuestionnaireId", "QuestionId" });

            migrationBuilder.CreateIndex(
                name: "IX_ResearchAnalysisRuns_WorkspaceId_ResearcherId_QuestionnaireId_CreatedUtc",
                table: "ResearchAnalysisRuns",
                columns: new[] { "WorkspaceId", "ResearcherId", "QuestionnaireId", "CreatedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "QualitativeThemeCodes");

            migrationBuilder.DropTable(
                name: "ResearchAnalysisRuns");
        }
    }
}
