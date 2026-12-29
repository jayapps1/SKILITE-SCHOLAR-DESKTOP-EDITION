using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class QuestionnaireClassificationAndMappingReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsSimulated",
                table: "ResearchQuestionnaires",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ResearchPurpose",
                table: "ResearchQuestionnaires",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetPopulation",
                table: "ResearchQuestionnaires",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ClassificationConfidence",
                table: "QuestionnaireQuestions",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<bool>(
                name: "ClassificationConfirmed",
                table: "QuestionnaireQuestions",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "FieldRole",
                table: "QuestionnaireQuestions",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<double>(
                name: "MappingConfidence",
                table: "QuestionnaireQuestions",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<string>(
                name: "MappingQuestionFingerprint",
                table: "QuestionnaireQuestions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MappingStatus",
                table: "QuestionnaireQuestions",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "SuggestedMappingJson",
                table: "QuestionnaireQuestions",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsSimulated",
                table: "ResearchQuestionnaires");

            migrationBuilder.DropColumn(
                name: "ResearchPurpose",
                table: "ResearchQuestionnaires");

            migrationBuilder.DropColumn(
                name: "TargetPopulation",
                table: "ResearchQuestionnaires");

            migrationBuilder.DropColumn(
                name: "ClassificationConfidence",
                table: "QuestionnaireQuestions");

            migrationBuilder.DropColumn(
                name: "ClassificationConfirmed",
                table: "QuestionnaireQuestions");

            migrationBuilder.DropColumn(
                name: "FieldRole",
                table: "QuestionnaireQuestions");

            migrationBuilder.DropColumn(
                name: "MappingConfidence",
                table: "QuestionnaireQuestions");

            migrationBuilder.DropColumn(
                name: "MappingQuestionFingerprint",
                table: "QuestionnaireQuestions");

            migrationBuilder.DropColumn(
                name: "MappingStatus",
                table: "QuestionnaireQuestions");

            migrationBuilder.DropColumn(
                name: "SuggestedMappingJson",
                table: "QuestionnaireQuestions");
        }
    }
}
