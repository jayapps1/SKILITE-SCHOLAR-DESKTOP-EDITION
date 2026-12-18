using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLocalWorkspaceSyncMappings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "LocalSyncedItemStates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    StableItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RelativeLogicalName = table.Column<string>(type: "TEXT", maxLength: 400, nullable: false),
                    LastSyncedRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    LastSyncedHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    IsPendingUpload = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsDeletedLocally = table.Column<bool>(type: "INTEGER", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocalSyncedItemStates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorkspaceSyncMappings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudWorkspaceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    IsSyncEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    LastSyncedRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    LastSyncedMetadataHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    LastSyncedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastErrorMessage = table.Column<string>(type: "TEXT", maxLength: 600, nullable: true),
                    AutoBackupEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    AutoBackupIntervalDays = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkspaceSyncMappings", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LocalSyncedItemStates_WorkspaceId_StableItemId",
                table: "LocalSyncedItemStates",
                columns: new[] { "WorkspaceId", "StableItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceSyncMappings_WorkspaceId",
                table: "WorkspaceSyncMappings",
                column: "WorkspaceId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LocalSyncedItemStates");

            migrationBuilder.DropTable(
                name: "WorkspaceSyncMappings");
        }
    }
}
