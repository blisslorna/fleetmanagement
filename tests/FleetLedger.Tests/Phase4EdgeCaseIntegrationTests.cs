using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.BankIntegration;
using FleetLedger.Infrastructure.BankIntegration.Parsers;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class Phase4EdgeCaseIntegrationTests
{
    private sealed class NullLogger : IAppLogger
    {
        public void LogInfo(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogWarning(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogError(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogCritical(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
    }

    private static FleetLedgerDbContext CreateInMemoryDb(string name)
        => new(new DbContextOptionsBuilder<FleetLedgerDbContext>().UseInMemoryDatabase(name).Options);

    private static (
        JournalService Journal,
        SubledgerAccountingService Subledger,
        VehiclePrepaymentService Prepayment,
        PaymentAllocationService Allocation,
        DailyRemittanceService Remittance,
        BankReconciliationService BankRecon) CreateServices(FleetLedgerDbContext db)
    {
        var logger = new NullLogger();
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        var subledger = new SubledgerAccountingService(db, journal, audit);
        var prepayment = new VehiclePrepaymentService(db, audit, journal);
        var allocation = new PaymentAllocationService(db, audit, prepayment, journal);
        var assignment = new DriverAssignmentService(db, audit);
        var remittance = new DailyRemittanceService(db, assignment, audit);
        var driverSvc = new DriverService(db, audit);
        var resolution = new PaymentResolutionService(db, assignment, audit);
        var parserFactory = new BankStatementParserFactory(new ProfileDrivenCsvParser());
        var bankRecon = new BankReconciliationService(
            db,
            parserFactory,
            resolution,
            driverSvc,
            allocation,
            new NotificationService(db, logger),
            subledger,
            new ExpenseService(db, audit, journal),
            journal);
        return (journal, subledger, prepayment, allocation, remittance, bankRecon);
    }

    [Fact]
    public async Task Holiday_Arrears_LoanProtection_MpesaFee_And_FifoSplit_ReconcilesToZeroVariance()
    {
        await using var db = CreateInMemoryDb(nameof(Holiday_Arrears_LoanProtection_MpesaFee_And_FifoSplit_ReconcilesToZeroVariance));
        var (journal, subledger, _, _, _, bankRecon) = CreateServices(db);
        await journal.EnsureSystemAccountsSeededAsync();

        var day1 = new DateTime(2026, 11, 26);
        var day2 = new DateTime(2026, 11, 27);
        var holiday = new DateTime(2026, 11, 28);

        var vehicle = new Vehicle
        {
            RegistrationNumber = "KCA 401P",
            Make = "Toyota",
            Model = "Hiace",
            ExpectedDailyRemittance = 10000m,
            Status = VehicleStatus.Active,
            CreatedAt = day1
        };
        var driver = new Driver
        {
            FullName = "John Kamau",
            NationalId = "ID-401",
            PhoneNumber = "0712000401",
            Status = DriverStatus.Active,
            AutoDeductLoanAmount = 2000m,
            AutoDeductSavingsAmount = 1000m,
            CreatedAt = day1
        };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = day1,
            IsActive = true,
            ShiftType = ShiftType.FullDay
        });

        db.PublicHolidays.Add(new PublicHoliday
        {
            Date = DateOnly.FromDateTime(holiday),
            Name = "National Holiday",
            IsRecurringAnnual = false
        });

        db.DailyRemittances.AddRange(
            new DailyRemittance { VehicleId = vehicle.Id, DriverId = driver.Id, RemittanceDate = day1, OriginalTarget = 10000m, ExpectedAmount = 10000m, CachedAllocatedAmount = 0m, Status = DailyRemittanceStatus.Pending },
            new DailyRemittance { VehicleId = vehicle.Id, DriverId = driver.Id, RemittanceDate = day2, OriginalTarget = 10000m, ExpectedAmount = 10000m, CachedAllocatedAmount = 0m, Status = DailyRemittanceStatus.Pending },
            new DailyRemittance { VehicleId = vehicle.Id, DriverId = driver.Id, RemittanceDate = holiday, OriginalTarget = 10000m, ExpectedAmount = 0m, CachedAllocatedAmount = 0m, Status = DailyRemittanceStatus.Exempted }
        );
        await db.SaveChangesAsync();

        // Active Driver Loan (1130) via Subledger so GL 1130 == Subledger
        var loanRes = await subledger.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(
            DriverId: driver.Id,
            PrincipalAmount: 8000m,
            InterestRatePercent: 0m,
            DisbursementDate: day1,
            PaymentMethod: "Cash",
            Notes: "Initial loan"), "Owner");
        Assert.True(loanRes.IsSuccess);

        // Incoming M-Pesa deposit on holiday at 23:58 EAT with KES 100 fee (out-of-order TransTime)
        var incomingReq = new IncomingBankPaymentRequest(
            Reference: "MPESA-HOL-001",
            Amount: 25000m,
            DepositorName: "JOHN KAMAU",
            BankName: "M-Pesa",
            TransactionFee: 100m,
            SourceChannel: "M-Pesa",
            TransTime: "20261128235800");

        var res1 = await bankRecon.ProcessIncomingBankPaymentAsync(incomingReq);
        // Replay exact same callback -> idempotent
        var res2 = await bankRecon.ProcessIncomingBankPaymentAsync(incomingReq);

        Assert.Equal(res1.BankTransactionId, res2.BankTransactionId);
        Assert.Equal("Transaction reference already processed.", res2.Message);
        Assert.Equal(1, await db.BankTransactions.CountAsync(t => t.ExternalTransactionReference == "MPESA-HOL-001"));

        var savedTx = await db.BankTransactions.FindAsync(res1.BankTransactionId);
        Assert.NotNull(savedTx);
        Assert.Equal(holiday, savedTx!.TransactionDate.Date);
        Assert.Equal(BankTransactionStatus.MatchedPendingConfirmation, savedTx.Status);
        Assert.Null(savedTx.PaymentId);

        // Route deposit to VehicleRemittance
        var routeRes = await bankRecon.RouteDepositAsync(new RouteBankDepositDto(
            BankTransactionId: savedTx.Id,
            Purpose: BankDepositPurpose.VehicleRemittance,
            DriverId: driver.Id,
            VehicleId: vehicle.Id,
            Reason: "Route holiday arrears + surplus",
            OverriddenBy: "Owner"));

        Assert.NotNull(routeRes.PaymentId);
        Assert.True(routeRes.HasSurplus, $"Expected surplus on routeRes. Summary: {routeRes.Summary}");

        var d1 = await db.DailyRemittances.FirstAsync(r => r.VehicleId == vehicle.Id && r.RemittanceDate == day1);
        var d2 = await db.DailyRemittances.FirstAsync(r => r.VehicleId == vehicle.Id && r.RemittanceDate == day2);
        var d3 = await db.DailyRemittances.FirstAsync(r => r.VehicleId == vehicle.Id && r.RemittanceDate == holiday);
        Assert.Equal(DailyRemittanceStatus.FullyPaid, d1.Status);
        Assert.Equal(DailyRemittanceStatus.FullyPaid, d2.Status);
        Assert.Equal(DailyRemittanceStatus.Exempted, d3.Status);
        Assert.Equal(0m, d3.CachedAllocatedAmount);

        var loan = await db.DriverLoans.FirstAsync(l => l.DriverId == driver.Id);
        Assert.True(loan.OutstandingPrincipal == 6000m, $"Expected 6000, got {loan.OutstandingPrincipal}. Summary: {routeRes.Summary}");

        var savingsTotal = await db.DriverSavingsTransactions
            .Where(s => s.DriverId == driver.Id && s.MovementType == DriverSavingsMovementType.Contribution)
            .SumAsync(s => s.Amount);
        Assert.Equal(1000m, savingsTotal);

        // Roll remaining surplus (2000) into 2120 Vehicle Prepayment
        var (_, _, prepayment, _, _, _) = CreateServices(db);
        var prepayRoll = await prepayment.CreatePrepaymentFromPaymentAsync(new CreatePrepaymentRequestDto(
            PaymentId: routeRes.PaymentId!.Value,
            Amount: routeRes.SurplusAmount,
            Notes: "Roll remaining surplus to tomorrow prepayment"), "Owner");
        Assert.True(prepayRoll.IsSuccess, prepayRoll.ErrorMessage);

        var prepay = await db.VehiclePrepayments.FirstAsync(p => p.VehicleId == vehicle.Id);
        Assert.Equal(2000m, prepay.AvailableAmount);

        var allLines = await db.JournalEntryLines.ToListAsync();
        Assert.Equal(allLines.Sum(l => l.DebitAmount), allLines.Sum(l => l.CreditAmount));

        var recon = await journal.ReconcileSubledgersAsync();
        Assert.True(recon.AllReconciled, string.Join("; ", recon.Items.Where(i => !i.IsReconciled).Select(i => $"{i.SubledgerName}: exp={i.ExpectedSubledgerBalance}, gl={i.GeneralLedgerBalance}, diff={i.Difference}")));
    }

    [Fact]
    public async Task Prepayment_DoesNotBurn_On_Holiday_Or_Downtime_Matures_On_ActiveDay()
    {
        await using var db = CreateInMemoryDb(nameof(Prepayment_DoesNotBurn_On_Holiday_Or_Downtime_Matures_On_ActiveDay));
        var (journal, _, prepayment, _, remittance, _) = CreateServices(db);
        await journal.EnsureSystemAccountsSeededAsync();

        var holiday = new DateTime(2026, 11, 28);
        var downtimeDay = new DateTime(2026, 11, 29);
        var activeDay = new DateTime(2026, 11, 30);

        var vehicle = new Vehicle
        {
            RegistrationNumber = "KCA 402P",
            Make = "Nissan",
            Model = "Caravan",
            ExpectedDailyRemittance = 5000m,
            Status = VehicleStatus.Active,
            CreatedAt = holiday
        };
        var driver = new Driver
        {
            FullName = "Mary Wanjiku",
            NationalId = "ID-402",
            PhoneNumber = "0712000402",
            Status = DriverStatus.Active,
            CreatedAt = holiday
        };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = holiday,
            IsActive = true
        });
        db.PublicHolidays.Add(new PublicHoliday
        {
            Date = DateOnly.FromDateTime(holiday),
            Name = "Test Holiday",
            IsRecurringAnnual = false
        });
        db.VehicleDowntimes.Add(new VehicleDowntime
        {
            VehicleId = vehicle.Id,
            StartDate = downtimeDay,
            EndDate = downtimeDay,
            DowntimeType = "Mechanical Breakdown",
            Reason = "Gearbox service",
            ExemptRemittance = true
        });
        await db.SaveChangesAsync();

        var seedPayment = new Payment
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            Amount = 5000m,
            PaymentDate = holiday.AddDays(-1)
        };
        db.Payments.Add(seedPayment);
        await db.SaveChangesAsync();

        var prepRes = await prepayment.CreatePrepaymentFromPaymentAsync(new CreatePrepaymentRequestDto(
            PaymentId: seedPayment.Id,
            Amount: 5000m,
            Notes: "Seed prepayment"), "Owner");
        Assert.True(prepRes.IsSuccess);

        // Generate holiday target -> prepayment must NOT burn
        await remittance.GetOrCreateDailyRemittancesForDateAsync(holiday);
        await prepayment.AutoApplyAvailablePrepaymentsAsync(holiday, vehicle.Id, "System");

        // Downtime day (UnderMaintenance) -> prepayment must NOT burn
        vehicle.Status = VehicleStatus.UnderMaintenance;
        await db.SaveChangesAsync();
        await remittance.GetOrCreateDailyRemittancesForDateAsync(downtimeDay);
        await prepayment.AutoApplyAvailablePrepaymentsAsync(downtimeDay, vehicle.Id, "System");

        var activePrepBefore = await db.VehiclePrepayments.FirstAsync(p => p.VehicleId == vehicle.Id);
        Assert.Equal(5000m, activePrepBefore.AvailableAmount);

        // Active operating day -> prepayment matures automatically
        vehicle.Status = VehicleStatus.Active;
        await db.SaveChangesAsync();
        await remittance.GetOrCreateDailyRemittancesForDateAsync(activeDay);
        await prepayment.AutoApplyAvailablePrepaymentsAsync(activeDay, vehicle.Id, "System");

        var activeRem = await db.DailyRemittances.FirstAsync(r => r.VehicleId == vehicle.Id && r.RemittanceDate == activeDay);
        Assert.Equal(DailyRemittanceStatus.FullyPaid, activeRem.Status);
        Assert.Equal(5000m, activeRem.CachedAllocatedAmount);

        var activePrepAfter = await db.VehiclePrepayments.FirstAsync(p => p.VehicleId == vehicle.Id);
        Assert.Equal(0m, activePrepAfter.AvailableAmount);

        var recon = await journal.ReconcileSubledgersAsync();
        Assert.True(recon.AllReconciled, string.Join("; ", recon.Items.Where(i => !i.IsReconciled).Select(i => $"{i.SubledgerName}: exp={i.ExpectedSubledgerBalance}, gl={i.GeneralLedgerBalance}, diff={i.Difference}")));
    }

    [Fact]
    public async Task ClosedPeriod_Rejects_Routing_Depreciation_And_Reversal_Without_PartialWrites()
    {
        await using var db = CreateInMemoryDb(nameof(ClosedPeriod_Rejects_Routing_Depreciation_And_Reversal_Without_PartialWrites));
        var (journal, subledger, _, _, _, bankRecon) = CreateServices(db);
        await journal.EnsureSystemAccountsSeededAsync();

        var closedDate = new DateTime(2026, 10, 15);
        db.AccountingPeriods.Add(new AccountingPeriod
        {
            Name = "October 2026",
            StartDate = new DateTime(2026, 10, 1),
            EndDate = new DateTime(2026, 10, 31),
            Status = AccountingPeriodStatus.Closed,
            ClosedAt = new DateTime(2026, 11, 2),
            ClosedBy = "Owner"
        });

        var vehicle = new Vehicle
        {
            RegistrationNumber = "KCA 403P",
            Make = "Isuzu",
            Model = "NQR",
            ExpectedDailyRemittance = 6000m,
            Status = VehicleStatus.Active,
            CreatedAt = closedDate
        };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var faRes = await subledger.AcquireFixedAssetAsync(new AcquireFixedAssetRequestDto(
            Name: "KCA 403P Bus",
            AcquisitionCost: 1200000m,
            SalvageValue: 0m,
            UsefulLifeMonths: 60,
            AcquisitionDate: new DateTime(2026, 1, 1),
            VehicleId: vehicle.Id,
            PaymentMethod: "Bank"), "Owner");
        Assert.True(faRes.IsSuccess, faRes.ErrorMessage);

        var closedTx = new BankTransaction
        {
            ExternalTransactionReference = "CLOSED-TX-001",
            SourceChannel = "M-Pesa",
            TransactionFingerprint = "FP-CLOSED-001",
            TransactionDate = closedDate,
            Amount = 6000m,
            DepositorName = "UNKNOWN SENDER",
            Status = BankTransactionStatus.Unmatched
        };
        db.BankTransactions.Add(closedTx);
        await db.SaveChangesAsync();

        int initialJournalCount = await db.JournalEntries.CountAsync();

        // 1. Depreciation in closed period must fail cleanly
        var depRes = await subledger.RunMonthlyDepreciationAsync("2026-10", "Owner");
        Assert.False(depRes.IsSuccess);
        Assert.Equal(initialJournalCount, await db.JournalEntries.CountAsync());

        // 2. Routing into closed period must reject cleanly without partial writes
        await Assert.ThrowsAnyAsync<Exception>(() => bankRecon.RouteDepositAsync(new RouteBankDepositDto(
            BankTransactionId: closedTx.Id,
            Purpose: BankDepositPurpose.VehicleRemittance,
            VehicleId: vehicle.Id,
            Reason: "Attempt in closed period",
            OverriddenBy: "Owner")));
        Assert.Equal(0, await db.Payments.CountAsync());
        Assert.Equal(initialJournalCount, await db.JournalEntries.CountAsync());

        // 3. Webhook reversal in closed period must NOT auto-reverse; must raise ReversalRequired notification
        var revRes = await bankRecon.ProcessWebhookReversalAsync(new WebhookReversalRequestDto("M-Pesa", "CLOSED-TX-001", "Daraja reversal"));
        Assert.True(revRes.Success);
        Assert.Equal("ReversalRequired", revRes.Outcome);
        Assert.Equal(1, await db.Notifications.CountAsync(n => !n.IsRead));

        var recon = await journal.ReconcileSubledgersAsync();
        Assert.True(recon.AllReconciled, string.Join("; ", recon.Items.Where(i => !i.IsReconciled).Select(i => $"{i.SubledgerName}: exp={i.ExpectedSubledgerBalance}, gl={i.GeneralLedgerBalance}, diff={i.Difference}")));
    }
}
