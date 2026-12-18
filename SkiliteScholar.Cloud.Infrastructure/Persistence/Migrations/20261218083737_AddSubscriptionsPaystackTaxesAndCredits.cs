using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkiliteScholar.Cloud.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSubscriptionsPaystackTaxesAndCredits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CreditLedgerEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudAccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Bucket = table.Column<int>(type: "INTEGER", nullable: false),
                    EntryType = table.Column<int>(type: "INTEGER", nullable: false),
                    DeltaCredits = table.Column<int>(type: "INTEGER", nullable: false),
                    ReferenceKey = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 400, nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CreditLedgerEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CreditLedgerEntries_CloudAccounts_CloudAccountId",
                        column: x => x.CloudAccountId,
                        principalTable: "CloudAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CreditPackageDefinitions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    PackageCode = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    Currency = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                    BasePricePesewas = table.Column<long>(type: "INTEGER", nullable: false),
                    CreditAmount = table.Column<int>(type: "INTEGER", nullable: false),
                    ExpirationDays = table.Column<int>(type: "INTEGER", nullable: true),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CreditPackageDefinitions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceSnapshots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    InvoiceNumber = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    CloudAccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PaymentTransactionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CustomerEmail = table.Column<string>(type: "TEXT", nullable: false),
                    CustomerName = table.Column<string>(type: "TEXT", nullable: true),
                    ItemDescription = table.Column<string>(type: "TEXT", nullable: false),
                    Currency = table.Column<string>(type: "TEXT", nullable: false),
                    BasePricePesewas = table.Column<long>(type: "INTEGER", nullable: false),
                    TotalTaxPesewas = table.Column<long>(type: "INTEGER", nullable: false),
                    TotalPayablePesewas = table.Column<long>(type: "INTEGER", nullable: false),
                    TaxLinesJson = table.Column<string>(type: "TEXT", nullable: false),
                    PaymentReference = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    PaidUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    BillingPeriodStartUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    BillingPeriodEndUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ReceiptDisclaimer = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceSnapshots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvoiceSnapshots_CloudAccounts_CloudAccountId",
                        column: x => x.CloudAccountId,
                        principalTable: "CloudAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ModelCreditRates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ModelId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    OperationType = table.Column<int>(type: "INTEGER", nullable: false),
                    CreditsPer1KInputTokens = table.Column<decimal>(type: "TEXT", precision: 10, scale: 4, nullable: false),
                    CreditsPer1KOutputTokens = table.Column<decimal>(type: "TEXT", precision: 10, scale: 4, nullable: false),
                    MinimumCreditsPerRequest = table.Column<int>(type: "INTEGER", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModelCreditRates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PaymentTransactions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudAccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Purpose = table.Column<int>(type: "INTEGER", nullable: false),
                    TargetPlanDefinitionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    TargetCreditPackageId = table.Column<Guid>(type: "TEXT", nullable: true),
                    TargetBillingCycle = table.Column<int>(type: "INTEGER", nullable: true),
                    BillingEmail = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Currency = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                    BaseAmountPesewas = table.Column<long>(type: "INTEGER", nullable: false),
                    TaxAmountPesewas = table.Column<long>(type: "INTEGER", nullable: false),
                    TotalAmountPesewas = table.Column<long>(type: "INTEGER", nullable: false),
                    TaxBreakdownJson = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    EnvironmentMode = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    GatewayAuthorizationUrl = table.Column<string>(type: "TEXT", nullable: true),
                    GatewayTransactionId = table.Column<string>(type: "TEXT", nullable: true),
                    FulfilledUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    FailureReason = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentTransactions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PaymentTransactions_CloudAccounts_CloudAccountId",
                        column: x => x.CloudAccountId,
                        principalTable: "CloudAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PaymentWebhookEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Provider = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    EventId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    EventType = table.Column<string>(type: "TEXT", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    PayloadHash = table.Column<string>(type: "TEXT", nullable: false),
                    Outcome = table.Column<string>(type: "TEXT", nullable: false),
                    ProcessedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentWebhookEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SubscriptionPlanDefinitions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    PlanCode = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    Tier = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    Currency = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                    MonthlyBasePricePesewas = table.Column<long>(type: "INTEGER", nullable: false),
                    AnnualBasePricePesewas = table.Column<long>(type: "INTEGER", nullable: true),
                    MonthlyCreditAllowance = table.Column<int>(type: "INTEGER", nullable: false),
                    AllowedModelsCsv = table.Column<string>(type: "TEXT", nullable: false),
                    DailyRequestLimit = table.Column<int>(type: "INTEGER", nullable: false),
                    MaxTokensPerRequest = table.Column<int>(type: "INTEGER", nullable: false),
                    FutureCloudStorageGb = table.Column<int>(type: "INTEGER", nullable: false),
                    PrioritySupport = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    EffectiveFromUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SubscriptionPlanDefinitions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TaxRuleDefinitions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Code = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    RatePercent = table.Column<decimal>(type: "TEXT", precision: 8, scale: 4, nullable: false),
                    FixedServiceChargePesewas = table.Column<long>(type: "INTEGER", nullable: false),
                    IsGovernmentTax = table.Column<bool>(type: "INTEGER", nullable: false),
                    PricingMode = table.Column<int>(type: "INTEGER", nullable: false),
                    EffectiveFromUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EffectiveToUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    DisplayOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TaxRuleDefinitions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AccountSubscriptions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CloudAccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PlanDefinitionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PlanTier = table.Column<int>(type: "INTEGER", nullable: false),
                    BillingCycle = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    CurrentPeriodStartUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CurrentPeriodEndUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    GracePeriodEndsUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    FutureStorageGraceEndsUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ScheduledPlanDefinitionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CancelAtPeriodEnd = table.Column<bool>(type: "INTEGER", nullable: false),
                    CancelledUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountSubscriptions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AccountSubscriptions_CloudAccounts_CloudAccountId",
                        column: x => x.CloudAccountId,
                        principalTable: "CloudAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AccountSubscriptions_SubscriptionPlanDefinitions_PlanDefinitionId",
                        column: x => x.PlanDefinitionId,
                        principalTable: "SubscriptionPlanDefinitions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AccountSubscriptions_CloudAccountId",
                table: "AccountSubscriptions",
                column: "CloudAccountId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AccountSubscriptions_PlanDefinitionId",
                table: "AccountSubscriptions",
                column: "PlanDefinitionId");

            migrationBuilder.CreateIndex(
                name: "IX_CreditLedgerEntries_CloudAccountId_CreatedUtc",
                table: "CreditLedgerEntries",
                columns: new[] { "CloudAccountId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CreditLedgerEntries_CloudAccountId_EntryType_ReferenceKey",
                table: "CreditLedgerEntries",
                columns: new[] { "CloudAccountId", "EntryType", "ReferenceKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CreditPackageDefinitions_PackageCode",
                table: "CreditPackageDefinitions",
                column: "PackageCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceSnapshots_CloudAccountId",
                table: "InvoiceSnapshots",
                column: "CloudAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceSnapshots_InvoiceNumber",
                table: "InvoiceSnapshots",
                column: "InvoiceNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceSnapshots_PaymentTransactionId",
                table: "InvoiceSnapshots",
                column: "PaymentTransactionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ModelCreditRates_ModelId_OperationType",
                table: "ModelCreditRates",
                columns: new[] { "ModelId", "OperationType" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentTransactions_CloudAccountId_CreatedUtc",
                table: "PaymentTransactions",
                columns: new[] { "CloudAccountId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentTransactions_Reference",
                table: "PaymentTransactions",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentWebhookEvents_Provider_EventId",
                table: "PaymentWebhookEvents",
                columns: new[] { "Provider", "EventId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SubscriptionPlanDefinitions_PlanCode_Version",
                table: "SubscriptionPlanDefinitions",
                columns: new[] { "PlanCode", "Version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AccountSubscriptions");

            migrationBuilder.DropTable(
                name: "CreditLedgerEntries");

            migrationBuilder.DropTable(
                name: "CreditPackageDefinitions");

            migrationBuilder.DropTable(
                name: "InvoiceSnapshots");

            migrationBuilder.DropTable(
                name: "ModelCreditRates");

            migrationBuilder.DropTable(
                name: "PaymentTransactions");

            migrationBuilder.DropTable(
                name: "PaymentWebhookEvents");

            migrationBuilder.DropTable(
                name: "TaxRuleDefinitions");

            migrationBuilder.DropTable(
                name: "SubscriptionPlanDefinitions");
        }
    }
}
