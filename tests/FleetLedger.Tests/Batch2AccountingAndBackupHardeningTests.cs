using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Backup;
using FleetLedger.Infrastructure.BankIntegration;
using FleetLedger.Infrastructure.BankIntegration.Parsers;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class Batch2AccountingAndBackupHardeningTests
{
    private static FleetLedgerDbContext CreateDb(string name)
    {
        var opts = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(name)
            .Options;
        return new FleetLedgerDbContext(opts);
    }

    [Fact]
    public async Task RecordDriverLoanRepayment_WhenJournalFails_PreservesLoanAndRestoresPrincipal()
    {
        await using var db = CreateDb(nameof(RecordDriverLoanRepayment_WhenJournalFails_PreservesLoanAndRestoresPrincipal));
        var audit = new AuditService(db);
        var failingJournal = new FailingJournalService();
        var svc = new SubledgerAccountingService(db, failingJournal, audit);

        var driver = new Driver { FullName = "Samuel Kamau", PhoneNumber = "0712000111", Status = DriverStatus.Active };
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var loan = new DriverLoan
        {
            DriverId = driver.Id,
            LoanReference = "DL-2026-001",
            DisbursementDate = new DateTime(2026, 5, 1),
            PrincipalAmount = 10000m,
            OutstandingPrincipal = 10000m,
            PaymentMethod = "M-Pesa",
            Status = LoanStatus.Active
        };
        db.DriverLoans.Add(loan);
        await db.SaveChangesAsync();

        // Attempt full repayment where journal posting fails -> must NOT delete DriverLoan
        var res = await svc.RecordDriverLoanRepaymentAsync(new DriverLoanRepaymentRequestDto(
            DriverLoanId: loan.Id,
            PaymentDate: new DateTime(2026, 5, 10),
            PrincipalPaid: 10000m,
            InterestPaid: 0m,
            PaymentMethod: "M-Pesa",
            Reference: "REP-FAIL-1"));

        Assert.False(res.IsSuccess);

        var reloadedLoan = await db.DriverLoans.FirstOrDefaultAsync(l => l.Id == loan.Id);
        Assert.NotNull(reloadedLoan);
        Assert.Equal(10000m, reloadedLoan!.OutstandingPrincipal);
        Assert.Equal(LoanStatus.Active, reloadedLoan.Status);
        Assert.Equal(0, await db.DriverLoanRepayments.CountAsync());
    }

    [Fact]
    public async Task PostJournalAsync_RoundsSubCentLines_AndRejectsUnbalancedAfterRounding()
    {
        await using var db = CreateDb(nameof(PostJournalAsync_RoundsSubCentLines_AndRejectsUnbalancedAfterRounding));
        var audit = new AuditService(db);
        var journalService = new JournalService(db, audit);

        // Two debits of 100.004 round to 100.00 + 100.00 = 200.00; credit of 200.008 rounds to 200.01 -> must reject!
        var unbalanced = await journalService.PostJournalAsync(new PostJournalRequestDto(
            AccountingDate: new DateTime(2026, 6, 15),
            Description: "Sub-cent rounding test",
            SourceType: AccountingSourceType.Manual,
            SourceRecordId: "MAN-ROUND-1",
            Lines:
            [
                new(AccountingCodes.CashOnHand, 100.004m, 0m, "Debit 1"),
                new(AccountingCodes.BankAccount, 100.004m, 0m, "Debit 2"),
                new(AccountingCodes.OtherOperatingIncome, 0m, 200.008m, "Credit 1")
            ]));

        Assert.False(unbalanced.IsSuccess);
        Assert.Contains("Unbalanced", unbalanced.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        // Balanced after 2-decimal rounding: 100.004 -> 100.00 and 100.004 -> 100.00 => 200.00
        var balanced = await journalService.PostJournalAsync(new PostJournalRequestDto(
            AccountingDate: new DateTime(2026, 6, 15),
            Description: "Balanced sub-cent rounding test",
            SourceType: AccountingSourceType.Manual,
            SourceRecordId: "MAN-ROUND-2",
            Lines:
            [
                new(AccountingCodes.CashOnHand, 100.004m, 0m, "Debit 1"),
                new(AccountingCodes.OtherOperatingIncome, 0m, 100.004m, "Credit 1")
            ]));

        Assert.True(balanced.IsSuccess);
        var persistedLines = await db.JournalEntryLines.ToListAsync();
        Assert.All(persistedLines, l =>
        {
            Assert.Equal(Math.Round(l.DebitAmount, 2), l.DebitAmount);
            Assert.Equal(Math.Round(l.CreditAmount, 2), l.CreditAmount);
        });
    }

    [Fact]
    public async Task ClosedPeriodLocks_BlockMutationsAcrossExpensesReversalsRemittancesPrepaymentsMaintenanceAndBankRecon()
    {
        await using var db = CreateDb(nameof(ClosedPeriodLocks_BlockMutationsAcrossExpensesReversalsRemittancesPrepaymentsMaintenanceAndBankRecon));
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        var expenseSvc = new ExpenseService(db, audit, journal);
        var prepaymentSvc = new VehiclePrepaymentService(db, audit, journal);
        var assignmentSvc = new DriverAssignmentService(db, audit);
        var remittanceSvc = new DailyRemittanceService(db, assignmentSvc, audit);
        var maintSvc = new MaintenanceService(db, audit, expenseSvc);

        // Lock January 2026
        db.AccountingPeriods.Add(new AccountingPeriod
        {
            Name = "2026-01",
            StartDate = new DateTime(2026, 1, 1),
            EndDate = new DateTime(2026, 1, 31),
            Status = AccountingPeriodStatus.Closed
        });

        var vehicle = new Vehicle { RegistrationNumber = "KCA 999Z", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Closed Period Driver", PhoneNumber = "0700111222", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var closedDate = new DateTime(2026, 1, 15);
        var openDate = new DateTime(2026, 2, 15);

        // 1. Expense edit & void in closed period -> blocked
        var exp = new Expense
        {
            VehicleId = vehicle.Id,
            ExpenseScope = ExpenseScope.Vehicle,
            Category = ExpenseCategory.Fuel,
            Amount = 1500m,
            ExpenseDate = closedDate,
            Description = "Jan Fuel",
            PaymentMethod = "Cash",
            Status = ExpenseStatus.Active
        };
        db.Expenses.Add(exp);

        // 2. DailyRemittance adjust & close/reopen in closed period -> blocked
        var rem = new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = closedDate,
            OriginalTarget = 3000m,
            ExpectedAmount = 3000m,
            Status = DailyRemittanceStatus.Pending
        };
        db.DailyRemittances.Add(rem);

        // 3. Maintenance record in closed period with NoShiftImpact -> moving ServiceDate to open period must be blocked
        var maint = new MaintenanceRecord
        {
            VehicleId = vehicle.Id,
            MaintenanceType = MaintenanceType.OilChange,
            Description = "Jan oil change",
            ServiceDate = closedDate,
            Mileage = 10000,
            Cost = 4000m,
            Status = MaintenanceStatus.Completed,
            ShiftImpactMode = ShiftImpactMode.NoShiftImpact
        };
        db.MaintenanceRecords.Add(maint);

        // 4. BankTransaction in closed period -> Ignore must throw InvalidOperationException
        var bankTx = new BankTransaction
        {
            BankName = "Equity Bank",
            SourceChannel = "Equity Bank",
            ExternalTransactionReference = "CLOSED-TX-1",
            TransactionFingerprint = "fp-closed-1",
            TransactionDate = closedDate,
            Amount = 3000m,
            DepositorName = "TEST",
            NormalizedDepositorName = "TEST",
            Status = BankTransactionStatus.Unmatched
        };
        db.BankTransactions.Add(bankTx);
        await db.SaveChangesAsync();

        var updateExpRes = await expenseSvc.UpdateExpenseAsync(new UpdateExpenseDto(exp.Id, 2000m, ExpenseCategory.Fuel, "Edited", "Cash", null, null, null, null));
        Assert.False(updateExpRes.IsSuccess);

        var voidExpRes = await expenseSvc.VoidExpenseAsync(new VoidExpenseDto(exp.Id, "Void attempt", "Owner"));
        Assert.False(voidExpRes.IsSuccess);

        var adjRes = await remittanceSvc.AdjustDailyTargetAsync(new UpdateRemittanceTargetDto(rem.Id, -500m, "Closed adj", "Owner"));
        Assert.False(adjRes.IsSuccess);

        var reopenRes = await remittanceSvc.ReopenOperatingDayAsync(closedDate);
        Assert.False(reopenRes.IsSuccess);

        var prepExemptRes = await prepaymentSvc.HandleRemittanceExemptionAsync(rem.Id, "Closed exemption", "Owner");
        Assert.False(prepExemptRes.IsSuccess);

        await Assert.ThrowsAsync<InvalidOperationException>(() => maintSvc.UpdateMaintenanceAsync(new UpdateMaintenanceDto(
            Id: maint.Id,
            ServiceDate: openDate,
            MaintenanceType: MaintenanceType.OilChange,
            Description: "Attempt move to Feb",
            Mileage: 10050,
            Cost: 4000m,
            Garage: null,
            NextServiceDate: null,
            NextServiceMileage: null,
            Status: MaintenanceStatus.Completed,
            InvoiceNumber: null,
            TechnicianNotes: null,
            Notes: null,
            AlsoRecordExpense: false,
            ShiftImpactMode: ShiftImpactMode.NoShiftImpact)));

        var bankReconSvc = new BankReconciliationService(
            db,
            new BankStatementParserFactory(new ProfileDrivenCsvParser()),
            new PaymentResolutionService(db, assignmentSvc, audit),
            new DriverService(db, audit),
            new PaymentAllocationService(db, audit, prepaymentSvc, journal),
            new NotificationService(db, new NullAppLogger()),
            new SubledgerAccountingService(db, journal, audit),
            expenseSvc,
            journal);

        await Assert.ThrowsAsync<InvalidOperationException>(() => bankReconSvc.IgnoreTransactionAsync(bankTx.Id, "Closed period ignore"));
    }

    [Fact]
    public async Task ReconcileSubledgersAsync_EvaluatesHistoricalBalancesAsOfCutoff_WithoutPostCutoffDrift()
    {
        await using var db = CreateDb(nameof(ReconcileSubledgersAsync_EvaluatesHistoricalBalancesAsOfCutoff_WithoutPostCutoffDrift));
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        var subledger = new SubledgerAccountingService(db, journal, audit);

        await journal.EnsureSystemAccountsSeededAsync();

        // Seed opening cash so loan disbursement passes liquid-funds check
        var openRes = await journal.PostJournalAsync(new PostJournalRequestDto(
            AccountingDate: new DateTime(2026, 1, 1),
            Description: "Owner opening capital",
            SourceType: AccountingSourceType.Manual,
            SourceRecordId: "CAP-001",
            Lines:
            [
                new(AccountingCodes.MpesaClearing, 50000m, 0m, "Opening M-Pesa"),
                new(AccountingCodes.OwnerCapital, 0m, 50000m, "Owner equity")
            ]));
        Assert.True(openRes.IsSuccess);

        var driver = new Driver { FullName = "Cutoff Driver", PhoneNumber = "0722333444", Status = DriverStatus.Active };
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        // Disburse KES 10,000 driver loan in January 2026
        var loanRes = await subledger.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(
            DriverId: driver.Id,
            PrincipalAmount: 10000m,
            InterestRatePercent: 0m,
            DisbursementDate: new DateTime(2026, 1, 10),
            PaymentMethod: "M-Pesa",
            Notes: "Jan loan"));
        Assert.True(loanRes.IsSuccess);

        // Repay KES 4,000 AFTER Jan 31 cutoff (in February 2026)
        var repRes = await subledger.RecordDriverLoanRepaymentAsync(new DriverLoanRepaymentRequestDto(
            DriverLoanId: loanRes.Value!.Id,
            PaymentDate: new DateTime(2026, 2, 5),
            PrincipalPaid: 4000m,
            InterestPaid: 0m,
            PaymentMethod: "M-Pesa",
            Reference: "FEB-REP-1"));
        Assert.True(repRes.IsSuccess);

        // Reconcile as of Jan 31, 2026 -> subledger 1130 MUST be 10,000 (matching GL 1130), NOT live 6,000!
        var janRecon = await journal.ReconcileSubledgersAsync(new DateTime(2026, 1, 31));
        var item1130 = Assert.Single(janRecon.Items, i => i.AccountCode == AccountingCodes.DriverLoansReceivable);
        Assert.Equal(10000m, item1130.ExpectedSubledgerBalance);
        Assert.Equal(10000m, item1130.GeneralLedgerBalance);
        Assert.True(item1130.IsReconciled);
    }

    [Theory]
    [InlineData("SET @@GLOBAL.general_log = 1;")]
    [InlineData("SET @@SESSION.sql_log_bin = 0;")]
    [InlineData("CREATE TRIGGER evil_trig AFTER INSERT ON vehicles FOR EACH ROW BEGIN GRANT ALL ON *.* TO 'hacker'@'%'; END;")]
    [InlineData("CREATE EVENT evil_evt ON SCHEDULE EVERY 1 HOUR DO BEGIN PREPARE s FROM 'DROP DATABASE mysql'; EXECUTE s; END;")]
    [InlineData("CREATE PROCEDURE evil_proc() BEGIN SELECT * FROM owners INTO OUTFILE '/tmp/pwn.txt'; END;")]
    public void SqlRestoreScriptValidator_BlocksPrivilegedSetAndUnsafeCompoundRoutineBodies(string maliciousSql)
    {
        var result = SqlRestoreScriptValidator.ValidateAndSplitStatements(maliciousSql, "fleetledgerdb");
        Assert.False(result.IsValid);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Fact]
    public void BackupEncryptionService_Decompress_EnforcesMaxSizeGuardrail()
    {
        byte[] raw = new byte[4096];
        Array.Fill(raw, (byte)'A');
        byte[] compressed = BackupEncryptionService.Compress(raw);

        Assert.Throws<InvalidDataException>(() => BackupEncryptionService.Decompress(compressed, maxDecompressedBytes: 1024));
    }

    private sealed class FailingJournalService : IJournalService
    {
        public Task EnsureSystemAccountsSeededAsync() => Task.CompletedTask;
        public Task<Result<JournalEntryDto>> PostJournalAsync(PostJournalRequestDto request, string actor = "System")
            => Task.FromResult(Result<JournalEntryDto>.Failure("Simulated journal failure"));
        public Task<Result<JournalEntryDto>> ReverseJournalAsync(int journalEntryId, string reason, string idempotencyKey, string actor = "Owner") => throw new NotImplementedException();
        public Task<IReadOnlyList<ChartOfAccountDto>> GetChartOfAccountsAsync() => throw new NotImplementedException();
        public Task<Result<ChartOfAccountDto>> CreateAccountAsync(CreateChartOfAccountRequestDto request, string actor = "Owner") => throw new NotImplementedException();
        public Task<IReadOnlyList<JournalEntryDto>> GetJournalEntriesAsync(DateTime? fromDate = null, DateTime? toDate = null, AccountingSourceType? sourceType = null, JournalEntryStatus? status = null, int? vehicleId = null) => throw new NotImplementedException();
        public Task<JournalPagedResultDto> GetJournalEntriesPagedAsync(DateTime? fromDate = null, DateTime? toDate = null, AccountingSourceType? sourceType = null, JournalEntryStatus? status = null, int? vehicleId = null, string? accountCode = null, string? reference = null, int page = 1, int pageSize = 25) => throw new NotImplementedException();
        public Task<Result<AccountingExportFileDto>> ExportReportAsync(string reportType, string format, DateTime? fromDate = null, DateTime? toDate = null, DateTime? asOfDate = null, string? accountCode = null, int? vehicleId = null) => throw new NotImplementedException();
        public Task<MonthEndStatusDto> GetMonthEndStatusAsync(DateTime? asOfDate = null) => throw new NotImplementedException();
        public Task<MonthEndChecklistDto> GetMonthEndChecklistAsync(int? periodId = null) => throw new NotImplementedException();
        public Task<Result<GeneralLedgerReportDto>> GetGeneralLedgerAsync(string accountCode, DateTime? fromDate = null, DateTime? toDate = null, int? vehicleId = null) => throw new NotImplementedException();
        public Task<TrialBalanceDto> GetTrialBalanceAsync(DateTime? asOfDate = null, int? vehicleId = null) => throw new NotImplementedException();
        public Task<IncomeStatementDto> GetIncomeStatementAsync(DateTime fromDate, DateTime toDate, int? vehicleId = null) => throw new NotImplementedException();
        public Task<BalanceSheetDto> GetBalanceSheetAsync(DateTime? asOfDate = null, int? vehicleId = null) => throw new NotImplementedException();
        public Task<CashFlowStatementDto> GetCashFlowStatementAsync(DateTime fromDate, DateTime toDate, int? vehicleId = null) => throw new NotImplementedException();
        public Task<SubledgerReconciliationReportDto> ReconcileSubledgersAsync(DateTime? asOfDate = null) => throw new NotImplementedException();
        public Task<IReadOnlyList<AccountingPeriodDto>> GetAccountingPeriodsAsync() => throw new NotImplementedException();
        public Task<Result<AccountingPeriodDto>> CreateAccountingPeriodAsync(CreateAccountingPeriodRequestDto request, string actor = "Owner") => throw new NotImplementedException();
        public Task<Result<AccountingPeriodDto>> CloseAccountingPeriodAsync(int periodId, string actor = "Owner") => throw new NotImplementedException();
        public Task<Result<AccountingPeriodDto>> CloseAccountingPeriodAsync(int periodId, string actor, bool enforceChecklist, bool allowOverride = false, string? overrideReason = null) => throw new NotImplementedException();
        public Task<Result<AccountingPeriodDto>> ReopenAccountingPeriodAsync(int periodId, string reason, string actor = "Owner") => throw new NotImplementedException();
        public Task<int> AutoLockEligiblePeriodsAsync(int autoLockAfterDays, DateTime? asOfBusinessDateEat = null, string actor = "System") => throw new NotImplementedException();
        public Task<HistoricalInitializationPreviewDto> GetHistoricalInitializationPreviewAsync() => throw new NotImplementedException();
        public Task<Result<HistoricalInitializationResultDto>> InitializeHistoricalAccountingAsync(HistoricalInitializationRequestDto request, string actor = "Owner") => throw new NotImplementedException();
    }

    private sealed class NullAppLogger : IAppLogger
    {
        public void LogInfo(string message, string? module = null, string? action = null, string? user = null) { }
        public void LogWarning(string message, string? module = null, string? action = null, string? user = null) { }
        public void LogError(string message, Exception? ex = null, string? module = null, string? action = null, string? user = null) { }
        public void LogCritical(string message, Exception? ex = null, string? module = null, string? action = null, string? user = null) { }
        public string GetLogsDirectory() => Path.GetTempPath();
    }
}
