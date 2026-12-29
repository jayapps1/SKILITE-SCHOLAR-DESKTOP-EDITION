using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PromoteReferenceScopeMetadataColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ActiveInReportCitations",
                table: "AcademicSources",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "CitationKey",
                table: "AcademicSources",
                type: "TEXT",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "GroundsResearchDesign",
                table: "AcademicSources",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "RelevanceStatus",
                table: "AcademicSources",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_AcademicSources_WorkspaceId_LifecycleStatus_GroundsResearchDesign_ActiveInReportCitations",
                table: "AcademicSources",
                columns: new[] { "WorkspaceId", "LifecycleStatus", "GroundsResearchDesign", "ActiveInReportCitations" });

            // Backfill legacy __ref: system tags into first-class columns without data loss
            migrationBuilder.Sql("""
                UPDATE AcademicSources
                SET CitationKey = SUBSTR(
                    (SELECT t.Name FROM SourceTags t WHERE t.AcademicSourceId = AcademicSources.Id AND LOWER(t.NormalizedName) LIKE '__ref:key=%' LIMIT 1),
                    11)
                WHERE EXISTS (SELECT 1 FROM SourceTags t WHERE t.AcademicSourceId = AcademicSources.Id AND LOWER(t.NormalizedName) LIKE '__ref:key=%');

                UPDATE AcademicSources
                SET GroundsResearchDesign = 0
                WHERE EXISTS (SELECT 1 FROM SourceTags t WHERE t.AcademicSourceId = AcademicSources.Id AND LOWER(t.NormalizedName) = '__ref:design=0');

                UPDATE AcademicSources
                SET ActiveInReportCitations = 0
                WHERE EXISTS (SELECT 1 FROM SourceTags t WHERE t.AcademicSourceId = AcademicSources.Id AND LOWER(t.NormalizedName) = '__ref:report=0');

                UPDATE AcademicSources
                SET RelevanceStatus = CASE
                    WHEN EXISTS (SELECT 1 FROM SourceTags t WHERE t.AcademicSourceId = AcademicSources.Id AND LOWER(t.NormalizedName) = '__ref:rel=relevant') THEN 1
                    WHEN EXISTS (SELECT 1 FROM SourceTags t WHERE t.AcademicSourceId = AcademicSources.Id AND LOWER(t.NormalizedName) = '__ref:rel=partiallyrelevant') THEN 2
                    WHEN EXISTS (SELECT 1 FROM SourceTags t WHERE t.AcademicSourceId = AcademicSources.Id AND LOWER(t.NormalizedName) = '__ref:rel=irrelevant') THEN 3
                    ELSE RelevanceStatus
                END
                WHERE EXISTS (SELECT 1 FROM SourceTags t WHERE t.AcademicSourceId = AcademicSources.Id AND LOWER(t.NormalizedName) LIKE '__ref:rel=%');

                DELETE FROM SourceTags WHERE LOWER(NormalizedName) LIKE '__ref:%';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AcademicSources_WorkspaceId_LifecycleStatus_GroundsResearchDesign_ActiveInReportCitations",
                table: "AcademicSources");

            migrationBuilder.DropColumn(
                name: "ActiveInReportCitations",
                table: "AcademicSources");

            migrationBuilder.DropColumn(
                name: "CitationKey",
                table: "AcademicSources");

            migrationBuilder.DropColumn(
                name: "GroundsResearchDesign",
                table: "AcademicSources");

            migrationBuilder.DropColumn(
                name: "RelevanceStatus",
                table: "AcademicSources");
        }
    }
}
