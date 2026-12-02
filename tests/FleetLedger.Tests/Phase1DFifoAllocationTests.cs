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
public class Phase1DFifoAllocationTests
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

    private static (
        DailyRemittanceService RemittanceService,
        PaymentAllocationService AllocationService,
        VehiclePrepaymentService PrepaymentService,
        ReversalService ReversalService) CreateServices(FleetLedgerDbContext db)
    {
        var audit = new AuditService(db);
        var prepayment = new VehiclePrepaymentService(db, audit);
        var allocation = new PaymentAllocationService(db, audit, prepayment);
        var assignment = new DriverAssignmentService(db, audit);
        var remittance = new DailyRemittanceService(db, assignment, audit);
        var reversal = new ReversalService(db, audit);
        return (remittance, allocation, prepayment, reversal);
    }

    private static async Task<(Vehicle veh, Driver drv)> SeedVehicleAndDriverAsync(FleetLedgerDbContext db, decimal target = 3000m)
    {
        var veh = new Vehicle
        {
            RegistrationNumber = $"KDR-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}",
            Make = "Toyota",
            Model = "Hiace",
            ExpectedDailyRemittance = target,
            Status = VehicleStatus.Active
        };
        var drv = new Driver
        {
            FullName = "Phase1D Driver",
            NationalId = Guid.NewGuid().ToString("N")[..8],
            PhoneNumber = "0712345678",
            Status = DriverStatus.Active
        };
        db.Vehicles.Add(veh);
        db.Drivers.Add(drv);
        await db.SaveChangesAsync();
        return (veh, drv);
    }

    private static async Task<Payment> SeedPaymentAsync(
        FleetLedgerDbContext db,
        int vehicleId,
        int driverId,
        decimal amount,
        DateTime paymentDate,
        string? sourceMethod = "Equity Bank")
    {
        BankTransaction? bankTx = null;
        if (!string.Equals(sourceMethod, "Cash", StringComparison.OrdinalIgnoreCase) && sourceMethod != null)
        {
            bankTx = new BankTransaction
            {
                BankName = sourceMethod,
                ExternalTransactionReference = $"REF-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}",
                TransactionDate = paymentDate,
                Amount = amount,
                DepositorName = "Phase1D Driver",
                Status = BankTransactionStatus.AutoReconciled
            };
            db.BankTransactions.Add(bankTx);
            await db.SaveChangesAsync();
        }

        var payment = new Payment
        {
            BankTransactionId = bankTx?.Id,
            VehicleId = vehicleId,
            DriverId = driverId,
            Amount = amount,
            PaymentDate = paymentDate,
            Status = PaymentStatus.Confirmed,
            Notes = $"Phase1D {sourceMethod ?? "Cash"}"
        };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();
        return payment;
    }

    [Fact]
    public async Task Phase1D_01_02_03_04_ArrearsFirstFifo_OldestPartialMultipleAndBeforeCurrentDay()
    {
        using var db = CreateInMemoryDb(nameof(Phase1D_01_02_03_04_ArrearsFirstFifo_OldestPartialMultipleAndBeforeCurrentDay));
        var (remSvc, allocSvc, _, _) = CreateServices(db);
        var (veh, drv) = await SeedVehicleAndDriverAsync(db, 3000m);

        var today = BusinessTime.GetCurrentBusinessDateEat();
        var d3 = today.AddDays(-3);
        var d2 = today.AddDays(-2);
        var d1 = today.AddDays(-1);

        var r3 = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(d3)).Single(r => r.VehicleId == veh.Id);
        var r2 = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(d2)).Single(r => r.VehicleId == veh.Id);
        var r1 = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(d1)).Single(r => r.VehicleId == veh.Id);
        var rToday = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(today)).Single(r => r.VehicleId == veh.Id);

        // Partial payment (1,200) -> settles oldest obligation (d3) partially
        var p1 = await SeedPaymentAsync(db, veh.Id, drv.Id, 1200m, today);
        var res1 = await allocSvc.AutoAllocatePaymentAsync(p1.Id);
        Assert.True(res1.IsSuccess);
        Assert.Equal(1200m, (await db.DailyRemittances.FindAsync(r3.Id))!.GetAuthoritativeAllocatedAmount());
        Assert.Equal(1800m, (await db.DailyRemittances.FindAsync(r3.Id))!.GetAuthoritativeBalance());
        Assert.Equal(0m, (await db.DailyRemittances.FindAsync(r2.Id))!.GetAuthoritativeAllocatedAmount());
        Assert.Equal(0m, (await db.DailyRemittances.FindAsync(rToday.Id))!.GetAuthoritativeAllocatedAmount());

        // Second payment (6,000) -> finishes d3 (1,800), settles d2 (3,000), partially settles d1 (1,200), leaves today untouched
        var p2 = await SeedPaymentAsync(db, veh.Id, drv.Id, 6000m, today);
        var res2 = await allocSvc.AutoAllocatePaymentAsync(p2.Id);
        Assert.True(res2.IsSuccess);
        Assert.Equal(DailyRemittanceStatus.FullyPaid, (await db.DailyRemittances.FindAsync(r3.Id))!.Status);
        Assert.Equal(DailyRemittanceStatus.FullyPaid, (await db.DailyRemittances.FindAsync(r2.Id))!.Status);
        Assert.Equal(1200m, (await db.DailyRemittances.FindAsync(r1.Id))!.GetAuthoritativeAllocatedAmount());
        Assert.Equal(1800m, (await db.DailyRemittances.FindAsync(r1.Id))!.GetAuthoritativeBalance());
        Assert.Equal(0m, (await db.DailyRemittances.FindAsync(rToday.Id))!.GetAuthoritativeAllocatedAmount());
    }

    [Fact]
    public async Task Phase1D_05_06_16_17_SettlesArrearsAndCurrentDay_ExcessGoesToPrepayment2120_RevenueRecognizedOnce()
    {
        using var db = CreateInMemoryDb(nameof(Phase1D_05_06_16_17_SettlesArrearsAndCurrentDay_ExcessGoesToPrepayment2120_RevenueRecognizedOnce));
        var (remSvc, allocSvc, prepSvc, _) = CreateServices(db);
        var (veh, drv) = await SeedVehicleAndDriverAsync(db, 3000m);

        var today = BusinessTime.GetCurrentBusinessDateEat();
        var yesterday = today.AddDays(-1);
        var tomorrow = today.AddDays(1);

        var rYest = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(yesterday)).Single(r => r.VehicleId == veh.Id);
        var rToday = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(today)).Single(r => r.VehicleId == veh.Id);
        var rTomorrow = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(tomorrow)).Single(r => r.VehicleId == veh.Id);

        // Payment 8,500: settles yesterday (3,000), today (3,000), excess 2,500 -> VehiclePrepayment (2120)
        var p = await SeedPaymentAsync(db, veh.Id, drv.Id, 8500m, today);
        var res = await allocSvc.AutoAllocatePaymentAsync(p.Id);
        Assert.True(res.IsSuccess);
        Assert.Equal(0m, res.Value!.RemainingPaymentAmount);

        Assert.Equal(DailyRemittanceStatus.FullyPaid, (await db.DailyRemittances.FindAsync(rYest.Id))!.Status);
        Assert.Equal(DailyRemittanceStatus.FullyPaid, (await db.DailyRemittances.FindAsync(rToday.Id))!.Status);
        Assert.Equal(0m, (await db.DailyRemittances.FindAsync(rTomorrow.Id))!.GetAuthoritativeAllocatedAmount());

        // Historical/current allocations recognized exactly once
        var allocs = await db.PaymentAllocations.Where(a => a.PaymentId == p.Id && a.Status == PaymentAllocationStatus.Active).ToListAsync();
        Assert.Equal(2, allocs.Count);
        Assert.All(allocs, a =>
        {
            Assert.True(a.IsRevenueRecognized);
            Assert.NotNull(a.RecognizedAtUtc);
        });

        // Excess 2,500 in Account 2120 prepayment
        var prep = await db.VehiclePrepayments.SingleAsync(vp => vp.SourcePaymentId == p.Id);
        Assert.Equal(2500m, prep.OriginalAmount);
        Assert.Equal(2500m, prep.AvailableAmount);
        Assert.Equal(2500m, prep.LiabilityBalance);
        Assert.Equal(0m, prep.RecognizedAmount);
        Assert.Equal(PrepaymentAccountingCodes.VehiclePrepaymentLiabilityAccount, prep.LiabilityAccountCode);

        // Allocate 2,500 from prepayment to tomorrow -> stays in Account 2120 (AppliedAmount), not 4010
        var futAlloc = await prepSvc.AllocatePrepaymentToRemittanceAsync(
            new AllocatePrepaymentRequestDto(prep.Id, rTomorrow.Id, 2500m, "FUT:1"),
            "Owner",
            today);
        Assert.True(futAlloc.IsSuccess);

        var prepAfter = await db.VehiclePrepayments.FindAsync(prep.Id);
        Assert.Equal(0m, prepAfter!.AvailableAmount);
        Assert.Equal(2500m, prepAfter.AppliedAmount);
        Assert.Equal(2500m, prepAfter.LiabilityBalance);
        Assert.Equal(0m, prepAfter.RecognizedAmount);

        var futAllocationRow = await db.PaymentAllocations.SingleAsync(a => a.VehiclePrepaymentId == prep.Id);
        Assert.False(futAllocationRow.IsRevenueRecognized);
        Assert.Null(futAllocationRow.RecognizedAtUtc);
    }

    [Fact]
    public async Task Phase1D_07_08_09_ExemptSkipped_ZeroTargetHandled_AdjustmentsRespected()
    {
        using var db = CreateInMemoryDb(nameof(Phase1D_07_08_09_ExemptSkipped_ZeroTargetHandled_AdjustmentsRespected));
        var (remSvc, allocSvc, _, _) = CreateServices(db);
        var (veh, drv) = await SeedVehicleAndDriverAsync(db, 3000m);

        var today = BusinessTime.GetCurrentBusinessDateEat();
        var d3 = today.AddDays(-3); // Exempted
        var d2 = today.AddDays(-2); // Zero target via adjustment (-3,000)
        var d1 = today.AddDays(-1); // Adjusted to 4,500 (+1,500)

        var r3 = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(d3)).Single(r => r.VehicleId == veh.Id);
        var r2 = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(d2)).Single(r => r.VehicleId == veh.Id);
        var r1 = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(d1)).Single(r => r.VehicleId == veh.Id);
        var rToday = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(today)).Single(r => r.VehicleId == veh.Id);

        await remSvc.SetRemittanceExemptStatusAsync(new ExemptRemittanceDto(r3.Id, "Garage maintenance"));
        await remSvc.AdjustDailyTargetAsync(new UpdateRemittanceTargetDto(r2.Id, -3000m, "Zero target day"));
        await remSvc.AdjustDailyTargetAsync(new UpdateRemittanceTargetDto(r1.Id, 1500m, "Peak weekend target"));

        var p = await SeedPaymentAsync(db, veh.Id, drv.Id, 5000m, today);
        var res = await allocSvc.AutoAllocatePaymentAsync(p.Id);
        Assert.True(res.IsSuccess);

        // Exempted d3 skipped, zero-target d2 skipped, adjusted d1 gets 4,500, today gets remaining 500
        Assert.Equal(0m, (await db.DailyRemittances.FindAsync(r3.Id))!.GetAuthoritativeAllocatedAmount());
        Assert.Equal(DailyRemittanceStatus.Exempted, (await db.DailyRemittances.FindAsync(r3.Id))!.Status);
        Assert.Equal(0m, (await db.DailyRemittances.FindAsync(r2.Id))!.GetAuthoritativeAllocatedAmount());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, (await db.DailyRemittances.FindAsync(r2.Id))!.Status);
        Assert.Equal(4500m, (await db.DailyRemittances.FindAsync(r1.Id))!.GetAuthoritativeAllocatedAmount());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, (await db.DailyRemittances.FindAsync(r1.Id))!.Status);
        Assert.Equal(500m, (await db.DailyRemittances.FindAsync(rToday.Id))!.GetAuthoritativeAllocatedAmount());
        Assert.Equal(2500m, (await db.DailyRemittances.FindAsync(rToday.Id))!.GetAuthoritativeBalance());
    }

    [Fact]
    public async Task Phase1D_10_11_VehicleIsolation_AndDriverChangesPreserveHistoricalAttribution()
    {
        using var db = CreateInMemoryDb(nameof(Phase1D_10_11_VehicleIsolation_AndDriverChangesPreserveHistoricalAttribution));
        var (remSvc, allocSvc, _, _) = CreateServices(db);
        var (v1, d1) = await SeedVehicleAndDriverAsync(db, 3000m);
        var v2 = new Vehicle { RegistrationNumber = "KDR-999Z", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var d2 = new Driver { FullName = "Second Driver", NationalId = "88887777", PhoneNumber = "0799999999", Status = DriverStatus.Active };
        db.Vehicles.Add(v2);
        db.Drivers.Add(d2);
        await db.SaveChangesAsync();

        var yesterday = BusinessTime.GetCurrentBusinessDateEat().AddDays(-1);
        var today = BusinessTime.GetCurrentBusinessDateEat();

        var rV1Yest = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(yesterday)).Single(r => r.VehicleId == v1.Id);
        var rV1Entity = await db.DailyRemittances.FindAsync(rV1Yest.Id);
        rV1Entity!.DriverId = d1.Id;
        await db.SaveChangesAsync();

        // Driver d2 takes over v1 today and pays 3,000 for v1
        var pV1 = await SeedPaymentAsync(db, v1.Id, d2.Id, 3000m, today);
        await allocSvc.AutoAllocatePaymentAsync(pV1.Id);

        // Cross-vehicle isolation: v2 yesterday untouched; v1 yesterday settled and keeps d1 attribution
        var v1YestDb = await db.DailyRemittances.FindAsync(rV1Yest.Id);
        Assert.Equal(DailyRemittanceStatus.FullyPaid, v1YestDb!.Status);
        Assert.Equal(d1.Id, v1YestDb.DriverId);

        var rV2Yest = await db.DailyRemittances.SingleAsync(r => r.VehicleId == v2.Id && r.RemittanceDate == yesterday);
        Assert.Equal(0m, rV2Yest.GetAuthoritativeAllocatedAmount());
    }

    [Fact]
    public async Task Phase1D_12_13_14_PriorAllocationsExcluded_ReversedAllocationsReallocatable_IdempotentRetries()
    {
        using var db = CreateInMemoryDb(nameof(Phase1D_12_13_14_PriorAllocationsExcluded_ReversedAllocationsReallocatable_IdempotentRetries));
        var (remSvc, allocSvc, _, reversalSvc) = CreateServices(db);
        var (veh, drv) = await SeedVehicleAndDriverAsync(db, 3000m);

        var today = BusinessTime.GetCurrentBusinessDateEat();
        var yesterday = today.AddDays(-1);
        var rYest = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(yesterday)).Single(r => r.VehicleId == veh.Id);
        var rToday = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(today)).Single(r => r.VehicleId == veh.Id);

        // p1 settles 1,000 of yesterday
        var p1 = await SeedPaymentAsync(db, veh.Id, drv.Id, 1000m, yesterday);
        await allocSvc.AutoAllocatePaymentAsync(p1.Id);

        // Idempotent retry of AutoAllocatePaymentAsync & AllocateFifoAsync
        var retry1 = await allocSvc.AutoAllocatePaymentAsync(p1.Id);
        var retry2 = await allocSvc.AllocateFifoAsync(new FifoAllocationRequestDto(p1.Id, veh.Id));
        Assert.True(retry1.IsSuccess);
        Assert.False(retry2.IsSuccess); // No remaining allocatable funds
        Assert.Single(await db.PaymentAllocations.Where(a => a.PaymentId == p1.Id && a.Status == PaymentAllocationStatus.Active).ToListAsync());

        // Reverse p1's allocation -> yesterday becomes 3,000 deficit again and p1's 1,000 is available for reallocation
        var allocId = (await db.PaymentAllocations.SingleAsync(a => a.PaymentId == p1.Id)).Id;
        var rev = await reversalSvc.ReversePaymentAllocationAsync(allocId, null, ReversalReasonCategory.IncorrectDate, "Reassign test", $"REV_ALLOC_{allocId}", "Owner");
        Assert.True(rev.IsSuccess);
        Assert.Equal(3000m, (await db.DailyRemittances.FindAsync(rYest.Id))!.GetAuthoritativeBalance());

        // Re-running AutoAllocatePaymentAsync on p1 validly reallocates 1,000 to yesterday
        var realloc = await allocSvc.AutoAllocatePaymentAsync(p1.Id);
        Assert.True(realloc.IsSuccess);
        Assert.Equal(2000m, (await db.DailyRemittances.FindAsync(rYest.Id))!.GetAuthoritativeBalance());
        Assert.Equal(0m, (await db.DailyRemittances.FindAsync(rToday.Id))!.GetAuthoritativeAllocatedAmount());
    }

    [Fact]
    public async Task Phase1D_18_19_20_22_FutureMaturity_LateExemption_AllocationVsPaymentReversal_BalancedMovements()
    {
        using var db = CreateInMemoryDb(nameof(Phase1D_18_19_20_22_FutureMaturity_LateExemption_AllocationVsPaymentReversal_BalancedMovements));
        var (remSvc, allocSvc, prepSvc, reversalSvc) = CreateServices(db);
        var (veh, drv) = await SeedVehicleAndDriverAsync(db, 3000m);

        var today = BusinessTime.GetCurrentBusinessDateEat();
        var tomorrow = today.AddDays(1);
        var dayAfter = today.AddDays(2);
        await remSvc.GetOrCreateDailyRemittancesForDateAsync(today);
        var rTomorrow = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(tomorrow)).Single(r => r.VehicleId == veh.Id);
        var rDayAfter = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(dayAfter)).Single(r => r.VehicleId == veh.Id);

        // Pay 9,000 -> today (3,000) + Prepayment (6,000)
        var p = await SeedPaymentAsync(db, veh.Id, drv.Id, 9000m, today);
        await allocSvc.AutoAllocatePaymentAsync(p.Id);
        var prep = await db.VehiclePrepayments.SingleAsync(vp => vp.SourcePaymentId == p.Id);

        // Allocate 3,000 to tomorrow and 3,000 to dayAfter
        await prepSvc.AllocatePrepaymentToRemittanceAsync(new AllocatePrepaymentRequestDto(prep.Id, rTomorrow.Id, 3000m), "Owner", today);
        await prepSvc.AllocatePrepaymentToRemittanceAsync(new AllocatePrepaymentRequestDto(prep.Id, rDayAfter.Id, 3000m), "Owner", today);

        // Mature tomorrow when business date reaches tomorrow
        var mat = await prepSvc.MatureEligiblePrepaymentsAsync(tomorrow, veh.Id, "System");
        Assert.True(mat.IsSuccess);
        Assert.Equal(1, mat.Value!.AllocationsMatured);
        Assert.Equal(3000m, mat.Value.TotalRevenueRecognized);

        // Late exemption on tomorrow -> reverses recognition (Dr 4010 / Cr 2120) and restores AvailableAmount = 3,000
        await remSvc.SetRemittanceExemptStatusAsync(new ExemptRemittanceDto(rTomorrow.Id, "Late accident exemption", "Owner"));
        var prepAfterExempt = await db.VehiclePrepayments.FindAsync(prep.Id);
        Assert.Equal(3000m, prepAfterExempt!.AvailableAmount);
        Assert.Equal(3000m, prepAfterExempt.AppliedAmount);
        Assert.Equal(0m, prepAfterExempt.RecognizedAmount);
        Assert.Equal(0m, prepAfterExempt.RefundedAmount);

        // Allocation correction on dayAfter -> restores AvailableAmount = 6,000 without incrementing RefundedAmount
        var dayAfterAlloc = await db.PaymentAllocations.SingleAsync(a => a.DailyRemittanceId == rDayAfter.Id && a.Status == PaymentAllocationStatus.Active);
        await reversalSvc.ReversePaymentAllocationAsync(dayAfterAlloc.Id, null, ReversalReasonCategory.IncorrectDate, "Wrong date", $"REV_ALLOC_{dayAfterAlloc.Id}", "Owner");
        var prepAfterAllocRev = await db.VehiclePrepayments.FindAsync(prep.Id);
        Assert.Equal(6000m, prepAfterAllocRev!.AvailableAmount);
        Assert.Equal(0m, prepAfterAllocRev.RefundedAmount);

        // Conservation & movement balance invariant
        Assert.Equal(
            prepAfterAllocRev.OriginalAmount,
            prepAfterAllocRev.AvailableAmount + prepAfterAllocRev.AppliedAmount + prepAfterAllocRev.RecognizedAmount + prepAfterAllocRev.RefundedAmount + prepAfterAllocRev.ReversedAmount);

        // Actual payment reversal -> distinct from allocation correction, marks payment Reversed and reverses prepayment
        var payRev = await reversalSvc.ReversePaymentAsync(p.Id, null, ReversalReasonCategory.Other, "Bounced payment", $"REV_PAY_{p.Id}", "Owner");
        Assert.True(payRev.IsSuccess);
        Assert.Equal(PaymentStatus.Reversed, (await db.Payments.FindAsync(p.Id))!.Status);
        var prepFinal = await db.VehiclePrepayments.FindAsync(prep.Id);
        Assert.Equal(PrepaymentStatus.Reversed, prepFinal!.Status);
        Assert.Equal(0m, prepFinal.LiabilityBalance);
    }

    [Theory]
    [InlineData("Cash")]
    [InlineData("Equity Bank")]
    [InlineData("M-Pesa")]
    public async Task Phase1D_21_CashBankAndMpesa_UseIdenticalFifoPriority(string paymentMethod)
    {
        using var db = CreateInMemoryDb($"{nameof(Phase1D_21_CashBankAndMpesa_UseIdenticalFifoPriority)}_{paymentMethod}");
        var (remSvc, allocSvc, _, _) = CreateServices(db);
        var (veh, drv) = await SeedVehicleAndDriverAsync(db, 3000m);

        var today = BusinessTime.GetCurrentBusinessDateEat();
        var yesterday = today.AddDays(-1);
        var rYest = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(yesterday)).Single(r => r.VehicleId == veh.Id);
        var rToday = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(today)).Single(r => r.VehicleId == veh.Id);

        var p = await SeedPaymentAsync(db, veh.Id, drv.Id, 4500m, today, paymentMethod);
        var res = await allocSvc.AutoAllocatePaymentAsync(p.Id);
        Assert.True(res.IsSuccess);

        Assert.Equal(DailyRemittanceStatus.FullyPaid, (await db.DailyRemittances.FindAsync(rYest.Id))!.Status);
        Assert.Equal(1500m, (await db.DailyRemittances.FindAsync(rToday.Id))!.GetAuthoritativeAllocatedAmount());
        Assert.Equal(1500m, (await db.DailyRemittances.FindAsync(rToday.Id))!.GetAuthoritativeBalance());
    }

    [Fact]
    public async Task Phase1D_15_23_24_MySql_ConcurrentAllocation_RollbackAndBackupRestorePreservation()
    {
        var dbName = NewEphemeralName("fl_phase1d");
        string? backupDir = null;
        await CreateEphemeralDatabaseAsync(dbName);
        try
        {
            await using (var setupDb = CreateMySqlContext(dbName))
            {
                await setupDb.Database.MigrateAsync();
                await DatabaseInitializer.InitializeAsync(setupDb, seedSampleData: false);
            }

            // 1. Real MySQL concurrency test: two simultaneous 3,000 payments against a single 3,000 obligation
            int vehicleId, remId, p1Id, p2Id;
            await using (var seedDb = CreateMySqlContext(dbName))
            {
                var (remSvc, _, _, _) = CreateServices(seedDb);
                var (veh, drv) = await SeedVehicleAndDriverAsync(seedDb, 3000m);
                var today = BusinessTime.GetCurrentBusinessDateEat();
                var rem = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(today)).Single(r => r.VehicleId == veh.Id);

                var p1 = await SeedPaymentAsync(seedDb, veh.Id, drv.Id, 3000m, today, "M-Pesa");
                var p2 = await SeedPaymentAsync(seedDb, veh.Id, drv.Id, 3000m, today, "Equity Bank");

                vehicleId = veh.Id;
                remId = rem.Id;
                p1Id = p1.Id;
                p2Id = p2.Id;
            }

            // Run both allocations concurrently on separate DbContext instances against MySQL 8.0
            var t1 = Task.Run(async () =>
            {
                await using var db1 = CreateMySqlContext(dbName);
                var (_, alloc1, _, _) = CreateServices(db1);
                return await alloc1.AutoAllocatePaymentAsync(p1Id);
            });
            var t2 = Task.Run(async () =>
            {
                await using var db2 = CreateMySqlContext(dbName);
                var (_, alloc2, _, _) = CreateServices(db2);
                return await alloc2.AutoAllocatePaymentAsync(p2Id);
            });

            var results = await Task.WhenAll(t1, t2);
            Assert.All(results, r => Assert.True(r.IsSuccess, r.ErrorMessage));

            await using (var verifyDb = CreateMySqlContext(dbName))
            {
                var remDb = await verifyDb.DailyRemittances.Include(r => r.Allocations).SingleAsync(r => r.Id == remId);
                // Obligation is NEVER over-allocated (exactly 3,000 allocated, never 6,000)
                Assert.Equal(3000m, remDb.GetAuthoritativeAllocatedAmount());
                Assert.Equal(DailyRemittanceStatus.FullyPaid, remDb.Status);

                // The second payment's 3,000 is safely held in VehiclePrepayments (Account 2120)
                var totalPrepaid = await verifyDb.VehiclePrepayments
                    .Where(vp => vp.VehicleId == vehicleId)
                    .SumAsync(vp => vp.AvailableAmount);
                Assert.Equal(3000m, totalPrepaid);

                // 2. Failed transaction test: AllocatePaymentAsync on non-existent remittance leaves zero partial changes
                var (_, allocVerify, _, _) = CreateServices(verifyDb);
                var failRes = await allocVerify.AllocatePaymentAsync(p1Id, 999999, 500m);
                Assert.False(failRes.IsSuccess);
                Assert.Equal(3000m, (await verifyDb.DailyRemittances.Include(r => r.Allocations).SingleAsync(r => r.Id == remId)).GetAuthoritativeAllocatedAmount());
            }

            // 3. Backup & Restore preservation on MySQL
            backupDir = Path.Combine(Path.GetTempPath(), $"fl_1d_bak_{Guid.NewGuid():N}");
            Directory.CreateDirectory(backupDir);
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", backupDir);
            string backupFile;
            await using (var bakDb = CreateMySqlContext(dbName))
            {
                var bakSvc = new BackupService(bakDb, new NullLogger(), new AuditService(bakDb));
                var backup = await bakSvc.CreateBackupAsync(new CreateBackupRequestDto { BackupType = BackupType.FullManual, CreatedBy = "Phase1DTest" });
                backupFile = backup.FullPath;
            }

            await using (var resDb = CreateMySqlContext(dbName))
            {
                var bakSvc = new BackupService(resDb, new NullLogger(), new AuditService(resDb));
                var restoreRes = await bakSvc.RestoreBackupAsync(new RestoreBackupRequestDto
                {
                    BackupFilePath = backupFile,
                    CreateSafetySnapshot = true,
                    RestoredBy = "Phase1DTest"
                });
                Assert.True(restoreRes.Success, restoreRes.Message);
                Assert.True(restoreRes.Validation?.IsValid);
            }

            await using (var postRestoreDb = CreateMySqlContext(dbName))
            {
                Assert.Equal(1, await postRestoreDb.PaymentAllocations.CountAsync(a => a.DailyRemittanceId == remId && a.Status == PaymentAllocationStatus.Active));
                Assert.Equal(1, await postRestoreDb.VehiclePrepayments.CountAsync(vp => vp.VehicleId == vehicleId));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", null);
            if (backupDir != null && Directory.Exists(backupDir))
                Directory.Delete(backupDir, true);
            await DropEphemeralDatabaseAsync(dbName);
        }
    }
}
