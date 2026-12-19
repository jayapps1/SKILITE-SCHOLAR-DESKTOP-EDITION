using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBibliographicProvenanceAndRejectedDois : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CitationReadinessStatus",
                table: "AcademicSources",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "FieldProvenanceJson",
                table: "AcademicSources",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "RejectedDoisJson",
                table: "AcademicSources",
                type: "TEXT",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CitationReadinessStatus",
                table: "AcademicSources");

            migrationBuilder.DropColumn(
                name: "FieldProvenanceJson",
                table: "AcademicSources");

            migrationBuilder.DropColumn(
                name: "RejectedDoisJson",
                table: "AcademicSources");
        }
    }
}
