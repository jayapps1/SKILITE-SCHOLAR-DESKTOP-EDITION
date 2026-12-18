using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Cloud.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCloudStorageSyncAndBackups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CloudStorageAccountStates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudAccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AllocatedBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    ActiveFilesBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    RetainedRevisionsBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    BackupBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    ReservedBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    CreditBalanceVersion = table.Column<long>(type: "INTEGER", nullable: false),
                    ConcurrencyStamp = table.Column<Guid>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CloudStorageAccountStates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CloudStorageAccountStates_CloudAccounts_CloudAccountId",
                        column: x => x.CloudAccountId,
                        principalTable: "CloudAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CloudSyncOperationLogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudAccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudWorkspaceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    DeviceConnectionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Direction = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    UploadedCount = table.Column<int>(type: "INTEGER", nullable: false),
                    DownloadedCount = table.Column<int>(type: "INTEGER", nullable: false),
                    ConflictCount = table.Column<int>(type: "INTEGER", nullable: false),
                    Succeeded = table.Column<bool>(type: "INTEGER", nullable: false),
                    ErrorSummary = table.Column<string>(type: "TEXT", nullable: true),
                    CompletedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CloudSyncOperationLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CloudWorkspaces",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudAccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OriginLocalWorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 240, nullable: false),
                    ShortDescription = table.Column<string>(type: "TEXT", nullable: true),
                    ResearchMode = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    MetadataJson = table.Column<string>(type: "TEXT", nullable: false),
                    MetadataSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    IsDeleted = table.Column<bool>(type: "INTEGER", nullable: false),
                    DeletedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastSyncedByDeviceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CloudWorkspaces", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CloudWorkspaces_CloudAccounts_CloudAccountId",
                        column: x => x.CloudAccountId,
                        principalTable: "CloudAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "StorageQuotaReservations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudAccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ReservationKey = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    RequestedBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    CommittedBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ResolvedUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorageQuotaReservations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SyncConflictRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudWorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudAccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    StableItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemLabel = table.Column<string>(type: "TEXT", maxLength: 260, nullable: false),
                    LocalRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    CloudRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    LocalPreview = table.Column<string>(type: "TEXT", nullable: false),
                    CloudPreview = table.Column<string>(type: "TEXT", nullable: false),
                    LocalObjectKey = table.Column<string>(type: "TEXT", nullable: true),
                    CloudObjectKey = table.Column<string>(type: "TEXT", nullable: true),
                    Resolution = table.Column<int>(type: "INTEGER", nullable: false),
                    DetectedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ResolvedUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SyncConflictRecords", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CloudBackupRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudWorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudAccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SchemaVersion = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    WorkspaceTitleSnapshot = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    ManifestJson = table.Column<string>(type: "TEXT", nullable: false),
                    ManifestSha256 = table.Column<string>(type: "TEXT", nullable: false),
                    ArchiveObjectKey = table.Column<string>(type: "TEXT", maxLength: 400, nullable: false),
                    ArchiveSha256 = table.Column<string>(type: "TEXT", nullable: false),
                    TotalSizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    FileCount = table.Column<int>(type: "INTEGER", nullable: false),
                    RetentionDays = table.Column<int>(type: "INTEGER", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CloudBackupRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CloudBackupRecords_CloudWorkspaces_CloudWorkspaceId",
                        column: x => x.CloudWorkspaceId,
                        principalTable: "CloudWorkspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CloudWorkspaceFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudWorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudAccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    StableItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Category = table.Column<int>(type: "INTEGER", nullable: false),
                    RelativeLogicalName = table.Column<string>(type: "TEXT", maxLength: 400, nullable: false),
                    MimeType = table.Column<string>(type: "TEXT", nullable: false),
                    CurrentRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    CurrentObjectKey = table.Column<string>(type: "TEXT", maxLength: 400, nullable: false),
                    ContentSha256 = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    ScanStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    IsDeleted = table.Column<bool>(type: "INTEGER", nullable: false),
                    DeletedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastUpdatedByDeviceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CloudWorkspaceFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CloudWorkspaceFiles_CloudWorkspaces_CloudWorkspaceId",
                        column: x => x.CloudWorkspaceId,
                        principalTable: "CloudWorkspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CloudFileRevisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudWorkspaceFileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudAccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RevisionNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    ObjectKey = table.Column<string>(type: "TEXT", maxLength: 400, nullable: false),
                    ContentSha256 = table.Column<string>(type: "TEXT", nullable: false),
                    SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedByDeviceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CloudFileRevisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CloudFileRevisions_CloudWorkspaceFiles_CloudWorkspaceFileId",
                        column: x => x.CloudWorkspaceFileId,
                        principalTable: "CloudWorkspaceFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CloudBackupRecords_CloudAccountId_CloudWorkspaceId_CreatedUtc",
                table: "CloudBackupRecords",
                columns: new[] { "CloudAccountId", "CloudWorkspaceId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CloudBackupRecords_CloudWorkspaceId",
                table: "CloudBackupRecords",
                column: "CloudWorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_CloudFileRevisions_CloudWorkspaceFileId_RevisionNumber",
                table: "CloudFileRevisions",
                columns: new[] { "CloudWorkspaceFileId", "RevisionNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CloudStorageAccountStates_CloudAccountId",
                table: "CloudStorageAccountStates",
                column: "CloudAccountId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CloudSyncOperationLogs_CloudAccountId_CompletedUtc",
                table: "CloudSyncOperationLogs",
                columns: new[] { "CloudAccountId", "CompletedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CloudWorkspaceFiles_CloudAccountId_CurrentObjectKey",
                table: "CloudWorkspaceFiles",
                columns: new[] { "CloudAccountId", "CurrentObjectKey" });

            migrationBuilder.CreateIndex(
                name: "IX_CloudWorkspaceFiles_CloudWorkspaceId_StableItemId",
                table: "CloudWorkspaceFiles",
                columns: new[] { "CloudWorkspaceId", "StableItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CloudWorkspaces_CloudAccountId_OriginLocalWorkspaceId",
                table: "CloudWorkspaces",
                columns: new[] { "CloudAccountId", "OriginLocalWorkspaceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StorageQuotaReservations_CloudAccountId_ReservationKey",
                table: "StorageQuotaReservations",
                columns: new[] { "CloudAccountId", "ReservationKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SyncConflictRecords_CloudAccountId_CloudWorkspaceId_Resolution",
                table: "SyncConflictRecords",
                columns: new[] { "CloudAccountId", "CloudWorkspaceId", "Resolution" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CloudBackupRecords");

            migrationBuilder.DropTable(
                name: "CloudFileRevisions");

            migrationBuilder.DropTable(
                name: "CloudStorageAccountStates");

            migrationBuilder.DropTable(
                name: "CloudSyncOperationLogs");

            migrationBuilder.DropTable(
                name: "StorageQuotaReservations");

            migrationBuilder.DropTable(
                name: "SyncConflictRecords");

            migrationBuilder.DropTable(
                name: "CloudWorkspaceFiles");

            migrationBuilder.DropTable(
                name: "CloudWorkspaces");
        }
    }
}
