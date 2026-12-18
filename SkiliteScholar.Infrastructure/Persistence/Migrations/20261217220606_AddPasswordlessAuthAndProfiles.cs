using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPasswordlessAuthAndProfiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AuthenticationEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: true),
                    EventType = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Succeeded = table.Column<bool>(type: "INTEGER", nullable: false),
                    Summary = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    OccurredUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuthenticationEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ResearcherAccounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    NormalizedPhoneNumber = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    CountryIsoCode = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                    CountryDialCode = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    FailedAuthAttempts = table.Column<int>(type: "INTEGER", nullable: false),
                    LockoutEndUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastFailedAuthUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    FailedRecoveryAttempts = table.Column<int>(type: "INTEGER", nullable: false),
                    RecoveryLockoutEndUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastAuthenticatedUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearcherAccounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RecoveryCodes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    GenerationVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    CodeHash = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    IsUsed = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UsedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    RevokedUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecoveryCodes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RecoveryCodes_ResearcherAccounts_ResearcherId",
                        column: x => x.ResearcherId,
                        principalTable: "ResearcherAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ResearcherPreferences",
                columns: table => new
                {
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Theme = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    InterfaceFontFamily = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    InterfaceTextSize = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    DocumentFontFamily = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    DocumentFontSize = table.Column<double>(type: "REAL", nullable: false),
                    DocumentLineSpacing = table.Column<double>(type: "REAL", nullable: false),
                    DocumentPaperAppearance = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    IsSidebarCollapsed = table.Column<bool>(type: "INTEGER", nullable: false),
                    InactivityLockMinutes = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 15),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearcherPreferences", x => x.ResearcherId);
                    table.ForeignKey(
                        name: "FK_ResearcherPreferences_ResearcherAccounts_ResearcherId",
                        column: x => x.ResearcherId,
                        principalTable: "ResearcherAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ResearcherProfiles",
                columns: table => new
                {
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    FullName = table.Column<string>(type: "TEXT", maxLength: 150, nullable: true),
                    Email = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    AvatarFileName = table.Column<string>(type: "TEXT", maxLength: 120, nullable: true),
                    Institution = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Faculty = table.Column<string>(type: "TEXT", maxLength: 150, nullable: true),
                    Department = table.Column<string>(type: "TEXT", maxLength: 150, nullable: true),
                    ProgrammeOfStudy = table.Column<string>(type: "TEXT", maxLength: 180, nullable: true),
                    AcademicLevel = table.Column<string>(type: "TEXT", maxLength: 24, nullable: true),
                    StudentIndexNumber = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    AcademicYear = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    Semester = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    SupervisorName = table.Column<string>(type: "TEXT", maxLength: 150, nullable: true),
                    ResearchInterests = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    ProfilePromptDismissed = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearcherProfiles", x => x.ResearcherId);
                    table.ForeignKey(
                        name: "FK_ResearcherProfiles_ResearcherAccounts_ResearcherId",
                        column: x => x.ResearcherId,
                        principalTable: "ResearcherAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ResearcherSessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TokenHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    IsRemembered = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastActivityUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    RevokedUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearcherSessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearcherSessions_ResearcherAccounts_ResearcherId",
                        column: x => x.ResearcherId,
                        principalTable: "ResearcherAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TotpCredentials",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CredentialStorageKey = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    LastAcceptedTimeStep = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    RevokedUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TotpCredentials", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TotpCredentials_ResearcherAccounts_ResearcherId",
                        column: x => x.ResearcherId,
                        principalTable: "ResearcherAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuthenticationEvents_ResearcherId_OccurredUtc",
                table: "AuthenticationEvents",
                columns: new[] { "ResearcherId", "OccurredUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_RecoveryCodes_ResearcherId_IsUsed_RevokedUtc",
                table: "RecoveryCodes",
                columns: new[] { "ResearcherId", "IsUsed", "RevokedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ResearcherAccounts_NormalizedPhoneNumber",
                table: "ResearcherAccounts",
                column: "NormalizedPhoneNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ResearcherSessions_ResearcherId_RevokedUtc_ExpiresUtc",
                table: "ResearcherSessions",
                columns: new[] { "ResearcherId", "RevokedUtc", "ExpiresUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ResearcherSessions_TokenHash",
                table: "ResearcherSessions",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TotpCredentials_ResearcherId_IsActive",
                table: "TotpCredentials",
                columns: new[] { "ResearcherId", "IsActive" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuthenticationEvents");

            migrationBuilder.DropTable(
                name: "RecoveryCodes");

            migrationBuilder.DropTable(
                name: "ResearcherPreferences");

            migrationBuilder.DropTable(
                name: "ResearcherProfiles");

            migrationBuilder.DropTable(
                name: "ResearcherSessions");

            migrationBuilder.DropTable(
                name: "TotpCredentials");

            migrationBuilder.DropTable(
                name: "ResearcherAccounts");
        }
    }
}
