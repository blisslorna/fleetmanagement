using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.BankIntegration;
using FleetLedger.Infrastructure.BankIntegration.Parsers;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

/// <summary>
/// Real database integration test suite executing against a live MySQL 8.0 staging instance.
/// Verifies database schema constraints, migrations, idempotency, concurrency, and financial invariants.
/// </summary>
public class MySqlStagingReadinessTests
{
    private const string StagingConnectionString = 
        "Server=localhost;Port=3306;Database=fleetledger_staging;User=root;Password=1234;TreatTinyAsBoolean=true;SslMode=None;ConnectionTimeout=30;";

    private class NullLogger : IAppLogger
    {
        public void LogInfo(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogWarning(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogError(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogCritical(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
    }

    private static FleetLedgerDbContext CreateMySqlDbContext()
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseMySql(StagingConnectionString, new MySqlServerVersion(new Version(8, 0, 43)))
            .EnableSensitiveDataLogging()
            .Options;

        return new FleetLedgerDbContext(options);
    }

    private static (
        DailyRemittanceService remittanceService,
        PaymentAllocationService allocationService,
        DriverAssignmentService assignmentService,
        BankReconciliationService reconService,
        ReportService reportService,
        VehicleService vehicleService,
        DriverService driverService,
        AuditService auditService
    ) CreateServices(FleetLedgerDbContext db)
    {
        var auditService = new AuditService(db);
        var assignmentService = new DriverAssignmentService(db, auditService);
        var allocationService = new PaymentAllocationService(db, auditService);
        var remittanceService = new DailyRemittanceService(db, assignmentService, auditService);
        var driverService = new DriverService(db, auditService);
        var vehicleService = new VehicleService(db, auditService);
        var resolutionService = new PaymentResolutionService(db, assignmentService, auditService);
        var csvParser = new ProfileDrivenCsvParser();
        var factory = new BankStatementParserFactory(csvParser);
        var notificationService = new NotificationService(db, new NullLogger());
        var reconService = new BankReconciliationService(db, factory, resolutionService, driverService, allocationService, notificationService);
        var reportService = new ReportService(db);

        return (remittanceService, allocationService, assignmentService, reconService, reportService, vehicleService, driverService, auditService);
    }

    private static async Task<Vehicle> CreateTestVehicleAsync(FleetLedgerDbContext db, decimal target = 3000m)
    {
        var reg = "K" + Guid.NewGuid().ToString("N")[..5].ToUpper();
        var vehicle = new Vehicle
        {
            RegistrationNumber = reg,
            Make = "Toyota",
            Model = "HiAce",
            Year = 2023,
            Status = VehicleStatus.Active,
            ExpectedDailyRemittance = target,
            ExpectedWeeklyRemittance = target * 6m
        };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();
        return vehicle;
    }

    private static async Task<Driver> CreateTestDriverAsync(FleetLedgerDbContext db, string name = "Test Driver")
    {
        var phone = "+2547" + Random.Shared.Next(10000000, 99999999);
        var driver = new Driver
        {
            FullName = name,
            PhoneNumber = phone,
            NationalId = "ID-" + Guid.NewGuid().ToString("N")[..6],
            Status = DriverStatus.Active,
            EmploymentStartDate = DateTime.Today.AddMonths(-6)
        };
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();
        return driver;
    }

    // =========================================================================
    // SECTION 1: MYSQL MIGRATION & SCHEMA CONSTRAINTS VERIFICATION
    // =========================================================================

    [Fact]
    public async Task Section1_DatabaseInitializer_IsIdempotent_PreservesDataAcrossMultipleRuns()
    {
        using var db = CreateMySqlDbContext();

        // Capture initial row counts
        int initialVehicles = await db.Vehicles.CountAsync();
        int initialRemittances = await db.DailyRemittances.CountAsync();
        int initialPayments = await db.Payments.CountAsync();
        Assert.True(initialVehicles > 0, "Staging database must contain seed vehicles.");

        // Run 1: Apply migrations and schema setup
        await DatabaseInitializer.InitializeAsync(db);

        int postRun1Vehicles = await db.Vehicles.CountAsync();
        int postRun1Remittances = await db.DailyRemittances.CountAsync();
        Assert.Equal(initialVehicles, postRun1Vehicles);
        Assert.Equal(initialRemittances, postRun1Remittances);

        // Run 2: Re-run immediately to verify strict idempotency
        await DatabaseInitializer.InitializeAsync(db);

        int postRun2Vehicles = await db.Vehicles.CountAsync();
        int postRun2Remittances = await db.DailyRemittances.CountAsync();
        int postRun2Payments = await db.Payments.CountAsync();

        Assert.Equal(initialVehicles, postRun2Vehicles);
        Assert.Equal(initialRemittances, postRun2Remittances);
        Assert.Equal(initialPayments, postRun2Payments);
    }

    [Fact]
    public async Task Section1_MySqlEngine_EnforcesUniqueIndex_On_VehicleId_And_RemittanceDate()
    {
        using var db = CreateMySqlDbContext();
        var vehicle = await CreateTestVehicleAsync(db, 3000m);
        var testDate = new DateTime(2027, 1, 15);

        // Insert first remittance
        var r1 = new DailyRemittance
        {
            VehicleId = vehicle.Id,
            RemittanceDate = testDate,
            OriginalTarget = 3000m,
            ExpectedAmount = 3000m,
            Status = DailyRemittanceStatus.Pending
        };
        db.DailyRemittances.Add(r1);
        await db.SaveChangesAsync();

        // Attempt inserting duplicate remittance for SAME vehicle and SAME date
        var r2 = new DailyRemittance
        {
            VehicleId = vehicle.Id,
            RemittanceDate = testDate,
            OriginalTarget = 3000m,
            ExpectedAmount = 3000m,
            Status = DailyRemittanceStatus.Pending
        };
        db.DailyRemittances.Add(r2);

        // Must throw DbUpdateException due to MySQL unique key constraint
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("IX_daily_remittances_VehicleId_RemittanceDate", ex.InnerException?.Message ?? ex.Message);
    }

    [Fact]
    public async Task Section1_MySqlEngine_EnforcesUniqueIndex_On_Payment_BankTransactionId()
    {
        using var db1 = CreateMySqlDbContext();
        var vehicle = await CreateTestVehicleAsync(db1, 3000m);
        var driver = await CreateTestDriverAsync(db1, "Unique Test Driver");

        var bt = new BankTransaction
        {
            ExternalTransactionReference = "BT-UNIQUE-" + Guid.NewGuid().ToString("N")[..8],
            TransactionFingerprint = "FP-" + Guid.NewGuid().ToString("N")[..8],
            Amount = 1000m,
            TransactionDate = DateTime.Today,
            BankName = "Equity Bank",
            DepositorName = driver.FullName,
            Direction = TransactionDirection.Credit,
            TransactionType = BankTransactionType.Deposit,
            Status = BankTransactionStatus.MatchedPendingConfirmation
        };
        db1.BankTransactions.Add(bt);
        await db1.SaveChangesAsync();

        // Payment 1 links to bt.Id in db1
        var p1 = new Payment
        {
            BankTransactionId = bt.Id,
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            Amount = 1000m,
            PaymentDate = DateTime.Today,
            Status = PaymentStatus.Confirmed
        };
        db1.Payments.Add(p1);
        await db1.SaveChangesAsync();

        // Payment 2 in a fresh DbContext attempts to insert duplicate link to SAME bt.Id
        using var db2 = CreateMySqlDbContext();
        var p2 = new Payment
        {
            BankTransactionId = bt.Id,
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            Amount = 1000m,
            PaymentDate = DateTime.Today,
            Status = PaymentStatus.Confirmed
        };
        db2.Payments.Add(p2);

        // MySQL engine MUST reject duplicate BankTransactionId
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db2.SaveChangesAsync());
        Assert.True(
            (ex.InnerException?.Message ?? ex.Message).Contains("IX_payments_BankTransactionId", StringComparison.OrdinalIgnoreCase)
            || (ex.InnerException?.Message ?? ex.Message).Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Section1_MySqlEngine_EnforcesDeleteRestrict_OnVehiclesWithFinancialHistory()
    {
        using var db = CreateMySqlDbContext();
        // Pick vehicle that has remittances or payments
        var vehicleWithPayments = await db.Vehicles.FirstAsync(v => v.Payments.Any() || v.DailyRemittances.Any());

        db.Vehicles.Remove(vehicleWithPayments);

        // Must throw DbUpdateException violating foreign key constraint
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.True(ex.InnerException?.Message.Contains("foreign key constraint", StringComparison.OrdinalIgnoreCase) == true
                 || ex.InnerException?.Message.Contains("FK_", StringComparison.OrdinalIgnoreCase) == true);

        db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task Section1_SchemaVerification_MonetaryPrecision_IsDecimal18_2()
    {
        using var db = CreateMySqlDbContext();
        using var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT TABLE_NAME, COLUMN_NAME, DATA_TYPE, NUMERIC_PRECISION, NUMERIC_SCALE 
            FROM information_schema.COLUMNS 
            WHERE TABLE_SCHEMA = 'fleetledger_staging' 
              AND TABLE_NAME IN ('daily_remittances', 'daily_remittance_driver_shifts', 'payments', 'payment_allocations', 'expenses', 'vehicles', 'maintenance_records', 'driver_compliance_records')
              AND DATA_TYPE = 'decimal'
              AND COLUMN_NAME NOT IN ('CurrentOdometerKm');";

        using var reader = await cmd.ExecuteReaderAsync();
        int count = 0;
        while (await reader.ReadAsync())
        {
            count++;
            var precision = reader.GetInt32(3);
            var scale = reader.GetInt32(4);
            Assert.Equal(18, precision);
            Assert.Equal(2, scale);
        }

        Assert.True(count >= 10, "Expected at least 10 decimal monetary columns in core financial tables.");
    }

    [Fact]
    public void Section1_RollbackAndRecovery_Procedure_Verified()
    {
        var candidateDirs = new[]
        {
            Directory.GetCurrentDirectory(),
            AppContext.BaseDirectory,
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "tests")),
            Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "tests"))
        };

        string? backupPath = null;
        foreach (var dir in candidateDirs)
        {
            var candidate = Path.Combine(dir, "fleetledger_staging_backup.sql");
            if (File.Exists(candidate))
            {
                backupPath = candidate;
                break;
            }
        }

        Assert.True(backupPath != null && File.Exists(backupPath), $"Staging backup file fleetledger_staging_backup.sql not found in search paths: {string.Join("; ", candidateDirs)}");
        var fileInfo = new FileInfo(backupPath);
        Assert.True(fileInfo.Length > 1024, "Backup file must be non-empty and valid.");
    }

