using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddResearchStarter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ResearchStarters",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProjectTitle = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    ProjectDescription = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    ProjectType = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    TargetUsers = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    ProposedSolution = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    ProblemDescription = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    ExistingSituation = table.Column<string>(type: "TEXT", maxLength: 3000, nullable: true),
                    CurrentChallenges = table.Column<string>(type: "TEXT", maxLength: 3000, nullable: true),
                    AffectedStakeholders = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    ProposedImprovement = table.Column<string>(type: "TEXT", maxLength: 3000, nullable: true),
                    Significance = table.Column<string>(type: "TEXT", maxLength: 3000, nullable: true),
                    ResearchAim = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    Scope = table.Column<string>(type: "TEXT", maxLength: 3000, nullable: true),
                    Limitations = table.Column<string>(type: "TEXT", maxLength: 3000, nullable: true),
                    Assumptions = table.Column<string>(type: "TEXT", maxLength: 3000, nullable: true),
                    ExpectedOutcomes = table.Column<string>(type: "TEXT", maxLength: 3000, nullable: true),
                    LastCompletedStep = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    ContextRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    ConcurrencyVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    WritingPreferredLanguage = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false, defaultValue: "English"),
                    WritingStyle = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false, defaultValue: "NaturalAcademic"),
                    WritingSpellingConvention = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false, defaultValue: "British"),
                    WritingExplanationDepth = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false, defaultValue: "Balanced"),
                    WritingAdditionalInstructions = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchStarters", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchStarters_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ResearchCustomFields",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchStarterId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 400, nullable: true),
                    FieldType = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    SerializedValue = table.Column<string>(type: "TEXT", maxLength: 8000, nullable: true),
                    DefaultValue = table.Column<string>(type: "TEXT", maxLength: 8000, nullable: true),
                    IsRequired = table.Column<bool>(type: "INTEGER", nullable: false),
                    DisplayOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    IncludeInAiContext = table.Column<bool>(type: "INTEGER", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchCustomFields", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchCustomFields_ResearchStarters_ResearchStarterId",
                        column: x => x.ResearchStarterId,
                        principalTable: "ResearchStarters",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ResearchObjectives",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchStarterId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Statement = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Category = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    DisplayOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchObjectives", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchObjectives_ResearchStarters_ResearchStarterId",
                        column: x => x.ResearchStarterId,
                        principalTable: "ResearchStarters",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ResearchQuestions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchStarterId = table.Column<Guid>(type: "TEXT", nullable: false),
                    QuestionText = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    DisplayOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    RelatedObjectiveIdsCsv = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchQuestions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchQuestions_ResearchStarters_ResearchStarterId",
                        column: x => x.ResearchStarterId,
                        principalTable: "ResearchStarters",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ResearchCustomFieldOptions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CustomFieldId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Label = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    DisplayOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchCustomFieldOptions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchCustomFieldOptions_ResearchCustomFields_CustomFieldId",
                        column: x => x.CustomFieldId,
                        principalTable: "ResearchCustomFields",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ResearchCustomFieldOptions_CustomFieldId_DisplayOrder",
                table: "ResearchCustomFieldOptions",
                columns: new[] { "CustomFieldId", "DisplayOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_ResearchCustomFields_ResearchStarterId_DisplayOrder",
                table: "ResearchCustomFields",
                columns: new[] { "ResearchStarterId", "DisplayOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_ResearchCustomFields_ResearchStarterId_NormalizedName",
                table: "ResearchCustomFields",
                columns: new[] { "ResearchStarterId", "NormalizedName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ResearchObjectives_ResearchStarterId_DisplayOrder",
                table: "ResearchObjectives",
                columns: new[] { "ResearchStarterId", "DisplayOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_ResearchQuestions_ResearchStarterId_DisplayOrder",
                table: "ResearchQuestions",
                columns: new[] { "ResearchStarterId", "DisplayOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_ResearchStarters_WorkspaceId",
                table: "ResearchStarters",
                column: "WorkspaceId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ResearchCustomFieldOptions");

            migrationBuilder.DropTable(
                name: "ResearchObjectives");

            migrationBuilder.DropTable(
                name: "ResearchQuestions");

            migrationBuilder.DropTable(
                name: "ResearchCustomFields");

            migrationBuilder.DropTable(
                name: "ResearchStarters");
        }
    }
}
