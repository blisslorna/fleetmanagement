using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Backup;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Logging;
using FleetLedger.Infrastructure.Security;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class EndToEndLaunchSmokeTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    private class NullLogger : IAppLogger
    {
        public void LogInfo(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogWarning(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogError(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogCritical(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
    }

    [Fact]
    public async Task CompleteLaunchWorkflow_FromOwnerInitToPnLToBackupContainerValidation()
    {
        string dbName = $"E2ELaunchDb_{Guid.NewGuid():N}";
        string tempBackupDir = Path.Combine(Path.GetTempPath(), "FleetLedgerE2EBackup", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempBackupDir);

        try
        {
            // 1. Initial Setup: Owner Registration & Session Establishment
            using (var db = CreateInMemoryDbContext(dbName))
            {
                var hasher = new Pbkdf2PasswordHasher();
                var session = new SessionService();
                var audit = new AuditService(db);
                var authService = new AuthService(db, hasher, session, audit, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()));

                Assert.True(await authService.IsFirstRunAsync());

                var regResult = await authService.InitializeOwnerAsync(
                    new CreateOwnerDto("superfleet", "LaunchSecretPass!2026", "Matatu King", "king@matatu.co.ke", "0722000111"));
                Assert.True(regResult.IsSuccess);
                Assert.NotNull(session.CurrentOwner);

                // 2. Vehicle & Driver Registration & Assignment
                var vehicle = new Vehicle
                {
                    Id = 1,
                    RegistrationNumber = "KDA 888Z",
                    Make = "Toyota",
                    Model = "HiAce",
                    Year = 2022,
                    Capacity = 14,
                    CurrentMileage = 32000,
                    Status = VehicleStatus.Active,
                    CreatedAt = DateTime.UtcNow
                };
                db.Vehicles.Add(vehicle);

                var driver = new Driver
                {
                    Id = 1,
                    FullName = "Peter Kamau",
                    PhoneNumber = "0712345678",
                    NationalId = "28491023",
                    EmploymentStartDate = DateTime.UtcNow.Date.AddDays(-60),
                    Status = DriverStatus.Active,
                    CreatedAt = DateTime.UtcNow
                };
                db.Drivers.Add(driver);

                db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
                {
                    Id = 1,
                    VehicleId = 1,
                    DriverId = 1,
                    StartDate = DateTime.UtcNow.Date.AddDays(-30),
                    DailyTarget = 7000m,
                    IsActive = true,
                    CreatedAt = DateTime.UtcNow
                });

                // 3. Daily Remittance Target & Payment Allocation
                var today = new DateTime(2026, 9, 22);
                var remittance = new DailyRemittance
                {
                    Id = 1,
                    VehicleId = 1,
                    RemittanceDate = today,
                    ExpectedAmount = 7000m,
                    OriginalTarget = 7000m,
                    CachedAllocatedAmount = 7000m,
                    Status = DailyRemittanceStatus.FullyPaid,
                    CreatedAt = DateTime.UtcNow
                };
                db.DailyRemittances.Add(remittance);

                var payment = new Payment
                {
                    Id = 1,
                    VehicleId = 1,
                    DriverId = 1,
                    Amount = 7000m,
                    PaymentDate = today,
                    MatchingMethod = PaymentMatchingMethod.ExactName,
                    Status = PaymentStatus.Confirmed,
                    CreatedAt = DateTime.UtcNow
                };
                db.Payments.Add(payment);

                db.PaymentAllocations.Add(new PaymentAllocation
                {
                    Id = 1,
                    DailyRemittanceId = 1,
                    PaymentId = 1,
                    AllocatedAmount = 7000m,
                    Status = PaymentAllocationStatus.Active,
                    CreatedAt = DateTime.UtcNow
                });

                // 4. Operational Expense & Maintenance with 1-to-1 relationship
                var expense = new Expense
                {
                    Id = 1,
                    VehicleId = 1,
                    ExpenseScope = ExpenseScope.Vehicle,
                    ExpenseDate = today,
                    Category = ExpenseCategory.Maintenance,
                    Amount = 2500m,
                    Description = "Engine oil, filter replacement, and labor",
                    CreatedAt = DateTime.UtcNow
                };
                db.Expenses.Add(expense);

                db.MaintenanceRecords.Add(new MaintenanceRecord
                {
                    Id = 1,
                    VehicleId = 1,
                    ExpenseId = 1, // Owning FK
                    ServiceDate = today,
                    MaintenanceType = MaintenanceType.OilChange,
                    Mileage = 32000,
                    Cost = 2500m,
                    Status = MaintenanceStatus.Completed,
                    CreatedAt = DateTime.UtcNow
                });

                await db.SaveChangesAsync();

                // 5. Profit & Loss Computation
                var reportService = new ReportService(db);
                var pnl = await reportService.GetVehicleProfitLossAsync(1, today, today);

                Assert.Equal(7000m, pnl.TotalAllocatedRemittances);
                Assert.Equal(2500m, pnl.DirectExpenses);
                Assert.Equal(4500m, pnl.NetOperatingResult);
                Assert.True(pnl.OperatingMarginPercentage > 60m);
            }

            // 6. Backup Creation & Container Serialization
            string backupPath = Path.Combine(tempBackupDir, "LaunchSnapshot.flb");
            string sqlDump = "CREATE TABLE `owners` (`id` INT PRIMARY KEY); INSERT INTO `owners` VALUES (1);";
            var manifest = new BackupManifest
            {
                ApplicationVersion = "1.0.0",
                BuildNumber = "2026.09.22",
                SchemaVersion = 1,
                DatabaseName = "fleetledger",
                CreatedBy = "superfleet",
                CreatedAtUtc = DateTime.UtcNow,
                TableCount = 19,
                BackupType = BackupType.FullManual
            };

            var payloadBytes = BackupIntegrityService.PackPayload(manifest, sqlDump);
            var (cipher, nonce, tag, salt, iters) = BackupEncryptionService.Encrypt(payloadBytes, "LaunchKeyPass#2026", 600000);

            var header = new FlbHeader
            {
                Version = FlbHeader.CurrentVersion,
                AlgorithmId = FlbHeader.AlgoAes256Gcm,
                KdfId = FlbHeader.KdfPbkdf2Sha256,
                IterationCount = iters,
                Salt = salt,
                Nonce = nonce,
                Tag = tag,
                OriginalLength = (ulong)payloadBytes.Length,
                Checksum = BackupIntegrityService.ComputeSha256(payloadBytes)
            };

            using (var fs = File.Create(backupPath))
            {
                FlbContainerWriter.WriteContainer(fs, header, cipher);
            }
            Assert.True(File.Exists(backupPath));

            // 7. Verify Container Reader & Compatibility Validation
            using (var fs = File.OpenRead(backupPath))
            {
                var (readHeader, readPayload) = FlbContainerReader.ReadContainer(fs);
                Assert.Equal(FlbHeader.CurrentVersion, readHeader.Version);
                Assert.Equal(FlbHeader.AlgoAes256Gcm, readHeader.AlgorithmId);
                Assert.Equal(600000u, readHeader.IterationCount);

                // Decrypt and unpack
                byte[] decryptedBytes = BackupEncryptionService.Decrypt(
                    readPayload, "LaunchKeyPass#2026", readHeader.Salt, readHeader.Nonce, readHeader.Tag, (int)readHeader.IterationCount);
                var (restoredManifest, restoredSql) = BackupIntegrityService.UnpackPayload(decryptedBytes);

                Assert.Equal("fleetledger", restoredManifest.DatabaseName);
                Assert.Equal("1.0.0", restoredManifest.ApplicationVersion);
                Assert.Equal(sqlDump, restoredSql);
            }

            // 8. Restore Validation Engine Checks Invariants
            using (var db = CreateInMemoryDbContext(dbName))
            {
                var validationEngine = new RestoreValidationService(db);
                var validationResult = await validationEngine.ValidateRestoredDatabaseAsync(1);

                Assert.True(validationResult.IsValid);
                Assert.True(validationResult.SchemaVersionMatched);
                Assert.True(validationResult.ReferentialIntegrityPassed);
                Assert.True(validationResult.FinancialLedgerInvariantsPassed);
                Assert.Empty(validationResult.ValidationErrors);
            }
        }
        finally
        {
            if (Directory.Exists(tempBackupDir))
            {
                Directory.Delete(tempBackupDir, true);
            }
        }
    }
}
