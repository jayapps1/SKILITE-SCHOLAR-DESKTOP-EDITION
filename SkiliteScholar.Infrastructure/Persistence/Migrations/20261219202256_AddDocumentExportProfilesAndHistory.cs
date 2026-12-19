using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDocumentExportProfilesAndHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DocumentExportHistoryRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchDocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DocumentRevision = table.Column<int>(type: "INTEGER", nullable: false),
                    CompilationSnapshotId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Format = table.Column<int>(type: "INTEGER", nullable: false),
                    Scope = table.Column<int>(type: "INTEGER", nullable: false),
                    ScopeDescription = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    CitationStyle = table.Column<int>(type: "INTEGER", nullable: false),
                    CitationPolicy = table.Column<int>(type: "INTEGER", nullable: false),
                    FilePath = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    FileName = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    FileSizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    PageCount = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    WarningCount = table.Column<int>(type: "INTEGER", nullable: false),
                    ErrorMessage = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentExportHistoryRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentExportHistoryRecords_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DocumentExportProfiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    InstitutionName = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    InstitutionLogoRelativePath = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Faculty = table.Column<string>(type: "TEXT", maxLength: 250, nullable: false),
                    Department = table.Column<string>(type: "TEXT", maxLength: 250, nullable: false),
                    Programme = table.Column<string>(type: "TEXT", maxLength: 250, nullable: false),
                    ResearchTitle = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    StudentName = table.Column<string>(type: "TEXT", maxLength: 250, nullable: false),
                    IndexNumber = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    SupervisorName = table.Column<string>(type: "TEXT", maxLength: 250, nullable: false),
                    AcademicYear = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    Qualification = table.Column<string>(type: "TEXT", maxLength: 250, nullable: false),
                    SubmissionDate = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    PaperSize = table.Column<int>(type: "INTEGER", nullable: false),
                    Orientation = table.Column<int>(type: "INTEGER", nullable: false),
                    MarginTopInches = table.Column<double>(type: "REAL", nullable: false),
                    MarginBottomInches = table.Column<double>(type: "REAL", nullable: false),
                    MarginLeftInches = table.Column<double>(type: "REAL", nullable: false),
                    MarginRightInches = table.Column<double>(type: "REAL", nullable: false),
                    FontFamily = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    BodyFontSizePt = table.Column<double>(type: "REAL", nullable: false),
                    LineSpacing = table.Column<double>(type: "REAL", nullable: false),
                    ParagraphSpacingAfterPt = table.Column<double>(type: "REAL", nullable: false),
                    FirstLineIndentInches = table.Column<double>(type: "REAL", nullable: false),
                    HeadingDepthForToc = table.Column<int>(type: "INTEGER", nullable: false),
                    FormattingSource = table.Column<int>(type: "INTEGER", nullable: false),
                    PresetName = table.Column<string>(type: "TEXT", maxLength: 150, nullable: false),
                    PreliminaryStartPage = table.Column<int>(type: "INTEGER", nullable: false),
                    MainStartPage = table.Column<int>(type: "INTEGER", nullable: false),
                    HeaderText = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    FooterText = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    ShowPageBorder = table.Column<bool>(type: "INTEGER", nullable: false),
                    ChapterPageBreaks = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeCoverPage = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeTitlePage = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeDeclaration = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeCertification = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeDedication = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeAcknowledgements = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeAbstract = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeTableOfContents = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeListOfFigures = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeListOfTables = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeListOfAbbreviations = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeReferences = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeAppendices = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeDraftWatermark = table.Column<bool>(type: "INTEGER", nullable: false),
                    DeclarationText = table.Column<string>(type: "TEXT", nullable: false),
                    CertificationText = table.Column<string>(type: "TEXT", nullable: false),
                    DedicationText = table.Column<string>(type: "TEXT", nullable: false),
                    AcknowledgementsText = table.Column<string>(type: "TEXT", nullable: false),
                    AbstractText = table.Column<string>(type: "TEXT", nullable: false),
                    AbbreviationsJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentExportProfiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentExportProfiles_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentExportHistoryRecords_WorkspaceId_CreatedUtc",
                table: "DocumentExportHistoryRecords",
                columns: new[] { "WorkspaceId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentExportProfiles_WorkspaceId",
                table: "DocumentExportProfiles",
                column: "WorkspaceId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DocumentExportHistoryRecords");

            migrationBuilder.DropTable(
                name: "DocumentExportProfiles");
        }
    }
}
