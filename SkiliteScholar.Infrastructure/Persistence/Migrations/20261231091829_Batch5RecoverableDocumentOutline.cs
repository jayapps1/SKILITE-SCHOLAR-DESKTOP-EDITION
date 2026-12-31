using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Batch5RecoverableDocumentOutline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DocumentStateSnapshotJson",
                table: "ResearchDocumentVersions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OutlineRemovalId",
                table: "ResearchDocumentSections",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DocumentStateSnapshotJson",
                table: "ResearchDocumentVersions");

            migrationBuilder.DropColumn(
                name: "OutlineRemovalId",
                table: "ResearchDocumentSections");
        }
    }
}
