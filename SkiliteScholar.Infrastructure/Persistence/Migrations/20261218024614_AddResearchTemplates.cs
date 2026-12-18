using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddResearchTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ResearchTemplates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 150, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    Origin = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    OriginalFileName = table.Column<string>(type: "TEXT", maxLength: 260, nullable: true),
                    StoredFileName = table.Column<string>(type: "TEXT", maxLength: 160, nullable: true),
                    FileContentHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    ImportWarningsSummary = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    ConcurrencyVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ActivatedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    FmtFontFamily = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    FmtBodyFontSizePt = table.Column<double>(type: "REAL", nullable: false),
                    FmtHeading1FontSizePt = table.Column<double>(type: "REAL", nullable: false),
                    FmtHeading2FontSizePt = table.Column<double>(type: "REAL", nullable: false),
                    FmtHeading3FontSizePt = table.Column<double>(type: "REAL", nullable: false),
                    FmtLineSpacing = table.Column<double>(type: "REAL", nullable: false),
                    FmtParagraphSpacingAfterPt = table.Column<double>(type: "REAL", nullable: false),
                    FmtTextAlignment = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    FmtPageSize = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    FmtPageOrientation = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    FmtMarginTopCm = table.Column<double>(type: "REAL", nullable: false),
                    FmtMarginBottomCm = table.Column<double>(type: "REAL", nullable: false),
                    FmtMarginLeftCm = table.Column<double>(type: "REAL", nullable: false),
                    FmtMarginRightCm = table.Column<double>(type: "REAL", nullable: false),
                    FmtEnableChapterNumbering = table.Column<bool>(type: "INTEGER", nullable: false),
                    FmtEnableSectionNumbering = table.Column<bool>(type: "INTEGER", nullable: false),
                    FmtCitationStyle = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    FmtNumberFiguresByChapter = table.Column<bool>(type: "INTEGER", nullable: false),
                    FmtNumberTablesByChapter = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchTemplates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchTemplates_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ResearchTemplateSections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchTemplateId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ParentSectionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Classification = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    DisplayOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    NestingLevel = table.Column<int>(type: "INTEGER", nullable: false),
                    IsOptional = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsNumbered = table.Column<bool>(type: "INTEGER", nullable: false),
                    CustomNumberingPrefix = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    GuidePurpose = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    GuideDescription = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    GuideRequiredTopics = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    GuideIncludeInfo = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    GuideAvoidInfo = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    GuideTargetWords = table.Column<int>(type: "INTEGER", nullable: true),
                    GuideMinWords = table.Column<int>(type: "INTEGER", nullable: true),
                    GuideMaxWords = table.Column<int>(type: "INTEGER", nullable: true),
                    GuideWritingStyleOverride = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    GuideDepthOverride = table.Column<string>(type: "TEXT", maxLength: 24, nullable: true),
                    GuideRequireCitations = table.Column<bool>(type: "INTEGER", nullable: false),
                    GuideRequireAcademicSources = table.Column<bool>(type: "INTEGER", nullable: false),
                    GuideRequireProjectEvidence = table.Column<bool>(type: "INTEGER", nullable: false),
                    GuideIncludeStarterContext = table.Column<bool>(type: "INTEGER", nullable: false),
                    GuideDiagramExpectations = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    GuideAdditionalInstructions = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    GuideLinkedObjectiveIds = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    GuideLinkedQuestionIds = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ResearchTemplateSections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ResearchTemplateSections_ResearchTemplates_ResearchTemplateId",
                        column: x => x.ResearchTemplateId,
                        principalTable: "ResearchTemplates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TemplateRevisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ResearchTemplateId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RevisionNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    Summary = table.Column<string>(type: "TEXT", maxLength: 400, nullable: false),
                    SectionCount = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TemplateRevisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TemplateRevisions_ResearchTemplates_ResearchTemplateId",
                        column: x => x.ResearchTemplateId,
                        principalTable: "ResearchTemplates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SectionCustomFields",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    TemplateSectionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 400, nullable: true),
                    FieldType = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    SerializedValue = table.Column<string>(type: "TEXT", maxLength: 8000, nullable: true),
                    DefaultValue = table.Column<string>(type: "TEXT", maxLength: 8000, nullable: true),
                    IsRequired = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeInAiContext = table.Column<bool>(type: "INTEGER", nullable: false),
                    DisplayOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    MappedStarterFieldId = table.Column<Guid>(type: "TEXT", nullable: true),
                    MappedStarterPropertyName = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    OverrideMappedValue = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SectionCustomFields", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SectionCustomFields_ResearchTemplateSections_TemplateSectionId",
                        column: x => x.TemplateSectionId,
                        principalTable: "ResearchTemplateSections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SectionCustomFieldOptions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    SectionCustomFieldId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Label = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    DisplayOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SectionCustomFieldOptions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SectionCustomFieldOptions_SectionCustomFields_SectionCustomFieldId",
                        column: x => x.SectionCustomFieldId,
                        principalTable: "SectionCustomFields",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ResearchTemplates_WorkspaceId_Status",
                table: "ResearchTemplates",
                columns: new[] { "WorkspaceId", "Status" });

            migrationBuilder.CreateIndex(
                name: "UX_ResearchTemplates_OneActivePerWorkspace",
                table: "ResearchTemplates",
                column: "WorkspaceId",
                unique: true,
                filter: "\"Status\" = 'Active'");

            migrationBuilder.CreateIndex(
                name: "IX_ResearchTemplateSections_ResearchTemplateId_ParentSectionId_DisplayOrder",
                table: "ResearchTemplateSections",
                columns: new[] { "ResearchTemplateId", "ParentSectionId", "DisplayOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_SectionCustomFieldOptions_SectionCustomFieldId_DisplayOrder",
                table: "SectionCustomFieldOptions",
                columns: new[] { "SectionCustomFieldId", "DisplayOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_SectionCustomFields_TemplateSectionId_DisplayOrder",
                table: "SectionCustomFields",
                columns: new[] { "TemplateSectionId", "DisplayOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_SectionCustomFields_TemplateSectionId_NormalizedName",
                table: "SectionCustomFields",
                columns: new[] { "TemplateSectionId", "NormalizedName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TemplateRevisions_ResearchTemplateId_RevisionNumber",
                table: "TemplateRevisions",
                columns: new[] { "ResearchTemplateId", "RevisionNumber" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SectionCustomFieldOptions");

            migrationBuilder.DropTable(
                name: "TemplateRevisions");

            migrationBuilder.DropTable(
                name: "SectionCustomFields");

            migrationBuilder.DropTable(
                name: "ResearchTemplateSections");

            migrationBuilder.DropTable(
                name: "ResearchTemplates");
        }
    }
}
