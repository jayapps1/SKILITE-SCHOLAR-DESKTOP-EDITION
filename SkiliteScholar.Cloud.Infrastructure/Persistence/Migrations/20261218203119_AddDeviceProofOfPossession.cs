using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Cloud.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDeviceProofOfPossession : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PublicKeySpkiBase64",
                table: "DesktopDeviceConnections",
                type: "TEXT",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PublicKeyThumbprint",
                table: "DesktopDeviceConnections",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UnverifiedProfilePhone",
                table: "CloudAccounts",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DevicePopChallenges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Nonce = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    DeviceFingerprintHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    PublicKeyThumbprint = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    IsConsumed = table.Column<bool>(type: "INTEGER", nullable: false),
                    ConsumedUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DevicePopChallenges", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DesktopDeviceConnections_PublicKeyThumbprint",
                table: "DesktopDeviceConnections",
                column: "PublicKeyThumbprint",
                unique: true,
                filter: "\"PublicKeyThumbprint\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DevicePopChallenges_PublicKeyThumbprint_CreatedUtc",
                table: "DevicePopChallenges",
                columns: new[] { "PublicKeyThumbprint", "CreatedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DevicePopChallenges");

            migrationBuilder.DropIndex(
                name: "IX_DesktopDeviceConnections_PublicKeyThumbprint",
                table: "DesktopDeviceConnections");

            migrationBuilder.DropColumn(
                name: "PublicKeySpkiBase64",
                table: "DesktopDeviceConnections");

            migrationBuilder.DropColumn(
                name: "PublicKeyThumbprint",
                table: "DesktopDeviceConnections");

            migrationBuilder.DropColumn(
                name: "UnverifiedProfilePhone",
                table: "CloudAccounts");
        }
    }
}
