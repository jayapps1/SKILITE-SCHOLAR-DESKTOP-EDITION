using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddQuestionnaireAuthoringHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "InstrumentApprovalState",
                table: "ResearchQuestionnaires",
                type: "TEXT",
                maxLength: 40,
                nullable: false,
                defaultValue: "Draft");

            migrationBuilder.AddColumn<string>(
                name: "InstrumentDesignJson",
                table: "ResearchQuestionnaires",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "InstrumentRevisionId",
                table: "QuestionnaireRespondents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "QuestionnaireInstrumentRevisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    QuestionnaireId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RevisionNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    SnapshotJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuestionnaireInstrumentRevisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuestionnaireInstrumentRevisions_ResearchQuestionnaires_QuestionnaireId",
                        column: x => x.QuestionnaireId,
                        principalTable: "ResearchQuestionnaires",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_QuestionnaireInstrumentRevisions_QuestionnaireId_RevisionNumber",
                table: "QuestionnaireInstrumentRevisions",
                columns: new[] { "QuestionnaireId", "RevisionNumber" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "QuestionnaireInstrumentRevisions");

            migrationBuilder.DropColumn(
                name: "InstrumentApprovalState",
                table: "ResearchQuestionnaires");

            migrationBuilder.DropColumn(
                name: "InstrumentDesignJson",
                table: "ResearchQuestionnaires");

            migrationBuilder.DropColumn(
                name: "InstrumentRevisionId",
                table: "QuestionnaireRespondents");
        }
    }
}
