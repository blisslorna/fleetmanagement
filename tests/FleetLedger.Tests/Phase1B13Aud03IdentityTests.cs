using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Backup;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

[Collection("BackupEnvironment")]
public class Phase1B13Aud03IdentityTests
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

    private static BackupMetadataDto CreateTestFlbFromSql(string sqlScript, string backupDir, int tableCount = 1)
    {
        Directory.CreateDirectory(backupDir);
        var manifest = new BackupManifest
        {
            ApplicationVersion = AppVersionInfo.Version,
            BuildNumber = AppVersionInfo.BuildNumber,
            SchemaVersion = AppVersionInfo.ApplicationSchemaVersion,
            CreatedAtUtc = DateTime.UtcNow,
            CreatedBy = "Phase1B13Test",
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

    private static string GetLastRestoreOperationId(string backupDir, string destinationDb)
    {
        string journalPath = Path.Combine(backupDir, "restore_journal.jsonl");
        foreach (var line in File.ReadAllLines(journalPath).Reverse())
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.TryGetProperty("eventType", out var ev) &&
                ev.GetString() == "RestoreStarted" &&
                doc.RootElement.TryGetProperty("destinationDb", out var dbProp) &&
                string.Equals(dbProp.GetString(), destinationDb, StringComparison.OrdinalIgnoreCase) &&
                doc.RootElement.TryGetProperty("restoreOperationId", out var opProp))
            {
                return opProp.GetString()!;
            }
        }
        throw new InvalidOperationException($"No RestoreStarted operation ID found for '{destinationDb}'.");
    }

    private static async Task SeedAndInterruptRestoreAsync(string dbName, string backupDir, int rowId, string transId, decimal amount)
    {
        await using var ctx = CreateMySqlContext(dbName);
        await ctx.Database.MigrateAsync();

        await using (var conn = new MySqlConnection(ConnStrFor(dbName)))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"
                INSERT INTO `mpesa_transactions` (`Id`, `TransId`, `TransactionType`, `TransTime`, `TransAmount`, `BusinessShortCode`, `BillRefNumber`, `Msisdn`, `FirstName`, `RawPayload`, `ReceivedAt`, `IsSimulation`, `ProcessingStatus`, `RetryCount`, `MatchingConfidence`, `CreatedAt`)
                VALUES ({rowId}, '{transId}', 'Pay Bill', UTC_TIMESTAMP(), {amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}, '174379', 'KDA101Z', '254700000101', 'TestUser', '{{}}', UTC_TIMESTAMP(), 0, 'Processed', 0, 1.00, UTC_TIMESTAMP());";
            await cmd.ExecuteNonQueryAsync();
        }

        var badFlb = CreateTestFlbFromSql("INSERT INTO `missing_table_1b13` (`Id`) VALUES (1);", backupDir, tableCount: 1);
        var svc = CreateBackupService(ctx, backupDir);
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.RestoreBackupAsync(new RestoreBackupRequestDto
        {
            BackupFilePath = badFlb.FullPath,
            CreateSafetySnapshot = false,
            RestoredBy = "Phase1B13Test"
        }));
    }

    private static async Task<long> CountMpesaTableAndRowsAsync(string dbName)
    {
        await using var conn = new MySqlConnection(ConnStrFor(dbName));
        await conn.OpenAsync();
        await using var tblCmd = conn.CreateCommand();
        tblCmd.CommandText = "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = @db AND TABLE_NAME = 'mpesa_transactions';";
        tblCmd.Parameters.AddWithValue("@db", dbName);
        if (Convert.ToInt64(await tblCmd.ExecuteScalarAsync()) == 0)
            return -1; // Table does not exist (zero mutation)

        await using var cntCmd = conn.CreateCommand();
        cntCmd.CommandText = "SELECT COUNT(*) FROM `mpesa_transactions`;";
        return Convert.ToInt64(await cntCmd.ExecuteScalarAsync());
    }

    [Fact]
    public async Task AUD03_1B13_IdentityValidation_EnforcesDatabaseAndOperationIsolation_WithoutMutationOnReject()
    {
        string dbA = NewEphemeralName("fl_1b13_dba");
        string dbB = NewEphemeralName("fl_1b13_dbb");
        string backupDir = Path.Combine(Path.GetTempPath(), $"fl_1b13_iso_{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDir);

        try
        {
            await CreateEphemeralDatabaseAsync(dbA);
            await CreateEphemeralDatabaseAsync(dbB);

            // Interrupt restore on dbA (creates durable artifact for dbA) and dbB (creates durable artifact for dbB)
            await SeedAndInterruptRestoreAsync(dbA, backupDir, 101, "TX_1B13_A1", 3100m);
            await SeedAndInterruptRestoreAsync(dbB, backupDir, 202, "TX_1B13_B1", 4200m);

            string opA = GetLastRestoreOperationId(backupDir, dbA);
            string opB = GetLastRestoreOperationId(backupDir, dbB);
            string artifactA = Directory.GetFiles(backupDir, $"mpesa_preserve_{dbA}_*.json").Single();
            string artifactB = Directory.GetFiles(backupDir, $"mpesa_preserve_{dbB}_*.json").Single();

            await using var ctxB = CreateMySqlContext(dbB);
            var svcB = CreateBackupService(ctxB, backupDir);

            // 2. Wrong destination database: artifactA cannot recover dbB (zero DB mutation!)
            var wrongDbEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svcB.RecoverPreservedMpesaFromArtifactAsync(artifactA, opA, "Test"));
            Assert.Contains("database identity mismatch", wrongDbEx.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(-1, await CountMpesaTableAndRowsAsync(dbB));

            // 7. Renamed artifact: renaming artifactA to look like dbB still fails cross-database check!
            string renamedPath = Path.Combine(backupDir, $"mpesa_preserve_{dbB}_renamed.json");
            File.Copy(artifactA, renamedPath, overwrite: true);
            var renamedEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svcB.RecoverPreservedMpesaFromArtifactAsync(renamedPath, opA, "Test"));
            Assert.Contains("database identity mismatch", renamedEx.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(-1, await CountMpesaTableAndRowsAsync(dbB));

            // 3. Wrong restore operation identifier: artifactB with opA rejected before mutation
            var wrongOpEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svcB.RecoverPreservedMpesaFromArtifactAsync(artifactB, opA, "Test"));
            Assert.Contains("operation identity mismatch", wrongOpEx.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(-1, await CountMpesaTableAndRowsAsync(dbB));

            // 5. Missing operation identifier rejected
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svcB.RecoverPreservedMpesaFromArtifactAsync(artifactB, "", "Test"));
            Assert.Equal(-1, await CountMpesaTableAndRowsAsync(dbB));

            // 4. Missing database identity in malformed artifact rejected
            var missingDbNode = JsonNode.Parse(await File.ReadAllTextAsync(artifactB))!;
            missingDbNode["Payload"]!["DatabaseName"] = "";
            string missingDbPath = Path.Combine(backupDir, "missing_db.json");
            await File.WriteAllTextAsync(missingDbPath, missingDbNode.ToJsonString());
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svcB.RecoverPreservedMpesaFromArtifactAsync(missingDbPath, opB, "Test"));
            Assert.Equal(-1, await CountMpesaTableAndRowsAsync(dbB));

            // 6. Modified artifact identity (DatabaseName changed to dbB in artifactA without valid checksum) fails SHA-256
            var tamperedNode = JsonNode.Parse(await File.ReadAllTextAsync(artifactA))!;
            tamperedNode["Payload"]!["DatabaseName"] = dbB;
            string tamperedPath = Path.Combine(backupDir, "tampered.json");
            await File.WriteAllTextAsync(tamperedPath, tamperedNode.ToJsonString());
            var tamperEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svcB.RecoverPreservedMpesaFromArtifactAsync(tamperedPath, opA, "Test"));
            Assert.Contains("SHA-256", tamperEx.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(-1, await CountMpesaTableAndRowsAsync(dbB));

            // 1 & 9. Correct database & correct operation succeeds, and retry is idempotent!
            int ins1 = await svcB.RecoverPreservedMpesaFromArtifactAsync(artifactB, opB, "Test");
            Assert.Equal(1, ins1);
            int ins2 = await svcB.RecoverPreservedMpesaFromArtifactAsync(artifactB, opB, "Test");
            Assert.Equal(0, ins2);
            Assert.Equal(1, await CountMpesaTableAndRowsAsync(dbB));

            // 8. Previous restore artifact is marked Superseded when a new restore runs on dbB and rejected
            var badFlb2 = CreateTestFlbFromSql("INSERT INTO `missing_table_2` (`Id`) VALUES (1);", backupDir, tableCount: 1);
            await Assert.ThrowsAsync<InvalidOperationException>(() => svcB.RestoreBackupAsync(new RestoreBackupRequestDto
            {
                BackupFilePath = badFlb2.FullPath,
                CreateSafetySnapshot = false,
                RestoredBy = "Phase1B13Test"
            }));
            string opB2 = GetLastRestoreOperationId(backupDir, dbB);
            Assert.NotEqual(opB, opB2);

            // Previous artifactB is now Superseded AND belongs to opB (not opB2)
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svcB.RecoverPreservedMpesaFromArtifactAsync(artifactB, opB2, "Test"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svcB.RecoverPreservedMpesaFromArtifactAsync(artifactB, opB, "Test"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", null);
            await DropEphemeralDatabaseAsync(dbA);
            await DropEphemeralDatabaseAsync(dbB);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }
}
