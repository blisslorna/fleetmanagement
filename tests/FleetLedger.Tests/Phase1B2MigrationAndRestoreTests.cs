using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Backup;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

[Collection("BackupEnvironment")]
public class Phase1B2MigrationAndRestoreTests
{
    private const string RootConnBase = "Server=localhost;Port=3306;User=root;Password=1234;TreatTinyAsBoolean=true;SslMode=None;AllowUserVariables=True;";

    private class NullLogger : IAppLogger
    {
        public void LogInfo(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogWarning(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogError(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogCritical(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
    }

    private static string ConnStrFor(string dbName)
        => $"{RootConnBase}Database={dbName};";

    private static FleetLedgerDbContext CreateMySqlContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseMySql(ConnStrFor(dbName), new MySqlServerVersion(new Version(8, 0, 43)))
            .Options;
        return new FleetLedgerDbContext(options);
    }

    private static async Task CreateEphemeralDatabaseAsync(string dbName)
    {
        await using var conn = new MySqlConnection(RootConnBase);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"DROP DATABASE IF EXISTS `{dbName}`; CREATE DATABASE `{dbName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;";
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task DropEphemeralDatabaseAsync(string dbName)
    {
        await using var conn = new MySqlConnection(RootConnBase);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"DROP DATABASE IF EXISTS `{dbName}`;";
        await cmd.ExecuteNonQueryAsync();
    }

    private static string FindStagingBackupSqlPath()
    {
        var candidates = new[]
        {
            Path.Combine(Directory.GetCurrentDirectory(), "fleetledger_staging_backup.sql"),
            Path.Combine(Directory.GetCurrentDirectory(), "tests", "fleetledger_staging_backup.sql"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "fleetledger_staging_backup.sql")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fleetledger_staging_backup.sql")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "tests", "fleetledger_staging_backup.sql"))
        };
        return candidates.First(File.Exists);
    }

    private static async Task LoadSqlFileIntoDatabaseAsync(string dbName, string sqlPath)
    {
        string sql = await File.ReadAllTextAsync(sqlPath);
        var validation = SqlRestoreScriptValidator.ValidateAndSplitStatements(sql, dbName);
        Assert.True(validation.IsValid, validation.ErrorMessage);

        await using var conn = new MySqlConnection(ConnStrFor(dbName));
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 300;
        foreach (var stmt in validation.Statements)
        {
            cmd.CommandText = stmt;
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static BackupMetadataDto CreateTestFlbFromSql(string sqlScript, string backupDir, int tableCount = 20)
    {
        Directory.CreateDirectory(backupDir);
        var manifest = new BackupManifest
        {
            ApplicationVersion = AppVersionInfo.Version,
            BuildNumber = AppVersionInfo.BuildNumber,
            SchemaVersion = AppVersionInfo.ApplicationSchemaVersion,
            CreatedAtUtc = DateTime.UtcNow,
            CreatedBy = "IntegrationTest",
            BackupType = BackupType.FullManual,
            DatabaseEngine = "MySQL",
            DatabaseEngineVersion = "8.0.43",
            TableCount = tableCount,
            PayloadSha256 = BackupIntegrityService.ComputeSha256Hex(Encoding.UTF8.GetBytes(sqlScript))
        };
        byte[] payload = BackupIntegrityService.PackPayload(manifest, sqlScript);
        byte[] checksum = BackupIntegrityService.ComputeSha256(payload);
        byte[] compressed = BackupEncryptionService.Compress(payload);

        string fullPath = Path.Combine(backupDir, $"test_backup_{Guid.NewGuid():N}.flb");
        var header = new FlbHeader
        {
            Version = FlbHeader.CurrentVersion,
            AlgorithmId = FlbHeader.AlgoNone,
            KdfId = FlbHeader.KdfNone,
            OriginalLength = (ulong)payload.Length,
            Checksum = checksum
        };
        using var fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write);
        FlbContainerWriter.WriteContainer(fs, header, compressed);

        return new BackupMetadataDto { FileName = Path.GetFileName(fullPath), FullPath = fullPath, TableCount = tableCount };
    }

    // =========================================================================
    // 1. SQL LEXER & DESTINATION PROTECTION TESTS
    // =========================================================================

    [Fact]
    public void SqlRestoreValidator_AllowsValidBackupAndMatchingUse_RejectsUnsafeStatements()
    {
        const string dest = "fleetledger_test_db";

        // 1. Valid mysqldump --databases header + insert containing "DROP DATABASE" inside string literal
        string validSql = $@"
CREATE DATABASE /*!32312 IF NOT EXISTS*/ `{dest}`;
USE `{dest}`;
SET FOREIGN_KEY_CHECKS = 0;
DROP TABLE IF EXISTS `audit_logs`;
CREATE TABLE `audit_logs` (`Id` int NOT NULL);
INSERT INTO `audit_logs` VALUES (1, 'User note: DROP DATABASE other_db;');
SET FOREIGN_KEY_CHECKS = 1;
";
        var ok = SqlRestoreScriptValidator.ValidateAndSplitStatements(validSql, dest);
        Assert.True(ok.IsValid, ok.ErrorMessage);
        Assert.Equal(7, ok.Statements.Count);

        // 2. Reject foreign USE
        var foreignUse = SqlRestoreScriptValidator.ValidateAndSplitStatements("USE `other_db`; SELECT 1;", dest);
        Assert.False(foreignUse.IsValid);

        // 3. Reject cross-schema qualified identifier
        var crossSchema = SqlRestoreScriptValidator.ValidateAndSplitStatements("INSERT INTO `other_db`.`vehicles` VALUES (1);", dest);
        Assert.False(crossSchema.IsValid);

        // 4. Reject comment-obfuscated DROP DATABASE
        var commentDrop = SqlRestoreScriptValidator.ValidateAndSplitStatements("/*bypass*/ DROP /*x*/ DATABASE `fleetledger_test_db`;", dest);
        Assert.False(commentDrop.IsValid);

        // 5. Reject ANSI_QUOTES & privilege escalation & OUTFILE
        Assert.False(SqlRestoreScriptValidator.ValidateAndSplitStatements("SET sql_mode='ANSI_QUOTES';", dest).IsValid);
        Assert.False(SqlRestoreScriptValidator.ValidateAndSplitStatements("GRANT ALL PRIVILEGES ON *.* TO 'x'@'localhost';", dest).IsValid);
        Assert.False(SqlRestoreScriptValidator.ValidateAndSplitStatements("SELECT * INTO OUTFILE '/tmp/x.txt' FROM `vehicles`;", dest).IsValid);
    }

    // =========================================================================
    // 2. PROCEDURE-FREE MIGRATION, PARTIAL RETRY & DEFINITION MISMATCH TESTS
    // =========================================================================

    [Fact]
    public async Task ReconcileMigration_PartialUpgradeRetry_And_DefinitionMismatchAbort_OnIsolatedMySql()
    {
        string dbName = $"fl_mig_test_{Guid.NewGuid():N}"[..24];
        await CreateEphemeralDatabaseAsync(dbName);

        try
        {
            await LoadSqlFileIntoDatabaseAsync(dbName, FindStagingBackupSqlPath());

            // Inject a conflicting column type on drivers.RoutineDayOff (varchar instead of int)
            await using (var conn = new MySqlConnection(ConnStrFor(dbName)))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "ALTER TABLE `drivers` ADD COLUMN `RoutineDayOff` varchar(20) NULL;";
                await cmd.ExecuteNonQueryAsync();
            }

            // Attempt MigrateAsync -> must fail fast naming CONFLICT_drivers_RoutineDayOff_definition_mismatch
            await using (var db = CreateMySqlContext(dbName))
            {
                var ex = await Assert.ThrowsAsync<MySqlException>(() => db.Database.MigrateAsync());
                Assert.Contains("CONFLICT_drivers_RoutineDayOff_definition_mismatch", ex.Message);

                var applied = await db.Database.GetAppliedMigrationsAsync();
                Assert.DoesNotContain(applied, m => m.Contains("ReconcilePostSept2026Schema"));
            }

            // Repair conflicting column (PhotoUrl is already present in staging backup, simulating partial upgrade), then retry MigrateAsync
            await using (var conn = new MySqlConnection(ConnStrFor(dbName)))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "ALTER TABLE `drivers` DROP COLUMN `RoutineDayOff`;";
                await cmd.ExecuteNonQueryAsync();
            }

            await using (var retryDb = CreateMySqlContext(dbName))
            {
                await retryDb.Database.MigrateAsync();
                var applied = await retryDb.Database.GetAppliedMigrationsAsync();
                Assert.Contains(applied, m => m.Contains("ReconcilePostSept2026Schema"));

                var validator = new RestoreValidationService(retryDb);
                var valRes = await validator.ValidateRestoredDatabaseAsync(AppVersionInfo.ApplicationSchemaVersion);
                Assert.True(valRes.SchemaVersionMatched, string.Join("; ", valRes.ValidationErrors));
                Assert.True(valRes.ReferentialIntegrityPassed, string.Join("; ", valRes.ValidationErrors));
                Assert.Equal(RequiredSchemaDefinition.Current.RequiredTables.Count, valRes.TablesVerified);
                // fleetledger_staging_backup.sql has 3 historical seed rows with cache drift; validator must detect without mutating
                Assert.False(valRes.FinancialLedgerInvariantsPassed);
                Assert.All(valRes.ValidationErrors, e => Assert.Contains("cache drift detected", e));
            }
        }
        finally
        {
            await DropEphemeralDatabaseAsync(dbName);
        }
    }

    // =========================================================================
    // 3. END-TO-END COMPLETE-REPLACEMENT RESTORE + ROLLBACK FAILURE-INJECTION
    // =========================================================================

    [Fact]
    public async Task BackupService_EndToEnd_CompleteReplacement_And_RollbackFailureInjection_OnIsolatedMySql()
    {
        string dbName = $"fl_rst_test_{Guid.NewGuid():N}"[..24];
        string tempBackupDir = Path.Combine(Path.GetTempPath(), $"fl_bak_{Guid.NewGuid():N}");
        Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", tempBackupDir);
        await CreateEphemeralDatabaseAsync(dbName);

        try
        {
            // 1. Initialize destination with all 24 tables + destination-only marker data + VIEW + TRIGGER + PROCEDURE
            await using (var initDb = CreateMySqlContext(dbName))
            {
                await initDb.Database.MigrateAsync();
                await DatabaseSeeder.SeedReferenceDataAsync(initDb);

                var markerVeh = new Vehicle { RegistrationNumber = "KZZ 999Z", Make = "Isuzu", Model = "Bus", ExpectedDailyRemittance = 5000m, Status = VehicleStatus.Active };
                initDb.Vehicles.Add(markerVeh);
                await initDb.SaveChangesAsync();

                initDb.VehicleDowntimes.Add(new VehicleDowntime
                {
                    VehicleId = markerVeh.Id,
                    StartDate = DateTime.UtcNow.Date,
                    DowntimeType = "Mechanical Breakdown",
                    Reason = "DESTINATION_MARKER_SHOULD_NOT_SURVIVE",
                    Status = "Active"
                });
                await initDb.SaveChangesAsync();
            }

            await using (var conn = new MySqlConnection(ConnStrFor(dbName)))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "CREATE VIEW `v_dest_only_view` AS SELECT Id FROM `vehicles`;";
                await cmd.ExecuteNonQueryAsync();
                cmd.CommandText = "CREATE PROCEDURE `sp_dest_only_proc`() BEGIN SELECT 1; END;";
                await cmd.ExecuteNonQueryAsync();
            }

            // 2. Package the 19-table Sept-28 SQL dump into an .flb archive and run BackupService.RestoreBackupAsync
            string legacySql = await File.ReadAllTextAsync(FindStagingBackupSqlPath());
            var legacyFlb = CreateTestFlbFromSql(legacySql, tempBackupDir, tableCount: 20);

            RestoreResultDto restoreRes;
            await using (var restoreDb = CreateMySqlContext(dbName))
            {
                var backupService = new BackupService(restoreDb, new NullLogger(), new AuditService(restoreDb));
                restoreRes = await backupService.RestoreBackupAsync(new RestoreBackupRequestDto
                {
                    BackupFilePath = legacyFlb.FullPath,
                    CreateSafetySnapshot = true,
                    RestoredBy = "Phase1BTest"
                });

                Assert.NotNull(restoreRes.SafetySnapshotPath);
                Assert.True(File.Exists(restoreRes.SafetySnapshotPath));
                Assert.True(restoreRes.Validation!.SchemaVersionMatched, string.Join("; ", restoreRes.Validation.ValidationErrors));
                Assert.True(restoreRes.Validation.ReferentialIntegrityPassed);
                Assert.Equal(RequiredSchemaDefinition.Current.RequiredTables.Count, restoreRes.Validation.TablesVerified);
                Assert.All(restoreRes.Validation.ValidationErrors, e => Assert.Contains("cache drift detected", e));

                // Verify destination-only marker rows and objects are GONE, historical rows & mpesa_transactions PRESERVED
                Assert.Equal(0, await restoreDb.VehicleDowntimes.CountAsync(d => d.Reason == "DESTINATION_MARKER_SHOULD_NOT_SURVIVE"));
                Assert.Equal(5, await restoreDb.Vehicles.CountAsync());
                Assert.Equal(4, await restoreDb.Drivers.CountAsync());
                Assert.Equal(47, await restoreDb.DailyRemittances.CountAsync());
                Assert.Equal(6, await restoreDb.Payments.CountAsync());
                Assert.Equal(6, await restoreDb.PaymentAllocations.CountAsync());

                // Verify DailyRemittanceService works post-restore and rebuild cache so subsequent safety snapshot is 100% invariant-clean
                var audit = new AuditService(restoreDb);
                var remSvc = new DailyRemittanceService(restoreDb, new DriverAssignmentService(restoreDb, audit), audit);
                var summary = await remSvc.GetFleetDailySummaryAsync(DateTime.UtcNow.Date);
                Assert.NotNull(summary);
                await remSvc.RebuildAllocationsCacheAsync();
                Assert.Equal(52, await restoreDb.DailyRemittances.CountAsync());
            }

            // Verify destination-only VIEW, PROCEDURE, and mpesa_transactions preservation
            await using (var conn = new MySqlConnection(ConnStrFor(dbName)))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM information_schema.VIEWS WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'v_dest_only_view';";
                cmd.Parameters.AddWithValue("@db", dbName);
                Assert.Equal(0L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));

                cmd.CommandText = "SELECT COUNT(*) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = @db AND ROUTINE_NAME = 'sp_dest_only_proc';";
                Assert.Equal(0L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));

                cmd.CommandText = $"SELECT COUNT(*) FROM `{dbName}`.`mpesa_transactions`;";
                Assert.Equal(11L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
            }

            // 3. Failure-Injection + RollbackFromSafetySnapshotAsync Verification
            string failingSql = @"
SET FOREIGN_KEY_CHECKS = 0;
DROP TABLE IF EXISTS `vehicles`;
INSERT INTO `non_existent_table_for_failure_injection` VALUES (1);
SET FOREIGN_KEY_CHECKS = 1;";
            var failingFlb = CreateTestFlbFromSql(failingSql, tempBackupDir, tableCount: 1);

            await using (var failDb = CreateMySqlContext(dbName))
            {
                var backupService = new BackupService(failDb, new NullLogger(), new AuditService(failDb));
                var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    backupService.RestoreBackupAsync(new RestoreBackupRequestDto
                    {
                        BackupFilePath = failingFlb.FullPath,
                        CreateSafetySnapshot = true,
                        RestoredBy = "Phase1BFailTest"
                    }));
                Assert.Contains("pre_restore_safety_snapshot", ex.Message);
            }

