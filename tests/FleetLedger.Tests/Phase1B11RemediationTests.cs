using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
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
public class Phase1B11RemediationTests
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

    private static BackupService CreateBackupService(FleetLedgerDbContext db, string backupDir)
    {
        Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", backupDir);
        return new BackupService(db, new NullLogger(), new AuditService(db));
    }

    private static BackupMetadataDto CreateTestFlbFromSql(string sqlScript, string backupDir, int tableCount = 24)
    {
        Directory.CreateDirectory(backupDir);
        var manifest = new BackupManifest
        {
            ApplicationVersion = AppVersionInfo.Version,
            BuildNumber = AppVersionInfo.BuildNumber,
            SchemaVersion = AppVersionInfo.ApplicationSchemaVersion,
            CreatedAtUtc = DateTime.UtcNow,
            CreatedBy = "Phase1B11Test",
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
    // AUD-10-01: Fail-Closed Conflict-Rejecting Environment Policy (Full Matrix)
    // =========================================================================

    [Theory]
    [InlineData(null, null, null, false)]
    [InlineData("Production", "Production", "Production", false)]
    [InlineData("Staging", "Staging", "Staging", false)]
    [InlineData("Development", "Development", "Development", true)]
    [InlineData("Production", "Development", "Development", false)]
    [InlineData("Development", "Production", "Production", false)]
    [InlineData(null, "Development", "Production", false)]
    [InlineData("Invalid", "Development", "Development", false)]
    [InlineData("Development", null, null, true)]
    [InlineData(null, "Development", null, true)]
    [InlineData("Development", "Development", null, true)]
    [InlineData("Production", null, "Development", false)]
    [InlineData("", "Development", "Development", true)]
    [InlineData("  development  ", "  DEVELOPMENT ", null, true)]
    [InlineData("Testing", "Development", "Development", false)]
    public void AUD10_01_EnvironmentVariableConflictMatrix_AlwaysFailsClosed(
        string? fleetEnv,
        string? dotnetEnv,
        string? aspnetEnv,
        bool expected)
    {
        var emptyConfig = new ConfigurationBuilder().Build();
        bool actual = DatabaseInitializationPolicy.ShouldSeedSampleData(
            emptyConfig,
            key => key switch
            {
                "FLEETLEDGER_ENVIRONMENT" => fleetEnv,
                "DOTNET_ENVIRONMENT" => dotnetEnv,
                "ASPNETCORE_ENVIRONMENT" => aspnetEnv,
                _ => null
            });

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("Development", "Development", null, true)]
    [InlineData("Development", "Production", null, false)]
    [InlineData("Development", null, "Staging", false)]
    [InlineData(null, "Development", "Production", false)]
    [InlineData(null, "  development ", "DEVELOPMENT", true)]
    public void AUD10_01_ConfigurationAndEnvVarConflicts_AlwaysFailClosed(
        string? fleetEnv,
        string? configEnv,
        string? configFleetEnv,
        bool expected)
    {
        var dict = new Dictionary<string, string?>();
        if (configEnv != null) dict["Environment"] = configEnv;
        if (configFleetEnv != null) dict["FleetLedger:Environment"] = configFleetEnv;

        var config = new ConfigurationBuilder().AddInMemoryCollection(dict).Build();
        bool actual = DatabaseInitializationPolicy.ShouldSeedSampleData(
            config,
            key => key == "FLEETLEDGER_ENVIRONMENT" ? fleetEnv : null);

        Assert.Equal(expected, actual);
    }

    // =========================================================================
    // AUD-03: Collision Detection + Durable Crash-Safe Recovery & Idempotency
    // =========================================================================

    [Fact]
    public async Task AUD03_PrimaryKeyIdCollision_AbortsRestoreSafely_LogsCollision_AndPreservesSnapshot()
    {
        string dbName = NewEphemeralName("fl_aud03_pkcol");
        string backupDir = Path.Combine(Path.GetTempPath(), $"fl_aud03_pkcol_{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDir);

        try
        {
            await CreateEphemeralDatabaseAsync(dbName);
            await using var ctx = CreateMySqlContext(dbName);
            await ctx.Database.MigrateAsync();

            // Seed Id=1 in backup A
            await using (var conn = new MySqlConnection(ConnStrFor(dbName)))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    INSERT INTO `mpesa_transactions` (`Id`, `TransId`, `TransactionType`, `TransTime`, `TransAmount`, `BusinessShortCode`, `BillRefNumber`, `Msisdn`, `FirstName`, `RawPayload`, `ReceivedAt`, `IsSimulation`, `ProcessingStatus`, `RetryCount`, `MatchingConfidence`, `CreatedAt`)
                    VALUES (1, 'MPESA_BACKUP_01', 'Pay Bill', UTC_TIMESTAMP(), 1500.00, '174379', 'KDA101Z', '254711000001', 'BackupUser', '{}', UTC_TIMESTAMP(), 0, 'Processed', 0, 1.00, UTC_TIMESTAMP());";
                await cmd.ExecuteNonQueryAsync();
            }

            var svc = CreateBackupService(ctx, backupDir);
            var backupWithId1 = await svc.CreateBackupAsync(new CreateBackupRequestDto { BackupType = BackupType.FullManual, CreatedBy = "Test" });

            // Mutate live DB so Id=1 has a DIFFERENT TransId/Amount (PK collision)
            await using (var conn = new MySqlConnection(ConnStrFor(dbName)))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE `mpesa_transactions` SET `TransId` = 'MPESA_LIVE_CONFLICT', `TransAmount` = 9900.00 WHERE `Id` = 1;";
                await cmd.ExecuteNonQueryAsync();
            }

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.RestoreBackupAsync(new RestoreBackupRequestDto
            {
                BackupFilePath = backupWithId1.FullPath,
                CreateSafetySnapshot = true,
                RestoredBy = "Test"
            }));

            Assert.Contains("PrimaryKeyIdCollision", ex.Message);
            var events = ReadJournalEvents(backupDir);
            Assert.Contains("MpesaCollisionDetected", events);
            Assert.Equal(1, events.Count(e => e == "RestoreFailed"));

            // Roll back via safety snapshot and verify original live row is intact
            string snapshot = Directory.GetFiles(backupDir, "pre_restore_safety_snapshot_*.flb").OrderByDescending(File.GetCreationTimeUtc).First();
            var rb = await svc.RollbackFromSafetySnapshotAsync(snapshot, "Test");
            Assert.True(rb.Success, rb.Message);

            await using var vConn = new MySqlConnection(ConnStrFor(dbName));
            await vConn.OpenAsync();
            await using var vCmd = vConn.CreateCommand();
            vCmd.CommandText = "SELECT COUNT(*) FROM `mpesa_transactions` WHERE `Id` = 1 AND `TransId` = 'MPESA_LIVE_CONFLICT' AND `TransAmount` = 9900.00;";
            Assert.Equal(1L, Convert.ToInt64(await vCmd.ExecuteScalarAsync()));
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", null);
            await DropEphemeralDatabaseAsync(dbName);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }

    [Fact]
    public async Task AUD03_UniqueTransIdCollision_AbortsRestoreSafely_AndLogsCollision()
    {
        string dbName = NewEphemeralName("fl_aud03_tidcol");
        string backupDir = Path.Combine(Path.GetTempPath(), $"fl_aud03_tidcol_{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDir);

        try
        {
            await CreateEphemeralDatabaseAsync(dbName);
            await using var ctx = CreateMySqlContext(dbName);
            await ctx.Database.MigrateAsync();

            await using (var conn = new MySqlConnection(ConnStrFor(dbName)))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    INSERT INTO `mpesa_transactions` (`Id`, `TransId`, `TransactionType`, `TransTime`, `TransAmount`, `BusinessShortCode`, `BillRefNumber`, `Msisdn`, `FirstName`, `RawPayload`, `ReceivedAt`, `IsSimulation`, `ProcessingStatus`, `RetryCount`, `MatchingConfidence`, `CreatedAt`)
                    VALUES (1, 'MPESA_DUP_TX', 'Pay Bill', UTC_TIMESTAMP(), 1500.00, '174379', 'KDA101Z', '254711000001', 'BackupUser', '{}', UTC_TIMESTAMP(), 0, 'Processed', 0, 1.00, UTC_TIMESTAMP());";
                await cmd.ExecuteNonQueryAsync();
            }

            var svc = CreateBackupService(ctx, backupDir);
            var backup = await svc.CreateBackupAsync(new CreateBackupRequestDto { BackupType = BackupType.FullManual, CreatedBy = "Test" });

            // Change live row to Id=99 with the SAME TransId ('MPESA_DUP_TX') and different amount
            await using (var conn = new MySqlConnection(ConnStrFor(dbName)))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    DELETE FROM `mpesa_transactions` WHERE `Id` = 1;
                    INSERT INTO `mpesa_transactions` (`Id`, `TransId`, `TransactionType`, `TransTime`, `TransAmount`, `BusinessShortCode`, `BillRefNumber`, `Msisdn`, `FirstName`, `RawPayload`, `ReceivedAt`, `IsSimulation`, `ProcessingStatus`, `RetryCount`, `MatchingConfidence`, `CreatedAt`)
                    VALUES (99, 'MPESA_DUP_TX', 'Pay Bill', UTC_TIMESTAMP(), 4400.00, '174379', 'KDB202Z', '254711000099', 'LiveUser', '{}', UTC_TIMESTAMP(), 0, 'Processed', 0, 1.00, UTC_TIMESTAMP());";
                await cmd.ExecuteNonQueryAsync();
            }

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.RestoreBackupAsync(new RestoreBackupRequestDto
            {
                BackupFilePath = backup.FullPath,
                CreateSafetySnapshot = true,
                RestoredBy = "Test"
            }));

            Assert.Contains("UniqueTransIdCollision", ex.Message);
            Assert.Contains("MpesaCollisionDetected", ReadJournalEvents(backupDir));
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", null);
            await DropEphemeralDatabaseAsync(dbName);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }

    [Fact]
    public async Task AUD03_InterruptedRestoreAfterCleanup_FreshSessionRecoveryFromDiskArtifact_IsDurableAndIdempotent()
    {
        string dbName = NewEphemeralName("fl_aud03_crash");
        string backupDir = Path.Combine(Path.GetTempPath(), $"fl_aud03_crash_{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDir);

        try
        {
            await CreateEphemeralDatabaseAsync(dbName);
            await using (var ctx = CreateMySqlContext(dbName))
            {
                await ctx.Database.MigrateAsync();

                await using (var conn = new MySqlConnection(ConnStrFor(dbName)))
                {
                    await conn.OpenAsync();
                    await using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
                        INSERT INTO `mpesa_transactions` (`Id`, `TransId`, `TransactionType`, `TransTime`, `TransAmount`, `BusinessShortCode`, `BillRefNumber`, `Msisdn`, `FirstName`, `RawPayload`, `ReceivedAt`, `IsSimulation`, `ProcessingStatus`, `RetryCount`, `MatchingConfidence`, `CreatedAt`)
                        VALUES
                            (101, 'MPESA_CRASH_101', 'Pay Bill', UTC_TIMESTAMP(), 3100.00, '174379', 'KDA101Z', '254700000101', 'CrashA', '{}', UTC_TIMESTAMP(), 0, 'Processed', 0, 1.00, UTC_TIMESTAMP()),
                            (102, 'MPESA_CRASH_102', 'Pay Bill', UTC_TIMESTAMP(), 4200.00, '174379', 'KDB202Z', '254700000102', 'CrashB', '{}', UTC_TIMESTAMP(), 0, 'Processed', 0, 1.00, UTC_TIMESTAMP());";
                    await cmd.ExecuteNonQueryAsync();
                }

                // Trigger a restore that drops destination tables (including mpesa_transactions) and fails before completing
                var badFlb = CreateTestFlbFromSql("INSERT INTO `missing_table_crash_sim` (`Id`) VALUES (1);", backupDir, tableCount: 1);
                var svc = CreateBackupService(ctx, backupDir);

                await Assert.ThrowsAsync<InvalidOperationException>(() => svc.RestoreBackupAsync(new RestoreBackupRequestDto
                {
                    BackupFilePath = badFlb.FullPath,
                    CreateSafetySnapshot = false,
                    RestoredBy = "CrashSim"
                }));
            }

            // Simulate a brand-new process / MySQL session after connection loss & verify durable artifact survived on disk
            string artifactPath = Directory.GetFiles(backupDir, "mpesa_preserve_*.json").Single();
            string restoreOpId = File.ReadAllLines(Path.Combine(backupDir, "restore_journal.jsonl"))
                .Select(l => JsonDocument.Parse(l))
                .Where(d => d.RootElement.TryGetProperty("eventType", out var ev) && ev.GetString() == "RestoreStarted")
                .Select(d => d.RootElement.GetProperty("restoreOperationId").GetString()!)
                .Last();

            await using (var freshCtx = CreateMySqlContext(dbName))
            {
                var freshSvc = CreateBackupService(freshCtx, backupDir);

                // First recovery pass recreates mpesa_transactions and inserts both rows
                int inserted1 = await freshSvc.RecoverPreservedMpesaFromArtifactAsync(artifactPath, restoreOpId, "Recovery1");
                Assert.Equal(2, inserted1);

                // Second recovery pass (idempotent retry) inserts 0 duplicates
                int inserted2 = await freshSvc.RecoverPreservedMpesaFromArtifactAsync(artifactPath, restoreOpId, "Recovery2");
                Assert.Equal(0, inserted2);
            }

            await using var vConn = new MySqlConnection(ConnStrFor(dbName));
            await vConn.OpenAsync();
            await using var vCmd = vConn.CreateCommand();
            vCmd.CommandText = "SELECT COUNT(*), SUM(`TransAmount`) FROM `mpesa_transactions`;";
            await using var r = await vCmd.ExecuteReaderAsync();
            Assert.True(await r.ReadAsync());
            Assert.Equal(2L, r.GetInt64(0));
            Assert.Equal(7300.00m, r.GetDecimal(1));
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", null);
            await DropEphemeralDatabaseAsync(dbName);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }
}
