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
public class Phase1B9RemediationTests
{
    private const string RootConnBase = "Server=localhost;Port=3306;User=root;Password=1234;TreatTinyAsBoolean=true;SslMode=None;AllowUserVariables=True;";

    private sealed class CapturingLogger : IAppLogger
    {
        public List<string> CriticalMessages { get; } = [];
        public void LogInfo(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogWarning(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogError(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogCritical(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null)
            => CriticalMessages.Add(message);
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

    private static BackupService CreateBackupService(FleetLedgerDbContext db, string backupDir, IAppLogger? logger = null)
    {
        Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", backupDir);
        return new BackupService(db, logger ?? new CapturingLogger(), new AuditService(db));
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
            CreatedBy = "Phase1B9Test",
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
    // AUD-05: Restore Journal Write-Failure & Rollback Failure Tests
    // =========================================================================

    [Fact]
    public async Task AUD05_UnwritableJournal_OnRestoreStarted_AbortsBeforeDestinationMutation()
    {
        string dbName = NewEphemeralName("fl_aud05_rst");
        string backupDir = Path.Combine(Path.GetTempPath(), $"fl_aud05_rst_{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDir);

        try
        {
            await CreateEphemeralDatabaseAsync(dbName);
            await using var ctx = CreateMySqlContext(dbName);
            await ctx.Database.MigrateAsync();

            var sentinelVehicle = new Vehicle
            {
                RegistrationNumber = "KDN 901A",
                Make = "Toyota",
                Model = "Hiace",
                ExpectedDailyRemittance = 3500m,
                Status = VehicleStatus.Active
            };
            ctx.Vehicles.Add(sentinelVehicle);
            await ctx.SaveChangesAsync();

            var svc = CreateBackupService(ctx, backupDir);
            var backup = await svc.CreateBackupAsync(new CreateBackupRequestDto { BackupType = BackupType.FullManual, CreatedBy = "Test" });

            // Lock restore_journal.jsonl exclusively to simulate an unwritable journal path
            string journalPath = Path.Combine(backupDir, "restore_journal.jsonl");
            using (var lockStream = new FileStream(journalPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.RestoreBackupAsync(new RestoreBackupRequestDto
                {
                    BackupFilePath = backup.FullPath,
                    CreateSafetySnapshot = false,
                    RestoredBy = "Test"
                }));
                Assert.Contains("external restore journal is not writable", ex.Message, StringComparison.OrdinalIgnoreCase);
            }

            // Destination database must remain completely untouched
            Assert.Equal(1, await ctx.Vehicles.CountAsync(v => v.RegistrationNumber == "KDN 901A"));
            Assert.Empty(ReadJournalEvents(backupDir));
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", null);
            await DropEphemeralDatabaseAsync(dbName);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }

    [Fact]
    public async Task AUD05_UnwritableJournal_OnRollbackStarted_AbortsBeforeRollbackMutation()
    {
        string dbName = NewEphemeralName("fl_aud05_rbk");
        string backupDir = Path.Combine(Path.GetTempPath(), $"fl_aud05_rbk_{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDir);

        try
        {
            await CreateEphemeralDatabaseAsync(dbName);
            await using var ctx = CreateMySqlContext(dbName);
            await ctx.Database.MigrateAsync();

            var svc = CreateBackupService(ctx, backupDir);
            var snapshot = await svc.CreateBackupAsync(new CreateBackupRequestDto { BackupType = BackupType.PreRestoreSnapshot, CreatedBy = "Test" });

            // Add a live post-snapshot row that must NOT be wiped if RollbackStarted cannot be persisted
            ctx.Vehicles.Add(new Vehicle
            {
                RegistrationNumber = "KDN 902B",
                Make = "Isuzu",
                Model = "NQR",
                ExpectedDailyRemittance = 5000m,
                Status = VehicleStatus.Active
            });
            await ctx.SaveChangesAsync();

            string journalPath = Path.Combine(backupDir, "restore_journal.jsonl");
            using (var lockStream = new FileStream(journalPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    svc.RollbackFromSafetySnapshotAsync(snapshot.FullPath, "Test"));
                Assert.Contains("external restore journal is not writable", ex.Message, StringComparison.OrdinalIgnoreCase);
            }

            Assert.Equal(1, await ctx.Vehicles.CountAsync(v => v.RegistrationNumber == "KDN 902B"));
            Assert.Empty(ReadJournalEvents(backupDir));
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", null);
            await DropEphemeralDatabaseAsync(dbName);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }

    [Fact]
    public async Task AUD05_RollbackFailure_WithWritableJournal_RecordsRollbackStartedAndSingleRollbackFailed()
    {
        string dbName = NewEphemeralName("fl_aud05_rbkfail");
        string backupDir = Path.Combine(Path.GetTempPath(), $"fl_aud05_rbkfail_{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDir);

        try
        {
            await CreateEphemeralDatabaseAsync(dbName);
            await using var ctx = CreateMySqlContext(dbName);
            await ctx.Database.MigrateAsync();

            var badRollbackFlb = CreateTestFlbFromSql("INSERT INTO `missing_table_rbk` (`Id`) VALUES (1);", backupDir, tableCount: 1);
            var svc = CreateBackupService(ctx, backupDir);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svc.RollbackFromSafetySnapshotAsync(badRollbackFlb.FullPath, "Test"));

            var events = ReadJournalEvents(backupDir);
            Assert.Equal("RollbackStarted", events.First());
            Assert.Equal(1, events.Count(e => e == "RollbackFailed"));
            Assert.Equal(0, events.Count(e => e == "RollbackCompleted"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", null);
            await DropEphemeralDatabaseAsync(dbName);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }

    // =========================================================================
    // AUD-07: Cumulative Sequential Partial Reversal Validation (15+ scenarios)
    // =========================================================================

    private static FleetLedgerDbContext CreateInMemoryDb(string name)
        => new(new DbContextOptionsBuilder<FleetLedgerDbContext>().UseInMemoryDatabase(name).Options);

    private static FinancialReversalRecord MakeReversal(
        ReversalEntityType entityType,
        int entityId,
        decimal originalAmount,
        decimal reversedAmount,
        decimal remainingEffective,
        DateTime? reversalDate = null,
        FinancialReversalStatus status = FinancialReversalStatus.Completed,
        ReversalActionType actionType = ReversalActionType.Reversal)
        => new()
        {
            ReversalReferenceNumber = $"REV-{Guid.NewGuid():N}"[..20],
            EntityType = entityType,
            EntityId = entityId,
            ActionType = actionType,
            OriginalAmount = originalAmount,
            ReversedAmount = reversedAmount,
            RemainingEffectiveAmount = remainingEffective,
            Currency = "KES",
            ReasonDescription = "AUD-07 test",
            ReversalDate = reversalDate ?? DateTime.UtcNow,
            EffectiveAccountingDate = DateTime.UtcNow.Date,
            InitiatedBy = "Test",
            Status = status,
            IdempotencyKey = Guid.NewGuid().ToString("N")
        };

    [Fact]
    public async Task AUD07_NoReversals_IsValid()
    {
        await using var db = CreateInMemoryDb($"aud07_none_{Guid.NewGuid():N}");
        var res = await new RestoreValidationService(db).ValidateRestoredDatabaseAsync(AppVersionInfo.ApplicationSchemaVersion);
        Assert.True(res.FinancialLedgerInvariantsPassed);
        Assert.True(res.IsValid);
    }

    [Fact]
    public async Task AUD07_SinglePartialAndSingleFullReversal_AreValid()
    {
        await using var db1 = CreateInMemoryDb($"aud07_one_part_{Guid.NewGuid():N}");
        db1.FinancialReversalRecords.Add(MakeReversal(ReversalEntityType.Payment, 1, 1000m, 400m, 600m));
        await db1.SaveChangesAsync();
        Assert.True((await new RestoreValidationService(db1).ValidateRestoredDatabaseAsync(AppVersionInfo.ApplicationSchemaVersion)).IsValid);

        await using var db2 = CreateInMemoryDb($"aud07_one_full_{Guid.NewGuid():N}");
        db2.FinancialReversalRecords.Add(MakeReversal(ReversalEntityType.Payment, 2, 1000m, 1000m, 0m));
        await db2.SaveChangesAsync();
        Assert.True((await new RestoreValidationService(db2).ValidateRestoredDatabaseAsync(AppVersionInfo.ApplicationSchemaVersion)).IsValid);
    }

    [Fact]
    public async Task AUD07_TwoAndThreeSequentialPartialReversals_CumulativeModel_AreValid()
    {
        var t0 = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        await using var db = CreateInMemoryDb($"aud07_seq3_{Guid.NewGuid():N}");
        db.FinancialReversalRecords.AddRange(
            MakeReversal(ReversalEntityType.Payment, 10, 1000m, 300m, 700m, t0),
            MakeReversal(ReversalEntityType.Payment, 10, 1000m, 200m, 500m, t0.AddMinutes(5)),
            MakeReversal(ReversalEntityType.Payment, 10, 1000m, 500m, 0m, t0.AddMinutes(10))
        );
        await db.SaveChangesAsync();

        var res = await new RestoreValidationService(db).ValidateRestoredDatabaseAsync(AppVersionInfo.ApplicationSchemaVersion);
        Assert.True(res.FinancialLedgerInvariantsPassed, string.Join("; ", res.ValidationErrors));
        Assert.True(res.IsValid);
    }

    [Fact]
    public async Task AUD07_MultipleReversals_ExpenseAndUnrelatedEntities_AreGroupedIndependently()
    {
        var t0 = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        await using var db = CreateInMemoryDb($"aud07_multi_{Guid.NewGuid():N}");
        db.FinancialReversalRecords.AddRange(
            MakeReversal(ReversalEntityType.SupplierRefund, 21, 5000m, 1500m, 3500m, t0, actionType: ReversalActionType.Correction),
            MakeReversal(ReversalEntityType.SupplierRefund, 21, 5000m, 1000m, 2500m, t0.AddMinutes(1), actionType: ReversalActionType.Correction),
            MakeReversal(ReversalEntityType.Payment, 21, 2000m, 500m, 1500m, t0),
            MakeReversal(ReversalEntityType.Payment, 22, 3000m, 3000m, 0m, t0)
        );
        await db.SaveChangesAsync();

        var res = await new RestoreValidationService(db).ValidateRestoredDatabaseAsync(AppVersionInfo.ApplicationSchemaVersion);
        Assert.True(res.FinancialLedgerInvariantsPassed, string.Join("; ", res.ValidationErrors));
        Assert.True(res.IsValid);
    }

    [Fact]
    public async Task AUD07_AllocationCorrection_ExcludedFromPaymentReversalAggregation()
    {
        var t0 = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        await using var db = CreateInMemoryDb($"aud07_alloc_{Guid.NewGuid():N}");
        var veh = new Vehicle { RegistrationNumber = "KDA 101Z", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var drv = new Driver { FullName = "Driver A", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        db.Vehicles.Add(veh);
        db.Drivers.Add(drv);
        await db.SaveChangesAsync();

        var pay = new Payment { VehicleId = veh.Id, DriverId = drv.Id, Amount = 3000m, PaymentDate = DateTime.Today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(pay);
        await db.SaveChangesAsync();

        // Both have EntityId = pay.Id (e.g., allocation #1 happened to get Id == pay.Id): must NOT collide!
        db.FinancialReversalRecords.AddRange(
            MakeReversal(ReversalEntityType.Payment, pay.Id, 3000m, 1000m, 2000m, t0),
            MakeReversal(ReversalEntityType.PaymentAllocation, pay.Id, 3000m, 3000m, 0m, t0.AddMinutes(1))
        );
        await db.SaveChangesAsync();

        var res = await new RestoreValidationService(db).ValidateRestoredDatabaseAsync(AppVersionInfo.ApplicationSchemaVersion);
        Assert.True(res.FinancialLedgerInvariantsPassed, string.Join("; ", res.ValidationErrors));
        Assert.True(res.IsValid);
    }

    [Theory]
    [InlineData(1000, 600, 400, 1000, 500, -100, false)] // cumulative over-reversal
    [InlineData(1000, 300, 700, 1000, 200, 600, false)]  // inconsistent RemainingEffectiveAmount (expected 500)
    [InlineData(-1000, 200, -1200, 0, 0, 0, false)]     // negative original amount
    [InlineData(1000, -200, 1200, 0, 0, 0, false)]      // negative reversal amount
    public async Task AUD07_InvalidSequentialAndNegativeCases_AreRejected(
        decimal orig1, decimal rev1, decimal rem1,
        decimal orig2, decimal rev2, decimal rem2,
        bool expectedValid)
    {
        var t0 = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        await using var db = CreateInMemoryDb($"aud07_bad_{Guid.NewGuid():N}");
        db.FinancialReversalRecords.Add(MakeReversal(ReversalEntityType.Payment, 50, orig1, rev1, rem1, t0));
        if (orig2 != 0m || rev2 != 0m)
        {
            db.FinancialReversalRecords.Add(MakeReversal(ReversalEntityType.Payment, 50, orig2, rev2, rem2, t0.AddMinutes(2)));
        }
        await db.SaveChangesAsync();

        var res = await new RestoreValidationService(db).ValidateRestoredDatabaseAsync(AppVersionInfo.ApplicationSchemaVersion);
        Assert.Equal(expectedValid, res.FinancialLedgerInvariantsPassed);
        Assert.Equal(expectedValid, res.IsValid);
    }

    [Fact]
    public async Task AUD07_RealReversalService_TwoSequentialPartialPaymentReversals_PassRestoreValidation()
    {
        await using var db = CreateInMemoryDb($"aud07_real_{Guid.NewGuid():N}");
        var veh = new Vehicle { RegistrationNumber = "KDB 202Z", ExpectedDailyRemittance = 5000m, Status = VehicleStatus.Active };
        var drv = new Driver { FullName = "Driver B", NationalId = "22222222", PhoneNumber = "0722222222", Status = DriverStatus.Active };
        db.Vehicles.Add(veh);
        db.Drivers.Add(drv);
        await db.SaveChangesAsync();

        var pay = new Payment { VehicleId = veh.Id, DriverId = drv.Id, Amount = 5000m, PaymentDate = DateTime.Today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(pay);
        await db.SaveChangesAsync();

        var reversalSvc = new ReversalService(db, new AuditService(db));
        var r1 = await reversalSvc.ReversePaymentAsync(pay.Id, 1500m, ReversalReasonCategory.EnteredInError, "First partial", "Owner", "Owner", "k-aud07-1");
        Assert.True(r1.IsSuccess, r1.ErrorMessage);
        var r2 = await reversalSvc.ReversePaymentAsync(pay.Id, 1000m, ReversalReasonCategory.EnteredInError, "Second partial", "Owner", "Owner", "k-aud07-2");
        Assert.True(r2.IsSuccess, r2.ErrorMessage);

        var res = await new RestoreValidationService(db).ValidateRestoredDatabaseAsync(AppVersionInfo.ApplicationSchemaVersion);
        Assert.True(res.FinancialLedgerInvariantsPassed, string.Join("; ", res.ValidationErrors));
        Assert.True(res.IsValid);
    }

    // =========================================================================
    // AUD-06: WPF Production Sample-Data Seeding Policy Tests
    // =========================================================================

    [Theory]
    [InlineData("Development", null, true)]
    [InlineData("development", null, true)]
    [InlineData("Production", null, false)]
    [InlineData("Staging", null, false)]
    [InlineData(null, "Development", true)]
    [InlineData(null, "Production", false)]
    [InlineData(null, "InvalidEnvName", false)]
    [InlineData(null, null, false)]
    [InlineData("", "", false)]
    public void AUD06_WpfEnvironmentPolicy_FailClosedExceptExplicitDevelopment(
        string? envVar,
        string? configValue,
        bool expectedSeedSampleData)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(configValue == null
                ? new Dictionary<string, string?>()
                : new Dictionary<string, string?> { ["Environment"] = configValue })
            .Build();

        bool actual = DatabaseInitializationPolicy.ShouldSeedSampleData(
            config,
            key => key == "FLEETLEDGER_ENVIRONMENT" ? envVar : null);

        Assert.Equal(expectedSeedSampleData, actual);
    }

    [Fact]
    public async Task AUD06_WpfProductionPolicy_InitializesSchemaAndReferenceData_WithoutSampleOperationalData()
    {
        string dbName = NewEphemeralName("fl_aud06_wpf_prod");
        try
        {
            await CreateEphemeralDatabaseAsync(dbName);
            await using var ctx = CreateMySqlContext(dbName);

            bool seedSampleData = DatabaseInitializationPolicy.ShouldSeedSampleData(
                new ConfigurationBuilder().Build(),
                _ => null); // Missing environment must fail safely to Production (false)

            Assert.False(seedSampleData);
            await DatabaseInitializer.InitializeAsync(ctx, seedSampleData);

            Assert.Equal(0, await ctx.Vehicles.CountAsync());
            Assert.Equal(0, await ctx.Drivers.CountAsync());
            Assert.Equal(0, await ctx.Payments.CountAsync());
            Assert.Equal(0, await ctx.DailyRemittances.CountAsync());
            Assert.True(await ctx.FleetLookupItems.CountAsync() >= 1);
            Assert.Contains("20261118140145_ReconcilePostSept2026Schema", await ctx.Database.GetAppliedMigrationsAsync());
        }
        finally
        {
            await DropEphemeralDatabaseAsync(dbName);
        }
    }

    // =========================================================================
    // AUD-03: mpesa_transactions Live-Row Preservation (Scenarios A, B, C, D)
    // =========================================================================

    [Fact]
    public async Task AUD03_ScenarioA_And_ScenarioD_IncomingDumpOmitsMpesa_PreservesAllRowsAndLeavesSiblingUntouched()
    {
        string dstDb = NewEphemeralName("fl_aud03_a_dst");
        string sibDb = NewEphemeralName("fl_aud03_a_sib");
        string backupDir = Path.Combine(Path.GetTempPath(), $"fl_aud03_a_{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDir);

        try
        {
            await CreateEphemeralDatabaseAsync(dstDb);
            await CreateEphemeralDatabaseAsync(sibDb);

            // Scenario D: Sibling schema with its own mpesa_transactions row
            await using (var sibConn = new MySqlConnection(ConnStrFor(sibDb)))
            {
                await sibConn.OpenAsync();
                await using var sibCmd = sibConn.CreateCommand();
                sibCmd.CommandText = @"
                    CREATE TABLE `mpesa_transactions` (`Id` INT PRIMARY KEY, `TransId` VARCHAR(50) NOT NULL, `TransAmount` DECIMAL(18,2) NOT NULL);
                    INSERT INTO `mpesa_transactions` (`Id`, `TransId`, `TransAmount`) VALUES (777, 'SIB_MPESA_777', 9999.00);";
                await sibCmd.ExecuteNonQueryAsync();
            }

            // Initialize dstDb (which creates mpesa_transactions via migration 20260924061140) and take a backup WITHOUT mpesa_transactions
            await using var dstCtx = CreateMySqlContext(dstDb);
            await dstCtx.Database.MigrateAsync();
            await DatabaseInitializer.InitializeAsync(dstCtx, seedSampleData: false);

            var dumpWithoutMpesa = await new MySqlNativeDumper(new CapturingLogger()).TryDumpAsync("localhost", 3306, dstDb, "root", "1234");
            Assert.False(string.IsNullOrWhiteSpace(dumpWithoutMpesa));
            // Strip mpesa_transactions DDL/DML from incoming dump to simulate Scenario A (legacy dump omits mpesa_transactions)
            string strippedDump = System.Text.RegularExpressions.Regex.Replace(
                dumpWithoutMpesa!,
                @"DROP TABLE IF EXISTS `mpesa_transactions`;[\s\S]*?UNLOCK TABLES;",
                string.Empty,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            strippedDump = System.Text.RegularExpressions.Regex.Replace(
                strippedDump,
                @"DROP TABLE IF EXISTS `mpesa_transactions`;[\s\S]*?CREATE TABLE `mpesa_transactions`[\s\S]*?;",
                string.Empty,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var incomingFlb = CreateTestFlbFromSql(strippedDump, backupDir, tableCount: 24);

            // Insert 2 live historical rows into dstDb.mpesa_transactions
            await using (var conn = new MySqlConnection(ConnStrFor(dstDb)))
            {
                await conn.OpenAsync();
                await using var insCmd = conn.CreateCommand();
                insCmd.CommandText = @"
                    INSERT INTO `mpesa_transactions` (`TransId`, `TransactionType`, `TransTime`, `TransAmount`, `BusinessShortCode`, `BillRefNumber`, `Msisdn`, `FirstName`, `RawPayload`, `ReceivedAt`, `IsSimulation`, `ProcessingStatus`, `RetryCount`, `MatchingConfidence`, `CreatedAt`)
                    VALUES
                        ('MPESA_HIST_001', 'Pay Bill', UTC_TIMESTAMP(), 3500.00, '174379', 'KDA101Z', '254700111222', 'Alice', '{}', UTC_TIMESTAMP(), 0, 'Processed', 0, 1.00, UTC_TIMESTAMP()),
                        ('MPESA_HIST_002', 'Pay Bill', UTC_TIMESTAMP(), 4200.00, '174379', 'KDB202Z', '254700333444', 'Bob', '{}', UTC_TIMESTAMP(), 0, 'Processed', 0, 1.00, UTC_TIMESTAMP());";
                await insCmd.ExecuteNonQueryAsync();
            }

            var svc = CreateBackupService(dstCtx, backupDir);
            var res = await svc.RestoreBackupAsync(new RestoreBackupRequestDto
            {
                BackupFilePath = incomingFlb.FullPath,
                CreateSafetySnapshot = true,
                RestoredBy = "AUD03_Test"
            });
            Assert.True(res.Success, res.Message);

            // Verify mpesa_transactions still exists and both historical rows & values survived intact
            await using (var vConn = new MySqlConnection(ConnStrFor(dstDb)))
            {
                await vConn.OpenAsync();
                await using var vCmd = vConn.CreateCommand();
                vCmd.CommandText = "SELECT `TransId`, `TransAmount`, `Msisdn` FROM `mpesa_transactions` ORDER BY `TransId`;";
                var rows = new List<(string TransId, decimal Amount, string Msisdn)>();
                await using var r = await vCmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    rows.Add((r.GetString(0), r.GetDecimal(1), r.GetString(2)));
                }
                Assert.Equal(2, rows.Count);
                Assert.Equal(("MPESA_HIST_001", 3500.00m, "254700111222"), rows[0]);
                Assert.Equal(("MPESA_HIST_002", 4200.00m, "254700333444"), rows[1]);
            }

            // Scenario D: Verify sibling mpesa_transactions untouched
            await using (var sConn = new MySqlConnection(ConnStrFor(sibDb)))
            {
                await sConn.OpenAsync();
                await using var sCmd = sConn.CreateCommand();
                sCmd.CommandText = "SELECT COUNT(*) FROM `mpesa_transactions` WHERE `Id` = 777 AND `TransId` = 'SIB_MPESA_777';";
                Assert.Equal(1L, Convert.ToInt64(await sCmd.ExecuteScalarAsync()));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", null);
            await DropEphemeralDatabaseAsync(dstDb);
            await DropEphemeralDatabaseAsync(sibDb);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }

    [Fact]
    public async Task AUD03_ScenarioB_IncomingDumpContainsMpesa_PreservesHistoryWithoutDuplicates()
    {
        string dstDb = NewEphemeralName("fl_aud03_b_dst");
        string backupDir = Path.Combine(Path.GetTempPath(), $"fl_aud03_b_{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDir);

        try
        {
            await CreateEphemeralDatabaseAsync(dstDb);
            await using var dstCtx = CreateMySqlContext(dstDb);
            await dstCtx.Database.MigrateAsync();
            await DatabaseInitializer.InitializeAsync(dstCtx, seedSampleData: false);

            // Seed row 1 in backup
            await using (var conn = new MySqlConnection(ConnStrFor(dstDb)))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    INSERT INTO `mpesa_transactions` (`Id`, `TransId`, `TransactionType`, `TransTime`, `TransAmount`, `BusinessShortCode`, `BillRefNumber`, `Msisdn`, `FirstName`, `RawPayload`, `ReceivedAt`, `IsSimulation`, `ProcessingStatus`, `RetryCount`, `MatchingConfidence`, `CreatedAt`)
                    VALUES (1, 'MPESA_SHARED_01', 'Pay Bill', UTC_TIMESTAMP(), 1500.00, '174379', 'KDA101Z', '254711000001', 'Shared', '{}', UTC_TIMESTAMP(), 0, 'Processed', 0, 1.00, UTC_TIMESTAMP());";
                await cmd.ExecuteNonQueryAsync();
            }

            var svc = CreateBackupService(dstCtx, backupDir);
            var backupWithMpesa = await svc.CreateBackupAsync(new CreateBackupRequestDto { BackupType = BackupType.FullManual, CreatedBy = "AUD03_B" });

            // Add row 2 to live DB after backup
            await using (var conn = new MySqlConnection(ConnStrFor(dstDb)))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    INSERT INTO `mpesa_transactions` (`Id`, `TransId`, `TransactionType`, `TransTime`, `TransAmount`, `BusinessShortCode`, `BillRefNumber`, `Msisdn`, `FirstName`, `RawPayload`, `ReceivedAt`, `IsSimulation`, `ProcessingStatus`, `RetryCount`, `MatchingConfidence`, `CreatedAt`)
                    VALUES (2, 'MPESA_LIVE_02', 'Pay Bill', UTC_TIMESTAMP(), 2500.00, '174379', 'KDB202Z', '254711000002', 'LivePostBackup', '{}', UTC_TIMESTAMP(), 0, 'Processed', 0, 1.00, UTC_TIMESTAMP());";
                await cmd.ExecuteNonQueryAsync();
            }

            var res = await svc.RestoreBackupAsync(new RestoreBackupRequestDto
            {
                BackupFilePath = backupWithMpesa.FullPath,
                CreateSafetySnapshot = true,
                RestoredBy = "AUD03_B"
            });
            Assert.True(res.Success, res.Message);

            await using var vConn = new MySqlConnection(ConnStrFor(dstDb));
            await vConn.OpenAsync();
            await using var vCmd = vConn.CreateCommand();
            vCmd.CommandText = "SELECT COUNT(*), SUM(CASE WHEN `TransId`='MPESA_SHARED_01' THEN 1 ELSE 0 END), SUM(CASE WHEN `TransId`='MPESA_LIVE_02' THEN 1 ELSE 0 END) FROM `mpesa_transactions`;";
            await using var r = await vCmd.ExecuteReaderAsync();
            Assert.True(await r.ReadAsync());
            Assert.Equal(2L, r.GetInt64(0));
            Assert.Equal(1L, r.GetInt64(1));
            Assert.Equal(1L, r.GetInt64(2));
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", null);
            await DropEphemeralDatabaseAsync(dstDb);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }

    [Fact]
    public async Task AUD03_ScenarioC_RestoreFailureAfterCleanup_RollbackRestoresMpesaRowsFkChecksAndLock()
    {
        string dbName = NewEphemeralName("fl_aud03_c");
        string backupDir = Path.Combine(Path.GetTempPath(), $"fl_aud03_c_{Guid.NewGuid():N}");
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
                    VALUES (10, 'MPESA_ROLLBACK_10', 'Pay Bill', UTC_TIMESTAMP(), 8800.00, '174379', 'KDC303Z', '254799888777', 'RollbackRow', '{}', UTC_TIMESTAMP(), 0, 'Processed', 0, 1.00, UTC_TIMESTAMP());";
                await cmd.ExecuteNonQueryAsync();
            }

            var svc = CreateBackupService(ctx, backupDir);
            var badFlb = CreateTestFlbFromSql("INSERT INTO `nonexistent_table_aud03` (`Id`) VALUES (1);", backupDir, tableCount: 1);

            await Assert.ThrowsAsync<InvalidOperationException>(() => svc.RestoreBackupAsync(new RestoreBackupRequestDto
            {
                BackupFilePath = badFlb.FullPath,
                CreateSafetySnapshot = true,
                RestoredBy = "AUD03_C"
            }));

            string latestSnapshot = Directory.GetFiles(backupDir, "pre_restore_safety_snapshot_*.flb")
                .OrderByDescending(File.GetCreationTimeUtc)
                .First();

            var rbRes = await svc.RollbackFromSafetySnapshotAsync(latestSnapshot, "AUD03_C");
            Assert.True(rbRes.Success, rbRes.Message);

            await using var vConn = new MySqlConnection(ConnStrFor(dbName));
            await vConn.OpenAsync();
            await using var vCmd = vConn.CreateCommand();
            vCmd.CommandText = "SELECT COUNT(*) FROM `mpesa_transactions` WHERE `Id` = 10 AND `TransId` = 'MPESA_ROLLBACK_10' AND `TransAmount` = 8800.00;";
            Assert.Equal(1L, Convert.ToInt64(await vCmd.ExecuteScalarAsync()));

            await using var fkCmd = vConn.CreateCommand();
            fkCmd.CommandText = "SELECT @@FOREIGN_KEY_CHECKS;";
            Assert.Equal(1, Convert.ToInt32(await fkCmd.ExecuteScalarAsync()));

            await using var lockCmd = vConn.CreateCommand();
            lockCmd.CommandText = "SELECT IS_FREE_LOCK(@l);";
            lockCmd.Parameters.AddWithValue("@l", BackupService.BuildAdvisoryLockName(dbName));
            Assert.Equal(1, Convert.ToInt32(await lockCmd.ExecuteScalarAsync()));
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", null);
            await DropEphemeralDatabaseAsync(dbName);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }
}
