using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ResearchComponentSynchronization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ResearchSynchronizationReceipts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearcherId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SectionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OperationPurpose = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false, defaultValue: "ComponentReview"),
                    SectionVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    InputFingerprint = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ContentHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PayloadJson = table.Column<string>(type: "TEXT", nullable: false),
                    DecisionHash = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchSynchronizationReceipts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchSynchronizationReceipts_ResearchDocumentSections_SectionId",
                        column: x => x.SectionId,
                        principalTable: "ResearchDocumentSections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ResearchSynchronizationReceipts_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ResearchSynchronizationReceipts_SectionId",
                table: "ResearchSynchronizationReceipts",
                column: "SectionId");

            migrationBuilder.CreateIndex(
                name: "IX_ResearchSynchronizationReceipts_WorkspaceId_ResearcherId_SectionId_CreatedUtc",
                table: "ResearchSynchronizationReceipts",
                columns: new[] { "WorkspaceId", "ResearcherId", "SectionId", "CreatedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ResearchSynchronizationReceipts");
        }
    }
}
