using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAiConfigurationAndUsage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AiProviderConfigurations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProviderKind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    GenerationModelId = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    EmbeddingModelId = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    EmbeddingDimensions = table.Column<int>(type: "INTEGER", nullable: true),
                    EmbeddingModelRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    LastConnectionStatus = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    LastConnectionMessage = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    LastTestedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    RequestTimeoutSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                    MaxRequestTokens = table.Column<int>(type: "INTEGER", nullable: false),
                    MaxConcurrentRequests = table.Column<int>(type: "INTEGER", nullable: false),
                    DailyRequestLimit = table.Column<int>(type: "INTEGER", nullable: true),
                    MonthlyEstimatedSpendLimitUsd = table.Column<decimal>(type: "TEXT", nullable: true),
                    EnforceLocalLimits = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ConcurrencyVersion = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiProviderConfigurations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AiProviderConfigurations_ResearcherAccounts_ResearcherId",
                        column: x => x.ResearcherId,
                        principalTable: "ResearcherAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AiUsageRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    RequestId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProviderKind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    OperationType = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    RequestedModelId = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    ReturnedModelId = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    ProviderRequestId = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    InputTokens = table.Column<int>(type: "INTEGER", nullable: false),
                    OutputTokens = table.Column<int>(type: "INTEGER", nullable: false),
                    EmbeddingTokens = table.Column<int>(type: "INTEGER", nullable: false),
                    MeasurementKind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    EstimatedCostUsd = table.Column<decimal>(type: "TEXT", nullable: true),
                    PricingNote = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    DurationMs = table.Column<long>(type: "INTEGER", nullable: false),
                    Succeeded = table.Column<bool>(type: "INTEGER", nullable: false),
                    ErrorCategory = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    ErrorSummary = table.Column<string>(type: "TEXT", maxLength: 600, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiUsageRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AiUsageRecords_ResearcherAccounts_ResearcherId",
                        column: x => x.ResearcherId,
                        principalTable: "ResearcherAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AiUsageRecords_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiProviderConfigurations_ResearcherId_ProviderKind",
                table: "AiProviderConfigurations",
                columns: new[] { "ResearcherId", "ProviderKind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiUsageRecords_ResearcherId_CreatedUtc",
                table: "AiUsageRecords",
                columns: new[] { "ResearcherId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AiUsageRecords_ResearcherId_WorkspaceId_CreatedUtc",
                table: "AiUsageRecords",
                columns: new[] { "ResearcherId", "WorkspaceId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AiUsageRecords_WorkspaceId",
                table: "AiUsageRecords",
                column: "WorkspaceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiProviderConfigurations");

            migrationBuilder.DropTable(
                name: "AiUsageRecords");
        }
    }
}
