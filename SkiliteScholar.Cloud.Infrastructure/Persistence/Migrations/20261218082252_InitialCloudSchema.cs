using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Cloud.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCloudSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CloudAccounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    IdentityIssuer = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    ExternalSubjectId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Email = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    PlanTier = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CloudAccounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "UsageReservations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudAccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    EstimatedTokens = table.Column<int>(type: "INTEGER", nullable: false),
                    ActualTokens = table.Column<int>(type: "INTEGER", nullable: true),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ReconciledUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UsageReservations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CloudEntitlements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudAccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PlanTier = table.Column<int>(type: "INTEGER", nullable: false),
                    ManagedAiEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    AllowedModelsCsv = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    DailyRequestLimit = table.Column<int>(type: "INTEGER", nullable: false),
                    MaxTokensPerRequest = table.Column<int>(type: "INTEGER", nullable: false),
                    CloudStorageEligible = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreditsAvailable = table.Column<int>(type: "INTEGER", nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CloudEntitlements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CloudEntitlements_CloudAccounts_CloudAccountId",
                        column: x => x.CloudAccountId,
                        principalTable: "CloudAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DesktopDeviceConnections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudAccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DeviceName = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    DeviceFingerprintHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    AccessTokenHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    IssuedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastUsedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    RevokedUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DesktopDeviceConnections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DesktopDeviceConnections_CloudAccounts_CloudAccountId",
                        column: x => x.CloudAccountId,
                        principalTable: "CloudAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ManagedAiUsageRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudAccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DeviceConnectionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    IdempotencyKey = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    CorrelationId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    UpstreamProvider = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    RequestedModelId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    ExecutedModelId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    OperationType = table.Column<int>(type: "INTEGER", nullable: false),
                    InputTokens = table.Column<int>(type: "INTEGER", nullable: false),
                    OutputTokens = table.Column<int>(type: "INTEGER", nullable: false),
                    EmbeddingTokens = table.Column<int>(type: "INTEGER", nullable: false),
                    TotalTokens = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    EstimatedProviderCostUsd = table.Column<decimal>(type: "TEXT", precision: 18, scale: 6, nullable: true),
                    DurationMs = table.Column<long>(type: "INTEGER", nullable: false),
                    ErrorCode = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ManagedAiUsageRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ManagedAiUsageRecords_CloudAccounts_CloudAccountId",
                        column: x => x.CloudAccountId,
                        principalTable: "CloudAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CloudAccounts_IdentityIssuer_ExternalSubjectId",
                table: "CloudAccounts",
                columns: new[] { "IdentityIssuer", "ExternalSubjectId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CloudEntitlements_CloudAccountId",
                table: "CloudEntitlements",
                column: "CloudAccountId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DesktopDeviceConnections_AccessTokenHash",
                table: "DesktopDeviceConnections",
                column: "AccessTokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DesktopDeviceConnections_CloudAccountId_Status",
                table: "DesktopDeviceConnections",
                columns: new[] { "CloudAccountId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ManagedAiUsageRecords_CloudAccountId_CreatedUtc",
                table: "ManagedAiUsageRecords",
                columns: new[] { "CloudAccountId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ManagedAiUsageRecords_CloudAccountId_IdempotencyKey",
                table: "ManagedAiUsageRecords",
                columns: new[] { "CloudAccountId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UsageReservations_CloudAccountId_IdempotencyKey",
                table: "UsageReservations",
                columns: new[] { "CloudAccountId", "IdempotencyKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CloudEntitlements");

            migrationBuilder.DropTable(
                name: "DesktopDeviceConnections");

            migrationBuilder.DropTable(
                name: "ManagedAiUsageRecords");

            migrationBuilder.DropTable(
                name: "UsageReservations");

            migrationBuilder.DropTable(
                name: "CloudAccounts");
        }
    }
}
