using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FleetLedger.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBankRefAutoMatchAndWorkspace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "StatementImportId",
                table: "monthly_bank_reconciliations",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BankAccountId",
                table: "maintenance_records",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BankReference",
                table: "maintenance_records",
                type: "varchar(120)",
                maxLength: 120,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "LinkedBankStatementLineId",
                table: "maintenance_records",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NormalizedBankReference",
                table: "maintenance_records",
                type: "varchar(120)",
                maxLength: 120,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "BankAccountId",
                table: "expenses",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BankReference",
                table: "expenses",
                type: "varchar(120)",
                maxLength: 120,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "LinkedBankStatementLineId",
                table: "expenses",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NormalizedBankReference",
                table: "expenses",
                type: "varchar(120)",
                maxLength: 120,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ExclusionReason",
                table: "bank_statement_lines",
                type: "varchar(500)",
                maxLength: 500,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "HintCategory",
                table: "bank_statement_lines",
                type: "varchar(40)",
                maxLength: 40,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "HintVehicleReg",
                table: "bank_statement_lines",
                type: "varchar(32)",
                maxLength: 32,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "IsAdjustment",
                table: "bank_statement_lines",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "LinkedJournalEntryId",
                table: "bank_statement_lines",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LinkedMaintenanceRecordId",
                table: "bank_statement_lines",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MatchWarning",
                table: "bank_statement_lines",
                type: "varchar(500)",
                maxLength: 500,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "NormalizedReference",
                table: "bank_statement_lines",
                type: "varchar(120)",
                maxLength: 120,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "TransactionType",
                table: "bank_statement_lines",
                type: "varchar(120)",
                maxLength: 120,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "FinalizedAtUtc",
                table: "bank_statement_imports",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FinalizedByUserId",
                table: "bank_statement_imports",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "FinalizedByUserName",
                table: "bank_statement_imports",
                type: "varchar(120)",
                maxLength: 120,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "LastSavedAtUtc",
                table: "bank_statement_imports",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StatementMonth",
                table: "bank_statement_imports",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StatementYear",
                table: "bank_statement_imports",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "bank_statement_imports",
                type: "varchar(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_maintenance_records_LinkedBankStatementLineId",
                table: "maintenance_records",
                column: "LinkedBankStatementLineId");

            migrationBuilder.CreateIndex(
                name: "IX_maintenance_records_NormalizedBankReference",
                table: "maintenance_records",
                column: "NormalizedBankReference");

            migrationBuilder.CreateIndex(
                name: "IX_expenses_LinkedBankStatementLineId",
                table: "expenses",
                column: "LinkedBankStatementLineId");

            migrationBuilder.CreateIndex(
                name: "IX_expenses_NormalizedBankReference",
                table: "expenses",
                column: "NormalizedBankReference");

            migrationBuilder.CreateIndex(
                name: "IX_bank_statement_lines_BankAccountId_NormalizedReference",
                table: "bank_statement_lines",
                columns: new[] { "BankAccountId", "NormalizedReference" });

            migrationBuilder.CreateIndex(
                name: "IX_bank_statement_lines_LinkedJournalEntryId",
                table: "bank_statement_lines",
                column: "LinkedJournalEntryId");

            migrationBuilder.CreateIndex(
                name: "IX_bank_statement_lines_LinkedMaintenanceRecordId",
                table: "bank_statement_lines",
                column: "LinkedMaintenanceRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_bank_statement_imports_BankAccountId_StatementYear_Statement~",
                table: "bank_statement_imports",
                columns: new[] { "BankAccountId", "StatementYear", "StatementMonth" });

            migrationBuilder.AddForeignKey(
                name: "FK_bank_statement_lines_journal_entries_LinkedJournalEntryId",
                table: "bank_statement_lines",
                column: "LinkedJournalEntryId",
                principalTable: "journal_entries",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_bank_statement_lines_maintenance_records_LinkedMaintenanceRe~",
                table: "bank_statement_lines",
                column: "LinkedMaintenanceRecordId",
                principalTable: "maintenance_records",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_bank_statement_lines_journal_entries_LinkedJournalEntryId",
                table: "bank_statement_lines");

            migrationBuilder.DropForeignKey(
                name: "FK_bank_statement_lines_maintenance_records_LinkedMaintenanceRe~",
                table: "bank_statement_lines");

            migrationBuilder.DropIndex(
                name: "IX_maintenance_records_LinkedBankStatementLineId",
                table: "maintenance_records");

            migrationBuilder.DropIndex(
                name: "IX_maintenance_records_NormalizedBankReference",
                table: "maintenance_records");

            migrationBuilder.DropIndex(
                name: "IX_expenses_LinkedBankStatementLineId",
                table: "expenses");

            migrationBuilder.DropIndex(
                name: "IX_expenses_NormalizedBankReference",
                table: "expenses");

            migrationBuilder.DropIndex(
                name: "IX_bank_statement_lines_BankAccountId_NormalizedReference",
                table: "bank_statement_lines");

            migrationBuilder.DropIndex(
                name: "IX_bank_statement_lines_LinkedJournalEntryId",
                table: "bank_statement_lines");

            migrationBuilder.DropIndex(
                name: "IX_bank_statement_lines_LinkedMaintenanceRecordId",
                table: "bank_statement_lines");

            migrationBuilder.DropIndex(
                name: "IX_bank_statement_imports_BankAccountId_StatementYear_Statement~",
                table: "bank_statement_imports");

            migrationBuilder.DropColumn(
                name: "StatementImportId",
                table: "monthly_bank_reconciliations");

            migrationBuilder.DropColumn(
                name: "BankAccountId",
                table: "maintenance_records");

            migrationBuilder.DropColumn(
                name: "BankReference",
                table: "maintenance_records");

            migrationBuilder.DropColumn(
                name: "LinkedBankStatementLineId",
                table: "maintenance_records");

            migrationBuilder.DropColumn(
                name: "NormalizedBankReference",
                table: "maintenance_records");

            migrationBuilder.DropColumn(
                name: "BankAccountId",
                table: "expenses");

            migrationBuilder.DropColumn(
                name: "BankReference",
                table: "expenses");

            migrationBuilder.DropColumn(
                name: "LinkedBankStatementLineId",
                table: "expenses");

            migrationBuilder.DropColumn(
                name: "NormalizedBankReference",
                table: "expenses");

            migrationBuilder.DropColumn(
                name: "ExclusionReason",
                table: "bank_statement_lines");

            migrationBuilder.DropColumn(
                name: "HintCategory",
                table: "bank_statement_lines");

            migrationBuilder.DropColumn(
                name: "HintVehicleReg",
                table: "bank_statement_lines");

            migrationBuilder.DropColumn(
                name: "IsAdjustment",
                table: "bank_statement_lines");

            migrationBuilder.DropColumn(
                name: "LinkedJournalEntryId",
                table: "bank_statement_lines");

            migrationBuilder.DropColumn(
                name: "LinkedMaintenanceRecordId",
                table: "bank_statement_lines");

            migrationBuilder.DropColumn(
                name: "MatchWarning",
                table: "bank_statement_lines");

            migrationBuilder.DropColumn(
                name: "NormalizedReference",
                table: "bank_statement_lines");

            migrationBuilder.DropColumn(
                name: "TransactionType",
                table: "bank_statement_lines");

            migrationBuilder.DropColumn(
                name: "FinalizedAtUtc",
                table: "bank_statement_imports");

            migrationBuilder.DropColumn(
                name: "FinalizedByUserId",
                table: "bank_statement_imports");

            migrationBuilder.DropColumn(
                name: "FinalizedByUserName",
                table: "bank_statement_imports");

            migrationBuilder.DropColumn(
                name: "LastSavedAtUtc",
                table: "bank_statement_imports");

            migrationBuilder.DropColumn(
                name: "StatementMonth",
                table: "bank_statement_imports");

            migrationBuilder.DropColumn(
                name: "StatementYear",
                table: "bank_statement_imports");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "bank_statement_imports");
        }
    }
}