    [Fact]
    public async Task Section1_Recovery_RestoredDatabase_IsFullyOperational_AndReportsUsable()
    {
        // Connect to the freshly recovered MySQL database (restored from staging backup)
        const string recoveredConnStr = "Server=localhost;Port=3306;Database=fleetledger_recovered;User=root;Password=1234;TreatTinyAsBoolean=true;SslMode=None;";
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseMySql(recoveredConnStr, new MySqlServerVersion(new Version(8, 0, 43)))
            .Options;

        using var db = new FleetLedgerDbContext(options);
        await DatabaseInitializer.InitializeAsync(db);
        var (remittanceService, _, _, _, reportService, _, _, _) = CreateServices(db);

        // 1. Verify all recovered entities are queryable and intact
        int vehicleCount = await db.Vehicles.CountAsync();
        int driverCount = await db.Drivers.CountAsync();
        int remittanceCount = await db.DailyRemittances.CountAsync();
        int paymentCount = await db.Payments.CountAsync();
        int allocationCount = await db.PaymentAllocations.CountAsync();

        Assert.Equal(5, vehicleCount);
        Assert.Equal(4, driverCount);
        Assert.Equal(47, remittanceCount);
        Assert.Equal(6, paymentCount);
        Assert.Equal(6, allocationCount);

        // 2. Verify relational integrity: allocations are linked to payments and remittances
        var sampleAllocation = await db.PaymentAllocations
            .Include(a => a.Payment)
            .Include(a => a.DailyRemittance)
            .FirstAsync();
        Assert.NotNull(sampleAllocation.Payment);
        Assert.NotNull(sampleAllocation.DailyRemittance);

        // 3. Verify reports compute without error on the recovered database
        var sampleDate = sampleAllocation.DailyRemittance.RemittanceDate;
        var summary = await remittanceService.GetFleetDailySummaryAsync(sampleDate);
        Assert.NotNull(summary);
        Assert.True(summary.ActiveVehiclesCount >= 0);

        var scorecards = await reportService.GetDriverComplianceScorecardsAsync(sampleDate.AddDays(-30), sampleDate);
        Assert.NotEmpty(scorecards);
    }

