using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Cloud.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCloudTotpAuthenticator : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CloudTotpCredentials",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    NormalizedPhoneNumber = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    ExternalSubjectId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    SecretProtected = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    Issuer = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    AccountLabel = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    LastAcceptedTimeStep = table.Column<long>(type: "INTEGER", nullable: false),
                    FailedAttemptCount = table.Column<int>(type: "INTEGER", nullable: false),
                    LockedUntilUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EnrolledUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastUsedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    RevokedUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CloudTotpCredentials", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CloudTotpCredentials_NormalizedPhoneNumber_Status",
                table: "CloudTotpCredentials",
                columns: new[] { "NormalizedPhoneNumber", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CloudTotpCredentials");
        }
    }
}
