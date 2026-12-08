using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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

public class OperationalRulesDeepeningTests
{
    private static FleetLedgerDbContext CreateDb(string name)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        return new FleetLedgerDbContext(options);
    }

    private sealed class NullLogger : IAppLogger
    {
        public void LogInfo(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogWarning(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogError(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogCritical(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
    }

    [Fact]
    public async Task Prepayment2120_AutoApply_PausesWhenSettingDisabled_OrVehicleUnderMaintenance_OrExempted_OrPendingHoliday()
    {
        using var db = CreateDb(nameof(Prepayment2120_AutoApply_PausesWhenSettingDisabled_OrVehicleUnderMaintenance_OrExempted_OrPendingHoliday));
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        await journal.EnsureSystemAccountsSeededAsync();
        var prepaySvc = new VehiclePrepaymentService(db, audit, journal);

        var dToday = new DateTime(2026, 9, 20);
        var vehicle = new Vehicle
        {
            RegistrationNumber = "KDN 212P",
            Make = "Toyota",
            Model = "HiAce",
            Status = VehicleStatus.Active,
            ExpectedDailyRemittance = 10000m
        };
        var driver = new Driver
        {
            FullName = "Samuel Njoroge",
            NationalId = "31002211",
            PhoneNumber = "0711002233",
            EmploymentStartDate = dToday.AddMonths(-1),
            Status = DriverStatus.Active
        };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var sourcePay = new Payment
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            Amount = 10000m,
            PaymentDate = dToday.AddDays(-1),
            Status = PaymentStatus.Confirmed,
            MatchingMethod = PaymentMatchingMethod.CashDirect
        };
        db.Payments.Add(sourcePay);
        await db.SaveChangesAsync();

        var prepRes = await prepaySvc.CreatePrepaymentFromPaymentAsync(
            new CreatePrepaymentRequestDto(sourcePay.Id, 10000m, "Tomorrow cushion"),
            "Owner");
        Assert.True(prepRes.IsSuccess, prepRes.ErrorMessage);
        int prepId = prepRes.Value!.Id;

        var rem = new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = dToday,
            OriginalTarget = 10000m,
            ExpectedAmount = 10000m,
            Status = DailyRemittanceStatus.Pending
        };
        db.DailyRemittances.Add(rem);
        await db.SaveChangesAsync();

        // 1. Disabled in SystemSettings -> does not consume 2120
        db.SystemSettings.Add(new SystemSetting { SettingKey = "AutoApplyVehiclePrepayments", SettingValue = "false", Category = "Workflow" });
        await db.SaveChangesAsync();

        var resDisabled = await prepaySvc.AutoApplyAvailablePrepaymentsAsync(dToday, vehicle.Id, "System");
        Assert.True(resDisabled.IsSuccess);
        Assert.Equal(0, resDisabled.Value!.AllocationsMatured);
        Assert.Equal(10000m, (await db.VehiclePrepayments.FindAsync(prepId))!.AvailableAmount);

        // Enable setting now
        var settingRow = await db.SystemSettings.FirstAsync(s => s.SettingKey == "AutoApplyVehiclePrepayments");
        settingRow.SettingValue = "true";
        await db.SaveChangesAsync();

        // 2. Vehicle UnderMaintenance on active operating date -> pauses consumption
        vehicle.Status = VehicleStatus.UnderMaintenance;
        await db.SaveChangesAsync();

        var resMaint = await prepaySvc.AutoApplyAvailablePrepaymentsAsync(dToday, vehicle.Id, "System");
        Assert.True(resMaint.IsSuccess);
        Assert.Equal(0, resMaint.Value!.AllocationsMatured);
        Assert.Equal(10000m, (await db.VehiclePrepayments.FindAsync(prepId))!.AvailableAmount);

        // Restore Active, but mark holiday pending -> still paused
        vehicle.Status = VehicleStatus.Active;
        rem.IsHolidayDecisionPending = true;
        rem.Status = DailyRemittanceStatus.PendingHolidayDecision;
        await db.SaveChangesAsync();

        var resPendingHol = await prepaySvc.AutoApplyAvailablePrepaymentsAsync(dToday, vehicle.Id, "System");
        Assert.Equal(0, resPendingHol.Value!.AllocationsMatured);
        Assert.Equal(10000m, (await db.VehiclePrepayments.FindAsync(prepId))!.AvailableAmount);

        // Active operating day with non-zero target -> consumes 2120 -> 4010 cleanly
        rem.IsHolidayDecisionPending = false;
        rem.Status = DailyRemittanceStatus.Pending;
        await db.SaveChangesAsync();

        var resActive = await prepaySvc.AutoApplyAvailablePrepaymentsAsync(dToday, vehicle.Id, "System");
        Assert.True(resActive.IsSuccess, resActive.ErrorMessage);
        Assert.Equal(1, resActive.Value!.AllocationsMatured);
        Assert.Equal(0m, (await db.VehiclePrepayments.FindAsync(prepId))!.AvailableAmount);
        Assert.Equal(10000m, (await db.VehiclePrepayments.FindAsync(prepId))!.RecognizedAmount);
    }

    [Fact]
    public async Task BankReconciliation_RespectsRequireManualDepositRouting_AndAutoConfirmConfidenceThreshold()
    {
        using var db = CreateDb(nameof(BankReconciliation_RespectsRequireManualDepositRouting_AndAutoConfirmConfidenceThreshold));
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        await journal.EnsureSystemAccountsSeededAsync();
        var assignSvc = new DriverAssignmentService(db, audit);
        var csvParser = new ProfileDrivenCsvParser();
        var factory = new BankStatementParserFactory(csvParser);
        var driverSvc = new DriverService(db, audit);
        var resSvc = new PaymentResolutionService(db, assignSvc, audit);
        var prepSvc = new VehiclePrepaymentService(db, audit, journal);
        var allocSvc = new PaymentAllocationService(db, audit, prepSvc, journal);
        var notifSvc = new NotificationService(db, new NullLogger());
        var bankSvc = new BankReconciliationService(db, factory, resSvc, driverSvc, allocSvc, notifSvc, journalService: journal);

        var d = new DateTime(2026, 9, 22);
        var driver = new Driver { FullName = "John Kamau", NationalId = "22003344", PhoneNumber = "0712000111", Status = DriverStatus.Active };
        var vehicle = new Vehicle { RegistrationNumber = "KDO 771M", Make = "Toyota", Model = "HiAce", Status = VehicleStatus.Active, ExpectedDailyRemittance = 3000m };
        db.Drivers.Add(driver);
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        db.DriverPaymentNames.Add(new DriverPaymentName { DriverId = driver.Id, RecognizedName = "JOHN KAMAU", NormalizedName = "JOHN KAMAU", IsPrimary = true });
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment { DriverId = driver.Id, VehicleId = vehicle.Id, StartDate = d.AddDays(-5), DailyTarget = 3000m, Status = AssignmentStatus.Active });
        db.DailyRemittances.Add(new DailyRemittance { VehicleId = vehicle.Id, DriverId = driver.Id, RemittanceDate = d, OriginalTarget = 3000m, ExpectedAmount = 3000m, Status = DailyRemittanceStatus.Pending });

        // Explicitly enable RequireManualDepositRouting
        db.SystemSettings.Add(new SystemSetting { SettingKey = "RequireManualDepositRouting", SettingValue = "true", Category = "Workflow" });
        await db.SaveChangesAsync();

        var csv1 =
            "Txn Date,Reference,Particulars,Amount Debited,Amount Credited\n" +
            "22/09/2026,REQ_MAN_01,DEPOSIT BY JOHN KAMAU,,3000.00\n";
        using var s1 = new MemoryStream(Encoding.UTF8.GetBytes(csv1));
        var batch1 = await bankSvc.ImportStatementAsync(s1, "manual.csv", "EQUITY", "Owner");

        Assert.Equal(1, batch1.MatchedPendingCount);
        Assert.Equal(0, batch1.AutoReconciledCount);
        Assert.Empty(await db.Payments.ToListAsync());
        Assert.Equal(BankTransactionStatus.MatchedPendingConfirmation, (await db.BankTransactions.FirstAsync()).Status);

        // Disable RequireManualDepositRouting, set AutoConfirmConfidenceThreshold = 95, test fuzzy name ("KAMAU J")
        (await db.SystemSettings.FirstAsync(s => s.SettingKey == "RequireManualDepositRouting")).SettingValue = "false";
        db.SystemSettings.Add(new SystemSetting { SettingKey = "AutoConfirmConfidenceThreshold", SettingValue = "95", Category = "Banking" });
        await db.SaveChangesAsync();

        var csv2 =
            "Txn Date,Reference,Particulars,Amount Debited,Amount Credited\n" +
            "22/09/2026,REQ_FUZ_02,DEPOSIT BY KAMAU JOHN,,3000.00\n";
        using var s2 = new MemoryStream(Encoding.UTF8.GetBytes(csv2));
        var batch2 = await bankSvc.ImportStatementAsync(s2, "fuzzy.csv", "EQUITY", "Owner");

        Assert.Equal(1, batch2.MatchedPendingCount);
        Assert.Equal(0, batch2.AutoReconciledCount);
    }

    [Fact]
    public async Task MonthEndChecklist_BlocksUnallocatedInflows_UnresolvedHolidays_OpenMaintenance_AndSupportsAutoLockAfterDays()
    {
        using var db = CreateDb(nameof(MonthEndChecklist_BlocksUnallocatedInflows_UnresolvedHolidays_OpenMaintenance_AndSupportsAutoLockAfterDays));
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        await journal.EnsureSystemAccountsSeededAsync();
        var prepSvc = new VehiclePrepaymentService(db, audit, journal);
        var allocSvc = new PaymentAllocationService(db, audit, prepSvc, journal);
        var assignSvc = new DriverAssignmentService(db, audit);
        var remSvc = new DailyRemittanceService(db, assignSvc, audit);

        var periodRes = await journal.CreateAccountingPeriodAsync(new CreateAccountingPeriodRequestDto(
            "2026-10", "October 2026", new DateTime(2026, 10, 1), new DateTime(2026, 10, 31)), "Owner");
        Assert.True(periodRes.IsSuccess, periodRes.ErrorMessage);
        int octId = periodRes.Value!.Id;

        var octDate = new DateTime(2026, 10, 20);
        var vehicle = new Vehicle { RegistrationNumber = "KDN 888L", Make = "Toyota", Model = "HiAce", Status = VehicleStatus.Active, ExpectedDailyRemittance = 5000m, CurrentMileage = 50000 };
        var driver = new Driver { FullName = "Grace Wanjiku", NationalId = "29009911", PhoneNumber = "0711998877", EmploymentStartDate = octDate.AddMonths(-1), Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        // 1. Open DailyRemittance + Confirmed unallocated payment
        var rem = new DailyRemittance { VehicleId = vehicle.Id, DriverId = driver.Id, RemittanceDate = octDate, OriginalTarget = 5000m, ExpectedAmount = 5000m, Status = DailyRemittanceStatus.Underpaid };
        db.DailyRemittances.Add(rem);
        var pay = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 5000m, PaymentDate = octDate, Status = PaymentStatus.Confirmed, MatchingMethod = PaymentMatchingMethod.CashDirect };
        db.Payments.Add(pay);

        // 2. Unresolved Pending Holiday Decision inside October 2026
        var hol = new PublicHoliday { Name = "Mashujaa Day", Date = new DateOnly(2026, 10, 20), IsRecurringAnnual = false };
        db.PublicHolidays.Add(hol);
        await db.SaveChangesAsync();

        var holDec = new PublicHolidayOccurrenceDecision
        {
            PublicHolidayId = hol.Id,
            HolidayDate = new DateOnly(2026, 10, 20),
            DecisionStatus = HolidayDecisionStatus.Pending
        };
        db.PublicHolidayOccurrenceDecisions.Add(holDec);

        // 3. InProgress Maintenance inside October 2026
        var maint = new MaintenanceRecord
        {
            VehicleId = vehicle.Id,
            ServiceDate = new DateTime(2026, 10, 15),
            MaintenanceType = MaintenanceType.BrakeService,
            Description = "Oct pending brake check",
            Mileage = 50000,
            Cost = 0m,
            Status = MaintenanceStatus.InProgress,
            ShiftImpactMode = ShiftImpactMode.NoShiftImpact
        };
        db.MaintenanceRecords.Add(maint);
        await db.SaveChangesAsync();

        var checklist = await journal.GetMonthEndChecklistAsync(octId);
        Assert.Equal(1, checklist.UnallocatedPaymentsCount);
        Assert.Equal(1, checklist.UnresolvedHolidayDecisionsCount);
        Assert.Equal(1, checklist.OpenMaintenanceDowntimeCount);
        Assert.False(checklist.CanCloseSafely);
        Assert.False(checklist.Steps[0].Passed);
        Assert.False(checklist.Steps[4].Passed);

        var blockedClose = await journal.CloseAccountingPeriodAsync(octId, "Owner", enforceChecklist: true);
        Assert.False(blockedClose.IsSuccess);
        Assert.Contains("unallocated", blockedClose.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Holiday", blockedClose.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Maintenance", blockedClose.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // Clear all blockers cleanly
        var allocRes = await allocSvc.AutoAllocatePaymentAsync(pay.Id);
        Assert.True(allocRes.IsSuccess, allocRes.ErrorMessage);
        holDec.DecisionStatus = HolidayDecisionStatus.Enforced;
        maint.Status = MaintenanceStatus.Completed;
        await db.SaveChangesAsync();

        // AutoLockAfterDays = 5 -> before Nov 5 stays open, on Nov 10 locks automatically
        int beforeGrace = await journal.AutoLockEligiblePeriodsAsync(5, new DateTime(2026, 11, 3), "System");
        Assert.Equal(0, beforeGrace);

        int afterGrace = await journal.AutoLockEligiblePeriodsAsync(5, new DateTime(2026, 11, 10), "System");
        Assert.Equal(1, afterGrace);
        Assert.Equal(AccountingPeriodStatus.Closed, (await db.AccountingPeriods.FindAsync(octId))!.Status);
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "AccountingPeriodAutoLocked" && a.EntityId == octId.ToString()));

        // Closed-period mutation guardrails reject voluntary collections & allocations inside October 2026
        var volRes = await remSvc.RecordVoluntaryHolidayCollectionAsync(rem.Id, 1000m, "Late cash", "Owner");
        Assert.False(volRes.IsSuccess);
        Assert.Contains("closed accounting period", volRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LoansAndSavings_EnforceLiquidBalances_NonCashShortfallSeparation_ClosedPeriod_AndAuditTrail()
    {
        using var db = CreateDb(nameof(LoansAndSavings_EnforceLiquidBalances_NonCashShortfallSeparation_ClosedPeriod_AndAuditTrail));
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        await journal.EnsureSystemAccountsSeededAsync();
        var subledger = new SubledgerAccountingService(db, journal, audit);

        var dOpen = new DateTime(2026, 11, 10);
        var driver = new Driver { FullName = "Daniel Kiprop", NationalId = "28112233", PhoneNumber = "0711334455", EmploymentStartDate = dOpen.AddMonths(-2), Status = DriverStatus.Active };
        var vehicle = new Vehicle { RegistrationNumber = "KDN 113A", Make = "Isuzu", Model = "NMR", Status = VehicleStatus.Active, ExpectedDailyRemittance = 12000m };
        db.Drivers.Add(driver);
        db.Vehicles.Add(vehicle);
        db.AccountingPeriods.Add(new AccountingPeriod
        {
            PeriodCode = "2026-09",
            Name = "September 2026",
            StartDate = new DateTime(2026, 9, 1),
            EndDate = new DateTime(2026, 9, 30),
            Status = AccountingPeriodStatus.Closed,
            ClosedAt = DateTime.UtcNow,
            ClosedBy = "Owner"
        });
        await db.SaveChangesAsync();

        // 1. Shortfall-to-loan conversion is strictly rejected
        var nonCashRes = await subledger.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(
            driver.Id, 5000m, 0m, dOpen, "Cash", IsNonCashConversion: true), "Owner");
        Assert.False(nonCashRes.IsSuccess);
        Assert.Contains("remittance shortfalls", nonCashRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // 2. Insufficient liquid account balance rejects disbursement
        var emptyCashRes = await subledger.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(
            driver.Id, 5000m, 0m, dOpen, "Cash", SourceAccountCode: AccountingCodes.CashOnHand, ValidateSourceBalance: true), "Owner");
        Assert.False(emptyCashRes.IsSuccess);
        Assert.Contains("Insufficient balance", emptyCashRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // Fund Cash (1010) via Owner contribution
        var fundRes = await subledger.RecordOwnerEquityMovementAsync(new OwnerEquityMovementRequestDto(
            OwnerEquityMovementType.Contribution, 20000m, dOpen, "Cash", "Float"), "Owner");
        Assert.True(fundRes.IsSuccess, fundRes.ErrorMessage);

        // 3. Disburse Driver Loan (1130) & Repay -> structured JSON AuditLogs with before/after KES
        var disbRes = await subledger.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(
            driver.Id, 6000m, 0m, dOpen, "Cash", SourceAccountCode: AccountingCodes.CashOnHand, ValidateSourceBalance: true), "Owner");
        Assert.True(disbRes.IsSuccess, disbRes.ErrorMessage);

        var disbAudit = await db.AuditLogs.FirstOrDefaultAsync(a => a.Action == "DriverLoanDisbursed" && a.EntityId == disbRes.Value!.Id.ToString());
        Assert.NotNull(disbAudit);
        Assert.Contains("\"LiquidBalanceBefore\":20000", disbAudit!.PreviousValue);
        Assert.Contains("\"LiquidBalanceAfter\":14000", disbAudit.NewValue);

        var repRes = await subledger.RecordDriverLoanRepaymentAsync(new DriverLoanRepaymentRequestDto(
            disbRes.Value!.Id, 2500m, 200m, dOpen, "Cash"), "Owner");
        Assert.True(repRes.IsSuccess, repRes.ErrorMessage);
        Assert.Equal(3500m, repRes.Value!.OutstandingPrincipal);

        var repAudit = await db.AuditLogs.FirstOrDefaultAsync(a => a.Action == "DriverLoanRepaymentRecorded" && a.EntityId == disbRes.Value.Id.ToString());
        Assert.NotNull(repAudit);
        Assert.Contains("\"OutstandingBefore\":6000", repAudit!.PreviousValue);
        Assert.Contains("\"OutstandingAfter\":3500", repAudit.NewValue);

        // 4. Business Loan (2210 / 5310) & closed period block
        var bizClosedRes = await subledger.RecordBusinessLoanProceedsAsync(new CreateBusinessLoanRequestDto(
            "Equity Bank", 100000m, 12m, new DateTime(2026, 9, 15), vehicle.Id, "Bank"), "Owner");
        Assert.False(bizClosedRes.IsSuccess);
        Assert.Contains("closed accounting period", bizClosedRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var bizOpenRes = await subledger.RecordBusinessLoanProceedsAsync(new CreateBusinessLoanRequestDto(
            "Equity Bank", 100000m, 12m, dOpen, vehicle.Id, "Bank"), "Owner");
        Assert.True(bizOpenRes.IsSuccess, bizOpenRes.ErrorMessage);
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "BusinessLoanCreated" && a.EntityId == bizOpenRes.Value!.Id.ToString()));
    }
}
