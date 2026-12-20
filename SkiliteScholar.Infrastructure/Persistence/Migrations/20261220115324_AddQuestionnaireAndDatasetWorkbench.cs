using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddQuestionnaireAndDatasetWorkbench : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ResearchQuestionnaires",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    Status = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    SourceType = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    DatasetRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    OriginalSourceFileName = table.Column<string>(type: "TEXT", maxLength: 260, nullable: true),
                    OriginalSourceFileHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    SourceWorksheetName = table.Column<string>(type: "TEXT", maxLength: 160, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchQuestionnaires", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchQuestionnaires_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "QuestionnaireDatasetRevisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    QuestionnaireId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RevisionNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    SourceType = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    OriginalFileName = table.Column<string>(type: "TEXT", maxLength: 260, nullable: true),
                    FileContentHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    WorksheetName = table.Column<string>(type: "TEXT", maxLength: 160, nullable: true),
                    ImportedRowCount = table.Column<int>(type: "INTEGER", nullable: false),
                    Summary = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuestionnaireDatasetRevisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuestionnaireDatasetRevisions_ResearchQuestionnaires_QuestionnaireId",
                        column: x => x.QuestionnaireId,
                        principalTable: "ResearchQuestionnaires",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "QuestionnaireQuestions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    QuestionnaireId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SectionTitle = table.Column<string>(type: "TEXT", maxLength: 160, nullable: true),
                    VariableCode = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    QuestionText = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    QuestionType = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    IsRequired = table.Column<bool>(type: "INTEGER", nullable: false),
                    DisplayOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    ScaleMin = table.Column<int>(type: "INTEGER", nullable: true),
                    ScaleMax = table.Column<int>(type: "INTEGER", nullable: true),
                    ScaleMinLabel = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    ScaleMaxLabel = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    OriginalColumnHeader = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuestionnaireQuestions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuestionnaireQuestions_ResearchQuestionnaires_QuestionnaireId",
                        column: x => x.QuestionnaireId,
                        principalTable: "ResearchQuestionnaires",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "QuestionnaireRespondents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    QuestionnaireId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RespondentCode = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SubmittedTimestampUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    SourceRowNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    SourceMetadataJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    IsPotentialDuplicate = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuestionnaireRespondents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuestionnaireRespondents_ResearchQuestionnaires_QuestionnaireId",
                        column: x => x.QuestionnaireId,
                        principalTable: "ResearchQuestionnaires",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "QuestionnaireQuestionMappings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    QuestionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchObjectiveId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ResearchQuestionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    TemplateSectionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    MappingNotes = table.Column<string>(type: "TEXT", maxLength: 600, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuestionnaireQuestionMappings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuestionnaireQuestionMappings_QuestionnaireQuestions_QuestionId",
                        column: x => x.QuestionId,
                        principalTable: "QuestionnaireQuestions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "QuestionnaireQuestionOptions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    QuestionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Label = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    NumericValue = table.Column<double>(type: "REAL", nullable: true),
                    DisplayOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuestionnaireQuestionOptions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuestionnaireQuestionOptions_QuestionnaireQuestions_QuestionId",
                        column: x => x.QuestionId,
                        principalTable: "QuestionnaireQuestions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "QuestionnaireResponseValues",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RespondentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    QuestionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RawValue = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    CleanedValue = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    IsMissing = table.Column<bool>(type: "INTEGER", nullable: false),
                    ValidationWarning = table.Column<string>(type: "TEXT", maxLength: 400, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuestionnaireResponseValues", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuestionnaireResponseValues_QuestionnaireQuestions_QuestionId",
                        column: x => x.QuestionId,
                        principalTable: "QuestionnaireQuestions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_QuestionnaireResponseValues_QuestionnaireRespondents_RespondentId",
                        column: x => x.RespondentId,
                        principalTable: "QuestionnaireRespondents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_QuestionnaireDatasetRevisions_QuestionnaireId_RevisionNumber",
                table: "QuestionnaireDatasetRevisions",
                columns: new[] { "QuestionnaireId", "RevisionNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_QuestionnaireQuestionMappings_QuestionId",
                table: "QuestionnaireQuestionMappings",
                column: "QuestionId");

            migrationBuilder.CreateIndex(
                name: "IX_QuestionnaireQuestionOptions_QuestionId_DisplayOrder",
                table: "QuestionnaireQuestionOptions",
                columns: new[] { "QuestionId", "DisplayOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_QuestionnaireQuestions_QuestionnaireId_DisplayOrder",
                table: "QuestionnaireQuestions",
                columns: new[] { "QuestionnaireId", "DisplayOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_QuestionnaireRespondents_QuestionnaireId_RespondentCode",
                table: "QuestionnaireRespondents",
                columns: new[] { "QuestionnaireId", "RespondentCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QuestionnaireResponseValues_QuestionId",
                table: "QuestionnaireResponseValues",
                column: "QuestionId");

            migrationBuilder.CreateIndex(
                name: "IX_QuestionnaireResponseValues_RespondentId_QuestionId",
                table: "QuestionnaireResponseValues",
                columns: new[] { "RespondentId", "QuestionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ResearchQuestionnaires_WorkspaceId_ResearcherId",
                table: "ResearchQuestionnaires",
                columns: new[] { "WorkspaceId", "ResearcherId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "QuestionnaireDatasetRevisions");

            migrationBuilder.DropTable(
                name: "QuestionnaireQuestionMappings");

            migrationBuilder.DropTable(
                name: "QuestionnaireQuestionOptions");

            migrationBuilder.DropTable(
                name: "QuestionnaireResponseValues");

            migrationBuilder.DropTable(
                name: "QuestionnaireQuestions");

            migrationBuilder.DropTable(
                name: "QuestionnaireRespondents");

            migrationBuilder.DropTable(
                name: "ResearchQuestionnaires");
        }
    }
}