            // Verify external restore journal recorded RestoreStarted, SafetySnapshotCompleted, and RestoreFailed
            string journalPath = Path.Combine(tempBackupDir, "restore_journal.jsonl");
            Assert.True(File.Exists(journalPath));
            string journalContent = await File.ReadAllTextAsync(journalPath);
            Assert.Contains("RestoreStarted", journalContent);
            Assert.Contains("SafetySnapshotCompleted", journalContent);
            Assert.Contains("RestoreFailed", journalContent);

            // Roll back using the safety snapshot from the failed restore (the latest pre_restore_safety_snapshot_*.flb)
            string latestSafetySnapshot = Directory.GetFiles(tempBackupDir, "pre_restore_safety_snapshot_*.flb")
                .OrderByDescending(File.GetCreationTimeUtc)
                .First();

            await using (var rollbackDb = CreateMySqlContext(dbName))
            {
                var backupService = new BackupService(rollbackDb, new NullLogger(), new AuditService(rollbackDb));
                var rbRes = await backupService.RollbackFromSafetySnapshotAsync(latestSafetySnapshot, "Phase1BRollback");
                Assert.True(rbRes.Success, rbRes.Message);
                Assert.Equal(5, await rollbackDb.Vehicles.CountAsync());
                Assert.Equal(52, await rollbackDb.DailyRemittances.CountAsync());
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", null);
            await DropEphemeralDatabaseAsync(dbName);
            if (Directory.Exists(tempBackupDir))
            {
                Directory.Delete(tempBackupDir, recursive: true);
            }
        }
    }

