using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FleetLedger.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddFuelLitresToExpense : Migration
    {
        private static readonly string[] columns = ["PaymentId", "DailyRemittanceId"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_driver_payment_names_NormalizedName",
                table: "driver_payment_names");

            migrationBuilder.DropIndex(
                name: "IX_bank_transactions_ExternalTransactionReference",
                table: "bank_transactions");

            migrationBuilder.AddColumn<string>(
                name: "ReversalReason",
                table: "payment_allocations",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "ReversedAt",
                table: "payment_allocations",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReversedBy",
                table: "payment_allocations",
                type: "varchar(50)",
                maxLength: 50,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "payment_allocations",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "CompletedDate",
                table: "maintenance_records",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ExpenseId",
                table: "maintenance_records",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InvoiceNumber",
                table: "maintenance_records",
                type: "varchar(50)",
                maxLength: 50,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "maintenance_records",
                type: "varchar(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "TechnicianNotes",
                table: "maintenance_records",
                type: "varchar(500)",
                maxLength: 500,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<decimal>(
                name: "FuelLitres",
                table: "expenses",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OdometerReading",
                table: "expenses",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PricePerLitre",
                table: "expenses",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "expenses",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "VoidReason",
                table: "expenses",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "VoidedAt",
                table: "expenses",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VoidedBy",
                table: "expenses",
                type: "varchar(50)",
                maxLength: 50,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "DayStatus",
                table: "daily_remittances",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<decimal>(
                name: "OriginalTarget",
                table: "daily_remittances",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "AutomatedResolutionStatus",
                table: "bank_transactions",
                type: "varchar(30)",
                maxLength: 30,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "Direction",
                table: "bank_transactions",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "FinalResolutionStatus",
                table: "bank_transactions",
                type: "varchar(30)",
                maxLength: 30,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "IsReversal",
                table: "bank_transactions",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ManualCorrectionReason",
                table: "bank_transactions",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "NormalizedDepositorName",
                table: "bank_transactions",
                type: "varchar(150)",
                maxLength: 150,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "OriginalDepositorName",
                table: "bank_transactions",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "OverriddenAt",
                table: "bank_transactions",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OverriddenBy",
                table: "bank_transactions",
                type: "varchar(50)",
                maxLength: 50,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "PaymentId",
                table: "bank_transactions",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RawNarration",
                table: "bank_transactions",
                type: "varchar(500)",
                maxLength: 500,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "RelatedTransactionId",
                table: "bank_transactions",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReversalReason",
                table: "bank_transactions",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ReviewReason",
                table: "bank_transactions",
                type: "varchar(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ReviewReasonExplanation",
                table: "bank_transactions",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "SourceType",
                table: "bank_transactions",
                type: "varchar(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "TransactionFingerprint",
                table: "bank_transactions",
                type: "varchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "daily_remittance_adjustments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    DailyRemittanceId = table.Column<int>(type: "int", nullable: false),
                    AmountAdjustment = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Reason = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AdjustedBy = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AdjustedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_daily_remittance_adjustments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_daily_remittance_adjustments_daily_remittances_DailyRemittan~",
                        column: x => x.DailyRemittanceId,
                        principalTable: "daily_remittances",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_payment_allocations_PaymentId_DailyRemittanceId",
                table: "payment_allocations",
                columns: columns);

            migrationBuilder.CreateIndex(
                name: "IX_maintenance_records_ExpenseId",
                table: "maintenance_records",
                column: "ExpenseId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_driver_payment_names_NormalizedName",
                table: "driver_payment_names",
                column: "NormalizedName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_bank_transactions_BankName_ExternalTransactionReference",
                table: "bank_transactions",
                columns: ["BankName", "ExternalTransactionReference"]);

            migrationBuilder.CreateIndex(
                name: "IX_bank_transactions_RelatedTransactionId",
                table: "bank_transactions",
                column: "RelatedTransactionId");

            migrationBuilder.CreateIndex(
                name: "IX_bank_transactions_TransactionFingerprint",
                table: "bank_transactions",
                column: "TransactionFingerprint");

            migrationBuilder.CreateIndex(
                name: "IX_daily_remittance_adjustments_DailyRemittanceId",
                table: "daily_remittance_adjustments",
                column: "DailyRemittanceId");

            migrationBuilder.AddForeignKey(
                name: "FK_bank_transactions_bank_transactions_RelatedTransactionId",
                table: "bank_transactions",
                column: "RelatedTransactionId",
                principalTable: "bank_transactions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_maintenance_records_expenses_ExpenseId",
                table: "maintenance_records",
                column: "ExpenseId",
                principalTable: "expenses",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_bank_transactions_bank_transactions_RelatedTransactionId",
                table: "bank_transactions");

            migrationBuilder.DropForeignKey(
                name: "FK_maintenance_records_expenses_ExpenseId",
                table: "maintenance_records");

            migrationBuilder.DropTable(
                name: "daily_remittance_adjustments");

            migrationBuilder.DropIndex(
                name: "IX_payment_allocations_PaymentId_DailyRemittanceId",
                table: "payment_allocations");

            migrationBuilder.DropIndex(
                name: "IX_maintenance_records_ExpenseId",
                table: "maintenance_records");

            migrationBuilder.DropIndex(
                name: "IX_driver_payment_names_NormalizedName",
                table: "driver_payment_names");

            migrationBuilder.DropIndex(
                name: "IX_bank_transactions_BankName_ExternalTransactionReference",
                table: "bank_transactions");

            migrationBuilder.DropIndex(
                name: "IX_bank_transactions_RelatedTransactionId",
                table: "bank_transactions");

            migrationBuilder.DropIndex(
                name: "IX_bank_transactions_TransactionFingerprint",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "ReversalReason",
                table: "payment_allocations");

            migrationBuilder.DropColumn(
                name: "ReversedAt",
                table: "payment_allocations");

            migrationBuilder.DropColumn(
                name: "ReversedBy",
                table: "payment_allocations");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "payment_allocations");

            migrationBuilder.DropColumn(
                name: "CompletedDate",
                table: "maintenance_records");

            migrationBuilder.DropColumn(
                name: "ExpenseId",
                table: "maintenance_records");

            migrationBuilder.DropColumn(
                name: "InvoiceNumber",
                table: "maintenance_records");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "maintenance_records");

            migrationBuilder.DropColumn(
                name: "TechnicianNotes",
                table: "maintenance_records");

            migrationBuilder.DropColumn(
                name: "FuelLitres",
                table: "expenses");

            migrationBuilder.DropColumn(
                name: "OdometerReading",
                table: "expenses");

            migrationBuilder.DropColumn(
                name: "PricePerLitre",
                table: "expenses");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "expenses");

            migrationBuilder.DropColumn(
                name: "VoidReason",
                table: "expenses");

            migrationBuilder.DropColumn(
                name: "VoidedAt",
                table: "expenses");

            migrationBuilder.DropColumn(
                name: "VoidedBy",
                table: "expenses");

            migrationBuilder.DropColumn(
                name: "DayStatus",
                table: "daily_remittances");

            migrationBuilder.DropColumn(
                name: "OriginalTarget",
                table: "daily_remittances");

            migrationBuilder.DropColumn(
                name: "AutomatedResolutionStatus",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "Direction",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "FinalResolutionStatus",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "IsReversal",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "ManualCorrectionReason",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "NormalizedDepositorName",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "OriginalDepositorName",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "OverriddenAt",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "OverriddenBy",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "PaymentId",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "RawNarration",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "RelatedTransactionId",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "ReversalReason",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "ReviewReason",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "ReviewReasonExplanation",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "SourceType",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "TransactionFingerprint",
                table: "bank_transactions");

            migrationBuilder.CreateIndex(
                name: "IX_driver_payment_names_NormalizedName",
                table: "driver_payment_names",
                column: "NormalizedName");

            migrationBuilder.CreateIndex(
                name: "IX_bank_transactions_ExternalTransactionReference",
                table: "bank_transactions",
                column: "ExternalTransactionReference",
                unique: true);
        }
    }
}
