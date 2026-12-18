using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Cloud.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPhoneVerificationAndPasswordlessIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FirstName",
                table: "CloudAccounts",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastName",
                table: "CloudAccounts",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NormalizedPhoneNumber",
                table: "CloudAccounts",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "PhoneVerified",
                table: "CloudAccounts",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "PhoneVerifiedUtc",
                table: "CloudAccounts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "TermsAcceptedUtc",
                table: "CloudAccounts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PhoneVerificationChallenges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    NormalizedPhoneNumber = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Purpose = table.Column<int>(type: "INTEGER", nullable: false),
                    CodeHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Salt = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    AttemptCount = table.Column<int>(type: "INTEGER", nullable: false),
                    MaxAttempts = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ResendAvailableUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    VerifiedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ConsumedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DeliveryProvider = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    ClientContextHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PhoneVerificationChallenges", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CloudAccounts_NormalizedPhoneNumber",
                table: "CloudAccounts",
                column: "NormalizedPhoneNumber",
                unique: true,
                filter: "\"NormalizedPhoneNumber\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PhoneVerificationChallenges_NormalizedPhoneNumber_CreatedUtc",
                table: "PhoneVerificationChallenges",
                columns: new[] { "NormalizedPhoneNumber", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PhoneVerificationChallenges_NormalizedPhoneNumber_Status",
                table: "PhoneVerificationChallenges",
                columns: new[] { "NormalizedPhoneNumber", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PhoneVerificationChallenges");

            migrationBuilder.DropIndex(
                name: "IX_CloudAccounts_NormalizedPhoneNumber",
                table: "CloudAccounts");

            migrationBuilder.DropColumn(
                name: "FirstName",
                table: "CloudAccounts");

            migrationBuilder.DropColumn(
                name: "LastName",
                table: "CloudAccounts");

            migrationBuilder.DropColumn(
                name: "NormalizedPhoneNumber",
                table: "CloudAccounts");

            migrationBuilder.DropColumn(
                name: "PhoneVerified",
                table: "CloudAccounts");

            migrationBuilder.DropColumn(
                name: "PhoneVerifiedUtc",
                table: "CloudAccounts");

            migrationBuilder.DropColumn(
                name: "TermsAcceptedUtc",
                table: "CloudAccounts");
        }
    }
}