    // =========================================================================
    // 4. REVERSAL-AWARE READ-ONLY FINANCIAL VALIDATION TESTS
    // =========================================================================

    [Fact]
    public async Task RestoreValidation_ReversalAwareReadOnly_DetectsOverReversalAndCacheDrift_WithoutMutating()
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase($"val_rev_aware_{Guid.NewGuid():N}")
            .Options;

        await using var db = new FleetLedgerDbContext(options);
        var veh = new Vehicle { RegistrationNumber = "KDA 700Z", ExpectedDailyRemittance = 10000m, Status = VehicleStatus.Active };
        var drv = new Driver { FullName = "Val Driver", NationalId = "7007007", PhoneNumber = "0770070070", Status = DriverStatus.Active };
        db.Vehicles.Add(veh);
        db.Drivers.Add(drv);
        await db.SaveChangesAsync();

        var rem = new DailyRemittance { VehicleId = veh.Id, DriverId = drv.Id, RemittanceDate = DateTime.Today, OriginalTarget = 10000m, ExpectedAmount = 10000m, CachedAllocatedAmount = 6000m, Status = DailyRemittanceStatus.Underpaid };
        var pay = new Payment { VehicleId = veh.Id, DriverId = drv.Id, Amount = 10000m, PaymentDate = DateTime.Today, Status = PaymentStatus.Confirmed };
        db.DailyRemittances.Add(rem);
        db.Payments.Add(pay);
        await db.SaveChangesAsync();

