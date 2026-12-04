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

    [Fact]
    public async Task LoanRepaymentsAndBankRouting_RequirePendingLoanMatchingSelectedTarget()
    {
        await using var db = CreateInMemoryDb(nameof(LoanRepaymentsAndBankRouting_RequirePendingLoanMatchingSelectedTarget));
        var (journal, subledger, _, _, _, bankRecon) = CreateServices(db);
        var expenseSvc = new ExpenseService(db, new AuditService(db), journal);
        await journal.EnsureSystemAccountsSeededAsync();

        var driverA = new Driver { FullName = "Driver Alpha", NationalId = "10101010", PhoneNumber = "0710101010", Status = DriverStatus.Active };
        var driverB = new Driver { FullName = "Driver Beta", NationalId = "20202020", PhoneNumber = "0720202020", Status = DriverStatus.Active };
        var vehA = new Vehicle { RegistrationNumber = "KDA 111A", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 5000m, Status = VehicleStatus.Active };
        var vehB = new Vehicle { RegistrationNumber = "KDB 222B", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 5000m, Status = VehicleStatus.Active };
        db.Drivers.AddRange(driverA, driverB);
        db.Vehicles.AddRange(vehA, vehB);
        await db.SaveChangesAsync();

        // Owner capital to fund loans/bank operations
        await subledger.RecordOwnerEquityMovementAsync(new OwnerEquityMovementRequestDto(OwnerEquityMovementType.Contribution, 200000m, DateTime.UtcNow.Date, "Bank"), "Owner");

        // Driver A loan fully paid off; Driver B loan active
        var loanA = (await subledger.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(driverA.Id, 2000m, 0m, DateTime.UtcNow.Date, "Bank"), "Owner")).Value!;
        var loanB = (await subledger.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(driverB.Id, 5000m, 0m, DateTime.UtcNow.Date, "Bank"), "Owner")).Value!;
        Assert.True((await subledger.RecordDriverLoanRepaymentAsync(new DriverLoanRepaymentRequestDto(loanA.Id, 2000m, 0m, DateTime.UtcNow.Date, "Bank"), "Owner")).IsSuccess);

        // 1. Repaying paid-off driver loan (even interest-only) must fail
        var closedDriverLoanRepay = await subledger.RecordDriverLoanRepaymentAsync(
            new DriverLoanRepaymentRequestDto(loanA.Id, 0m, 250m, DateTime.UtcNow.Date, "Bank"), "Owner");
        Assert.False(closedDriverLoanRepay.IsSuccess);
        Assert.Contains("no pending balance", closedDriverLoanRepay.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // 2. Bank Recon routing DriverLoanRepayment for Driver A pointing to Driver B's loan must fail
        var bankTxMismatch = new BankTransaction
        {
            ExternalTransactionReference = "DLN-MISMATCH-1",
            SourceChannel = "M-Pesa",
            TransactionFingerprint = "FP-DLN-MISMATCH-1",
            TransactionDate = DateTime.UtcNow.Date,
            Amount = 1000m,
            DepositorName = "DRIVER ALPHA",
            Status = BankTransactionStatus.NeedsReview
        };
        db.BankTransactions.Add(bankTxMismatch);
        await db.SaveChangesAsync();

        var exDriverMismatch = await Assert.ThrowsAsync<InvalidOperationException>(() => bankRecon.RouteDepositAsync(
            new RouteBankDepositDto(bankTxMismatch.Id, BankDepositPurpose.DriverLoanRepayment, DriverId: driverA.Id, DriverLoanId: loanB.Id, PrincipalPaid: 1000m, InterestPaid: 0m, Reason: "Wrong driver loan", OverriddenBy: "Owner")));
        Assert.Contains("does not belong to the selected driver", exDriverMismatch.Message, StringComparison.OrdinalIgnoreCase);

        // 3. Business loan on vehA vs expense/routing for vehB or already-paid-off business loan
        var bizLoan = (await subledger.RecordBusinessLoanProceedsAsync(
            new CreateBusinessLoanRequestDto("Equity Bank", 10000m, 0m, DateTime.UtcNow.Date, vehA.Id, "Bank"), "Owner")).Value!;

        var expNoLoanVehB = await expenseSvc.RecordExpenseAsync(new CreateExpenseDto(
            ExpenseScope.Vehicle, vehB.Id, ExpenseCategory.LoanAmortization, 1000m, DateTime.UtcNow.Date, "Loan payment on wrong vehicle", "Bank"));
        Assert.False(expNoLoanVehB.IsSuccess);
        Assert.Contains("no pending active loan", expNoLoanVehB.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var bankTxBizMismatch = new BankTransaction
        {
            ExternalTransactionReference = "BLN-MISMATCH-1",
            SourceChannel = "Bank",
            TransactionFingerprint = "FP-BLN-MISMATCH-1",
            TransactionDate = DateTime.UtcNow.Date,
            Amount = 2000m,
            DepositorName = "BANK DEBIT",
            Direction = TransactionDirection.Debit,
            Status = BankTransactionStatus.NeedsReview
        };
        db.BankTransactions.Add(bankTxBizMismatch);
        await db.SaveChangesAsync();

        var exBizVehMismatch = await Assert.ThrowsAsync<InvalidOperationException>(() => bankRecon.RouteDepositAsync(
            new RouteBankDepositDto(bankTxBizMismatch.Id, BankDepositPurpose.BusinessLoanRepayment, VehicleId: vehB.Id, BusinessLoanId: bizLoan.Id, PrincipalPaid: 2000m, InterestPaid: 0m, Reason: "Wrong vehicle", OverriddenBy: "Owner")));
        Assert.Contains("not linked to the selected vehicle", exBizVehMismatch.Message, StringComparison.OrdinalIgnoreCase);

        // Pay off business loan fully, then attempt interest-only repayment -> must fail
        Assert.True((await subledger.RecordBusinessLoanRepaymentAsync(new BusinessLoanRepaymentRequestDto(bizLoan.Id, 10000m, 0m, DateTime.UtcNow.Date, "Bank"), "Owner")).IsSuccess);
        var closedBizRepay = await subledger.RecordBusinessLoanRepaymentAsync(new BusinessLoanRepaymentRequestDto(bizLoan.Id, 0m, 300m, DateTime.UtcNow.Date, "Bank"), "Owner");
        Assert.False(closedBizRepay.IsSuccess);
        Assert.Contains("no pending balance", closedBizRepay.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DriverAndBusinessLoans_EnforceSourceAccountBalance_NonCashConversion_Idempotency_AndDirectAssetFinancing()
    {
        await using var db = CreateInMemoryDb(nameof(DriverAndBusinessLoans_EnforceSourceAccountBalance_NonCashConversion_Idempotency_AndDirectAssetFinancing));
        var (journal, subledger, _, _, _, _) = CreateServices(db);
        await journal.EnsureSystemAccountsSeededAsync();

        var today = DateTime.UtcNow.Date;
        var driver = new Driver { FullName = "Funding Source Driver", NationalId = "30303030", PhoneNumber = "0730303030", Status = DriverStatus.Active };
        var vehicle = new Vehicle { RegistrationNumber = "KDF 777X", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 8000m, Status = VehicleStatus.Active };
        db.Drivers.Add(driver);
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        // Seed Bank (1020) = 20,000 and Cash (1010) = 5,000 (M-Pesa 1030 = 0)
        await subledger.RecordOwnerEquityMovementAsync(new OwnerEquityMovementRequestDto(OwnerEquityMovementType.Contribution, 20000m, today, "Bank"), "Owner");
        await subledger.RecordOwnerEquityMovementAsync(new OwnerEquityMovementRequestDto(OwnerEquityMovementType.Contribution, 5000m, today, "Cash"), "Owner");

        var balancesBefore = await subledger.GetLiquidAccountBalancesAsync(today);
        Assert.Equal(5000m, balancesBefore.Single(b => b.AccountCode == AccountingCodes.CashOnHand).AvailableBalance);
        Assert.Equal(20000m, balancesBefore.Single(b => b.AccountCode == AccountingCodes.BankAccount).AvailableBalance);
        Assert.Equal(0m, balancesBefore.Single(b => b.AccountCode == AccountingCodes.MpesaClearing).AvailableBalance);

        // 1. Disbursing 10,000 from Cash (only 5,000 available) without AllowOverdraft -> fails clearly
        var failLowCash = await subledger.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(
            DriverId: driver.Id,
            PrincipalAmount: 10000m,
            InterestRatePercent: 0m,
            DisbursementDate: today,
            PaymentMethod: "Cash",
            SourceAccountCode: AccountingCodes.CashOnHand,
            AllowOverdraft: false,
            ValidateSourceBalance: true), "Owner");
        Assert.False(failLowCash.IsSuccess);
        Assert.Contains("Insufficient balance in Cash (1010)", failLowCash.ErrorMessage);
        Assert.Equal(0, await db.DriverLoans.CountAsync());

        // 2. Disbursing 8,000 from Bank (20,000 available) with IdempotencyKey -> succeeds once & deducts 1020
        var disbBank1 = await subledger.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(
            DriverId: driver.Id,
            PrincipalAmount: 8000m,
            InterestRatePercent: 5m,
            DisbursementDate: today,
            PaymentMethod: "Bank",
            SourceAccountCode: AccountingCodes.BankAccount,
            ValidateSourceBalance: true,
            IdempotencyKey: "DLN-IDEM-001"), "Owner");
        var disbBank2 = await subledger.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(
            DriverId: driver.Id,
            PrincipalAmount: 8000m,
            InterestRatePercent: 5m,
            DisbursementDate: today,
            PaymentMethod: "Bank",
            SourceAccountCode: AccountingCodes.BankAccount,
            ValidateSourceBalance: true,
            IdempotencyKey: "DLN-IDEM-001"), "Owner");
        Assert.True(disbBank1.IsSuccess);
        Assert.True(disbBank2.IsSuccess);
        Assert.Equal(disbBank1.Value!.Id, disbBank2.Value!.Id);

        // 3. Explicit overdraft confirmation allows disbursing 6,000 from Cash (5,000 avail)
        var disbOverdraft = await subledger.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(
            DriverId: driver.Id,
            PrincipalAmount: 6000m,
            InterestRatePercent: 0m,
            DisbursementDate: today,
            PaymentMethod: "Cash",
            SourceAccountCode: AccountingCodes.CashOnHand,
            AllowOverdraft: true,
            ValidateSourceBalance: true), "Owner");
        Assert.True(disbOverdraft.IsSuccess);

        // 4. Non-cash conversion or non-liquid payment method is blocked to keep DriverLoans strictly liquid
        var nonCashLoan = await subledger.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(
            DriverId: driver.Id,
            PrincipalAmount: 2500m,
            InterestRatePercent: 0m,
            DisbursementDate: today,
            IsNonCashConversion: true,
            NonCashCreditAccountCode: AccountingCodes.OtherOperatingIncome,
            Notes: "Attempted non-cash shortfall conversion"), "Owner");
        Assert.False(nonCashLoan.IsSuccess);
        Assert.Contains("explicit liquid account", nonCashLoan.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var invalidMethodLoan = await subledger.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(
            DriverId: driver.Id,
            PrincipalAmount: 2500m,
            InterestRatePercent: 0m,
            DisbursementDate: today,
            PaymentMethod: "Clearing"), "Owner");
        Assert.False(invalidMethodLoan.IsSuccess);

        // 5. Business loan validation: reject invalid destination account & 1510 without linked vehicle
        var badBizDest = await subledger.RecordBusinessLoanProceedsAsync(new CreateBusinessLoanRequestDto(
            LenderName: "Bad Lender",
            PrincipalAmount: 50000m,
            InterestRatePercent: 10m,
            StartDate: today,
            PaymentMethod: "Credit"), "Owner");
        Assert.False(badBizDest.IsSuccess);

        var assetLoanNoVeh = await subledger.RecordBusinessLoanProceedsAsync(new CreateBusinessLoanRequestDto(
            LenderName: "KCB Asset Finance",
            PrincipalAmount: 500000m,
            InterestRatePercent: 12m,
            StartDate: today,
            VehicleId: null,
            PaidDirectlyToVehicleAsset: true), "Owner");
        Assert.False(assetLoanNoVeh.IsSuccess);

        // Business loan paid directly toward vehicle asset purchase -> Debit 1510, Credit 2210 (tagged VehicleId)
        var directVehLoan = await subledger.RecordBusinessLoanProceedsAsync(new CreateBusinessLoanRequestDto(
            LenderName: "KCB Asset Finance",
            PrincipalAmount: 500000m,
            InterestRatePercent: 12m,
            StartDate: today,
            VehicleId: vehicle.Id,
            PaidDirectlyToVehicleAsset: true,
            DebitAccountCode: AccountingCodes.VehicleFixedAssets,
            Notes: "Financed matatu purchase"), "Owner");
        Assert.True(directVehLoan.IsSuccess);

        var bizJrnLines = await db.JournalEntryLines
            .Include(l => l.Account)
            .Where(l => l.JournalEntryId == directVehLoan.Value!.JournalEntryId)
            .ToListAsync();
        Assert.Contains(bizJrnLines, l => l.Account.Code == AccountingCodes.VehicleFixedAssets && l.DebitAmount == 500000m && l.VehicleId == vehicle.Id);
        Assert.Contains(bizJrnLines, l => l.Account.Code == AccountingCodes.BusinessLoansPayable && l.CreditAmount == 500000m && l.VehicleId == vehicle.Id);

        // 6. Business loan repayment from M-Pesa (0 balance) without overdraft -> fails cleanly
        var failMpesaRepay = await subledger.RecordBusinessLoanRepaymentAsync(new BusinessLoanRepaymentRequestDto(
            BusinessLoanId: directVehLoan.Value!.Id,
            PrincipalPaid: 5000m,
            InterestPaid: 1000m,
            PaymentDate: today,
            PaymentMethod: "M-Pesa",
            SourceAccountCode: AccountingCodes.MpesaClearing,
            ValidateSourceBalance: true), "Owner");
        Assert.False(failMpesaRepay.IsSuccess);
        Assert.Contains("Insufficient balance in M-Pesa (1030)", failMpesaRepay.ErrorMessage);

        // Business loan repayment from Bank (1020) -> Debit 2210 (5,000) + Debit 5310 (1,000) = Credit 1020 (6,000)
        var repayBiz = await subledger.RecordBusinessLoanRepaymentAsync(new BusinessLoanRepaymentRequestDto(
            BusinessLoanId: directVehLoan.Value!.Id,
            PrincipalPaid: 5000m,
            InterestPaid: 1000m,
            PaymentDate: today,
            PaymentMethod: "Bank",
            SourceAccountCode: AccountingCodes.BankAccount,
            ValidateSourceBalance: true), "Owner");
        Assert.True(repayBiz.IsSuccess);

        var repJrnLines = await db.JournalEntryLines
            .Include(l => l.Account)
            .Where(l => l.JournalEntry.SourceType == AccountingSourceType.BusinessLoan && l.JournalEntry.Id != directVehLoan.Value.JournalEntryId)
            .ToListAsync();
        Assert.Contains(repJrnLines, l => l.Account.Code == AccountingCodes.BusinessLoansPayable && l.DebitAmount == 5000m && l.VehicleId == vehicle.Id);
        Assert.Contains(repJrnLines, l => l.Account.Code == AccountingCodes.LoanInterestExpense && l.DebitAmount == 1000m && l.VehicleId == vehicle.Id);
        Assert.Contains(repJrnLines, l => l.Account.Code == AccountingCodes.BankAccount && l.CreditAmount == 6000m && l.VehicleId == vehicle.Id);

        // Per-vehicle P&L includes 5310 Loan Interest Expense (1,000)
        var vehPnl = await journal.GetIncomeStatementAsync(today, today, vehicle.Id);
        Assert.Contains(vehPnl.ExpenseLines, e => e.AccountCode == AccountingCodes.LoanInterestExpense && e.Amount == 1000m);

        var balancesAfter = await subledger.GetLiquidAccountBalancesAsync(today);
        Assert.Equal(-1000m, balancesAfter.Single(b => b.AccountCode == AccountingCodes.CashOnHand).AvailableBalance); // 5,000 - 6,000 overdraft
        Assert.Equal(6000m, balancesAfter.Single(b => b.AccountCode == AccountingCodes.BankAccount).AvailableBalance);  // 20,000 - 8,000 - 6,000

        var tb = await journal.GetTrialBalanceAsync();
        Assert.True(tb.IsBalanced);
        var recon = await journal.ReconcileSubledgersAsync();
        Assert.True(recon.AllReconciled, string.Join("; ", recon.Items.Where(i => !i.IsReconciled).Select(i => $"{i.SubledgerName}: exp={i.ExpectedSubledgerBalance}, gl={i.GeneralLedgerBalance}, diff={i.Difference}")));
        var bizLoanRecon = recon.Items.Single(i => i.AccountCode == AccountingCodes.BusinessLoansPayable);
        Assert.Equal(0m, bizLoanRecon.Difference);
        Assert.Equal(495000m, bizLoanRecon.ExpectedSubledgerBalance);
    }

    [Fact]
    public async Task GuidedMonthEndCloseChecklist_EnforcesPrerequisitesAndSupportsOwnerOverride()
    {
        await using var db = CreateInMemoryDb(nameof(GuidedMonthEndCloseChecklist_EnforcesPrerequisitesAndSupportsOwnerOverride));
        var (journal, subledger, _, _, _, _) = CreateServices(db);
        await journal.EnsureSystemAccountsSeededAsync();

        var periodStart = new DateTime(2026, 11, 1);
        var periodEnd = new DateTime(2026, 11, 30);
        var pRes = await journal.CreateAccountingPeriodAsync(new CreateAccountingPeriodRequestDto(
            PeriodCode: "2026-11",
            Name: "November 2026",
            StartDate: periodStart,
            EndDate: periodEnd), "Owner");
        Assert.True(pRes.IsSuccess, pRes.ErrorMessage);
        int novPeriodId = pRes.Value!.Id;

        var vehicle = new Vehicle { RegistrationNumber = "KDP 901X", ExpectedDailyRemittance = 3500m, Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var seedEquity = await subledger.RecordOwnerEquityMovementAsync(new OwnerEquityMovementRequestDto(
            MovementType: OwnerEquityMovementType.Contribution,
            Amount: 600000m,
            TransactionDate: new DateTime(2026, 11, 2),
            PaymentMethod: "Bank",
            Description: "Capital injection for Nov assets"), "Owner");
        Assert.True(seedEquity.IsSuccess, seedEquity.ErrorMessage);

        var faRes = await subledger.AcquireFixedAssetAsync(new AcquireFixedAssetRequestDto(
            Name: "KDP 901X Bus Body",
            AcquisitionCost: 300000m,
            SalvageValue: 0m,
            UsefulLifeMonths: 60,
            AcquisitionDate: new DateTime(2026, 11, 5),
            VehicleId: vehicle.Id,
            PaymentMethod: "Bank"), "Owner");
        Assert.True(faRes.IsSuccess, faRes.ErrorMessage);

        var pendingTx = new BankTransaction
        {
            ExternalTransactionReference = "NOV-PEND-001",
            SourceChannel = "M-Pesa",
            TransactionFingerprint = "FP-NOV-PEND-001",
            TransactionDate = new DateTime(2026, 11, 15),
            Amount = 4500m,
            DepositorName = "JOHN DOE",
            Status = BankTransactionStatus.NeedsReview
        };
        db.BankTransactions.Add(pendingTx);
        await db.SaveChangesAsync();

        // 1. Initial checklist shows Step 1 pending bank tx & Step 2 unrun depreciation blocking normal close
        var initialChecklist = await journal.GetMonthEndChecklistAsync(novPeriodId);
        Assert.Equal(novPeriodId, initialChecklist.PeriodId);
        Assert.Equal(1, initialChecklist.PendingBankTransactionsCount);
        Assert.Equal(4500m, initialChecklist.PendingBankTransactionsAmount);
        Assert.False(initialChecklist.DepreciationRunCompleted);
        Assert.True(initialChecklist.TrialBalanceBalanced);
        Assert.True(initialChecklist.AllReconciled);
        Assert.False(initialChecklist.CanCloseSafely);
        Assert.True(initialChecklist.CanOwnerOverride);

        Assert.False(initialChecklist.Steps[0].Passed);
        Assert.Equal("open-bank-recon", initialChecklist.Steps[0].ActionKey);
        Assert.False(initialChecklist.Steps[1].Passed);
        Assert.Equal("run-depreciation", initialChecklist.Steps[1].ActionKey);
        Assert.True(initialChecklist.Steps[2].Passed);
        Assert.Equal("override-close-period", initialChecklist.Steps[3].ActionKey);

        // 2. Normal close & override without reason must both fail
        var blockedClose = await journal.CloseAccountingPeriodAsync(novPeriodId, "Admin", enforceChecklist: true);
        Assert.False(blockedClose.IsSuccess);
        Assert.Contains("pending Bank/M-Pesa transaction", blockedClose.ErrorMessage);

        var missingReasonOverride = await journal.CloseAccountingPeriodAsync(novPeriodId, "Owner", enforceChecklist: true, allowOverride: true, overrideReason: "   ");
        Assert.False(missingReasonOverride.IsSuccess);
        Assert.Contains("override reason is required", missingReasonOverride.ErrorMessage);

        // 3. Clear the pending bank transaction and run monthly depreciation for 2026-11
        pendingTx.Status = BankTransactionStatus.Ignored;
        await db.SaveChangesAsync();

        var deprRes = await subledger.RunMonthlyDepreciationAsync("2026-11", "Owner");
        Assert.True(deprRes.IsSuccess, deprRes.ErrorMessage);
        Assert.Equal(1, deprRes.Value!.AssetsDepreciated);

        // 4. Checklist now passes all prerequisite steps and enables normal close
        var readyChecklist = await journal.GetMonthEndChecklistAsync(novPeriodId);
        Assert.Equal(0, readyChecklist.PendingBankTransactionsCount);
        Assert.True(readyChecklist.DepreciationRunCompleted);
        Assert.True(readyChecklist.AllReconciled);
        Assert.True(readyChecklist.TrialBalanceBalanced);
        Assert.True(readyChecklist.CanCloseSafely);
        Assert.All(readyChecklist.Steps.Take(3), s => Assert.True(s.Passed));
        Assert.Equal("close-period", readyChecklist.Steps[3].ActionKey);

        var cleanClose = await journal.CloseAccountingPeriodAsync(novPeriodId, "Owner", enforceChecklist: true);
        Assert.True(cleanClose.IsSuccess, cleanClose.ErrorMessage);
        Assert.Equal(AccountingPeriodStatus.Closed, cleanClose.Value!.Status);

        // Backdated posting into closed November period is blocked
        var backdatedPost = await subledger.RecordOwnerEquityMovementAsync(new OwnerEquityMovementRequestDto(
            MovementType: OwnerEquityMovementType.Contribution,
            Amount: 1000m,
            TransactionDate: new DateTime(2026, 11, 20),
            PaymentMethod: "Cash",
            Description: "Backdated attempt"), "Owner");
        Assert.False(backdatedPost.IsSuccess);

        // 5. Owner override with documented reason succeeds on a separate open period with pending bank tx & logs audit
        var decPeriodRes = await journal.CreateAccountingPeriodAsync(new CreateAccountingPeriodRequestDto(
            PeriodCode: "2026-12",
            Name: "December 2026",
            StartDate: new DateTime(2026, 12, 1),
            EndDate: new DateTime(2026, 12, 31)), "Owner");
        Assert.True(decPeriodRes.IsSuccess, decPeriodRes.ErrorMessage);
        int decPeriodId = decPeriodRes.Value!.Id;

        db.BankTransactions.Add(new BankTransaction
        {
            ExternalTransactionReference = "DEC-PEND-001",
            SourceChannel = "Bank",
            TransactionFingerprint = "FP-DEC-PEND-001",
            TransactionDate = new DateTime(2026, 12, 10),
            Amount = 2000m,
            DepositorName = "UNIDENTIFIED",
            Status = BankTransactionStatus.Unmatched
        });
        await db.SaveChangesAsync();

        var overrideClose = await journal.CloseAccountingPeriodAsync(
            decPeriodId,
            "Owner",
            enforceChecklist: true,
            allowOverride: true,
            overrideReason: "Year-end statutory cutoff; bank query escalated to KCB");
        Assert.True(overrideClose.IsSuccess, overrideClose.ErrorMessage);
        Assert.Equal(AccountingPeriodStatus.Closed, overrideClose.Value!.Status);
        Assert.Contains("Year-end statutory cutoff", overrideClose.Value.Notes);

        var tbFinal = await journal.GetTrialBalanceAsync();
        Assert.True(tbFinal.IsBalanced);
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "AccountingPeriodClosedOverride" && a.EntityId == decPeriodId.ToString()));
    }
}
