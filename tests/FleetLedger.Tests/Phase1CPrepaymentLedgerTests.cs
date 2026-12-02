using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
public class Phase1CPrepaymentLedgerTests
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

    private static FleetLedgerDbContext CreateInMemoryDb(string name)
        => new(new DbContextOptionsBuilder<FleetLedgerDbContext>().UseInMemoryDatabase(name).Options);

    private static FleetLedgerDbContext CreateMySqlContext(string dbName)
        => new(new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseMySql(ConnStrFor(dbName), new MySqlServerVersion(new Version(8, 0, 43)))
            .Options);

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

    private static async Task<(Vehicle veh, Driver drv, Payment pay)> SeedVehicleDriverAndPaymentAsync(
        FleetLedgerDbContext db,
        decimal target = 3000m,
        decimal paymentAmount = 10000m,
        string? bankName = "Equity Bank")
    {
        var veh = new Vehicle
        {
            RegistrationNumber = $"KDP-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}",
            Make = "Toyota",
            Model = "Hiace",
            ExpectedDailyRemittance = target,
            Status = VehicleStatus.Active
        };
        var drv = new Driver
        {
            FullName = "Phase1C Driver",
            NationalId = Guid.NewGuid().ToString("N")[..8],
            PhoneNumber = "0712345678",
            Status = DriverStatus.Active
        };
        db.Vehicles.Add(veh);
        db.Drivers.Add(drv);
        await db.SaveChangesAsync();

        BankTransaction? bankTx = null;
        if (bankName != null)
        {
            bankTx = new BankTransaction
            {
                ExternalTransactionReference = $"REF-{Guid.NewGuid():N}"[..16],
                TransactionFingerprint = Guid.NewGuid().ToString("N"),
                Amount = paymentAmount,
                Currency = "KES",
                DepositorName = drv.FullName,
                BankName = bankName,
                TransactionDate = DateTime.UtcNow.Date
            };
            db.BankTransactions.Add(bankTx);
            await db.SaveChangesAsync();
        }

        var pay = new Payment
        {
            VehicleId = veh.Id,
            DriverId = drv.Id,
            BankTransactionId = bankTx?.Id,
            Amount = paymentAmount,
            PaymentDate = DateTime.UtcNow,
            Status = PaymentStatus.Confirmed
        };
        db.Payments.Add(pay);
        await db.SaveChangesAsync();

        return (veh, drv, pay);
    }

    private static async Task<DailyRemittance> SeedRemittanceAsync(
        FleetLedgerDbContext db,
        int vehicleId,
        DateTime remittanceDate,
        decimal target = 3000m)
    {
        var rem = new DailyRemittance
        {
            VehicleId = vehicleId,
            RemittanceDate = remittanceDate.Date,
            OriginalTarget = target,
            ExpectedAmount = target,
            CachedAllocatedAmount = 0m,
            Status = target == 0m ? DailyRemittanceStatus.FullyPaid : DailyRemittanceStatus.Pending
        };
        db.DailyRemittances.Add(rem);
        await db.SaveChangesAsync();
        return rem;
    }

    // =========================================================================
    // 1–6: Prepayment Creation, Precision, Balances, & Partial Allocations
    // =========================================================================

    [Theory]
    [InlineData("Equity Bank", "Bank")]
    [InlineData("M-Pesa Paybill", "Mpesa")]
    [InlineData(null, "Cash")]
    public async Task Phase1C_CreatePrepayment_SupportsBankMpesaCash_AndRejectsInvalidAmounts(
        string? bankName,
        string expectedMethod)
    {
        await using var db = CreateInMemoryDb($"p1c_create_{Guid.NewGuid():N}");
        var (_, _, pay) = await SeedVehicleDriverAndPaymentAsync(db, paymentAmount: 1234.56m, bankName: bankName);
        var svc = new VehiclePrepaymentService(db, new AuditService(db));

        // Reject negative / zero / over-payment amounts
        Assert.False((await svc.CreatePrepaymentFromPaymentAsync(new CreatePrepaymentRequestDto(pay.Id, -100m))).IsSuccess);
        Assert.False((await svc.CreatePrepaymentFromPaymentAsync(new CreatePrepaymentRequestDto(pay.Id, 0m))).IsSuccess);
        Assert.False((await svc.CreatePrepaymentFromPaymentAsync(new CreatePrepaymentRequestDto(pay.Id, 2000m))).IsSuccess);

        var res = await svc.CreatePrepaymentFromPaymentAsync(new CreatePrepaymentRequestDto(pay.Id, 1234.56m, "Valid surplus"), "Owner");
        Assert.True(res.IsSuccess, res.ErrorMessage);
        var created = res.Value!;
        Assert.Equal(expectedMethod, created.PaymentMethod);
        Assert.Equal(1234.56m, created.OriginalAmount);
        Assert.Equal(1234.56m, created.AvailableAmount);
        Assert.Equal(1234.56m, created.LiabilityBalance);
        Assert.Equal(PrepaymentStatus.Available, created.Status);
        Assert.Equal("2120", created.LiabilityAccountCode);
        Assert.Equal("4010", created.RevenueAccountCode);
    }

    [Fact]
    public async Task Phase1C_PartialAllocation_ReconcilesBalances_AndRejectsOverAllocation()
    {
        await using var db = CreateInMemoryDb($"p1c_partial_{Guid.NewGuid():N}");
        var (veh, _, pay) = await SeedVehicleDriverAndPaymentAsync(db, target: 6000m, paymentAmount: 10000m);
        var todayEat = BusinessTime.GetCurrentBusinessDateEat();
        var eligibleRem = await SeedRemittanceAsync(db, veh.Id, todayEat, 6000m);
        var futureRem = await SeedRemittanceAsync(db, veh.Id, todayEat.AddDays(2), 6000m);

        var svc = new VehiclePrepaymentService(db, new AuditService(db));
        var prep = (await svc.CreatePrepaymentFromPaymentAsync(new CreatePrepaymentRequestDto(pay.Id, 10000m), "Owner")).Value!;

        // Reject > available
        var overRes = await svc.AllocatePrepaymentToRemittanceAsync(new AllocatePrepaymentRequestDto(prep.Id, eligibleRem.Id, 10001m), "Owner", todayEat);
        Assert.False(overRes.IsSuccess);

        // Allocate 6,000 to eligible date -> immediately recognized, 4,000 remains available
        var allocRes = await svc.AllocatePrepaymentToRemittanceAsync(new AllocatePrepaymentRequestDto(prep.Id, eligibleRem.Id, 6000m), "Owner", todayEat);
        Assert.True(allocRes.IsSuccess, allocRes.ErrorMessage);
        Assert.Equal(4000m, allocRes.Value!.RemainingPaymentAmount);

        var ledger = await svc.GetPrepaymentLedgerAsync(veh.Id);
        var item = Assert.Single(ledger.Prepayments);
        Assert.Equal(4000m, item.AvailableAmount);
        Assert.Equal(6000m, item.RecognizedAmount);
        Assert.Equal(4000m, item.LiabilityBalance);
        Assert.Equal(PrepaymentStatus.PartiallyRecognized, item.Status);

        // Reject allocating 5,000 when only 4,000 available
        Assert.False((await svc.AllocatePrepaymentToRemittanceAsync(new AllocatePrepaymentRequestDto(prep.Id, futureRem.Id, 5000m), "Owner", todayEat)).IsSuccess);
    }

    // =========================================================================
    // 7–12: Future Liability, EAT Maturity, Historical Immediate Recognition, Zero-Target
    // =========================================================================

    [Fact]
    public async Task Phase1C_FutureAllocation_RemainsLiabilityUntilEatDateArrives_AndMaturationIsIdempotent()
    {
        await using var db = CreateInMemoryDb($"p1c_mature_{Guid.NewGuid():N}");
        var (veh, _, pay) = await SeedVehicleDriverAndPaymentAsync(db, target: 3000m, paymentAmount: 6000m);
        var todayEat = new DateTime(2026, 11, 23);
        var futureDate = todayEat.AddDays(1);
        var futureRem = await SeedRemittanceAsync(db, veh.Id, futureDate, 3000m);
        var zeroTargetRem = await SeedRemittanceAsync(db, veh.Id, todayEat.AddDays(2), 0m);

        var svc = new VehiclePrepaymentService(db, new AuditService(db));
        var prep = (await svc.CreatePrepaymentFromPaymentAsync(new CreatePrepaymentRequestDto(pay.Id, 6000m), "Owner")).Value!;

        // Zero-target vehicle remittance remains FullyPaid (not Exempted)
        Assert.Equal(DailyRemittanceStatus.FullyPaid, zeroTargetRem.Status);

        // Allocate 3,000 to future date -> stays in LiabilityBalance (AppliedAmount), RecognizedAmount == 0
        var allocRes = await svc.AllocatePrepaymentToRemittanceAsync(
            new AllocatePrepaymentRequestDto(prep.Id, futureRem.Id, 3000m), "Owner", todayEat);
        Assert.True(allocRes.IsSuccess, allocRes.ErrorMessage);

        var beforeMat = Assert.Single((await svc.GetPrepaymentLedgerAsync(veh.Id)).Prepayments);
        Assert.Equal(3000m, beforeMat.AvailableAmount);
        Assert.Equal(3000m, beforeMat.AppliedAmount);
        Assert.Equal(0m, beforeMat.RecognizedAmount);
        Assert.Equal(6000m, beforeMat.LiabilityBalance);
        Assert.Equal(PrepaymentStatus.PartiallyApplied, beforeMat.Status);

        // Before operating date arrives: MatureEligiblePrepaymentsAsync recognizes 0
        var earlyMat = await svc.MatureEligiblePrepaymentsAsync(todayEat, veh.Id, "System");
        Assert.True(earlyMat.IsSuccess);
        Assert.Equal(0, earlyMat.Value!.AllocationsMatured);

        // On operating date (EAT == futureDate): matures 3,000 into 4010 revenue
        var onDateMat = await svc.MatureEligiblePrepaymentsAsync(futureDate, veh.Id, "System");
        Assert.True(onDateMat.IsSuccess);
        Assert.Equal(1, onDateMat.Value!.AllocationsMatured);
        Assert.Equal(3000m, onDateMat.Value!.TotalRevenueRecognized);

        // Second maturation run must NOT recognize twice
        var repeatMat = await svc.MatureEligiblePrepaymentsAsync(futureDate, veh.Id, "System");
        Assert.True(repeatMat.IsSuccess);
        Assert.Equal(0, repeatMat.Value!.AllocationsMatured);
        Assert.Equal(0m, repeatMat.Value!.TotalRevenueRecognized);

        var afterMat = Assert.Single((await svc.GetPrepaymentLedgerAsync(veh.Id)).Prepayments);
        Assert.Equal(3000m, afterMat.AvailableAmount);
        Assert.Equal(0m, afterMat.AppliedAmount);
        Assert.Equal(3000m, afterMat.RecognizedAmount);
        Assert.Equal(3000m, afterMat.LiabilityBalance);
        Assert.Equal(PrepaymentStatus.PartiallyRecognized, afterMat.Status);
    }

    // =========================================================================
    // 13–16: Exemptions Before & After Recognition (Idempotent + Append-Only)
    // =========================================================================

    [Fact]
    public async Task Phase1C_ExemptionBeforeAndAfterRecognition_ReleasesOrReversesRevenueIdempotently()
    {
        await using var db = CreateInMemoryDb($"p1c_exempt_{Guid.NewGuid():N}");
        var (veh, _, pay) = await SeedVehicleDriverAndPaymentAsync(db, target: 3000m, paymentAmount: 6000m);
        var todayEat = new DateTime(2026, 11, 23);
        var histRem = await SeedRemittanceAsync(db, veh.Id, todayEat.AddDays(-1), 3000m);
        var futRem = await SeedRemittanceAsync(db, veh.Id, todayEat.AddDays(3), 3000m);

        var audit = new AuditService(db);
        var prepSvc = new VehiclePrepaymentService(db, audit);
        var remSvc = new DailyRemittanceService(db, new DriverAssignmentService(db, audit), audit);

        var prep = (await prepSvc.CreatePrepaymentFromPaymentAsync(new CreatePrepaymentRequestDto(pay.Id, 6000m), "Owner")).Value!;

        // 3,000 historical (immediately recognized) + 3,000 future (applied, not recognized)
        await prepSvc.AllocatePrepaymentToRemittanceAsync(new AllocatePrepaymentRequestDto(prep.Id, histRem.Id, 3000m), "Owner", todayEat);
        await prepSvc.AllocatePrepaymentToRemittanceAsync(new AllocatePrepaymentRequestDto(prep.Id, futRem.Id, 3000m), "Owner", todayEat);

        // Exempt future remittance BEFORE recognition -> releases AppliedAmount to AvailableAmount
        var exFut = await remSvc.SetRemittanceExemptStatusAsync(new ExemptRemittanceDto(futRem.Id, "Scheduled maintenance"));
        Assert.True(exFut.IsSuccess, exFut.ErrorMessage);

        // Exempt historical remittance AFTER recognition -> reverses RecognizedAmount back to AvailableAmount
        var exHist = await remSvc.SetRemittanceExemptStatusAsync(new ExemptRemittanceDto(histRem.Id, "Retroactive accident exemption"));
        Assert.True(exHist.IsSuccess, exHist.ErrorMessage);

        // Idempotent repeat call must not double-reverse
        var exRepeat = await prepSvc.HandleRemittanceExemptionAsync(histRem.Id, "Repeat call", "Auditor");
        Assert.True(exRepeat.IsSuccess);

        var ledger = await prepSvc.GetPrepaymentLedgerAsync(veh.Id);
        var finalPrep = Assert.Single(ledger.Prepayments);
        Assert.Equal(6000m, finalPrep.AvailableAmount);
        Assert.Equal(0m, finalPrep.AppliedAmount);
        Assert.Equal(0m, finalPrep.RecognizedAmount);
        Assert.Equal(6000m, finalPrep.LiabilityBalance);
        Assert.Contains(ledger.Movements, m => m.MovementType == PrepaymentMovementType.ReleasedFromAllocation && m.Explanation.Contains("Scheduled maintenance"));
        Assert.Contains(ledger.Movements, m => m.MovementType == PrepaymentMovementType.RevenueRecognitionReversed && m.Explanation.Contains("Retroactive accident exemption"));
    }

    // =========================================================================
    // 17–22: Refunds, Actual Payment Reversals, & Allocation Corrections
    // =========================================================================

    [Fact]
    public async Task Phase1C_Refund_PaymentReversal_AndAllocationCorrection_DistinguishCashRefundFromCorrection()
    {
        await using var db = CreateInMemoryDb($"p1c_rev_{Guid.NewGuid():N}");
        var (veh, _, pay) = await SeedVehicleDriverAndPaymentAsync(db, target: 4000m, paymentAmount: 10000m);
        var todayEat = BusinessTime.GetCurrentBusinessDateEat();
        var rem = await SeedRemittanceAsync(db, veh.Id, todayEat, 4000m);

        var audit = new AuditService(db);
        var prepSvc = new VehiclePrepaymentService(db, audit);
        var revSvc = new ReversalService(db, audit);

        var prep = (await prepSvc.CreatePrepaymentFromPaymentAsync(new CreatePrepaymentRequestDto(pay.Id, 10000m), "Owner")).Value!;
        var allocRes = await prepSvc.AllocatePrepaymentToRemittanceAsync(new AllocatePrepaymentRequestDto(prep.Id, rem.Id, 4000m), "Owner", todayEat);
        Assert.True(allocRes.IsSuccess);

        // 18. Allocation correction does NOT record a cash refund (RefundedAmount stays 0)
        var allocRev = await revSvc.ReversePaymentAllocationAsync(allocRes.Value!.AllocationId, 4000m, ReversalReasonCategory.EnteredInError, "Wrong date allocation", "Owner", "Owner", "k-p1c-alloc-1");
        Assert.True(allocRev.IsSuccess, allocRev.ErrorMessage);

        var afterAllocCorr = Assert.Single((await prepSvc.GetPrepaymentLedgerAsync(veh.Id)).Prepayments);
        Assert.Equal(10000m, afterAllocCorr.AvailableAmount);
        Assert.Equal(0m, afterAllocCorr.RefundedAmount);
        Assert.Equal(0m, afterAllocCorr.RecognizedAmount);

        // Refund 2,500; reject over-refund > available
        Assert.False((await prepSvc.RefundPrepaymentAsync(new RefundPrepaymentRequestDto(prep.Id, 11000m, "Too much"), "Owner")).IsSuccess);
        var refRes = await prepSvc.RefundPrepaymentAsync(new RefundPrepaymentRequestDto(prep.Id, 2500m, "Cash refund to owner"), "Owner");
        Assert.True(refRes.IsSuccess, refRes.ErrorMessage);
        Assert.Equal(2500m, refRes.Value!.RefundedAmount);
        Assert.Equal(7500m, refRes.Value!.AvailableAmount);

        // 19–21. Multiple partial payment reversals & over-reversal rejection
        var pRev1 = await revSvc.ReversePaymentAsync(pay.Id, 3000m, ReversalReasonCategory.EnteredInError, "Partial bank reversal 1", "k-p1c-pay-1", "Owner", "Owner");
        Assert.True(pRev1.IsSuccess, pRev1.ErrorMessage);
        var pRev2 = await revSvc.ReversePaymentAsync(pay.Id, 2000m, ReversalReasonCategory.EnteredInError, "Partial bank reversal 2", "k-p1c-pay-2", "Owner", "Owner");
        Assert.True(pRev2.IsSuccess, pRev2.ErrorMessage);
        var pOver = await revSvc.ReversePaymentAsync(pay.Id, 6000m, ReversalReasonCategory.EnteredInError, "Over-reversal", "k-p1c-pay-over", "Owner", "Owner");
        Assert.False(pOver.IsSuccess);

        var finalPrep = Assert.Single((await prepSvc.GetPrepaymentLedgerAsync(veh.Id)).Prepayments);
        Assert.Equal(5000m, finalPrep.ReversedAmount);
        Assert.Equal(2500m, finalPrep.RefundedAmount);
        Assert.Equal(2500m, finalPrep.AvailableAmount);
        Assert.Equal(10000m, finalPrep.LiabilityBalance + finalPrep.RecognizedAmount + finalPrep.RefundedAmount + finalPrep.ReversedAmount);
    }

    // =========================================================================
    // 23–33: MySQL Migration, Concurrency, Backup & Restore Integration Tests
    // =========================================================================

    [Fact]
    public async Task Phase1C_MySqlIntegration_Concurrency_Migration_AndBackupRestorePreservePrepayments()
    {
        string dbName = NewEphemeralName("fl_p1c_mysql");
        string backupDir = Path.Combine(Path.GetTempPath(), $"fl_p1c_bk_{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDir);

        try
        {
            await CreateEphemeralDatabaseAsync(dbName);
            await using var ctx = CreateMySqlContext(dbName);
            await ctx.Database.MigrateAsync();
            await DatabaseInitializer.InitializeAsync(ctx, seedSampleData: false);

            var (veh, _, pay) = await SeedVehicleDriverAndPaymentAsync(ctx, target: 5000m, paymentAmount: 10000m);
            var todayEat = BusinessTime.GetCurrentBusinessDateEat();
            var futureRem = await SeedRemittanceAsync(ctx, veh.Id, todayEat.AddDays(3), 5000m);

            var prepSvc = new VehiclePrepaymentService(ctx, new AuditService(ctx));
            var prep = (await prepSvc.CreatePrepaymentFromPaymentAsync(new CreatePrepaymentRequestDto(pay.Id, 10000m, "MySQL concurrency test"), "Owner")).Value!;

            // 25. Concurrent allocations on separate contexts against the same prepayment cannot over-allocate
            var t1 = Task.Run(async () =>
            {
                await using var c1 = CreateMySqlContext(dbName);
                var s1 = new VehiclePrepaymentService(c1, new AuditService(c1));
                return await s1.AllocatePrepaymentToRemittanceAsync(new AllocatePrepaymentRequestDto(prep.Id, futureRem.Id, 6000m), "Worker1", todayEat);
            });
            var t2 = Task.Run(async () =>
            {
                await using var c2 = CreateMySqlContext(dbName);
                var s2 = new VehiclePrepaymentService(c2, new AuditService(c2));
                return await s2.AllocatePrepaymentToRemittanceAsync(new AllocatePrepaymentRequestDto(prep.Id, futureRem.Id, 6000m), "Worker2", todayEat);
            });

            var results = await Task.WhenAll(t1, t2);
            Assert.Equal(1, results.Count(r => r.IsSuccess)); // Only 1 of the two 6,000 allocations can succeed out of 10,000!

            // 26. Concurrent maturation calls on the maturity date cannot over-recognize
            var matDate = todayEat.AddDays(3);
            var m1 = Task.Run(async () =>
            {
                await using var c1 = CreateMySqlContext(dbName);
                return await new VehiclePrepaymentService(c1, new AuditService(c1)).MatureEligiblePrepaymentsAsync(matDate, veh.Id, "Job1");
            });
            var m2 = Task.Run(async () =>
            {
                await using var c2 = CreateMySqlContext(dbName);
                return await new VehiclePrepaymentService(c2, new AuditService(c2)).MatureEligiblePrepaymentsAsync(matDate, veh.Id, "Job2");
            });

            var matResults = await Task.WhenAll(m1, m2);
            Assert.Equal(6000m, matResults.Sum(r => r.Value!.TotalRevenueRecognized));

            // 32. Full Backup & Restore preserves vehicle_prepayments and prepayment_movements and passes RestoreValidationService
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", backupDir);
            var backupSvc = new BackupService(ctx, new NullLogger(), new AuditService(ctx));
            var backup = await backupSvc.CreateBackupAsync(new CreateBackupRequestDto { BackupType = BackupType.FullManual, CreatedBy = "Phase1CTest" });

            var restoreRes = await backupSvc.RestoreBackupAsync(new RestoreBackupRequestDto
            {
                BackupFilePath = backup.FullPath,
                CreateSafetySnapshot = true,
                RestoredBy = "Phase1CTest"
            });

            Assert.True(restoreRes.Success, restoreRes.Message);
            Assert.True(restoreRes.Validation?.IsValid);
            Assert.True(restoreRes.Validation?.FinancialLedgerInvariantsPassed);

            await using var verifyCtx = CreateMySqlContext(dbName);
            var restoredPrep = await verifyCtx.VehiclePrepayments.AsNoTracking().SingleAsync(vp => vp.Id == prep.Id);
            Assert.Equal(10000m, restoredPrep.OriginalAmount);
            Assert.Equal(4000m, restoredPrep.AvailableAmount);
            Assert.Equal(6000m, restoredPrep.RecognizedAmount);
            Assert.Equal(4000m, restoredPrep.LiabilityBalance);
            Assert.Equal(3, await verifyCtx.PrepaymentMovements.AsNoTracking().CountAsync(m => m.VehiclePrepaymentId == prep.Id));

            // 33. AutoApplyAvailablePrepaymentsAsync automatically applies remaining 4000m to an open remittance up to today
            var nextDay = matDate.AddDays(1);
            var remToday = new DailyRemittance
            {
                VehicleId = veh.Id,
                RemittanceDate = nextDay,
                OriginalTarget = 5000m,
                ExpectedAmount = 5000m,
                DayStatus = DailyRemittanceDayStatus.Open,
                Status = DailyRemittanceStatus.Pending
            };
            verifyCtx.DailyRemittances.Add(remToday);
            await verifyCtx.SaveChangesAsync();

            var autoRes = await new VehiclePrepaymentService(verifyCtx, new AuditService(verifyCtx))
                .AutoApplyAvailablePrepaymentsAsync(nextDay, veh.Id, "System");
            Assert.True(autoRes.IsSuccess, autoRes.ErrorMessage);
            Assert.Equal(4000m, autoRes.Value!.TotalRevenueRecognized);

            var updatedRem = await verifyCtx.DailyRemittances.AsNoTracking().SingleAsync(r => r.Id == remToday.Id);
            Assert.Equal(4000m, updatedRem.CachedAllocatedAmount);
            Assert.Equal(DailyRemittanceStatus.Underpaid, updatedRem.Status);

            var depletedPrep = await verifyCtx.VehiclePrepayments.AsNoTracking().SingleAsync(vp => vp.Id == prep.Id);
            Assert.Equal(0m, depletedPrep.AvailableAmount);
            Assert.Equal(10000m, depletedPrep.RecognizedAmount);
            Assert.Equal(0m, depletedPrep.LiabilityBalance);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", null);
            await DropEphemeralDatabaseAsync(dbName);
            if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }
}