        // Valid partial payment reversal (4,000) + valid active allocation (6,000) + old reversed allocation (4,000)
        db.PaymentAllocations.AddRange(
            new PaymentAllocation { PaymentId = pay.Id, DailyRemittanceId = rem.Id, AllocatedAmount = 6000m, Status = PaymentAllocationStatus.Active },
            new PaymentAllocation { PaymentId = pay.Id, DailyRemittanceId = rem.Id, AllocatedAmount = 4000m, Status = PaymentAllocationStatus.Reversed }
        );
        db.FinancialReversalRecords.Add(new FinancialReversalRecord
        {
            ReversalReferenceNumber = "REV-VALID-01",
            EntityType = ReversalEntityType.Payment,
            EntityId = pay.Id,
            OriginalAmount = 10000m,
            ReversedAmount = 4000m,
            RemainingEffectiveAmount = 6000m,
            ReasonDescription = "Partial reversal",
            IdempotencyKey = "k1",
            Status = FinancialReversalStatus.Completed
        });
        await db.SaveChangesAsync();

        var validator = new RestoreValidationService(db);
        var validRes = await validator.ValidateRestoredDatabaseAsync(AppVersionInfo.ApplicationSchemaVersion);
        Assert.True(validRes.IsValid, string.Join("; ", validRes.ValidationErrors));

