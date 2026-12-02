using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FleetLedger.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class HardenWebhooksAndAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SourceChannel",
                table: "bank_transactions",
                type: "varchar(60)",
                maxLength: 60,
                nullable: false,
                defaultValue: "Bank")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "webhook_audit_logs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    SourceChannel = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Endpoint = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    EventType = table.Column<string>(type: "varchar(40)", maxLength: 40, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ExternalTransactionId = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    HttpStatusCode = table.Column<int>(type: "int", nullable: false),
                    Outcome = table.Column<string>(type: "varchar(40)", maxLength: 40, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RawPayload = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ErrorMessage = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ElapsedMs = table.Column<long>(type: "bigint", nullable: false),
                    RemoteIp = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_webhook_audit_logs", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_bank_transactions_SourceChannel_ExternalTransactionReference",
                table: "bank_transactions",
                columns: new[] { "SourceChannel", "ExternalTransactionReference" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_webhook_audit_logs_CreatedAt",
                table: "webhook_audit_logs",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_webhook_audit_logs_SourceChannel_ExternalTransactionId",
                table: "webhook_audit_logs",
                columns: new[] { "SourceChannel", "ExternalTransactionId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "webhook_audit_logs");

            migrationBuilder.DropIndex(
                name: "IX_bank_transactions_SourceChannel_ExternalTransactionReference",
                table: "bank_transactions");

            migrationBuilder.DropColumn(
                name: "SourceChannel",
                table: "bank_transactions");
        }
    }
}
