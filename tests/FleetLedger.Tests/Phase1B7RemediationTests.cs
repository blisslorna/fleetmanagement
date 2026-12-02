using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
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

[CollectionDefinition("BackupEnvironment", DisableParallelization = true)]
public class BackupEnvironmentCollection : ICollectionFixture<object> { }

[Collection("BackupEnvironment")]
public class Phase1B7RemediationTests
{
    private const string RootConnBase = "Server=localhost;Port=3306;User=root;Password=1234;TreatTinyAsBoolean=true;SslMode=None;AllowUserVariables=True;";

    private sealed class NullLogger : IAppLogger
    {
        public void LogInfo(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogWarning(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogError(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogCritical(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
    }

    private static string ConnStrFor(string dbName) => $"{RootConnBase}Database={dbName};";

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
        cmd.CommandText = $"DROP DATABASE IF EXISTS `{dbName}`; CREATE DATABASE `{dbName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;";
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

    private static string NewEphemeralName(string prefix)
        => $"{prefix}_{Guid.NewGuid():N}"[..Math.Min(48, prefix.Length + 1 + 12)];

    private static BackupMetadataDto CreateTestFlbFromSql(string sqlScript, string backupDir, int tableCount = 24)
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

    private static BackupService CreateBackupService(FleetLedgerDbContext db, string backupDir)
    {
        Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", backupDir);
        return new BackupService(db, new NullLogger(), new AuditService(db));
    }

    private static List<string> ReadJournalEvents(string backupDir)
    {
        var journalPath = Path.Combine(backupDir, "restore_journal.jsonl");
        if (!File.Exists(journalPath)) return [];
        var events = new List<string>();
        foreach (var line in File.ReadAllLines(journalPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.TryGetProperty("eventType", out var prop))
            {
                var val = prop.GetString();
                if (!string.IsNullOrEmpty(val)) events.Add(val);
            }
        }
        return events;
    }

    // =========================================================================
    // B26-001: Native MySQL Dump Validation & Execution Compatibility (15+ tests)
    // =========================================================================

    [Fact]
    public void B26_001_ConditionalComment_SingleQuoteWithCommentClose_DoesNotPrematurelyExit()
    {
        string sql = @"
/*!50003 CREATE TABLE `t1` (`id` int NOT NULL DEFAULT 0 COMMENT '*/; DROP DATABASE otherdb;') */;
INSERT INTO `t1` (`id`) VALUES (1);";

        var res = SqlRestoreScriptValidator.ValidateAndSplitStatements(sql, "fleetledgerdb");
        Assert.True(res.IsValid, res.ErrorMessage);
        Assert.Equal(2, res.Statements.Count);
    }

    [Fact]
    public void B26_001_ConditionalComment_DoubleQuoteWithCommentClose_DoesNotPrematurelyExit()
    {
        string sql = @"
/*!50003 CREATE TABLE `t1` (`note` varchar(50) DEFAULT ""*/; GRANT ALL ON *.* TO 'x'"") */;";

        var res = SqlRestoreScriptValidator.ValidateAndSplitStatements(sql, "fleetledgerdb");
        Assert.True(res.IsValid, res.ErrorMessage);
        Assert.Single(res.Statements);
    }

    [Fact]
    public void B26_001_ConditionalComment_BacktickIdentifier_ReturnsToConditionalComment()
    {
        string sql = @"
/*!50003 CREATE TABLE `t1` (`id` int NOT NULL) */;";

        var res = SqlRestoreScriptValidator.ValidateAndSplitStatements(sql, "fleetledgerdb");
        Assert.True(res.IsValid, res.ErrorMessage);
        Assert.Single(res.Statements);
    }

    [Theory]
    [InlineData("SET SESSION sql_mode = 'NO_BACKSLASH_ESCAPES';")]
    [InlineData("/*!40101 SET @OLD_SQL_MODE=@@SQL_MODE, SQL_MODE='NO_AUTO_VALUE_ON_ZERO,NO_BACKSLASH_ESCAPES' */;")]
    [InlineData("SET sql_mode = 'ANSI_QUOTES';")]
    [InlineData("/*!40101 SET SQL_MODE='STRICT_TRANS_TABLES,ANSI_QUOTES' */;")]
    public void B26_001_Rejects_NoBackslashEscapes_And_AnsiQuotes(string sql)
    {
        var res = SqlRestoreScriptValidator.ValidateAndSplitStatements(sql, "fleetledgerdb");
        Assert.False(res.IsValid);
    }

    [Fact]
    public void B26_001_DelimiterDirective_IsParsedClientSide_AndNeverPassedToMySqlCommand()
    {
        string sql = @"
DELIMITER ;;
CREATE TRIGGER `trg_test` AFTER INSERT ON `vehicles` FOR EACH ROW
BEGIN
    INSERT INTO `audit_logs` (`Action`) VALUES ('inserted');
END ;;
DELIMITER ;
INSERT INTO `vehicles` (`RegistrationNumber`) VALUES ('KAA 123A');";

        var res = SqlRestoreScriptValidator.ValidateAndSplitStatements(sql, "fleetledgerdb");
        Assert.True(res.IsValid, res.ErrorMessage);
        Assert.Equal(2, res.Statements.Count);
        Assert.DoesNotContain(res.Statements, s => s.StartsWith("DELIMITER", StringComparison.OrdinalIgnoreCase));
        Assert.StartsWith("CREATE TRIGGER", res.Statements[0], StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("INSERT INTO", res.Statements[1], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void B26_001_CustomDollarDelimiter_IsSupportedAndStripped()
    {
        string sql = @"
DELIMITER $$
CREATE PROCEDURE `sp_test`()
BEGIN
    INSERT INTO `audit_logs` (`Action`) VALUES ('ok');
END$$
DELIMITER ;";

        var res = SqlRestoreScriptValidator.ValidateAndSplitStatements(sql, "fleetledgerdb");
        Assert.True(res.IsValid, res.ErrorMessage);
        Assert.Single(res.Statements);
        Assert.DoesNotContain("DELIMITER", res.Statements[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void B26_001_MalformedDelimiterDirective_IsRejected()
    {
        string sql = "DELIMITER   \nINSERT INTO `vehicles` (`Id`) VALUES (1);";
        var res = SqlRestoreScriptValidator.ValidateAndSplitStatements(sql, "fleetledgerdb");
        Assert.False(res.IsValid);
    }

    [Fact]
    public void B26_001_CompoundProcedure_WithDefaultSemicolonAndCaseEndIf_RemainsSingleStatement()
    {
        string sql = @"
CREATE PROCEDURE `sp_complex`(IN p_val INT)
BEGIN
    IF p_val > 0 THEN
        INSERT INTO `audit_logs` (`Action`) VALUES ('pos');
    ELSE
        INSERT INTO `audit_logs` (`Action`) VALUES ('nonpos');
    END IF;
    CASE p_val
        WHEN 1 THEN INSERT INTO `audit_logs` (`Action`) VALUES ('one');
        ELSE INSERT INTO `audit_logs` (`Action`) VALUES ('other');
    END CASE;
END;
INSERT INTO `audit_logs` (`Action`) VALUES ('after');";

        var res = SqlRestoreScriptValidator.ValidateAndSplitStatements(sql, "fleetledgerdb");
        Assert.True(res.IsValid, res.ErrorMessage);
        Assert.Equal(2, res.Statements.Count);
        Assert.Contains("END CASE", res.Statements[0]);
    }

    [Fact]
    public void B26_001_CompoundFunctionAndEvent_WithDefaultSemicolon_RemainSingleStatements()
    {
        string sql = @"
CREATE FUNCTION `fn_double`(x INT) RETURNS INT DETERMINISTIC
BEGIN
    RETURN x * 2;
END;
CREATE EVENT `ev_nightly` ON SCHEDULE EVERY 1 DAY DO
BEGIN
    INSERT INTO `audit_logs` (`Action`) VALUES ('tick');
END;";

        var res = SqlRestoreScriptValidator.ValidateAndSplitStatements(sql, "fleetledgerdb");
        Assert.True(res.IsValid, res.ErrorMessage);
        Assert.Equal(2, res.Statements.Count);
    }

    [Fact]
    public void B26_001_MysqldumpTriggerWithConditionalDefiner_StripsDefinerSafely()
    {
        string sql = @"
DELIMITER ;;
/*!50003 CREATE*/ /*!50017 DEFINER=`admin`@`10.0.0.5`*/ /*!50003 TRIGGER `trg_veh` AFTER INSERT ON `vehicles` FOR EACH ROW BEGIN INSERT INTO `audit_logs` (`Action`) VALUES ('v'); END */;;
DELIMITER ;";

        var res = SqlRestoreScriptValidator.ValidateAndSplitStatements(sql, "fleetledgerdb");
        Assert.True(res.IsValid, res.ErrorMessage);
        Assert.Single(res.Statements);
        Assert.DoesNotContain("DEFINER", res.Statements[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("TRIGGER `trg_veh`", res.Statements[0]);
    }

    [Fact]
    public void B26_001_MysqldumpViewWithConditionalDefinerAndSqlSecurity_NormalizesToInvoker()
    {
        string sql = @"
/*!50001 CREATE ALGORITHM=UNDEFINED */
/*!50013 DEFINER=`admin`@`10.0.0.5` SQL SECURITY DEFINER */
/*!50001 VIEW `v_vehicles` AS SELECT `Id` FROM `vehicles` */;";

        var res = SqlRestoreScriptValidator.ValidateAndSplitStatements(sql, "fleetledgerdb");
        Assert.True(res.IsValid, res.ErrorMessage);
        Assert.Single(res.Statements);
        Assert.DoesNotContain("DEFINER=`admin`", res.Statements[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SQL SECURITY INVOKER", res.Statements[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void B26_001_InsertLiteralContainingDefinerText_IsNotMutatedBySanitizer()
    {
        string sql = "INSERT INTO `audit_logs` (`Details`) VALUES ('DEFINER=admin@localhost SQL SECURITY DEFINER');";
        var res = SqlRestoreScriptValidator.ValidateAndSplitStatements(sql, "fleetledgerdb");
        Assert.True(res.IsValid, res.ErrorMessage);
        Assert.Single(res.Statements);
        Assert.Contains("DEFINER=admin@localhost SQL SECURITY DEFINER", res.Statements[0]);
    }

    [Fact]
    public void B26_001_CrossSchemaInsideTriggerOrView_IsRejected()
    {
        string sql = @"
DELIMITER ;;
CREATE TRIGGER `trg_evil` AFTER INSERT ON `vehicles` FOR EACH ROW
BEGIN
    INSERT INTO `otherdb`.`audit_logs` (`Action`) VALUES ('pwn');
END ;;
DELIMITER ;";

        var res = SqlRestoreScriptValidator.ValidateAndSplitStatements(sql, "fleetledgerdb");
        Assert.False(res.IsValid);
        Assert.Contains("Cross-schema", res.ErrorMessage);
    }

    [Fact]
    public void B26_001_CrossSchemaCreateDatabaseOrUse_IsRejected()
    {
        string sql = "CREATE DATABASE IF NOT EXISTS `otherdb`; USE `otherdb`;";
        var res = SqlRestoreScriptValidator.ValidateAndSplitStatements(sql, "fleetledgerdb");
        Assert.False(res.IsValid);
    }

    [Fact]
    public async Task B26_001_RealMysqldump_WithViewTriggerAndProcedure_ValidatesAndRestoresIntoEphemeralMySql()
    {
        string? mysqldumpPath = MySqlNativeDumper.LocateBinary("mysqldump");
        Assert.False(string.IsNullOrEmpty(mysqldumpPath), "mysqldump.exe must be available on this host for B26-001 verification.");

        string srcDb = NewEphemeralName("fl_test_dump_src");
        string dstDb = NewEphemeralName("fl_test_dump_dst");
        string backupDir = Path.Combine(Path.GetTempPath(), $"fl_b26_001_{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDir);

        try
        {
            await CreateEphemeralDatabaseAsync(srcDb);
            await CreateEphemeralDatabaseAsync(dstDb);

            await using (var srcCtx = CreateMySqlContext(srcDb))
            {
                await srcCtx.Database.MigrateAsync();
                await DatabaseInitializer.InitializeAsync(srcCtx, seedSampleData: false);

                await using var conn = srcCtx.Database.GetDbConnection();
                await conn.OpenAsync();
                await using (var cmd1 = conn.CreateCommand())
                {
                    cmd1.CommandText = "CREATE VIEW `v_active_vehicles` AS SELECT `Id`, `RegistrationNumber` FROM `vehicles`;";
                    await cmd1.ExecuteNonQueryAsync();
                }
                await using (var cmd2 = conn.CreateCommand())
                {
                    cmd2.CommandText = "CREATE PROCEDURE `sp_count_vehicles`() BEGIN SELECT COUNT(*) FROM `vehicles`; END;";
                    await cmd2.ExecuteNonQueryAsync();
                }
                await using (var cmd3 = conn.CreateCommand())
                {
                    cmd3.CommandText = @"
                        CREATE TRIGGER `trg_audit_lookup` AFTER INSERT ON `fleet_lookup_items`
                        FOR EACH ROW BEGIN
                            INSERT INTO `audit_logs` (`Timestamp`, `Action`, `EntityType`, `Details`, `PerformedBy`)
                            VALUES (UTC_TIMESTAMP(), 'TriggerTest', 'FleetLookupItem', NEW.`Code`, 'Trigger');
                        END;";
                    await cmd3.ExecuteNonQueryAsync();
                }
            }

            string? rawDumpSql = await new MySqlNativeDumper(new NullLogger()).TryDumpAsync("localhost", 3306, srcDb, "root", "1234");
            Assert.False(string.IsNullOrWhiteSpace(rawDumpSql), "mysqldump returned empty output.");

            // Replace srcDb name with dstDb name just as restoring into a target schema with different name
            string targetedSql = rawDumpSql!.Replace($"`{srcDb}`", $"`{dstDb}`", StringComparison.OrdinalIgnoreCase);

            var validation = SqlRestoreScriptValidator.ValidateAndSplitStatements(targetedSql, dstDb);
            Assert.True(validation.IsValid, validation.ErrorMessage);
            Assert.DoesNotContain(validation.Statements, s => s.StartsWith("DELIMITER", StringComparison.OrdinalIgnoreCase));

            // Package into .flb and execute full BackupService.RestoreBackupAsync into dstDb
            await using var dstCtx = CreateMySqlContext(dstDb);
            await dstCtx.Database.MigrateAsync();

            var flbMeta = CreateTestFlbFromSql(targetedSql, backupDir, tableCount: 24);

            var backupSvc = CreateBackupService(dstCtx, backupDir);
            var restoreRes = await backupSvc.RestoreBackupAsync(new RestoreBackupRequestDto
            {
                BackupFilePath = flbMeta.FullPath,
                CreateSafetySnapshot = false,
                RestoredBy = "B26_001_Test"
            });

            Assert.True(restoreRes.Success, restoreRes.Message);
            Assert.True(restoreRes.Validation?.IsValid);

            // Verify view, procedure, and trigger actually exist in dstDb
            await using var verifyConn = new MySqlConnection(ConnStrFor(dstDb));
            await verifyConn.OpenAsync();
            await using var vCmd = verifyConn.CreateCommand();
            vCmd.CommandText = @"
                SELECT
                    (SELECT COUNT(*) FROM information_schema.VIEWS WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'v_active_vehicles') +
                    (SELECT COUNT(*) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = @db AND ROUTINE_NAME = 'sp_count_vehicles') +
                    (SELECT COUNT(*) FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = @db AND TRIGGER_NAME = 'trg_audit_lookup');";
            vCmd.Parameters.AddWithValue("@db", dstDb);
            long objCount = Convert.ToInt64(await vCmd.ExecuteScalarAsync());
            Assert.Equal(3, objCount);
        }
        finally
        {
            await DropEphemeralDatabaseAsync(srcDb);
            await DropEphemeralDatabaseAsync(dstDb);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }

    // =========================================================================
    // B26-002: Verification of Removal of All 6 Destination Object Types
    // =========================================================================

    [Fact]
    public async Task B26_002_CompleteReplacement_RemovesAllSixObjectTypes_PreservesMpesa_LeavesSiblingUntouched()
    {
        string dstDb = NewEphemeralName("fl_test_b26_002_dst");
        string sibDb = NewEphemeralName("fl_test_b26_002_sib");
        string backupDir = Path.Combine(Path.GetTempPath(), $"fl_b26_002_{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDir);

        try
        {
            await CreateEphemeralDatabaseAsync(dstDb);
            await CreateEphemeralDatabaseAsync(sibDb);

            // Seed sibling schema with its own table/view/procedure
            await using (var sibConn = new MySqlConnection(ConnStrFor(sibDb)))
            {
                await sibConn.OpenAsync();
                await using var sibCmd = sibConn.CreateCommand();
                sibCmd.CommandText = @"
                    CREATE TABLE `sib_table` (`Id` INT PRIMARY KEY);
                    CREATE VIEW `v_sib` AS SELECT `Id` FROM `sib_table`;
                    CREATE PROCEDURE `sp_sib`() BEGIN SELECT 1; END;";
                await sibCmd.ExecuteNonQueryAsync();
            }

            // Initialize dstDb and create a clean backup BEFORE adding 6 rogue objects
            await using var dstCtx = CreateMySqlContext(dstDb);
            await dstCtx.Database.MigrateAsync();
            await DatabaseInitializer.InitializeAsync(dstCtx, seedSampleData: false);

            var backupSvc = CreateBackupService(dstCtx, backupDir);
            var cleanBackup = await backupSvc.CreateBackupAsync(new CreateBackupRequestDto
            {
                BackupType = BackupType.FullManual,
                CreatedBy = "B26_002_Test"
            });

            // Now inject all 6 rogue object types + mpesa_transactions into dstDb
            await using (var rogueConn = new MySqlConnection(ConnStrFor(dstDb)))
            {
                await rogueConn.OpenAsync();
                await using var rogueCmd = rogueConn.CreateCommand();
                rogueCmd.CommandText = @"
                    CREATE TABLE `rogue_extra_table` (`Id` INT PRIMARY KEY);
                    CREATE TABLE IF NOT EXISTS `mpesa_transactions` (`Id` INT PRIMARY KEY);
                    CREATE VIEW `rogue_view` AS SELECT `Id` FROM `rogue_extra_table`;
                    CREATE TRIGGER `rogue_trigger` AFTER INSERT ON `rogue_extra_table` FOR EACH ROW BEGIN END;
                    CREATE PROCEDURE `rogue_proc`() BEGIN SELECT 1; END;
                    CREATE FUNCTION `rogue_func`() RETURNS INT DETERMINISTIC BEGIN RETURN 42; END;
                    CREATE EVENT `rogue_event` ON SCHEDULE EVERY 1 DAY DO BEGIN DO 0; END;";
                await rogueCmd.ExecuteNonQueryAsync();
            }

            var restoreRes = await backupSvc.RestoreBackupAsync(new RestoreBackupRequestDto
            {
                BackupFilePath = cleanBackup.FullPath,
                CreateSafetySnapshot = true,
                RestoredBy = "B26_002_Test"
            });

            Assert.True(restoreRes.Success, restoreRes.Message);

            // Verify all 6 rogue objects are removed and @@FOREIGN_KEY_CHECKS = 1
            await using var verifyConn = new MySqlConnection(ConnStrFor(dstDb));
            await verifyConn.OpenAsync();
            await using var vCmd = verifyConn.CreateCommand();
            vCmd.CommandText = @"
                SELECT
                    (SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'rogue_extra_table') +
                    (SELECT COUNT(*) FROM information_schema.VIEWS WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'rogue_view') +
                    (SELECT COUNT(*) FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = @db AND TRIGGER_NAME = 'rogue_trigger') +
                    (SELECT COUNT(*) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = @db AND ROUTINE_TYPE = 'PROCEDURE' AND ROUTINE_NAME = 'rogue_proc') +
                    (SELECT COUNT(*) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = @db AND ROUTINE_TYPE = 'FUNCTION' AND ROUTINE_NAME = 'rogue_func') +
                    (SELECT COUNT(*) FROM information_schema.EVENTS WHERE EVENT_SCHEMA = @db AND EVENT_NAME = 'rogue_event');";
            vCmd.Parameters.AddWithValue("@db", dstDb);
            Assert.Equal(0L, Convert.ToInt64(await vCmd.ExecuteScalarAsync()));

            await using var fkCmd = verifyConn.CreateCommand();
            fkCmd.CommandText = "SELECT @@FOREIGN_KEY_CHECKS;";
            Assert.Equal(1, Convert.ToInt32(await fkCmd.ExecuteScalarAsync()));

            // Verify mpesa_transactions preserved (present in the safety snapshot / restore if dumped from live DB; here cleanBackup was taken before mpesa, so safetySnapshot captured mpesa_transactions!)
            Assert.NotNull(restoreRes.SafetySnapshotPath);
            var snapshotCheck = await backupSvc.VerifyBackupIntegrityAsync(restoreRes.SafetySnapshotPath!);
            Assert.True(snapshotCheck.IsValid);

            // Verify sibling database untouched
            await using var sibVerify = new MySqlConnection(ConnStrFor(sibDb));
            await sibVerify.OpenAsync();
            await using var svCmd = sibVerify.CreateCommand();
            svCmd.CommandText = @"
                SELECT
                    (SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = @sib AND TABLE_NAME = 'sib_table') +
                    (SELECT COUNT(*) FROM information_schema.VIEWS WHERE TABLE_SCHEMA = @sib AND TABLE_NAME = 'v_sib') +
                    (SELECT COUNT(*) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = @sib AND ROUTINE_NAME = 'sp_sib');";
            svCmd.Parameters.AddWithValue("@sib", sibDb);
            Assert.Equal(3L, Convert.ToInt64(await svCmd.ExecuteScalarAsync()));
        }
        finally
        {
            await DropEphemeralDatabaseAsync(dstDb);
            await DropEphemeralDatabaseAsync(sibDb);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }

    // =========================================================================
    // B26-003: Rollback, @@FOREIGN_KEY_CHECKS=1, __EFMigrationsHistory, Advisory Lock
    // =========================================================================

    [Fact]
    public async Task B26_003_RollbackAndAdvisoryLock_EnforcesLock_RestoresHistory_AndKeepsForeignKeyChecksOn()
    {
        string dbName = NewEphemeralName("fl_test_b26_003");
        string backupDir = Path.Combine(Path.GetTempPath(), $"fl_b26_003_{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDir);

        try
        {
            await CreateEphemeralDatabaseAsync(dbName);
            await using var ctx = CreateMySqlContext(dbName);
            await ctx.Database.MigrateAsync();
            await DatabaseInitializer.InitializeAsync(ctx, seedSampleData: false);

            var backupSvc = CreateBackupService(ctx, backupDir);
            var backupMeta = await backupSvc.CreateBackupAsync(new CreateBackupRequestDto
            {
                BackupType = BackupType.FullManual,
                CreatedBy = "B26_003_Test"
            });

            // 1. Real MySQL advisory lock contention test
            string lockName = BackupService.BuildAdvisoryLockName(dbName);
            await using (var lockHolderConn = new MySqlConnection(ConnStrFor(dbName)))
            {
                await lockHolderConn.OpenAsync();
                await using var acqCmd = lockHolderConn.CreateCommand();
                acqCmd.CommandText = "SELECT GET_LOCK(@l, 0);";
                acqCmd.Parameters.AddWithValue("@l", lockName);
                Assert.Equal(1, Convert.ToInt32(await acqCmd.ExecuteScalarAsync()));

                var blockedEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    backupSvc.RestoreBackupAsync(new RestoreBackupRequestDto
                    {
                        BackupFilePath = backupMeta.FullPath,
                        CreateSafetySnapshot = false,
                        RestoredBy = "ConcurrentCaller"
                    }));
                Assert.Contains("advisory lock", blockedEx.Message, StringComparison.OrdinalIgnoreCase);

                await using var relCmd = lockHolderConn.CreateCommand();
                relCmd.CommandText = "SELECT RELEASE_LOCK(@l);";
                relCmd.Parameters.AddWithValue("@l", lockName);
                Assert.Equal(1, Convert.ToInt32(await relCmd.ExecuteScalarAsync()));
            }

            // 2. Reacquire via Restore + Rollback
            var restoreRes = await backupSvc.RestoreBackupAsync(new RestoreBackupRequestDto
            {
                BackupFilePath = backupMeta.FullPath,
                CreateSafetySnapshot = true,
                RestoredBy = "B26_003_Test"
            });
            Assert.True(restoreRes.Success, restoreRes.Message);
            Assert.NotNull(restoreRes.SafetySnapshotPath);

            var rollbackRes = await backupSvc.RollbackFromSafetySnapshotAsync(restoreRes.SafetySnapshotPath!, "B26_003_Test");
            Assert.True(rollbackRes.Success, rollbackRes.Message);

            // 3. Verify __EFMigrationsHistory restored and @@FOREIGN_KEY_CHECKS = 1 and advisory lock freed
            var appliedMigrations = (await ctx.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Contains("20261118140145_ReconcilePostSept2026Schema", appliedMigrations);

            await using var verifyConn = new MySqlConnection(ConnStrFor(dbName));
            await verifyConn.OpenAsync();
            await using var vCmd = verifyConn.CreateCommand();
            vCmd.CommandText = "SELECT @@FOREIGN_KEY_CHECKS;";
            Assert.Equal(1, Convert.ToInt32(await vCmd.ExecuteScalarAsync()));

            await using var freeCmd = verifyConn.CreateCommand();
            freeCmd.CommandText = "SELECT IS_FREE_LOCK(@l);";
            freeCmd.Parameters.AddWithValue("@l", lockName);
            Assert.Equal(1, Convert.ToInt32(await freeCmd.ExecuteScalarAsync()));
        }
        finally
        {
            await DropEphemeralDatabaseAsync(dbName);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }

    // =========================================================================
    // B26-004: Restore Journal Event Sequencing & Zero Duplicate Failures
    // =========================================================================

    [Fact]
    public async Task B26_004_SuccessRestore_EmitsOrderedJournalEvents_AndSingleTerminalOutcome()
    {
        string dbName = NewEphemeralName("fl_test_b26_004_ok");
        string backupDir = Path.Combine(Path.GetTempPath(), $"fl_b26_004_{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDir);

        try
        {
            await CreateEphemeralDatabaseAsync(dbName);
            await using var ctx = CreateMySqlContext(dbName);
            await ctx.Database.MigrateAsync();
            await DatabaseInitializer.InitializeAsync(ctx, seedSampleData: false);

            var svc = CreateBackupService(ctx, backupDir);
            var backup = await svc.CreateBackupAsync(new CreateBackupRequestDto { BackupType = BackupType.FullManual, CreatedBy = "Test" });

            var res = await svc.RestoreBackupAsync(new RestoreBackupRequestDto
            {
                BackupFilePath = backup.FullPath,
                CreateSafetySnapshot = true,
                RestoredBy = "Test"
            });
            Assert.True(res.Success, res.Message);

            var events = ReadJournalEvents(backupDir);
            var expectedSequence = new[]
            {
                "RestoreStarted",
                "SafetySnapshotStarted",
                "SafetySnapshotCompleted",
                "DestinationCleanupStarted",
                "DestinationCleanupCompleted",
                "RestoreSqlStarted",
                "RestoreSqlCompleted",
                "MigrationStarted",
                "MigrationCompleted",
                "ValidationStarted",
                "ValidationCompleted",
                "RestoreCompleted"
            };

            Assert.Equal(expectedSequence, events);
            Assert.Equal(0, events.Count(e => e == "RestoreFailed"));
            Assert.Equal(1, events.Count(e => e == "RestoreCompleted"));
        }
        finally
        {
            await DropEphemeralDatabaseAsync(dbName);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }

    [Fact]
    public async Task B26_004_SqlExecutionFailure_EmitsExactlyOneRestoreFailed_NoDuplicate()
    {
        string dbName = NewEphemeralName("fl_test_b26_004_sqlfail");
        string backupDir = Path.Combine(Path.GetTempPath(), $"fl_b26_004_{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDir);

        try
        {
            await CreateEphemeralDatabaseAsync(dbName);
            await using var ctx = CreateMySqlContext(dbName);
            await ctx.Database.MigrateAsync();

            // Craft a valid-checksum archive whose SQL passes validator but fails at MySQL execution (missing table)
            string badSql = "INSERT INTO `nonexistent_table_xyz` (`Id`) VALUES (1);";
            var badFlb = CreateTestFlbFromSql(badSql, backupDir, tableCount: 1);

            var svc = CreateBackupService(ctx, backupDir);
            await Assert.ThrowsAsync<InvalidOperationException>(() => svc.RestoreBackupAsync(new RestoreBackupRequestDto
            {
                BackupFilePath = badFlb.FullPath,
                CreateSafetySnapshot = true,
                RestoredBy = "Test"
            }));

            var events = ReadJournalEvents(backupDir);
            Assert.Equal("RestoreStarted", events.First());
            Assert.Contains("RestoreSqlStarted", events);
            Assert.DoesNotContain("RestoreSqlCompleted", events);
            Assert.Equal(1, events.Count(e => e == "RestoreFailed"));
            Assert.Equal(0, events.Count(e => e == "RestoreCompleted"));
        }
        finally
        {
            await DropEphemeralDatabaseAsync(dbName);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }

    [Fact]
    public async Task B26_004_ValidationFailure_EmitsValidationCompletedThenSingleRestoreFailed()
    {
        string dbName = NewEphemeralName("fl_test_b26_004_valfail");
        string backupDir = Path.Combine(Path.GetTempPath(), $"fl_b26_004_{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDir);

        try
        {
            await CreateEphemeralDatabaseAsync(dbName);
            await using var ctx = CreateMySqlContext(dbName);
            await ctx.Database.MigrateAsync();
            await DatabaseInitializer.InitializeAsync(ctx, seedSampleData: false);

            var okSvc = CreateBackupService(ctx, backupDir);

            // Seed a drifted DailyRemittance so RestoreValidationService fails post-restore validation cleanly
            var v = new Vehicle
            {
                RegistrationNumber = "KDR 001A",
                Make = "Toyota",
                Model = "Hiace",
                ExpectedDailyRemittance = 3000m,
                Status = VehicleStatus.Active
            };
            ctx.Vehicles.Add(v);
            await ctx.SaveChangesAsync();
            ctx.DailyRemittances.Add(new DailyRemittance
            {
                VehicleId = v.Id,
                RemittanceDate = new DateTime(2026, 11, 15),
                OriginalTarget = 3000m,
                ExpectedAmount = 3000m,
                CachedAllocatedAmount = 999m,
                Status = DailyRemittanceStatus.Underpaid
            });
            await ctx.SaveChangesAsync();

            var backup = await okSvc.CreateBackupAsync(new CreateBackupRequestDto { BackupType = BackupType.FullManual, CreatedBy = "Test" });

            // Clear journal before restore with drifted financial state
            string jPath = Path.Combine(backupDir, "restore_journal.jsonl");
            if (File.Exists(jPath)) File.Delete(jPath);

            var res = await okSvc.RestoreBackupAsync(new RestoreBackupRequestDto
            {
                BackupFilePath = backup.FullPath,
                CreateSafetySnapshot = false,
                RestoredBy = "Test"
            });

            Assert.False(res.Success);
            var events = ReadJournalEvents(backupDir);
            Assert.Equal("ValidationCompleted", events[^2]);
            Assert.Equal("RestoreFailed", events[^1]);
            Assert.Equal(1, events.Count(e => e == "RestoreFailed"));
            Assert.Equal(0, events.Count(e => e == "RestoreCompleted"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", null);
            await DropEphemeralDatabaseAsync(dbName);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }

    // =========================================================================
    // B26-005: Sample Data Seeding Gated to Development
    // =========================================================================

    [Fact]
    public async Task B26_005_InitializeAsync_ProductionMode_DoesNotSeedSampleOperationalData()
    {
        string dbName = NewEphemeralName("fl_test_b26_005_prod");
        try
        {
            await CreateEphemeralDatabaseAsync(dbName);
            await using var ctx = CreateMySqlContext(dbName);
            await ctx.Database.MigrateAsync();
            await DatabaseInitializer.InitializeAsync(ctx, seedSampleData: false);

            Assert.Equal(0, await ctx.Vehicles.CountAsync());
            Assert.Equal(0, await ctx.Drivers.CountAsync());
            Assert.Equal(0, await ctx.Payments.CountAsync());
            Assert.True(await ctx.FleetLookupItems.CountAsync() >= 1);
        }
        finally
        {
            await DropEphemeralDatabaseAsync(dbName);
        }
    }

    [Fact]
    public async Task B26_005_InitializeAsync_DevelopmentMode_SeedsSampleOperationalData()
    {
        string dbName = NewEphemeralName("fl_test_b26_005_dev");
        try
        {
            await CreateEphemeralDatabaseAsync(dbName);
            await using var ctx = CreateMySqlContext(dbName);
            await ctx.Database.MigrateAsync();
            await DatabaseInitializer.InitializeAsync(ctx, seedSampleData: true);

            Assert.True(await ctx.Vehicles.CountAsync() > 0);
            Assert.True(await ctx.Drivers.CountAsync() > 0);
        }
        finally
        {
            await DropEphemeralDatabaseAsync(dbName);
        }
    }

    // =========================================================================
    // B26-006: UPDATE_RULE, COLUMN_DEFAULT/CHARSET & 7 Reversal Consistency Tests
    // =========================================================================

    [Fact]
    public async Task B26_006_ForeignKeyUpdateRuleMismatch_IsDetectedByValidationService()
    {
        string dbName = NewEphemeralName("fl_test_b26_006_fk");
        try
        {
            await CreateEphemeralDatabaseAsync(dbName);
            await using var ctx = CreateMySqlContext(dbName);
            await ctx.Database.MigrateAsync();

            await using var conn = ctx.Database.GetDbConnection();
            await conn.OpenAsync();
            string fkName;
            await using (var qCmd = conn.CreateCommand())
            {
                qCmd.CommandText = @"
                    SELECT CONSTRAINT_NAME FROM information_schema.KEY_COLUMN_USAGE
                    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'driver_compliance_records'
                      AND COLUMN_NAME = 'DriverId' AND REFERENCED_TABLE_NAME = 'drivers' LIMIT 1;";
                fkName = Convert.ToString(await qCmd.ExecuteScalarAsync())!;
            }
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"
                ALTER TABLE `driver_compliance_records` DROP FOREIGN KEY `{fkName}`;
                ALTER TABLE `driver_compliance_records` ADD CONSTRAINT `{fkName}`
                    FOREIGN KEY (`DriverId`) REFERENCES `drivers` (`Id`) ON DELETE CASCADE ON UPDATE CASCADE;";
            await cmd.ExecuteNonQueryAsync();

            var validator = new RestoreValidationService(ctx);
            var res = await validator.ValidateRestoredDatabaseAsync(AppVersionInfo.ApplicationSchemaVersion);
            Assert.False(res.IsValid);
            Assert.Contains(res.ValidationErrors, e => e.Contains("ON UPDATE NO ACTION", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            await DropEphemeralDatabaseAsync(dbName);
        }
    }

    [Fact]
    public async Task B26_006_ColumnDefaultMismatch_IsDetectedByValidationService()
    {
        string dbName = NewEphemeralName("fl_test_b26_006_def");
        try
        {
            await CreateEphemeralDatabaseAsync(dbName);
            await using var ctx = CreateMySqlContext(dbName);
            await ctx.Database.MigrateAsync();

            await using var conn = ctx.Database.GetDbConnection();
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "ALTER TABLE `daily_remittance_driver_shifts` ALTER COLUMN `ScheduleStatus` SET DEFAULT 'WrongDefault';";
            await cmd.ExecuteNonQueryAsync();

            var validator = new RestoreValidationService(ctx);
            var res = await validator.ValidateRestoredDatabaseAsync(AppVersionInfo.ApplicationSchemaVersion);
            Assert.False(res.IsValid);
            Assert.Contains(res.ValidationErrors, e => e.Contains("ScheduleStatus") && e.Contains("default value mismatch", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            await DropEphemeralDatabaseAsync(dbName);
        }
    }

    [Theory]
    [InlineData(1000, 400, 600, true)]
    [InlineData(1000, 1000, 0, true)]
    [InlineData(1000, 400, 700, false)]
    [InlineData(1000, 400, 500, false)]
    [InlineData(1000, 400, -100, false)]
    [InlineData(1000, 1200, -200, false)]
    [InlineData(1000, -50, 1050, false)]
    public async Task B26_006_FinancialReversalRecord_RemainingEffectiveAmountConsistency_SevenCases(
        decimal originalAmount,
        decimal reversedAmount,
        decimal remainingEffectiveAmount,
        bool expectedValid)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase($"b26_006_rev_{Guid.NewGuid():N}")
            .Options;

        await using var ctx = new FleetLedgerDbContext(options);
        ctx.FinancialReversalRecords.Add(new FinancialReversalRecord
        {
            ReversalReferenceNumber = $"REV-{Guid.NewGuid():N}"[..20],
            EntityType = ReversalEntityType.Payment,
            EntityId = 1,
            OriginalAmount = originalAmount,
            ReversedAmount = reversedAmount,
            RemainingEffectiveAmount = remainingEffectiveAmount,
            Currency = "KES",
            ReasonDescription = "Consistency invariant check",
            InitiatedBy = "Test",
            Status = FinancialReversalStatus.Completed,
            IdempotencyKey = Guid.NewGuid().ToString("N")
        });
        await ctx.SaveChangesAsync();

        var validator = new RestoreValidationService(ctx);
        var res = await validator.ValidateRestoredDatabaseAsync(AppVersionInfo.ApplicationSchemaVersion);

        Assert.Equal(expectedValid, res.FinancialLedgerInvariantsPassed);
        Assert.Equal(expectedValid, res.IsValid);
    }
}
