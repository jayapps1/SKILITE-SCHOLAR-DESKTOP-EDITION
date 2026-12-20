using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExpandResearchStarterStructuredFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BackgroundOfStudy",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DataCollectionMethods",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Delimitations",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 2500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FunctionalRequirementsSummary",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 3000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImplementationEvaluationNotes",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 3000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImplementationStatus",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "Proposed");

            migrationBuilder.AddColumn<string>(
                name: "NonFunctionalRequirementsSummary",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 3000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PreferredCitationStyle",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProjectAcademicLevel",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProjectDepartment",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 240,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProjectInstitution",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 240,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProjectProgramme",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 240,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResearchMethodology",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 2500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SoftwareDevelopmentMethodology",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 1500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StudyArea",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 600,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SystemArchitecture",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 2500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetPopulation",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 600,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TechnologyStack",
                table: "ResearchStarters",
                type: "TEXT",
                maxLength: 1500,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TargetTemplateSectionId",
                table: "ResearchCustomFields",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BackgroundOfStudy",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "DataCollectionMethods",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "Delimitations",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "FunctionalRequirementsSummary",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "ImplementationEvaluationNotes",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "ImplementationStatus",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "NonFunctionalRequirementsSummary",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "PreferredCitationStyle",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "ProjectAcademicLevel",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "ProjectDepartment",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "ProjectInstitution",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "ProjectProgramme",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "ResearchMethodology",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "SoftwareDevelopmentMethodology",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "StudyArea",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "SystemArchitecture",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "TargetPopulation",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "TechnologyStack",
                table: "ResearchStarters");

            migrationBuilder.DropColumn(
                name: "TargetTemplateSectionId",
                table: "ResearchCustomFields");
        }
    }
}
