using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCacheAndPaperPreferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AutomaticCacheCleanupEnabled",
                table: "ApplicationSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "CacheCleanupIntervalMinutes",
                table: "ApplicationSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 60);

            migrationBuilder.AddColumn<int>(
                name: "DiskCacheRetentionDays",
                table: "ApplicationSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<string>(
                name: "DocumentPaperAppearance",
                table: "ApplicationSettings",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "LightPaper");

            migrationBuilder.AddColumn<DateTime>(
                name: "LastCacheCleanupUtc",
                table: "ApplicationSettings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxDiskCacheSizeMb",
                table: "ApplicationSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 500);

            migrationBuilder.AddColumn<int>(
                name: "MemoryCacheExpirationMinutes",
                table: "ApplicationSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 15);

            migrationBuilder.AddColumn<bool>(
                name: "StartupCacheCleanupEnabled",
                table: "ApplicationSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AutomaticCacheCleanupEnabled",
                table: "ApplicationSettings");

            migrationBuilder.DropColumn(
                name: "CacheCleanupIntervalMinutes",
                table: "ApplicationSettings");

            migrationBuilder.DropColumn(
                name: "DiskCacheRetentionDays",
                table: "ApplicationSettings");

            migrationBuilder.DropColumn(
                name: "DocumentPaperAppearance",
                table: "ApplicationSettings");

            migrationBuilder.DropColumn(
                name: "LastCacheCleanupUtc",
                table: "ApplicationSettings");

            migrationBuilder.DropColumn(
                name: "MaxDiskCacheSizeMb",
                table: "ApplicationSettings");

            migrationBuilder.DropColumn(
                name: "MemoryCacheExpirationMinutes",
                table: "ApplicationSettings");

            migrationBuilder.DropColumn(
                name: "StartupCacheCleanupEnabled",
                table: "ApplicationSettings");
        }
    }
}
