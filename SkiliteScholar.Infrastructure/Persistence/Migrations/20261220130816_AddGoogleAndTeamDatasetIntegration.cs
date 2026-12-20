using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddGoogleAndTeamDatasetIntegration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ConnectedGoogleAccountEmail",
                table: "ResearchQuestionnaires",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExternalRange",
                table: "ResearchQuestionnaires",
                type: "TEXT",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExternalResourceId",
                table: "ResearchQuestionnaires",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExternalResourceUrl",
                table: "ResearchQuestionnaires",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExternalRowIdentityColumn",
                table: "ResearchQuestionnaires",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExternalWorksheetId",
                table: "ResearchQuestionnaires",
                type: "TEXT",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsSharedExternalResource",
                table: "ResearchQuestionnaires",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "LastSyncError",
                table: "ResearchQuestionnaires",
                type: "TEXT",
                maxLength: 600,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastSyncStatus",
                table: "ResearchQuestionnaires",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastSyncedUtc",
                table: "ResearchQuestionnaires",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "HasUserCleanedOverride",
                table: "QuestionnaireResponseValues",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SyncConflictNote",
                table: "QuestionnaireResponseValues",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ContributorLabel",
                table: "QuestionnaireRespondents",
                type: "TEXT",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExternalLastSubmittedUtc",
                table: "QuestionnaireRespondents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExternalResponseId",
                table: "QuestionnaireRespondents",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsRemoteDeletedPendingReview",
                table: "QuestionnaireRespondents",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ExternalGroupTitle",
                table: "QuestionnaireQuestions",
                type: "TEXT",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExternalQuestionId",
                table: "QuestionnaireQuestions",
                type: "TEXT",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsPotentialPiiField",
                table: "QuestionnaireQuestions",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsUnsupportedExternalType",
                table: "QuestionnaireQuestions",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "UnsupportedTypeNote",
                table: "QuestionnaireQuestions",
                type: "TEXT",
                maxLength: 400,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ContributorLabel",
                table: "QuestionnaireDatasetRevisions",
                type: "TEXT",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExternalResourceId",
                table: "QuestionnaireDatasetRevisions",
                type: "TEXT",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ConnectedGoogleAccountEmail",
                table: "ResearchQuestionnaires");

            migrationBuilder.DropColumn(
                name: "ExternalRange",
                table: "ResearchQuestionnaires");

            migrationBuilder.DropColumn(
                name: "ExternalResourceId",
                table: "ResearchQuestionnaires");

            migrationBuilder.DropColumn(
                name: "ExternalResourceUrl",
                table: "ResearchQuestionnaires");

            migrationBuilder.DropColumn(
                name: "ExternalRowIdentityColumn",
                table: "ResearchQuestionnaires");

            migrationBuilder.DropColumn(
                name: "ExternalWorksheetId",
                table: "ResearchQuestionnaires");

            migrationBuilder.DropColumn(
                name: "IsSharedExternalResource",
                table: "ResearchQuestionnaires");

            migrationBuilder.DropColumn(
                name: "LastSyncError",
                table: "ResearchQuestionnaires");

            migrationBuilder.DropColumn(
                name: "LastSyncStatus",
                table: "ResearchQuestionnaires");

            migrationBuilder.DropColumn(
                name: "LastSyncedUtc",
                table: "ResearchQuestionnaires");

            migrationBuilder.DropColumn(
                name: "HasUserCleanedOverride",
                table: "QuestionnaireResponseValues");

            migrationBuilder.DropColumn(
                name: "SyncConflictNote",
                table: "QuestionnaireResponseValues");

            migrationBuilder.DropColumn(
                name: "ContributorLabel",
                table: "QuestionnaireRespondents");

            migrationBuilder.DropColumn(
                name: "ExternalLastSubmittedUtc",
                table: "QuestionnaireRespondents");

            migrationBuilder.DropColumn(
                name: "ExternalResponseId",
                table: "QuestionnaireRespondents");

            migrationBuilder.DropColumn(
                name: "IsRemoteDeletedPendingReview",
                table: "QuestionnaireRespondents");

            migrationBuilder.DropColumn(
                name: "ExternalGroupTitle",
                table: "QuestionnaireQuestions");

            migrationBuilder.DropColumn(
                name: "ExternalQuestionId",
                table: "QuestionnaireQuestions");

            migrationBuilder.DropColumn(
                name: "IsPotentialPiiField",
                table: "QuestionnaireQuestions");

            migrationBuilder.DropColumn(
                name: "IsUnsupportedExternalType",
                table: "QuestionnaireQuestions");

            migrationBuilder.DropColumn(
                name: "UnsupportedTypeNote",
                table: "QuestionnaireQuestions");

            migrationBuilder.DropColumn(
                name: "ContributorLabel",
                table: "QuestionnaireDatasetRevisions");

            migrationBuilder.DropColumn(
                name: "ExternalResourceId",
                table: "QuestionnaireDatasetRevisions");
        }
    }
}
