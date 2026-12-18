using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Cloud.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAnnualBillingAndCreditSchedules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CreditPeriodsAllocatedInTerm",
                table: "AccountSubscriptions",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "CurrentCreditPeriodEndUtc",
                table: "AccountSubscriptions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CurrentCreditPeriodStartUtc",
                table: "AccountSubscriptions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NextCreditResetUtc",
                table: "AccountSubscriptions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ScheduledBillingCycle",
                table: "AccountSubscriptions",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CreditPeriodsAllocatedInTerm",
                table: "AccountSubscriptions");

            migrationBuilder.DropColumn(
                name: "CurrentCreditPeriodEndUtc",
                table: "AccountSubscriptions");

            migrationBuilder.DropColumn(
                name: "CurrentCreditPeriodStartUtc",
                table: "AccountSubscriptions");

            migrationBuilder.DropColumn(
                name: "NextCreditResetUtc",
                table: "AccountSubscriptions");

            migrationBuilder.DropColumn(
                name: "ScheduledBillingCycle",
                table: "AccountSubscriptions");
        }
    }
}