        // Introduce cache drift (CachedAllocatedAmount = 5000 vs active 6000) -> must fail WITHOUT mutating DB!
        rem.CachedAllocatedAmount = 5000m;
        await db.SaveChangesAsync();

        var driftRes = await validator.ValidateRestoredDatabaseAsync(AppVersionInfo.ApplicationSchemaVersion);
        Assert.False(driftRes.IsValid);
        Assert.False(driftRes.FinancialLedgerInvariantsPassed);
        var remReloaded = await db.DailyRemittances.AsNoTracking().FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(5000m, remReloaded.CachedAllocatedAmount); // Strictly read-only!

        // Restore cache and introduce over-reversal (4,000 + 7,000 = 11,000 > 10,000) -> must fail!
        rem.CachedAllocatedAmount = 6000m;
        db.FinancialReversalRecords.Add(new FinancialReversalRecord
        {
            ReversalReferenceNumber = "REV-OVER-02",
            EntityType = ReversalEntityType.Payment,
            EntityId = pay.Id,
            OriginalAmount = 10000m,
            ReversedAmount = 7000m,
            RemainingEffectiveAmount = 0m,
            ReasonDescription = "Over reversal",
            IdempotencyKey = "k2",
            Status = FinancialReversalStatus.Completed
        });
        await db.SaveChangesAsync();

        var overRes = await validator.ValidateRestoredDatabaseAsync(AppVersionInfo.ApplicationSchemaVersion);
        Assert.False(overRes.IsValid);
        Assert.Contains(overRes.ValidationErrors, e => e.Contains("over-reversed", StringComparison.OrdinalIgnoreCase));
    }
}
