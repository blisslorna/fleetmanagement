using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FleetLedger.Infrastructure.Migrations
{
    /// <summary>
    /// Non-destructive, procedure-free, definition-aware schema reconciliation migration
    /// aligning September 2026 and November 2026 MySQL schemas with FleetLedgerDbContext
    /// while preserving mpesa_transactions and all existing financial records.
    /// </summary>
    public partial class ReconcilePostSept2026Schema : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 1. Create post-September 2026 tables idempotently if absent
            migrationBuilder.Sql(@"
CREATE TABLE IF NOT EXISTS `driver_compliance_records` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `DriverId` int NOT NULL,
    `DocumentType` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
    `ReferenceNumber` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NULL,
    `ExpiryDate` datetime(6) NULL,
    `Status` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
    `Notes` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NULL,
    `DocumentUrl` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `UpdatedAt` datetime(6) NULL,
    PRIMARY KEY (`Id`),
    KEY `DriverId` (`DriverId`),
    CONSTRAINT `driver_compliance_records_ibfk_1` FOREIGN KEY (`DriverId`) REFERENCES `drivers` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;");

            migrationBuilder.Sql(@"
CREATE TABLE IF NOT EXISTS `daily_remittance_driver_shifts` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `DailyRemittanceId` int NOT NULL,
    `DriverId` int NOT NULL,
    `ShiftType` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
    `ScheduleStatus` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL DEFAULT 'Scheduled',
    `StartTime` time NULL,
    `EndTime` time NULL,
    `IndicativeTarget` decimal(18,2) NOT NULL DEFAULT 0.00,
    `IsDayOff` tinyint(1) NOT NULL DEFAULT 0,
    `DayOffType` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NULL,
    `IsReplacementDriver` tinyint(1) NOT NULL DEFAULT 0,
    `OccurrenceReason` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NULL,
    `Notes` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `UpdatedAt` datetime(6) NULL,
    PRIMARY KEY (`Id`),
    KEY `DailyRemittanceId` (`DailyRemittanceId`),
    KEY `DriverId` (`DriverId`),
    CONSTRAINT `daily_remittance_driver_shifts_ibfk_1` FOREIGN KEY (`DailyRemittanceId`) REFERENCES `daily_remittances` (`Id`) ON DELETE CASCADE,
    CONSTRAINT `daily_remittance_driver_shifts_ibfk_2` FOREIGN KEY (`DriverId`) REFERENCES `drivers` (`Id`) ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;");

            migrationBuilder.Sql(@"
CREATE TABLE IF NOT EXISTS `financial_reversal_records` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `ReversalReferenceNumber` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
    `EntityType` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
    `EntityId` int NOT NULL,
    `ActionType` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
    `OriginalAmount` decimal(18,2) NOT NULL,
    `ReversedAmount` decimal(18,2) NOT NULL,
    `RemainingEffectiveAmount` decimal(18,2) NOT NULL,
    `Currency` varchar(10) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL DEFAULT 'KES',
    `ReasonCategory` varchar(40) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
    `ReasonDescription` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
    `ReversalDate` datetime(6) NOT NULL,
    `EffectiveAccountingDate` datetime(6) NOT NULL,
    `InitiatedBy` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL DEFAULT 'Owner',
    `AuthorizedBy` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NULL,
    `Status` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL DEFAULT 'Completed',
    `RelatedReversalReference` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NULL,
    `IdempotencyKey` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
    `FinancialImpactSummary` varchar(2000) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `UpdatedAt` datetime(6) NULL,
    PRIMARY KEY (`Id`),
    UNIQUE KEY `uq_fin_rev_ref` (`ReversalReferenceNumber`),
    UNIQUE KEY `uq_fin_rev_idempotency` (`IdempotencyKey`),
    KEY `ix_fin_rev_entity` (`EntityType`, `EntityId`),
    KEY `ix_fin_rev_date` (`ReversalDate`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;");

            migrationBuilder.Sql(@"
CREATE TABLE IF NOT EXISTS `vehicle_downtimes` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `VehicleId` int NOT NULL,
    `StartDate` datetime(6) NOT NULL,
    `EndDate` datetime(6) NULL,
    `DowntimeType` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL DEFAULT 'Mechanical Breakdown',
    `Reason` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
    `ExemptRemittance` tinyint(1) NOT NULL DEFAULT 1,
    `IsPartialDay` tinyint(1) NOT NULL DEFAULT 0,
    `ReductionPercentage` decimal(5,2) NOT NULL DEFAULT 100.00,
    `MaintenanceRecordId` int NULL,
    `Status` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL DEFAULT 'Active',
    `ResolvedAt` datetime(6) NULL,
    `ResolvedBy` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NULL,
    `ResolutionNotes` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NULL,
    `Notes` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `UpdatedAt` datetime(6) NULL,
    PRIMARY KEY (`Id`),
    KEY `ix_downtime_veh_date` (`VehicleId`, `StartDate`),
    KEY `ix_downtime_status` (`Status`),
    KEY `MaintenanceRecordId` (`MaintenanceRecordId`),
    CONSTRAINT `vehicle_downtimes_ibfk_1` FOREIGN KEY (`VehicleId`) REFERENCES `vehicles` (`Id`) ON DELETE CASCADE,
    CONSTRAINT `vehicle_downtimes_ibfk_2` FOREIGN KEY (`MaintenanceRecordId`) REFERENCES `maintenance_records` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;");

            migrationBuilder.Sql(@"
CREATE TABLE IF NOT EXISTS `fleet_lookup_items` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `Category` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
    `Code` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
    `DisplayName` varchar(150) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
    `Description` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NULL,
    `MetadataJson` varchar(1000) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NULL,
    `SortOrder` int NOT NULL DEFAULT 0,
    `IsActive` tinyint(1) NOT NULL DEFAULT 1,
    `IsSystemDefault` tinyint(1) NOT NULL DEFAULT 0,
    `CreatedAt` datetime(6) NOT NULL,
    `UpdatedAt` datetime(6) NULL,
    PRIMARY KEY (`Id`),
    KEY `ix_lookup_cat` (`Category`),
    KEY `ix_lookup_active` (`IsActive`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;");

            // 2. Definition-aware conditional column reconciliation (Procedure-free MySQL 8.0.43 PREPARE/EXECUTE)
            EnsureColumn(migrationBuilder, "drivers", "PhotoUrl", "varchar(500)", true, "`PhotoUrl` varchar(500) NULL");
            EnsureColumn(migrationBuilder, "drivers", "RoutineDayOff", "int", true, "`RoutineDayOff` int NULL");

            EnsureColumn(migrationBuilder, "driver_vehicle_assignments", "IsCoDriver", "tinyint(1)", false, "`IsCoDriver` tinyint(1) NOT NULL DEFAULT 0");
            EnsureColumn(migrationBuilder, "driver_vehicle_assignments", "ShiftType", "varchar(30)", false, "`ShiftType` varchar(30) NOT NULL DEFAULT 'FullDay'");

            // Widen driver_compliance_records.ReferenceNumber from NOT NULL to NULL if needed (non-destructive)
            migrationBuilder.Sql(@"
SET @ref_nullable := (
    SELECT IS_NULLABLE FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'driver_compliance_records' AND COLUMN_NAME = 'ReferenceNumber'
    LIMIT 1
);
SET @ref_type := (
    SELECT COLUMN_TYPE FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'driver_compliance_records' AND COLUMN_NAME = 'ReferenceNumber'
    LIMIT 1
);
SET @ref_ddl := IF(
    @ref_nullable IS NULL,
    'ALTER TABLE `driver_compliance_records` ADD COLUMN `ReferenceNumber` varchar(100) NULL',
    IF(LOWER(@ref_type) <> 'varchar(100)',
       'SELECT `CONFLICT_driver_compliance_records_ReferenceNumber_definition_mismatch` FROM information_schema.TABLES LIMIT 1',
       IF(@ref_nullable = 'NO', 'ALTER TABLE `driver_compliance_records` MODIFY COLUMN `ReferenceNumber` varchar(100) NULL', 'DO 0'))
);
PREPARE __fl_stmt FROM @ref_ddl;
EXECUTE __fl_stmt;
DEALLOCATE PREPARE __fl_stmt;");

            EnsureColumn(migrationBuilder, "daily_remittance_driver_shifts", "ScheduleStatus", "varchar(30)", false, "`ScheduleStatus` varchar(30) NOT NULL DEFAULT 'Scheduled'");
            EnsureColumn(migrationBuilder, "daily_remittance_driver_shifts", "DayOffType", "varchar(30)", true, "`DayOffType` varchar(30) NULL");
            EnsureColumn(migrationBuilder, "daily_remittance_driver_shifts", "OccurrenceReason", "varchar(255)", true, "`OccurrenceReason` varchar(255) NULL");

            // 3. Definition-aware conditional index reconciliation
            EnsureIndex(migrationBuilder, "financial_reversal_records", "uq_fin_rev_ref", true, "ReversalReferenceNumber",
                "CREATE UNIQUE INDEX `uq_fin_rev_ref` ON `financial_reversal_records` (`ReversalReferenceNumber`)");
            EnsureIndex(migrationBuilder, "financial_reversal_records", "uq_fin_rev_idempotency", true, "IdempotencyKey",
                "CREATE UNIQUE INDEX `uq_fin_rev_idempotency` ON `financial_reversal_records` (`IdempotencyKey`)");
            EnsureIndex(migrationBuilder, "financial_reversal_records", "ix_fin_rev_entity", false, "EntityType,EntityId",
                "CREATE INDEX `ix_fin_rev_entity` ON `financial_reversal_records` (`EntityType`, `EntityId`)");
            EnsureIndex(migrationBuilder, "financial_reversal_records", "ix_fin_rev_date", false, "ReversalDate",
                "CREATE INDEX `ix_fin_rev_date` ON `financial_reversal_records` (`ReversalDate`)");

            EnsureIndex(migrationBuilder, "vehicle_downtimes", "ix_downtime_veh_date", false, "VehicleId,StartDate",
                "CREATE INDEX `ix_downtime_veh_date` ON `vehicle_downtimes` (`VehicleId`, `StartDate`)");
            EnsureIndex(migrationBuilder, "vehicle_downtimes", "ix_downtime_status", false, "Status",
                "CREATE INDEX `ix_downtime_status` ON `vehicle_downtimes` (`Status`)");

            EnsureIndex(migrationBuilder, "fleet_lookup_items", "ix_lookup_cat", false, "Category",
                "CREATE INDEX `ix_lookup_cat` ON `fleet_lookup_items` (`Category`)");
            EnsureIndex(migrationBuilder, "fleet_lookup_items", "ix_lookup_active", false, "IsActive",
                "CREATE INDEX `ix_lookup_active` ON `fleet_lookup_items` (`IsActive`)");

            // Pre-check duplicates on fleet_lookup_items (Category, Code) before creating unique index
            migrationBuilder.Sql(@"
SET @dup_lookup_count := (
    SELECT COUNT(*) FROM (
        SELECT 1 FROM `fleet_lookup_items` GROUP BY `Category`, `Code` HAVING COUNT(*) > 1
    ) AS dup_check
);
SET @dup_ddl := IF(@dup_lookup_count = 0, 'DO 0', 'SELECT CONFLICT_fleet_lookup_items_duplicate_Category_Code FROM information_schema.TABLES LIMIT 1');
PREPARE __fl_stmt FROM @dup_ddl;
EXECUTE __fl_stmt;
DEALLOCATE PREPARE __fl_stmt;");

            EnsureIndex(migrationBuilder, "fleet_lookup_items", "IX_fleet_lookup_items_Category_Code", true, "Category,Code",
                "CREATE UNIQUE INDEX `IX_fleet_lookup_items_Category_Code` ON `fleet_lookup_items` (`Category`, `Code`)");

            // 4. Definition-aware foreign key reconciliation
            EnsureForeignKey(migrationBuilder, "driver_compliance_records", "DriverId", "drivers", "Id", "CASCADE",
                "ALTER TABLE `driver_compliance_records` ADD CONSTRAINT `driver_compliance_records_ibfk_1` FOREIGN KEY (`DriverId`) REFERENCES `drivers` (`Id`) ON DELETE CASCADE");
            EnsureForeignKey(migrationBuilder, "daily_remittance_driver_shifts", "DailyRemittanceId", "daily_remittances", "Id", "CASCADE",
                "ALTER TABLE `daily_remittance_driver_shifts` ADD CONSTRAINT `daily_remittance_driver_shifts_ibfk_1` FOREIGN KEY (`DailyRemittanceId`) REFERENCES `daily_remittances` (`Id`) ON DELETE CASCADE");
            EnsureForeignKey(migrationBuilder, "daily_remittance_driver_shifts", "DriverId", "drivers", "Id", "RESTRICT",
                "ALTER TABLE `daily_remittance_driver_shifts` ADD CONSTRAINT `daily_remittance_driver_shifts_ibfk_2` FOREIGN KEY (`DriverId`) REFERENCES `drivers` (`Id`) ON DELETE RESTRICT");
            EnsureForeignKey(migrationBuilder, "vehicle_downtimes", "VehicleId", "vehicles", "Id", "CASCADE",
                "ALTER TABLE `vehicle_downtimes` ADD CONSTRAINT `vehicle_downtimes_ibfk_1` FOREIGN KEY (`VehicleId`) REFERENCES `vehicles` (`Id`) ON DELETE CASCADE");
            EnsureForeignKey(migrationBuilder, "vehicle_downtimes", "MaintenanceRecordId", "maintenance_records", "Id", "SET NULL",
                "ALTER TABLE `vehicle_downtimes` ADD CONSTRAINT `vehicle_downtimes_ibfk_2` FOREIGN KEY (`MaintenanceRecordId`) REFERENCES `maintenance_records` (`Id`) ON DELETE SET NULL");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException(
                "ReconcilePostSept2026Schema is strictly non-destructive. To roll back, restore from the verified pre-migration .flb backup.");
        }

        private static void EnsureColumn(
            MigrationBuilder migrationBuilder,
            string table,
            string column,
            string expectedColumnType,
            bool expectedNullable,
            string addColumnSql)
        {
            string nullableStr = expectedNullable ? "YES" : "NO";
            string conflictIdent = $"CONFLICT_{table}_{column}_definition_mismatch";
            string escapedAdd = addColumnSql.Replace("'", "''");

            migrationBuilder.Sql($@"
SET @col_exists := (
    SELECT COUNT(*) FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}'
);
SET @col_valid := (
    SELECT COUNT(*) FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}'
      AND LOWER(COLUMN_TYPE) = LOWER('{expectedColumnType}')
      AND IS_NULLABLE = '{nullableStr}'
);
SET @ddl := IF(
    @col_exists = 0,
    'ALTER TABLE `{table}` ADD COLUMN {escapedAdd}',
    IF(@col_valid = 1, 'DO 0', 'SELECT `{conflictIdent}` FROM information_schema.TABLES LIMIT 1')
);
PREPARE __fl_stmt FROM @ddl;
EXECUTE __fl_stmt;
DEALLOCATE PREPARE __fl_stmt;");
        }

        private static void EnsureIndex(
            MigrationBuilder migrationBuilder,
            string table,
            string indexName,
            bool isUnique,
            string orderedColumnsCsv,
            string createIndexSql)
        {
            int nonUnique = isUnique ? 0 : 1;
            string conflictIdent = $"CONFLICT_{table}_{indexName}_index_mismatch";
            string escapedCreate = createIndexSql.Replace("'", "''");

            migrationBuilder.Sql($@"
SET @idx_exists := (
    SELECT COUNT(*) FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' AND INDEX_NAME = '{indexName}'
);
SET @idx_valid := (
    SELECT COUNT(*) FROM (
        SELECT INDEX_NAME, NON_UNIQUE, GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX SEPARATOR ',') AS cols
        FROM information_schema.STATISTICS
        WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' AND INDEX_NAME = '{indexName}'
        GROUP BY INDEX_NAME, NON_UNIQUE
    ) s
    WHERE s.NON_UNIQUE = {nonUnique} AND LOWER(s.cols) = LOWER('{orderedColumnsCsv}')
);
SET @ddl := IF(
    @idx_exists = 0,
    '{escapedCreate}',
    IF(@idx_valid = 1, 'DO 0', 'SELECT `{conflictIdent}` FROM information_schema.TABLES LIMIT 1')
);
PREPARE __fl_stmt FROM @ddl;
EXECUTE __fl_stmt;
DEALLOCATE PREPARE __fl_stmt;");
        }

        private static void EnsureForeignKey(
            MigrationBuilder migrationBuilder,
            string table,
            string column,
            string referencedTable,
            string referencedColumn,
            string deleteRule,
            string addFkSql)
        {
            string conflictIdent = $"CONFLICT_{table}_{column}_fk_mismatch";
            string escapedAdd = addFkSql.Replace("'", "''");

            migrationBuilder.Sql($@"
SET @fk_exists := (
    SELECT COUNT(*) FROM information_schema.KEY_COLUMN_USAGE
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}' AND REFERENCED_TABLE_NAME IS NOT NULL
);
SET @fk_valid := (
    SELECT COUNT(*) FROM information_schema.KEY_COLUMN_USAGE kcu
    JOIN information_schema.REFERENTIAL_CONSTRAINTS rc
      ON kcu.CONSTRAINT_SCHEMA = rc.CONSTRAINT_SCHEMA AND kcu.CONSTRAINT_NAME = rc.CONSTRAINT_NAME
    WHERE kcu.TABLE_SCHEMA = DATABASE()
      AND kcu.TABLE_NAME = '{table}'
      AND kcu.COLUMN_NAME = '{column}'
      AND kcu.REFERENCED_TABLE_NAME = '{referencedTable}'
      AND kcu.REFERENCED_COLUMN_NAME = '{referencedColumn}'
      AND UPPER(rc.DELETE_RULE) = UPPER('{deleteRule}')
);
SET @ddl := IF(
    @fk_exists = 0,
    '{escapedAdd}',
    IF(@fk_valid = 1, 'DO 0', 'SELECT `{conflictIdent}` FROM information_schema.TABLES LIMIT 1')
);
PREPARE __fl_stmt FROM @ddl;
EXECUTE __fl_stmt;
DEALLOCATE PREPARE __fl_stmt;");
        }
    }
}
