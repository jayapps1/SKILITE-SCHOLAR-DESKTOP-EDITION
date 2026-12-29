using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GoogleCollectionLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExternalSourceResourceId",
                table: "QuestionnaireRespondents",
                type: "TEXT",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ParticipationState",
                table: "QuestionnaireRespondents",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "GooglePublicationBatchReceipts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OperationKey = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    RequestsJson = table.Column<string>(type: "TEXT", nullable: false),
                    OutcomesJson = table.Column<string>(type: "TEXT", nullable: false),
                    State = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GooglePublicationBatchReceipts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GooglePublicationBatchReceipts_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "GoogleQuestionnairePublications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    QuestionnaireId = table.Column<Guid>(type: "TEXT", nullable: false),
                    InstrumentRevisionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PublishedLocalRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    StructureFingerprint = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    MeasurementFingerprint = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    LocalSnapshotJson = table.Column<string>(type: "TEXT", nullable: false),
                    PlanJson = table.Column<string>(type: "TEXT", nullable: false),
                    ExternalQuestionMapJson = table.Column<string>(type: "TEXT", nullable: false),
                    VerifiedExternalJson = table.Column<string>(type: "TEXT", nullable: true),
                    ExternalFormId = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    ExternalRevisionId = table.Column<string>(type: "TEXT", nullable: true),
                    ResponderUri = table.Column<string>(type: "TEXT", nullable: true),
                    EditorUri = table.Column<string>(type: "TEXT", nullable: true),
                    DestinationAccount = table.Column<string>(type: "TEXT", maxLength: 320, nullable: false),
                    IsCurrent = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsSimulated = table.Column<bool>(type: "INTEGER", nullable: false),
                    MixedCollectionApproved = table.Column<bool>(type: "INTEGER", nullable: false),
                    MixedCollectionReason = table.Column<string>(type: "TEXT", nullable: true),
                    PublicationState = table.Column<int>(type: "INTEGER", nullable: false),
                    CollectionState = table.Column<int>(type: "INTEGER", nullable: false),
                    SynchronizationState = table.Column<int>(type: "INTEGER", nullable: false),
                    SpreadsheetMode = table.Column<int>(type: "INTEGER", nullable: false),
                    SpreadsheetId = table.Column<string>(type: "TEXT", nullable: true),
                    WorksheetId = table.Column<int>(type: "INTEGER", nullable: true),
                    WorksheetTitle = table.Column<string>(type: "TEXT", nullable: true),
                    LastMirrorFingerprint = table.Column<string>(type: "TEXT", nullable: true),
                    ResponseCursor = table.Column<string>(type: "TEXT", nullable: true),
                    LastReconciliationJson = table.Column<string>(type: "TEXT", nullable: true),
                    ActiveSyncOperationId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SyncLeaseUntilUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    PublishedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastSuccessfulSyncUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GoogleQuestionnairePublications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GoogleQuestionnairePublications_QuestionnaireInstrumentRevisions_InstrumentRevisionId",
                        column: x => x.InstrumentRevisionId,
                        principalTable: "QuestionnaireInstrumentRevisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GoogleQuestionnairePublications_ResearchQuestionnaires_QuestionnaireId",
                        column: x => x.QuestionnaireId,
                        principalTable: "ResearchQuestionnaires",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "GoogleCollectionConflicts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    QuestionnaireId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PublicationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    LocalSnapshotJson = table.Column<string>(type: "TEXT", nullable: false),
                    PublishedExternalJson = table.Column<string>(type: "TEXT", nullable: false),
                    CurrentExternalJson = table.Column<string>(type: "TEXT", nullable: false),
                    Summary = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    Resolved = table.Column<bool>(type: "INTEGER", nullable: false),
                    Resolution = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GoogleCollectionConflicts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GoogleCollectionConflicts_GoogleQuestionnairePublications_PublicationId",
                        column: x => x.PublicationId,
                        principalTable: "GoogleQuestionnairePublications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "GoogleCollectionOperations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    QuestionnaireId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PublicationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    State = table.Column<int>(type: "INTEGER", nullable: false),
                    OperationKey = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    Stage = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    KnownExternalId = table.Column<string>(type: "TEXT", nullable: true),
                    RequestJson = table.Column<string>(type: "TEXT", nullable: true),
                    OutcomeJson = table.Column<string>(type: "TEXT", nullable: true),
                    SafeError = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CompletedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GoogleCollectionOperations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GoogleCollectionOperations_GoogleQuestionnairePublications_PublicationId",
                        column: x => x.PublicationId,
                        principalTable: "GoogleQuestionnairePublications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "GoogleResponseRevisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    QuestionnaireId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RespondentId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ExternalResponseId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    OperationId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SourceResourceId = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    SnapshotJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GoogleResponseRevisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GoogleResponseRevisions_GoogleCollectionOperations_OperationId",
                        column: x => x.OperationId,
                        principalTable: "GoogleCollectionOperations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GoogleResponseRevisions_QuestionnaireRespondents_RespondentId",
                        column: x => x.RespondentId,
                        principalTable: "QuestionnaireRespondents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_QuestionnaireRespondents_QuestionnaireId_ExternalSourceResourceId_ExternalResponseId",
                table: "QuestionnaireRespondents",
                columns: new[] { "QuestionnaireId", "ExternalSourceResourceId", "ExternalResponseId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GoogleCollectionConflicts_PublicationId",
                table: "GoogleCollectionConflicts",
                column: "PublicationId");

            migrationBuilder.CreateIndex(
                name: "IX_GoogleCollectionConflicts_ResearcherId_WorkspaceId_PublicationId_Resolved",
                table: "GoogleCollectionConflicts",
                columns: new[] { "ResearcherId", "WorkspaceId", "PublicationId", "Resolved" });

            migrationBuilder.CreateIndex(
                name: "IX_GoogleCollectionOperations_PublicationId",
                table: "GoogleCollectionOperations",
                column: "PublicationId");

            migrationBuilder.CreateIndex(
                name: "IX_GoogleCollectionOperations_ResearcherId_OperationKey",
                table: "GoogleCollectionOperations",
                columns: new[] { "ResearcherId", "OperationKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GoogleCollectionOperations_ResearcherId_WorkspaceId_QuestionnaireId",
                table: "GoogleCollectionOperations",
                columns: new[] { "ResearcherId", "WorkspaceId", "QuestionnaireId" });

            migrationBuilder.CreateIndex(
                name: "IX_GooglePublicationBatchReceipts_ResearcherId_WorkspaceId_OperationKey",
                table: "GooglePublicationBatchReceipts",
                columns: new[] { "ResearcherId", "WorkspaceId", "OperationKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GooglePublicationBatchReceipts_WorkspaceId",
                table: "GooglePublicationBatchReceipts",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_GoogleQuestionnairePublications_InstrumentRevisionId",
                table: "GoogleQuestionnairePublications",
                column: "InstrumentRevisionId");

            migrationBuilder.CreateIndex(
                name: "IX_GoogleQuestionnairePublications_QuestionnaireId",
                table: "GoogleQuestionnairePublications",
                column: "QuestionnaireId",
                unique: true,
                filter: "\"PublicationState\" IN (0, 1, 2)");

            migrationBuilder.CreateIndex(
                name: "IX_GoogleQuestionnairePublications_ResearcherId_ExternalFormId",
                table: "GoogleQuestionnairePublications",
                columns: new[] { "ResearcherId", "ExternalFormId" });

            migrationBuilder.CreateIndex(
                name: "IX_GoogleQuestionnairePublications_ResearcherId_WorkspaceId_QuestionnaireId",
                table: "GoogleQuestionnairePublications",
                columns: new[] { "ResearcherId", "WorkspaceId", "QuestionnaireId" });

            migrationBuilder.CreateIndex(
                name: "IX_GoogleResponseRevisions_OperationId",
                table: "GoogleResponseRevisions",
                column: "OperationId");

            migrationBuilder.CreateIndex(
                name: "IX_GoogleResponseRevisions_ResearcherId_WorkspaceId_QuestionnaireId_RespondentId",
                table: "GoogleResponseRevisions",
                columns: new[] { "ResearcherId", "WorkspaceId", "QuestionnaireId", "RespondentId" });

            migrationBuilder.CreateIndex(
                name: "IX_GoogleResponseRevisions_RespondentId",
                table: "GoogleResponseRevisions",
                column: "RespondentId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GoogleCollectionConflicts");

            migrationBuilder.DropTable(
                name: "GooglePublicationBatchReceipts");

            migrationBuilder.DropTable(
                name: "GoogleResponseRevisions");

            migrationBuilder.DropTable(
                name: "GoogleCollectionOperations");

            migrationBuilder.DropTable(
                name: "GoogleQuestionnairePublications");

            migrationBuilder.DropIndex(
                name: "IX_QuestionnaireRespondents_QuestionnaireId_ExternalSourceResourceId_ExternalResponseId",
                table: "QuestionnaireRespondents");

            migrationBuilder.DropColumn(
                name: "ExternalSourceResourceId",
                table: "QuestionnaireRespondents");

            migrationBuilder.DropColumn(
                name: "ParticipationState",
                table: "QuestionnaireRespondents");
        }
    }
}
