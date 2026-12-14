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
            if (migrationBuilder.ActiveProvider == "Pomelo.EntityFrameworkCore.MySql")
            {
                // 1. Idempotently add SourceChannel to bank_transactions (safe on partial-upgrade retries)
                migrationBuilder.Sql(@"
SET @col_exists := (
    SELECT COUNT(*)
    FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'bank_transactions'
      AND COLUMN_NAME = 'SourceChannel'
);
SET @sql := IF(
    @col_exists = 0,
    'ALTER TABLE `bank_transactions` ADD `SourceChannel` varchar(60) CHARACTER SET utf8mb4 NOT NULL DEFAULT ''Bank'';',
    'SELECT 1;'
);
PREPARE stmt FROM @sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;");

                // 2. Idempotently create webhook_audit_logs table
                migrationBuilder.Sql(@"
CREATE TABLE IF NOT EXISTS `webhook_audit_logs` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `SourceChannel` varchar(60) CHARACTER SET utf8mb4 NOT NULL,
    `Endpoint` varchar(120) CHARACTER SET utf8mb4 NOT NULL,
    `EventType` varchar(40) CHARACTER SET utf8mb4 NOT NULL,
    `ExternalTransactionId` varchar(100) CHARACTER SET utf8mb4 NULL,
    `HttpStatusCode` int NOT NULL,
    `Outcome` varchar(40) CHARACTER SET utf8mb4 NOT NULL,
    `RawPayload` longtext CHARACTER SET utf8mb4 NOT NULL,
    `ErrorMessage` varchar(500) CHARACTER SET utf8mb4 NULL,
    `ElapsedMs` bigint NOT NULL,
    `RemoteIp` varchar(64) CHARACTER SET utf8mb4 NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `UpdatedAt` datetime(6) NULL,
    CONSTRAINT `PK_webhook_audit_logs` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;");

                // 3. Disambiguate any legacy duplicate (SourceChannel, ExternalTransactionReference) rows
                //    before applying the strict UNIQUE index (preserves all rows and FK references).
                migrationBuilder.Sql(@"
UPDATE `bank_transactions` bt
JOIN (
    SELECT `Id`,
           ROW_NUMBER() OVER (PARTITION BY `SourceChannel`, `ExternalTransactionReference` ORDER BY `Id`) AS rn
    FROM `bank_transactions`
    WHERE `ExternalTransactionReference` IS NOT NULL
      AND `ExternalTransactionReference` <> ''
) dup ON bt.`Id` = dup.`Id`
SET bt.`ExternalTransactionReference` = CONCAT(LEFT(bt.`ExternalTransactionReference`, 80), '-DUP-', bt.`Id`)
WHERE dup.rn > 1;");

                // 4. Idempotently create indexes
                migrationBuilder.Sql(@"
SET @idx_exists := (
    SELECT COUNT(*)
    FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'bank_transactions'
      AND INDEX_NAME = 'IX_bank_transactions_SourceChannel_ExternalTransactionReference'
);
SET @sql := IF(
    @idx_exists = 0,
    'CREATE UNIQUE INDEX `IX_bank_transactions_SourceChannel_ExternalTransactionReference` ON `bank_transactions` (`SourceChannel`, `ExternalTransactionReference`);',
    'SELECT 1;'
);
PREPARE stmt FROM @sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;");

                migrationBuilder.Sql(@"
SET @idx_exists := (
    SELECT COUNT(*)
    FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'webhook_audit_logs'
      AND INDEX_NAME = 'IX_webhook_audit_logs_CreatedAt'
);
SET @sql := IF(
    @idx_exists = 0,
    'CREATE INDEX `IX_webhook_audit_logs_CreatedAt` ON `webhook_audit_logs` (`CreatedAt`);',
    'SELECT 1;'
);
PREPARE stmt FROM @sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;");

                migrationBuilder.Sql(@"
SET @idx_exists := (
    SELECT COUNT(*)
    FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'webhook_audit_logs'
      AND INDEX_NAME = 'IX_webhook_audit_logs_SourceChannel_ExternalTransactionId'
);
SET @sql := IF(
    @idx_exists = 0,
    'CREATE INDEX `IX_webhook_audit_logs_SourceChannel_ExternalTransactionId` ON `webhook_audit_logs` (`SourceChannel`, `ExternalTransactionId`);',
    'SELECT 1;'
);
PREPARE stmt FROM @sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;");

                return;
            }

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
