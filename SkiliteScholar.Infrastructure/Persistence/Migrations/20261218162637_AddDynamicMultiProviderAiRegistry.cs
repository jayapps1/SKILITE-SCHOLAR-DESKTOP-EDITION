using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDynamicMultiProviderAiRegistry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AiProviderProfiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ConnectionName = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    ProviderPresetId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    AdapterKind = table.Column<int>(type: "INTEGER", nullable: false),
                    AuthMethod = table.Column<int>(type: "INTEGER", nullable: false),
                    BaseUrl = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    AllowInsecureLocalHttp = table.Column<bool>(type: "INTEGER", nullable: false),
                    TimeoutSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                    MaxRequestTokens = table.Column<int>(type: "INTEGER", nullable: false),
                    MaxConcurrentRequests = table.Column<int>(type: "INTEGER", nullable: false),
                    DailyRequestLimit = table.Column<int>(type: "INTEGER", nullable: true),
                    MonthlyEstimatedSpendLimitUsd = table.Column<decimal>(type: "TEXT", precision: 18, scale: 4, nullable: true),
                    EnforceLocalLimits = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsDefaultGeneration = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsDefaultEmbedding = table.Column<bool>(type: "INTEGER", nullable: false),
                    LastConnectionStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    LastConnectionMessage = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    LastTestedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ConfigurationRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiProviderProfiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AiModelAssignments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    TaskRole = table.Column<int>(type: "INTEGER", nullable: false),
                    ProviderProfileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ModelId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ProviderConfigurationRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiModelAssignments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AiModelAssignments_AiProviderProfiles_ProviderProfileId",
                        column: x => x.ProviderProfileId,
                        principalTable: "AiProviderProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AiModelDefinitions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProviderProfileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ModelId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    IsManuallyAdded = table.Column<bool>(type: "INTEGER", nullable: false),
                    CapabilitiesKnown = table.Column<bool>(type: "INTEGER", nullable: false),
                    SupportsTextGeneration = table.Column<bool>(type: "INTEGER", nullable: false),
                    SupportsEmbeddings = table.Column<bool>(type: "INTEGER", nullable: false),
                    SupportsStreaming = table.Column<bool>(type: "INTEGER", nullable: false),
                    SupportsImageInput = table.Column<bool>(type: "INTEGER", nullable: false),
                    SupportsStructuredOutput = table.Column<bool>(type: "INTEGER", nullable: false),
                    SupportsToolCalling = table.Column<bool>(type: "INTEGER", nullable: false),
                    MaxContextTokens = table.Column<int>(type: "INTEGER", nullable: true),
                    MaxOutputTokens = table.Column<int>(type: "INTEGER", nullable: true),
                    EmbeddingDimensions = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiModelDefinitions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AiModelDefinitions_AiProviderProfiles_ProviderProfileId",
                        column: x => x.ProviderProfileId,
                        principalTable: "AiProviderProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiModelAssignments_ProviderProfileId",
                table: "AiModelAssignments",
                column: "ProviderProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_AiModelAssignments_ResearcherId_WorkspaceId_TaskRole",
                table: "AiModelAssignments",
                columns: new[] { "ResearcherId", "WorkspaceId", "TaskRole" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiModelDefinitions_ProviderProfileId_ModelId",
                table: "AiModelDefinitions",
                columns: new[] { "ProviderProfileId", "ModelId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiProviderProfiles_ResearcherId_ConnectionName",
                table: "AiProviderProfiles",
                columns: new[] { "ResearcherId", "ConnectionName" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiModelAssignments");

            migrationBuilder.DropTable(
                name: "AiModelDefinitions");

            migrationBuilder.DropTable(
                name: "AiProviderProfiles");
        }
    }
}