    // =========================================================================
    // SECTION 2: REAL DATABASE FINANCIAL WORKFLOWS (CASES 1 TO 10)
    // =========================================================================

    [Fact]
    public async Task Section2_Case1_OneDeposit3000_FullySettlesTarget3000()
    {
        using var db = CreateMySqlDbContext();
        var (remittanceService, allocationService, _, _, _, _, _, _) = CreateServices(db);

        var vehicle = await CreateTestVehicleAsync(db, 3000m);
        var driver = await CreateTestDriverAsync(db, "Case1 Driver");
        var opDate = new DateTime(2027, 5, 1);

        var rems = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(opDate);
        var rem = rems.First(r => r.VehicleId == vehicle.Id);

        var p = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 3000m, PaymentDate = opDate, Status = PaymentStatus.Confirmed };
        db.Payments.Add(p);
        await db.SaveChangesAsync();

        var res = await allocationService.AutoAllocatePaymentAsync(p.Id);
        Assert.True(res.IsSuccess);

        var updatedRem = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(3000m, updatedRem.GetAuthoritativeAllocatedAmount());
        Assert.Equal(0m, updatedRem.GetAuthoritativeBalance());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, updatedRem.Status);
    }

    [Fact]
    public async Task Section2_Case2_TwoDeposits1500_SettleSameTarget()
    {
        using var db = CreateMySqlDbContext();
        var (remittanceService, allocationService, _, _, _, _, _, _) = CreateServices(db);

        var vehicle = await CreateTestVehicleAsync(db, 3000m);
        var driver = await CreateTestDriverAsync(db, "Case2 Driver");
        var opDate = new DateTime(2027, 5, 2);

        var rems = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(opDate);
        var rem = rems.First(r => r.VehicleId == vehicle.Id);

        var p1 = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 1500m, PaymentDate = opDate, Status = PaymentStatus.Confirmed };
        var p2 = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 1500m, PaymentDate = opDate, Status = PaymentStatus.Confirmed };
        db.Payments.AddRange(p1, p2);
        await db.SaveChangesAsync();

        await allocationService.AutoAllocatePaymentAsync(p1.Id);
        await allocationService.AutoAllocatePaymentAsync(p2.Id);

        var updatedRem = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(3000m, updatedRem.GetAuthoritativeAllocatedAmount());
        Assert.Equal(0m, updatedRem.GetAuthoritativeBalance());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, updatedRem.Status);
    }

    [Fact]
    public async Task Section2_Case3_Target3000_Deposit4000_Surplus1000_RevenueRecognizedOnce()
    {
        using var db = CreateMySqlDbContext();
        var (remittanceService, allocationService, _, _, reportService, _, _, _) = CreateServices(db);

        var vehicle = await CreateTestVehicleAsync(db, 3000m);
        var driver = await CreateTestDriverAsync(db, "Case3 Driver");
        var opDate = new DateTime(2027, 5, 3);

        var rems = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(opDate);
        var rem = rems.First(r => r.VehicleId == vehicle.Id);

        var p = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 4000m, PaymentDate = opDate, Status = PaymentStatus.Confirmed };
        db.Payments.Add(p);
        await db.SaveChangesAsync();

        await allocationService.AutoAllocatePaymentAsync(p.Id);

        var updatedRem = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(3000m, updatedRem.GetAuthoritativeAllocatedAmount());
        Assert.Equal(0m, updatedRem.GetAuthoritativeBalance());
        Assert.Equal(0m, updatedRem.GetAuthoritativeSurplus());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, updatedRem.Status);

        var prep = await db.VehiclePrepayments.SingleAsync(vp => vp.SourcePaymentId == p.Id);
        Assert.Equal(1000m, prep.AvailableAmount);
        Assert.Equal(1000m, prep.LiabilityBalance);

        // P&L recognizes KSh 3,000 earned revenue (excess 1,000 held as 2120 prepayment liability)
        var pl = await reportService.GetVehicleProfitLossAsync(vehicle.Id, opDate, opDate);
        Assert.Equal(3000m, pl.TotalAllocatedRemittances);
    }

    [Fact]
    public async Task Section2_Case4_PartialDeposit_FollowedByLaterDeposit_SettlesBalance()
    {
        using var db = CreateMySqlDbContext();
        var (remittanceService, allocationService, _, _, _, _, _, _) = CreateServices(db);

        var vehicle = await CreateTestVehicleAsync(db, 3000m);
        var driver = await CreateTestDriverAsync(db, "Case4 Driver");
        var opDate = new DateTime(2027, 5, 4);

        var rems = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(opDate);
        var rem = rems.First(r => r.VehicleId == vehicle.Id);

        // Deposit 1: 2,000 (leaves 1,000 deficit)
        var p1 = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 2000m, PaymentDate = opDate, Status = PaymentStatus.Confirmed };
        db.Payments.Add(p1);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(p1.Id);

        var remStep1 = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(1000m, remStep1.GetAuthoritativeBalance());
        Assert.Equal(DailyRemittanceStatus.Underpaid, remStep1.Status);

        // Deposit 2: Later deposit of 1,000
        var p2 = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 1000m, PaymentDate = opDate, Status = PaymentStatus.Confirmed };
        db.Payments.Add(p2);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(p2.Id);

        var remStep2 = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(0m, remStep2.GetAuthoritativeBalance());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, remStep2.Status);
    }

    [Fact]
    public async Task Section2_Case5_Surplus_AllocatedToHistoricalArrears_OnSameVehicle()
    {
        using var db = CreateMySqlDbContext();
        var (remittanceService, allocationService, _, _, reportService, _, _, _) = CreateServices(db);

        var vehicle = await CreateTestVehicleAsync(db, 3000m);
        var driver = await CreateTestDriverAsync(db, "Case5 Driver");
        var day1 = new DateTime(2027, 5, 5);
        var day2 = new DateTime(2027, 5, 6);

        // Day 1 has 1,000 deficit
        var rem1List = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(day1);
        var rem1 = rem1List.First(r => r.VehicleId == vehicle.Id);
        var p1 = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 2000m, PaymentDate = day1, Status = PaymentStatus.Confirmed };
        db.Payments.Add(p1);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(p1.Id);

        // Day 2 has target 3,000, receives 4,000 deposit
        var rem2List = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(day2);
        var rem2 = rem2List.First(r => r.VehicleId == vehicle.Id);
        var p2 = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 4000m, PaymentDate = day2, Status = PaymentStatus.Confirmed };
        db.Payments.Add(p2);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(p2.Id);

        // Day 1 deficit cleared via FIFO
        var updatedRem1 = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem1.Id);
        Assert.Equal(0m, updatedRem1.GetAuthoritativeBalance());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, updatedRem1.Status);

        // Day 2 settled
        var updatedRem2 = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem2.Id);
        Assert.Equal(0m, updatedRem2.GetAuthoritativeBalance());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, updatedRem2.Status);

        // Total recognized revenue across both dates is exactly 6,000
        var pl = await reportService.GetVehicleProfitLossAsync(vehicle.Id, day1, day2);
        Assert.Equal(6000m, pl.TotalAllocatedRemittances);
    }

    [Fact]
    public async Task Section2_Case6_PaymentReversal_RestoresOutstandingBalance_And_AuditTrail()
    {
        using var db = CreateMySqlDbContext();
        var (remittanceService, _, _, reconService, _, _, _, _) = CreateServices(db);

        var vehicle = await CreateTestVehicleAsync(db, 3000m);
        var driver = await CreateTestDriverAsync(db, "Case6 Driver");
        var opDate = new DateTime(2027, 5, 7);

        var rems = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(opDate);
        var rem = rems.First(r => r.VehicleId == vehicle.Id);

        var txRef = "REV-TEST-" + Guid.NewGuid().ToString("N")[..6];
        var bankTx = new BankTransaction
        {
            ExternalTransactionReference = txRef,
            TransactionFingerprint = "FP-" + txRef,
            Amount = 3000m,
            TransactionDate = opDate,
            BankName = "Equity Bank",
            DepositorName = driver.FullName,
            Direction = TransactionDirection.Credit,
            TransactionType = BankTransactionType.Deposit,
            Status = BankTransactionStatus.MatchedPendingConfirmation
        };
        db.BankTransactions.Add(bankTx);
        await db.SaveChangesAsync();

        db.PaymentMatchReviews.Add(new PaymentMatchReview
        {
            BankTransactionId = bankTx.Id,
            AssignedDriverId = driver.Id,
            AssignedVehicleId = vehicle.Id,
            ReviewType = ReviewType.ConfirmedMatch
        });
        await db.SaveChangesAsync();

        await reconService.ConfirmTransactionAsync(bankTx.Id);

        var remSettled = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(0m, remSettled.GetAuthoritativeBalance());

        // Reverse
        await reconService.RecordReversalAsync(bankTx.Id, 3000m, "Returned cheque");

        var remRestored = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(3000m, remRestored.GetAuthoritativeBalance());
        Assert.Equal(0m, remRestored.GetAuthoritativeAllocatedAmount());
    }

    [Fact]
    public async Task Section2_Case7_DuplicateBankTransaction_RejectedIdempotently()
    {
        using var db = CreateMySqlDbContext();
        var (_, _, _, reconService, _, _, _, _) = CreateServices(db);

        var driver = await CreateTestDriverAsync(db, "Case7 Driver");
        var refCode = "DUP-CHECK-" + Guid.NewGuid().ToString("N")[..6];
        var req = new IncomingBankPaymentRequest(Reference: refCode, Amount: 3000m, DepositorName: driver.FullName, Date: DateTime.Today);

        var res1 = await reconService.ProcessIncomingBankPaymentAsync(req);
        Assert.NotNull(res1);

        var res2 = await reconService.ProcessIncomingBankPaymentAsync(req);
        Assert.Equal("Transaction reference already processed.", res2.Message);

        var count = await db.BankTransactions.CountAsync(t => t.ExternalTransactionReference == refCode);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Section2_Case8_UnmatchedAndAmbiguous_NotRecognizedAsRevenue()
    {
        using var db = CreateMySqlDbContext();
        var (_, _, _, reconService, reportService, _, _, _) = CreateServices(db);

        var vehicle = await CreateTestVehicleAsync(db, 3000m);
        var refCode = "UNMATCHED-" + Guid.NewGuid().ToString("N")[..6];
        var req = new IncomingBankPaymentRequest(Reference: refCode, Amount: 5000m, DepositorName: "COMPLETELY UNKNOWN DEPOSITOR", Date: DateTime.Today);

        var res = await reconService.ProcessIncomingBankPaymentAsync(req);
        var tx = await db.BankTransactions.FindAsync(res.BankTransactionId);

        Assert.True(tx!.Status == BankTransactionStatus.Unmatched || tx.Status == BankTransactionStatus.NeedsReview);
        Assert.Null(tx.PaymentId);

        var pl = await reportService.GetVehicleProfitLossAsync(vehicle.Id, DateTime.Today, DateTime.Today);
        Assert.Equal(0m, pl.TotalAllocatedRemittances);
    }

    [Fact]
    public async Task Section2_Case9_VehicleIsolation_PreventsCrossVehicleAllocation()
    {
        using var db = CreateMySqlDbContext();
        var (remittanceService, allocationService, _, _, _, _, _, _) = CreateServices(db);

        var v1 = await CreateTestVehicleAsync(db, 3000m);
        var v2 = await CreateTestVehicleAsync(db, 3000m);
        var driver = await CreateTestDriverAsync(db, "Case9 Driver");
        var opDate = new DateTime(2027, 5, 8);

        var r1List = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(opDate);
        var r2 = r1List.First(r => r.VehicleId == v2.Id);

        var p1 = new Payment { VehicleId = v1.Id, DriverId = driver.Id, Amount = 3000m, PaymentDate = opDate, Status = PaymentStatus.Confirmed };
        db.Payments.Add(p1);
        await db.SaveChangesAsync();

        // Attempt allocating Payment(v1) to Remittance(v2) -> Must fail
        var allocResult = await allocationService.AllocatePaymentAsync(p1.Id, r2.Id, 1000m);
        Assert.False(allocResult.IsSuccess);
        Assert.Contains("Cannot allocate payment to a different vehicle", allocResult.ErrorMessage);
    }

    [Fact]
    public async Task Section2_Case10_Deposit_ReceivedAfterOperatingDateClosed_SettlesAuthoritatively()
    {
        using var db = CreateMySqlDbContext();
        var (remittanceService, allocationService, _, _, _, _, _, _) = CreateServices(db);

        var vehicle = await CreateTestVehicleAsync(db, 3000m);
        var driver = await CreateTestDriverAsync(db, "Case10 Driver");
        var pastDate = new DateTime(2027, 5, 9);

        var remList = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(pastDate);
        var rem = remList.First(r => r.VehicleId == vehicle.Id);

        // Remittance is marked Closed
        var remEntity = await db.DailyRemittances.FindAsync(rem.Id);
        remEntity!.DayStatus = DailyRemittanceDayStatus.Closed;
        await db.SaveChangesAsync();

        // Late payment arriving today dated for pastDate
        var latePayment = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 3000m, PaymentDate = pastDate, Status = PaymentStatus.Confirmed };
        db.Payments.Add(latePayment);
        await db.SaveChangesAsync();

        var allocResult = await allocationService.AutoAllocatePaymentAsync(latePayment.Id);
        Assert.True(allocResult.IsSuccess);

        var updatedRem = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(3000m, updatedRem.GetAuthoritativeAllocatedAmount());
        Assert.Equal(0m, updatedRem.GetAuthoritativeBalance());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, updatedRem.Status);
    }

    // =========================================================================
    // SECTION 3: CONCURRENCY & RACE CONDITIONS ON REAL MYSQL
    // =========================================================================

    [Fact]
    public async Task Section3_ConcurrentRemittanceGeneration_HandledSafely_By_MySqlUniqueIndex()
    {
        using var setupDb = CreateMySqlDbContext();
        var vehicle = await CreateTestVehicleAsync(setupDb, 3000m);
        var targetDate = new DateTime(2027, 6, 1);

        // Run 5 parallel tasks attempting to generate the daily remittance simultaneously
        var tasks = Enumerable.Range(0, 5).Select(async _ =>
        {
            using var db = CreateMySqlDbContext();
            var (remService, _, _, _, _, _, _, _) = CreateServices(db);
            try
            {
                return await remService.GetOrCreateDailyRemittancesForDateAsync(targetDate);
            }
            catch (DbUpdateException)
            {
                // Concurrency caught by unique constraint; subsequent fetch succeeds
                using var retryDb = CreateMySqlDbContext();
                var (retryService, _, _, _, _, _, _, _) = CreateServices(retryDb);
                return await retryService.GetOrCreateDailyRemittancesForDateAsync(targetDate);
            }
        });

        await Task.WhenAll(tasks);

        // Verify that exactly ONE remittance exists in MySQL for this vehicle and date
        using var verifyDb = CreateMySqlDbContext();
        var count = await verifyDb.DailyRemittances.CountAsync(r => r.VehicleId == vehicle.Id && r.RemittanceDate == targetDate);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Section3_ConcurrentAllocation_NeverExceedsPaymentAmount()
    {
        using var setupDb = CreateMySqlDbContext();
        var (remService, _, _, _, _, _, _, _) = CreateServices(setupDb);

        var vehicle = await CreateTestVehicleAsync(setupDb, 3000m);
        var driver = await CreateTestDriverAsync(setupDb, "Concurrent Driver");
        var opDate = new DateTime(2027, 6, 2);

        var rem = (await remService.GetOrCreateDailyRemittancesForDateAsync(opDate)).First(r => r.VehicleId == vehicle.Id);

        // Payment of 2,000
        var payment = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 2000m, PaymentDate = opDate, Status = PaymentStatus.Confirmed };
        setupDb.Payments.Add(payment);
        await setupDb.SaveChangesAsync();

        // Launch 4 concurrent tasks each trying to allocate 1,000 from the 2,000 payment
        var tasks = Enumerable.Range(0, 4).Select(async _ =>
        {
            try
            {
                using var workerDb = CreateMySqlDbContext();
                var (_, allocService, _, _, _, _, _, _) = CreateServices(workerDb);
                return await allocService.AllocatePaymentAsync(payment.Id, rem.Id, 1000m);
            }
            catch
            {
                return null;
            }
        });

        await Task.WhenAll(tasks);

        // Sum of all active allocations for this payment must NOT exceed 2,000
        using var verifyDb = CreateMySqlDbContext();
        var totalAllocated = await verifyDb.PaymentAllocations
            .Where(a => a.PaymentId == payment.Id && a.Status == PaymentAllocationStatus.Active)
            .SumAsync(a => a.AllocatedAmount);

        Assert.True(totalAllocated <= 2000m, $"Total allocated {totalAllocated} exceeded payment amount 2,000!");
        Assert.True(totalAllocated > 0m, "At least one allocation must have succeeded.");

        // An additional allocation attempt beyond the available funds must fail cleanly
        var (_, allocCheckService, _, _, _, _, _, _) = CreateServices(verifyDb);
        var overResult = await allocCheckService.AllocatePaymentAsync(payment.Id, rem.Id, 2000m);
        Assert.False(overResult.IsSuccess);
        Assert.Contains("Remaining unallocated payment", overResult.ErrorMessage);
    }

    // =========================================================================
    // SECTION 4: DRIVER ACCOUNTABILITY VERIFICATION ON REAL MYSQL
    // =========================================================================

    [Fact]
    public async Task Section4_CaseA_SharedVehicle_JohnDeposits3000_MaryDeposits0_MaryAssignedNoDebt()
    {
        using var db = CreateMySqlDbContext();
        var (remittanceService, allocationService, _, _, reportService, _, _, _) = CreateServices(db);

        var vehicle = await CreateTestVehicleAsync(db, 3000m);
        var john = await CreateTestDriverAsync(db, "John Doe (Case A)");
        var mary = await CreateTestDriverAsync(db, "Mary Smith (Case A)");
        var opDate = new DateTime(2027, 7, 1);

        var rem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(opDate)).First(r => r.VehicleId == vehicle.Id);

        // Configure shared shift
        await remittanceService.ConfigureDailyShiftsAsync(new ConfigureDailyShiftsDto(
            RemittanceId: rem.Id,
            Shifts:
            [
                new DailyShiftConfigItemDto(DriverId: john.Id, ShiftType: ShiftType.Morning, IndicativeTarget: 1500m, IsDayOff: false),
                new DailyShiftConfigItemDto(DriverId: mary.Id, ShiftType: ShiftType.Evening, IndicativeTarget: 1500m, IsDayOff: false)
            ],
            Reason: "Co-driver shift",
            ConfiguredBy: "Owner"
        ));

        // John deposits 3,000, Mary deposits 0
        var pJohn = new Payment { VehicleId = vehicle.Id, DriverId = john.Id, Amount = 3000m, PaymentDate = opDate, Status = PaymentStatus.Confirmed };
        db.Payments.Add(pJohn);
        await db.SaveChangesAsync();

        await allocationService.AutoAllocatePaymentAsync(pJohn.Id);

        // Vehicle balance is 0
        var remCheck = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(0m, remCheck.GetAuthoritativeBalance());

        // Mary has no personal financial debt
        var maryScorecard = (await reportService.GetDriverComplianceScorecardsAsync(opDate, opDate, driverId: mary.Id)).Single();
        Assert.Equal(0m, maryScorecard.TotalArrears);
    }

    [Fact]
    public async Task Section4_CaseB_SharedVehicle_John1500_Mary1000_VehicleDeficit500_NotDuplicated()
    {
        using var db = CreateMySqlDbContext();
        var (remittanceService, allocationService, _, _, reportService, _, _, _) = CreateServices(db);

        var vehicle = await CreateTestVehicleAsync(db, 3000m);
        var john = await CreateTestDriverAsync(db, "John Doe (Case B)");
        var mary = await CreateTestDriverAsync(db, "Mary Smith (Case B)");
        var opDate = new DateTime(2027, 7, 2);

        var rem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(opDate)).First(r => r.VehicleId == vehicle.Id);

        // Configure shared shift
        await remittanceService.ConfigureDailyShiftsAsync(new ConfigureDailyShiftsDto(
            RemittanceId: rem.Id,
            Shifts:
            [
                new DailyShiftConfigItemDto(DriverId: john.Id, ShiftType: ShiftType.Morning, IndicativeTarget: 1500m, IsDayOff: false),
                new DailyShiftConfigItemDto(DriverId: mary.Id, ShiftType: ShiftType.Evening, IndicativeTarget: 1500m, IsDayOff: false)
            ],
            Reason: "Co-driver shift",
            ConfiguredBy: "Owner"
        ));

        // John deposits 1,500
        var pJohn = new Payment { VehicleId = vehicle.Id, DriverId = john.Id, Amount = 1500m, PaymentDate = opDate, Status = PaymentStatus.Confirmed };
        // Mary deposits 1,000
        var pMary = new Payment { VehicleId = vehicle.Id, DriverId = mary.Id, Amount = 1000m, PaymentDate = opDate, Status = PaymentStatus.Confirmed };
        db.Payments.AddRange(pJohn, pMary);
        await db.SaveChangesAsync();

        await allocationService.AutoAllocatePaymentAsync(pJohn.Id);
        await allocationService.AutoAllocatePaymentAsync(pMary.Id);

        // Vehicle balance is 500
        var remCheck = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(2500m, remCheck.GetAuthoritativeAllocatedAmount());
        Assert.Equal(500m, remCheck.GetAuthoritativeBalance());

        // Scorecards
        var johnScorecard = (await reportService.GetDriverComplianceScorecardsAsync(opDate, opDate, driverId: john.Id)).Single();
        var maryScorecard = (await reportService.GetDriverComplianceScorecardsAsync(opDate, opDate, driverId: mary.Id)).Single();

        Assert.Equal(0m, johnScorecard.TotalArrears);
        Assert.Equal(0m, maryScorecard.TotalArrears); // Deficit belongs to vehicle, not Mary personally

        // Vehicle balance holds the authoritative 500 deficit, never duplicated across drivers
        Assert.Equal(0m, johnScorecard.TotalArrears + maryScorecard.TotalArrears);
        Assert.Equal(500m, remCheck.GetAuthoritativeBalance());
    }
}
