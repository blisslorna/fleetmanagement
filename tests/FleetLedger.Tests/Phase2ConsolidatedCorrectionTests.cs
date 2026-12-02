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
public class Phase2ConsolidatedCorrectionTests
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
        JournalService JournalSvc,
        SubledgerAccountingService SubledgerSvc,
        DailyRemittanceService RemittanceSvc,
        PaymentAllocationService AllocationSvc,
        VehiclePrepaymentService PrepaymentSvc,
        ExpenseService ExpenseSvc,
        ReversalService ReversalSvc) CreateServices(FleetLedgerDbContext db)
    {
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        var subledger = new SubledgerAccountingService(db, journal, audit);
        var prepayment = new VehiclePrepaymentService(db, audit, journal);
        var allocation = new PaymentAllocationService(db, audit, prepayment, journal);
        var remittance = new DailyRemittanceService(db, new DriverAssignmentService(db, audit), audit);
        var expense = new ExpenseService(db, audit, journal);
        var reversal = new ReversalService(db, audit, journal);
        return (journal, subledger, remittance, allocation, prepayment, expense, reversal);
    }

    [Fact]
    public async Task WorkstreamA_HistoricalInitialization_Idempotent_PreservesDates_RejectsUnbalancedOpening()
    {
        using var db = CreateInMemoryDb(nameof(WorkstreamA_HistoricalInitialization_Idempotent_PreservesDates_RejectsUnbalancedOpening));
        var (jrnSvc, _, _, _, _, _, _) = CreateServices(db);

        var veh = new Vehicle { RegistrationNumber = "KDH-100A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var drv = new Driver { FullName = "Hist Driver", NationalId = "10010010", PhoneNumber = "0700100100", Status = DriverStatus.Active };
        db.Vehicles.Add(veh);
        db.Drivers.Add(drv);
        await db.SaveChangesAsync();

        var histDate = BusinessTime.GetCurrentBusinessDateEat().AddDays(-10);
        var rem = new DailyRemittance { VehicleId = veh.Id, DriverId = drv.Id, RemittanceDate = histDate, OriginalTarget = 3000m, ExpectedAmount = 3000m, Status = DailyRemittanceStatus.FullyPaid, CachedAllocatedAmount = 3000m };
        db.DailyRemittances.Add(rem);
        await db.SaveChangesAsync();

        var pay = new Payment { VehicleId = veh.Id, DriverId = drv.Id, Amount = 3000m, PaymentDate = histDate, Status = PaymentStatus.Confirmed };
        db.Payments.Add(pay);
        await db.SaveChangesAsync();

        var alloc = new PaymentAllocation { PaymentId = pay.Id, DailyRemittanceId = rem.Id, AllocatedAmount = 3000m, Status = PaymentAllocationStatus.Active, IsRevenueRecognized = true, RecognizedAtUtc = histDate };
        db.PaymentAllocations.Add(alloc);

        var exp = new Expense { ExpenseScope = ExpenseScope.Vehicle, VehicleId = veh.Id, Category = ExpenseCategory.Fuel, Amount = 800m, ExpenseDate = histDate, Description = "Legacy fuel", PaymentMethod = "Cash", Status = ExpenseStatus.Active };
        db.Expenses.Add(exp);
        await db.SaveChangesAsync();

        // Preview sees unposted historical records
        var preview = await jrnSvc.GetHistoricalInitializationPreviewAsync();
        Assert.True(preview.HasAnyUnpostedHistory);
        Assert.Equal(1, preview.UnpostedPaymentsCount);
        Assert.Equal(1, preview.UnpostedAllocationsCount);
        Assert.Equal(1, preview.UnpostedExpensesCount);

        // Unbalanced opening balances rejected
        var badInit = await jrnSvc.InitializeHistoricalAccountingAsync(new HistoricalInitializationRequestDto(
            histDate,
            [new(AccountingCodes.BankAccount, 10000m, 0m), new(AccountingCodes.OwnerCapital, 0m, 9000m)]));
        Assert.False(badInit.IsSuccess);
        Assert.Equal(0, await db.JournalEntries.CountAsync());

        // Valid initialization with balanced opening balances
        var goodInit = await jrnSvc.InitializeHistoricalAccountingAsync(new HistoricalInitializationRequestDto(
            histDate,
            [new(AccountingCodes.BankAccount, 50000m, 0m), new(AccountingCodes.OwnerCapital, 0m, 50000m)],
            IncludeUnpostedOperationalHistory: true,
            SourceReference: "OPENING-2026"));
        Assert.True(goodInit.IsSuccess, goodInit.ErrorMessage);
        Assert.Equal(4, goodInit.Value!.NewlyPostedJournalsCount); // Opening + PayRcpt + AllocRev + Expense
        Assert.True(goodInit.Value.Reconciliation.AllReconciled);

        // Original historical dates preserved
        var journals = await db.JournalEntries.ToListAsync();
        Assert.All(journals, j => Assert.Equal(histDate.Date, j.AccountingDate.Date));

        // Repeated initialization is strictly idempotent
        var retryInit = await jrnSvc.InitializeHistoricalAccountingAsync(new HistoricalInitializationRequestDto(
            histDate,
            [new(AccountingCodes.BankAccount, 50000m, 0m), new(AccountingCodes.OwnerCapital, 0m, 50000m)],
            IncludeUnpostedOperationalHistory: true));
        Assert.True(retryInit.IsSuccess);
        Assert.Equal(0, retryInit.Value!.NewlyPostedJournalsCount);
        Assert.Equal(4, retryInit.Value.AlreadyPostedCount);
    }

    [Fact]
    public async Task WorkstreamB_AllFourExpenseReversalAndRefundScenarios_AccurateCashAndGl()
    {
        using var db = CreateInMemoryDb(nameof(WorkstreamB_AllFourExpenseReversalAndRefundScenarios_AccurateCashAndGl));
        var (jrnSvc, _, _, _, _, expSvc, revSvc) = CreateServices(db);
        var veh = new Vehicle { RegistrationNumber = "KDH-200B", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        db.Vehicles.Add(veh);
        await db.SaveChangesAsync();
        var today = BusinessTime.GetCurrentBusinessDateEat();

        // Scenario 1: Unpaid/Credit expense cancelled -> Dr 2140 Accounts Payable / Cr Expense (no cash movement!)
        var e1 = (await expSvc.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.Vehicle, veh.Id, ExpenseCategory.Repairs, 2000m, today, "Credit garage invoice", "Credit"))).Value!;
        var v1 = await expSvc.VoidExpenseAsync(new VoidExpenseDto(e1.Id, "Invoice cancelled", "Owner", ExpenseReversalMode.UnpaidCancellation));
        Assert.True(v1.IsSuccess);
        Assert.Equal(0m, (await jrnSvc.GetGeneralLedgerAsync(AccountingCodes.CashOnHand)).Value!.ClosingBalance);
        Assert.Equal(0m, (await jrnSvc.GetGeneralLedgerAsync(AccountingCodes.AccountsPayable)).Value!.ClosingBalance);
        Assert.Equal(0m, (await jrnSvc.GetGeneralLedgerAsync(AccountingCodes.RepairsAndMaintenance)).Value!.ClosingBalance);

        // Scenario 2: Erroneous paid expense corrected -> reverses original journal cleanly
        var e2 = (await expSvc.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.Vehicle, veh.Id, ExpenseCategory.Fuel, 1000m, today, "Duplicate fuel entry", "Cash"))).Value!;
        var v2 = await expSvc.VoidExpenseAsync(new VoidExpenseDto(e2.Id, "Entered in error", "Owner", ExpenseReversalMode.ErroneousRecordCorrection));
        Assert.True(v2.IsSuccess);
        Assert.Equal(0m, (await jrnSvc.GetGeneralLedgerAsync(AccountingCodes.FuelAndOperatingCosts)).Value!.ClosingBalance);
        Assert.Equal(0m, (await jrnSvc.GetGeneralLedgerAsync(AccountingCodes.CashOnHand)).Value!.ClosingBalance);

        // Scenario 3: Paid expense reversed WITHOUT receiving cash refund -> Dr 1110 Supplier Receivable / Cr Expense (cash stays -1,500)
        var e3 = (await expSvc.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.Vehicle, veh.Id, ExpenseCategory.Tyres, 1500m, today, "Defective tyre", "Bank"))).Value!;
        var v3 = await expSvc.VoidExpenseAsync(new VoidExpenseDto(e3.Id, "Returned awaiting supplier credit", "Owner", ExpenseReversalMode.PaidWithoutRefund));
        Assert.True(v3.IsSuccess);
        Assert.Equal(-1500m, (await jrnSvc.GetGeneralLedgerAsync(AccountingCodes.BankAccount)).Value!.ClosingBalance);
        Assert.Equal(1500m, (await jrnSvc.GetGeneralLedgerAsync(AccountingCodes.AccountsReceivable)).Value!.ClosingBalance);
        Assert.Equal(0m, (await jrnSvc.GetGeneralLedgerAsync(AccountingCodes.RepairsAndMaintenance)).Value!.ClosingBalance);

        // Scenario 4: Actual partial supplier refund on active paid expense -> Dr Cash / Cr Expense, rejects over-refund & duplicate key
        var e4 = (await expSvc.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.Vehicle, veh.Id, ExpenseCategory.Fuel, 2500m, today, "Bulk diesel", "Cash"))).Value!;
        var sr1 = await revSvc.RecordSupplierRefundAsync(new SupplierRefundRequestDto(e4.Id, 600m, ReversalReasonCategory.SupplierRefund, "Partial rebate", "SR_1", RefundDate: today));
        var srDup = await revSvc.RecordSupplierRefundAsync(new SupplierRefundRequestDto(e4.Id, 600m, ReversalReasonCategory.SupplierRefund, "Partial rebate", "SR_1", RefundDate: today));
        var srOver = await revSvc.RecordSupplierRefundAsync(new SupplierRefundRequestDto(e4.Id, 2000m, ReversalReasonCategory.SupplierRefund, "Too much", "SR_2", RefundDate: today));
        Assert.True(sr1.IsSuccess);
        Assert.True(srDup.IsSuccess);
        Assert.Equal(sr1.Value!.ReversalReferenceNumber, srDup.Value!.ReversalReferenceNumber);
        Assert.False(srOver.IsSuccess);
        Assert.Equal(1900m, (await jrnSvc.GetGeneralLedgerAsync(AccountingCodes.FuelAndOperatingCosts)).Value!.ClosingBalance);
        Assert.Equal(-1900m, (await jrnSvc.GetGeneralLedgerAsync(AccountingCodes.CashOnHand)).Value!.ClosingBalance);
    }

    [Fact]
    public async Task WorkstreamC_E_TwelveAreaReconciliation_FailClosedPeriod_AndOwnerEquity()
    {
        using var db = CreateInMemoryDb(nameof(WorkstreamC_E_TwelveAreaReconciliation_FailClosedPeriod_AndOwnerEquity));
        var (jrnSvc, subSvc, _, _, _, _, _) = CreateServices(db);
        var today = BusinessTime.GetCurrentBusinessDateEat();

        // Owner contribution & withdrawal classified as Equity (3020/3030), never Revenue/Expense
        var contrib = await subSvc.RecordOwnerEquityMovementAsync(new OwnerEquityMovementRequestDto(OwnerEquityMovementType.Contribution, 100000m, today, "Bank", "Capital top-up"));
        var withdraw = await subSvc.RecordOwnerEquityMovementAsync(new OwnerEquityMovementRequestDto(OwnerEquityMovementType.Withdrawal, 10000m, today, "Bank", "Owner draw"));
        Assert.True(contrib.IsSuccess);
        Assert.True(withdraw.IsSuccess);

        var pl = await jrnSvc.GetIncomeStatementAsync(today, today);
        Assert.Equal(0m, pl.TotalRevenue);
        Assert.Equal(0m, pl.TotalExpenses);

        var bs = await jrnSvc.GetBalanceSheetAsync(today);
        Assert.True(bs.IsBalanced);
        Assert.Equal(90000m, bs.TotalAssets);
        Assert.Equal(90000m, bs.TotalEquity);

        // Inject an unposted payment directly -> reconciliation detects Cash/2110 discrepancy & blocks period close
        var veh = new Vehicle { RegistrationNumber = "KDH-300C", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var drv = new Driver { FullName = "Gap Driver", NationalId = "30030030", PhoneNumber = "0700300300", Status = DriverStatus.Active };
        db.Vehicles.Add(veh);
        db.Drivers.Add(drv);
        await db.SaveChangesAsync();
        db.Payments.Add(new Payment { VehicleId = veh.Id, DriverId = drv.Id, Amount = 3000m, PaymentDate = today, Status = PaymentStatus.Confirmed });
        await db.SaveChangesAsync();

        var recon = await jrnSvc.ReconcileSubledgersAsync(today);
        Assert.Equal(12, recon.Items.Count);
        Assert.False(recon.AllReconciled);

        var period = (await jrnSvc.GetAccountingPeriodsAsync()).Single();
        var closeFail = await jrnSvc.CloseAccountingPeriodAsync(period.Id, "Owner");
        Assert.False(closeFail.IsSuccess);
        Assert.Contains("discrepancies", closeFail.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WorkstreamD_RealMySql_All20AccountingWorkflows_Reconciliation_AndBackupRestore()
    {
        var dbName = NewEphemeralName("fl_p2_full");
        string? backupDir = null;
        await CreateEphemeralDatabaseAsync(dbName);
        try
        {
            await using (var setupDb = CreateMySqlContext(dbName))
            {
                await setupDb.Database.MigrateAsync();
                await DatabaseInitializer.InitializeAsync(setupDb, seedSampleData: false);
            }

            var today = BusinessTime.GetCurrentBusinessDateEat();
            var yesterday = today.AddDays(-1);
            var tomorrow = today.AddDays(1);
            var dayAfter = today.AddDays(2);

            int vehId, drvId, pay1Id, pay2Id, rTomorrowId;
            await using (var db = CreateMySqlContext(dbName))
            {
                var (jrnSvc, subSvc, remSvc, allocSvc, prepSvc, expSvc, revSvc) = CreateServices(db);

                // Owner capital (Bank) + Owner withdrawal
                await subSvc.RecordOwnerEquityMovementAsync(new OwnerEquityMovementRequestDto(OwnerEquityMovementType.Contribution, 200000m, today, "Bank"));
                await subSvc.RecordOwnerEquityMovementAsync(new OwnerEquityMovementRequestDto(OwnerEquityMovementType.Withdrawal, 10000m, today, "Bank"));

                var veh = new Vehicle { RegistrationNumber = "KDM-2026", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
                var drv = new Driver { FullName = "MySQL Full Driver", NationalId = "99001122", PhoneNumber = "0799001122", Status = DriverStatus.Active };
                db.Vehicles.Add(veh);
                db.Drivers.Add(drv);
                await db.SaveChangesAsync();
                vehId = veh.Id;
                drvId = drv.Id;

                await remSvc.GetOrCreateDailyRemittancesForDateAsync(yesterday);
                await remSvc.GetOrCreateDailyRemittancesForDateAsync(today);
                rTomorrowId = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(tomorrow)).Single(r => r.VehicleId == vehId).Id;
                var rDayAfterId = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(dayAfter)).Single(r => r.VehicleId == vehId).Id;

                // 1-4. Payment receipt (M-Pesa) -> Arrears-first FIFO (yesterday + today) + Prepayment (2120)
                var mpesaTx = new BankTransaction { BankName = "M-Pesa", ExternalTransactionReference = "MP-100", TransactionDate = today, Amount = 12000m, DepositorName = drv.FullName, Status = BankTransactionStatus.AutoReconciled };
                db.BankTransactions.Add(mpesaTx);
                await db.SaveChangesAsync();
                var p1 = new Payment { BankTransactionId = mpesaTx.Id, VehicleId = vehId, DriverId = drvId, Amount = 12000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
                db.Payments.Add(p1);
                await db.SaveChangesAsync();
                pay1Id = p1.Id;
                Assert.True((await allocSvc.AutoAllocatePaymentAsync(pay1Id)).IsSuccess);

                var prep = await db.VehiclePrepayments.SingleAsync(vp => vp.SourcePaymentId == pay1Id);
                await prepSvc.AllocatePrepaymentToRemittanceAsync(new AllocatePrepaymentRequestDto(prep.Id, rTomorrowId, 3000m), "Owner", today);
                await prepSvc.AllocatePrepaymentToRemittanceAsync(new AllocatePrepaymentRequestDto(prep.Id, rDayAfterId, 3000m), "Owner", today);

                // 5-6. Prepayment maturity & late exemption
                await prepSvc.MatureEligiblePrepaymentsAsync(tomorrow, vehId, "System");
                await remSvc.SetRemittanceExemptStatusAsync(new ExemptRemittanceDto(rTomorrowId, "Accident downtime"));

                // 7-8. Allocation correction (no cash refund) & separate Cash payment reversal
                var dayAfterAlloc = await db.PaymentAllocations.SingleAsync(a => a.DailyRemittanceId == rDayAfterId && a.Status == PaymentAllocationStatus.Active);
                await revSvc.ReversePaymentAllocationAsync(dayAfterAlloc.Id, null, ReversalReasonCategory.IncorrectDate, "Wrong date", "MYSQL_ALLOC_REV");

                var p2 = new Payment { VehicleId = vehId, DriverId = drvId, Amount = 1500m, PaymentDate = today, Status = PaymentStatus.Confirmed };
                db.Payments.Add(p2);
                await db.SaveChangesAsync();
                pay2Id = p2.Id;
                // Allocate p2 to dayAfter (future) -> stays 2120/2110, then reverse p2
                await allocSvc.AllocatePaymentAsync(pay2Id, rDayAfterId, 1500m);
                await revSvc.ReversePaymentAsync(pay2Id, null, ReversalReasonCategory.Other, "Cash returned", "MYSQL_PAY_REV");

                // 9-11. Driver savings, Driver loan, Business loan
                await subSvc.RecordSavingsContributionAsync(new DriverSavingsRequestDto(drvId, 5000m, today, "Cash"));
                await subSvc.RecordSavingsWithdrawalAsync(new DriverSavingsRequestDto(drvId, 1000m, today, "Cash"));
                var dLoan = (await subSvc.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(drvId, 6000m, 10m, today, "Cash"))).Value!;
                await subSvc.RecordDriverLoanRepaymentAsync(new DriverLoanRepaymentRequestDto(dLoan.Id, 2000m, 200m, today, "Cash"));
                var bLoan = (await subSvc.RecordBusinessLoanProceedsAsync(new CreateBusinessLoanRequestDto("Equity Asset Loan", 50000m, 12m, today, vehId, "Bank"))).Value!;
                await subSvc.RecordBusinessLoanRepaymentAsync(new BusinessLoanRepaymentRequestDto(bLoan.Id, 5000m, 500m, today, "Bank"));

                // 12. Expense recording, unpaid cancellation, and supplier refund
                var ePaid = (await expSvc.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.Vehicle, vehId, ExpenseCategory.Fuel, 2000m, today, "Fuel", "Cash"))).Value!;
                await revSvc.RecordSupplierRefundAsync(new SupplierRefundRequestDto(ePaid.Id, 400m, ReversalReasonCategory.SupplierRefund, "Overcharge", "MYSQL_SR_1", RefundDate: today));
                var eUnpaid = (await expSvc.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.Vehicle, vehId, ExpenseCategory.Repairs, 3000m, today, "Credit parts", "Credit"))).Value!;
                await expSvc.VoidExpenseAsync(new VoidExpenseDto(eUnpaid.Id, "Cancelled credit invoice", "Owner", ExpenseReversalMode.UnpaidCancellation));

                // 13-15. Fixed asset acquisition, depreciation, disposal
                var asset = (await subSvc.AcquireFixedAssetAsync(new AcquireFixedAssetRequestDto("Bus Unit 1", 80000m, 5000m, 60, today, vehId, "Bank"))).Value!;
                await subSvc.RecordDepreciationAsync(new RecordDepreciationRequestDto(asset.Id, 2000m, today));
                await subSvc.DisposeFixedAssetAsync(new DisposeFixedAssetRequestDto(asset.Id, today, 79000m, "Bank"));

                // 18-19. Statements & 12-area Reconciliation on real MySQL
                var tb = await jrnSvc.GetTrialBalanceAsync(dayAfter);
                Assert.True(tb.IsBalanced);
                var bs = await jrnSvc.GetBalanceSheetAsync(dayAfter);
                Assert.True(bs.IsBalanced);
                var cf = await jrnSvc.GetCashFlowStatementAsync(yesterday, dayAfter);
                Assert.True(cf.IsReconciled);
                var recon = await jrnSvc.ReconcileSubledgersAsync(dayAfter);
                Assert.True(recon.AllReconciled, string.Join("; ", recon.Items.Where(i => !i.IsReconciled).Select(i => $"{i.SubledgerName}: diff={i.Difference}")));
            }

            // 20. Backup & Restore on real MySQL
            backupDir = Path.Combine(Path.GetTempPath(), $"fl_p2_full_bak_{Guid.NewGuid():N}");
            Directory.CreateDirectory(backupDir);
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", backupDir);
            string backupFile;
            await using (var bakDb = CreateMySqlContext(dbName))
            {
                var bakSvc = new BackupService(bakDb, new NullLogger(), new AuditService(bakDb));
                backupFile = (await bakSvc.CreateBackupAsync(new CreateBackupRequestDto { BackupType = BackupType.FullManual, CreatedBy = "Phase2Full" })).FullPath;
            }
            await using (var resDb = CreateMySqlContext(dbName))
            {
                var bakSvc = new BackupService(resDb, new NullLogger(), new AuditService(resDb));
                var restoreRes = await bakSvc.RestoreBackupAsync(new RestoreBackupRequestDto { BackupFilePath = backupFile, CreateSafetySnapshot = true, RestoredBy = "Phase2Full" });
                Assert.True(restoreRes.Success, restoreRes.Message);
                Assert.True(restoreRes.Validation?.IsValid);
            }
            await using (var postDb = CreateMySqlContext(dbName))
            {
                var (jrnPost, _, _, _, _, _, _) = CreateServices(postDb);
                Assert.True((await jrnPost.GetBalanceSheetAsync(dayAfter)).IsBalanced);
                Assert.True((await jrnPost.ReconcileSubledgersAsync(dayAfter)).AllReconciled);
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

    [Fact]
    public async Task FinalVerification_MySql_HistoricalPrepaymentMaturityAndRefund_AndOrphanedRefundDetection()
    {
        var dbName = NewEphemeralName("fl_p2_final");
        await CreateEphemeralDatabaseAsync(dbName);
        try
        {
            await using (var setupDb = CreateMySqlContext(dbName))
            {
                await setupDb.Database.MigrateAsync();
                await DatabaseInitializer.InitializeAsync(setupDb, seedSampleData: false);
            }

            var today = BusinessTime.GetCurrentBusinessDateEat();
            var histDate = today.AddDays(-5);

            await using (var db = CreateMySqlContext(dbName))
            {
                var (jrnSvc, _, _, _, _, _, _) = CreateServices(db);
                var veh = new Vehicle { RegistrationNumber = "KDF-909Z", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
                var drv = new Driver { FullName = "Hist Prep Driver", NationalId = "55443322", PhoneNumber = "0755443322", Status = DriverStatus.Active };
                db.Vehicles.Add(veh);
                db.Drivers.Add(drv);
                await db.SaveChangesAsync();

                var rem = new DailyRemittance { VehicleId = veh.Id, DriverId = drv.Id, RemittanceDate = histDate, OriginalTarget = 3000m, ExpectedAmount = 3000m, Status = DailyRemittanceStatus.FullyPaid, CachedAllocatedAmount = 3000m };
                db.DailyRemittances.Add(rem);
                await db.SaveChangesAsync();

                var pay = new Payment { VehicleId = veh.Id, DriverId = drv.Id, Amount = 5000m, PaymentDate = histDate, Status = PaymentStatus.Confirmed };
                db.Payments.Add(pay);
                await db.SaveChangesAsync();

                var prep = new VehiclePrepayment
                {
                    PrepaymentReference = "PREP-HIST-001",
                    VehicleId = veh.Id,
                    DriverId = drv.Id,
                    SourcePaymentId = pay.Id,
                    PaymentMethod = "Cash",
                    OriginalAmount = 5000m,
                    AvailableAmount = 0m,
                    AppliedAmount = 0m,
                    RecognizedAmount = 3000m,
                    RefundedAmount = 2000m,
                    ReversedAmount = 0m,
                    LiabilityBalance = 0m,
                    Status = PrepaymentStatus.FullyRecognized
                };
                db.VehiclePrepayments.Add(prep);
                await db.SaveChangesAsync();

                db.PaymentAllocations.Add(new PaymentAllocation { PaymentId = pay.Id, DailyRemittanceId = rem.Id, VehiclePrepaymentId = prep.Id, AllocatedAmount = 3000m, Status = PaymentAllocationStatus.Active, IsRevenueRecognized = true, RecognizedAtUtc = histDate });
                db.PrepaymentMovements.Add(new PrepaymentMovement
                {
                    VehiclePrepaymentId = prep.Id,
                    MovementSequence = 1,
                    MovementType = PrepaymentMovementType.RefundIssued,
                    Amount = 2000m,
                    AvailableAfter = 0m,
                    AppliedAfter = 0m,
                    RecognizedAfter = 3000m,
                    RefundedAfter = 2000m,
                    ReversedAfter = 0m,
                    LiabilityAfter = 0m,
                    MovementDate = histDate,
                    Explanation = "Historical prepayment refund",
                    Actor = "Owner"
                });
                await db.SaveChangesAsync();

                var initRes = await jrnSvc.InitializeHistoricalAccountingAsync(new HistoricalInitializationRequestDto(histDate, IncludeUnpostedOperationalHistory: true));
                Assert.True(initRes.IsSuccess, initRes.ErrorMessage);
                Assert.Equal(4, initRes.Value!.NewlyPostedJournalsCount); // PayRcpt + PrepCreate + PrepMature + PrepRefund
                Assert.True(initRes.Value.Reconciliation.AllReconciled, string.Join("; ", initRes.Value.Reconciliation.Items.Where(i => !i.IsReconciled).Select(i => $"{i.SubledgerName}:{i.Difference}")));

                // Inject an orphaned SupplierRefund journal -> Item 12 must detect it and block period close
                var orphanRes = await jrnSvc.PostJournalAsync(new PostJournalRequestDto(
                    histDate, "Orphaned refund", AccountingSourceType.SupplierRefund, "999999",
                    [new(AccountingCodes.CashOnHand, 100m, 0m), new(AccountingCodes.FuelAndOperatingCosts, 0m, 100m)],
                    IdempotencyKey: "ORPHAN_SR_999999"), "Owner");
                Assert.True(orphanRes.IsSuccess);

                var reconAfterOrphan = await jrnSvc.ReconcileSubledgersAsync(today);
                Assert.False(reconAfterOrphan.AllReconciled);
                var revItem = reconAfterOrphan.Items.Single(i => i.AccountCode == "GL-REV");
                Assert.False(revItem.IsReconciled);
                Assert.Contains("Orphaned:SupplierRefund:999999", revItem.AffectedReferences!);

                var period = await db.AccountingPeriods.FirstAsync();
                var closeFail = await jrnSvc.CloseAccountingPeriodAsync(period.Id, "Owner");
                Assert.False(closeFail.IsSuccess);
            }
        }
        finally
        {
            await DropEphemeralDatabaseAsync(dbName);
        }
    }
}
