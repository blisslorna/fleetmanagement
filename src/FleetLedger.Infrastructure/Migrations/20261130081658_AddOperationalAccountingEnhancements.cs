using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FleetLedger.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOperationalAccountingEnhancements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "InsuranceExpiry",
                table: "vehicles",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InsuranceProvider",
                table: "vehicles",
                type: "varchar(120)",
                maxLength: 120,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateOnly>(
                name: "NtsaInspectionExpiry",
                table: "vehicles",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PolicyNumber",
                table: "vehicles",
                type: "varchar(80)",
                maxLength: 80,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateOnly>(
                name: "PsvLicenseExpiry",
                table: "vehicles",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "SpeedGovernorExpiry",
                table: "vehicles",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "AutoDeductLoanAmount",
                table: "drivers",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "AutoDeductSavingsAmount",
                table: "drivers",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ExternalAccountBalance",
                table: "bank_transactions",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "TransactionFee",
                table: "bank_transactions",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "daily_digest_logs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    DigestDate = table.Column<DateOnly>(type: "date", nullable: false),
                    SentAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Channel = table.Column<string>(type: "varchar(80)", maxLength: 80, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SummaryJson = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_daily_digest_logs", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_daily_digest_logs_DigestDate",
                table: "daily_digest_logs",
                column: "DigestDate",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "daily_digest_logs");

            migrationBuilder.DropColumn(
                name: "InsuranceExpiry",
                table: "vehicles");

            migrationBuilder.DropColumn(
                name: "InsuranceProvider",
                table: "vehicles");

            migrationBuilder.DropColumn(
                name: "NtsaInspectionExpiry",
                table: "vehicles");

            migrationBuilder.DropColumn(
                name: "PolicyNumber",
                table: "vehicles");

            migrationBuilder.DropColumn(
                name: "PsvLicenseExpiry",
                table: "vehicles");

            migrationBuilder.DropColumn(
                name: "SpeedGovernorExpiry",
                table: "vehicles");

            migrationBuilder.DropColumn(
                name: "AutoDeductLoanAmount",
                table: "drivers");

            migrationBuilder.DropColumn(
                name: "AutoDeductSavingsAmount",
                table: "drivers");

            migrationBuilder.DropColumn(
                name: "ExternalAccountBalance",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "TransactionFee",
                table: "bank_transactions");
        }
    }
}
