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
public class Phase2GeneralLedgerTests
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

    private static async Task<(Vehicle veh, Driver drv)> SeedVehicleAndDriverAsync(FleetLedgerDbContext db, decimal target = 3000m)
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
            FullName = "Phase2 Driver",
            NationalId = Guid.NewGuid().ToString("N")[..8],
            PhoneNumber = "0712345678",
            Status = DriverStatus.Active
        };
        db.Vehicles.Add(veh);
        db.Drivers.Add(drv);
        await db.SaveChangesAsync();
        return (veh, drv);
    }

    [Fact]
    public async Task Phase2_01_02_03_04_05_06_JournalValidation_Idempotency_Immutability_Reversal_ClosedPeriod()
    {
        using var db = CreateInMemoryDb(nameof(Phase2_01_02_03_04_05_06_JournalValidation_Idempotency_Immutability_Reversal_ClosedPeriod));
        var (jrnSvc, _, _, _, _, _, _) = CreateServices(db);
        var today = BusinessTime.GetCurrentBusinessDateEat();

        // Reject blank Reference / Voucher # for manual journal entries
        var missingRef = await jrnSvc.PostJournalAsync(new PostJournalRequestDto(
            today, "Missing reference test", AccountingSourceType.Manual, "   ",
            [new(AccountingCodes.CashOnHand, 1000m, 0m), new(AccountingCodes.OwnerCapital, 0m, 1000m)]));
        Assert.False(missingRef.IsSuccess);
        Assert.Contains("Reference / Voucher # is required", missingRef.ErrorMessage);

        // 2. Reject unbalanced journal
        var unbal = await jrnSvc.PostJournalAsync(new PostJournalRequestDto(
            today, "Unbalanced test", AccountingSourceType.Manual, "MAN-1",
            [new(AccountingCodes.CashOnHand, 1000m, 0m), new(AccountingCodes.OwnerCapital, 0m, 900m)]));
        Assert.False(unbal.IsSuccess);
        Assert.Contains("Unbalanced", unbal.ErrorMessage);

        // Reject line with both positive debit and credit
        var bothPos = await jrnSvc.PostJournalAsync(new PostJournalRequestDto(
            today, "Invalid dual line", AccountingSourceType.Manual, "MAN-2",
            [new(AccountingCodes.CashOnHand, 1000m, 500m), new(AccountingCodes.OwnerCapital, 0m, 500m)]));
        Assert.False(bothPos.IsSuccess);

        // 1. Balanced posting + 3. Duplicate source-event prevention via IdempotencyKey
        var req = new PostJournalRequestDto(
            today, "Owner capital injection", AccountingSourceType.Manual, "CAP-1",
            [new(AccountingCodes.BankAccount, 50000m, 0m), new(AccountingCodes.OwnerCapital, 0m, 50000m)],
            IdempotencyKey: "CAP_IDEMP_1");
        var post1 = await jrnSvc.PostJournalAsync(req, "Owner");
        var post2 = await jrnSvc.PostJournalAsync(req, "Owner");
        Assert.True(post1.IsSuccess);
        Assert.True(post2.IsSuccess);
        Assert.Equal(post1.Value!.Id, post2.Value!.Id);
        Assert.Single(await db.JournalEntries.ToListAsync());

        // 4 & 5. Journal reversal creates mirror entry and marks original Reversed (duplicate reversal rejected)
        var rev1 = await jrnSvc.ReverseJournalAsync(post1.Value.Id, "Capital entry correction", "REV_CAP_1", "Owner");
        Assert.True(rev1.IsSuccess);
        Assert.Equal(JournalEntryStatus.Reversed, (await db.JournalEntries.FindAsync(post1.Value.Id))!.Status);

        var dupRev = await jrnSvc.ReverseJournalAsync(post1.Value.Id, "Duplicate", "REV_CAP_2", "Owner");
        Assert.False(dupRev.IsSuccess);

        var tbAfterRev = await jrnSvc.GetTrialBalanceAsync(today);
        Assert.True(tbAfterRev.IsBalanced);
        Assert.Equal(0m, tbAfterRev.TotalDebits); // Original + reversal net to 0

        // 6. Closed-period posting restriction
        var periods = await jrnSvc.GetAccountingPeriodsAsync();
        var closeRes = await jrnSvc.CloseAccountingPeriodAsync(periods.Single().Id, "Owner");
        Assert.True(closeRes.IsSuccess, closeRes.ErrorMessage);
        Assert.Equal(AccountingPeriodStatus.Closed, closeRes.Value!.Status);

        var postInClosed = await jrnSvc.PostJournalAsync(new PostJournalRequestDto(
            today, "Blocked closed period", AccountingSourceType.Manual, "MAN-3",
            [new(AccountingCodes.CashOnHand, 100m, 0m), new(AccountingCodes.OwnerCapital, 0m, 100m)],
            IdempotencyKey: "CLOSED_TEST"));
        Assert.False(postInClosed.IsSuccess);
        Assert.Contains("closed", postInClosed.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Phase2_07_08_09_10_11_12_13_Payments_Fifo_Prepayments_Maturity_Exemption_Reversals()
    {
        using var db = CreateInMemoryDb(nameof(Phase2_07_08_09_10_11_12_13_Payments_Fifo_Prepayments_Maturity_Exemption_Reversals));
        var (jrnSvc, _, remSvc, allocSvc, prepSvc, _, revSvc) = CreateServices(db);
        var (veh, drv) = await SeedVehicleAndDriverAsync(db, 3000m);

        var today = BusinessTime.GetCurrentBusinessDateEat();
        var yesterday = today.AddDays(-1);
        var tomorrow = today.AddDays(1);
        var dayAfter = today.AddDays(2);

        await remSvc.GetOrCreateDailyRemittancesForDateAsync(yesterday);
        await remSvc.GetOrCreateDailyRemittancesForDateAsync(today);
        var rTomorrow = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(tomorrow)).Single(r => r.VehicleId == veh.Id);
        var rDayAfter = (await remSvc.GetOrCreateDailyRemittancesForDateAsync(dayAfter)).Single(r => r.VehicleId == veh.Id);

        // Payment 12,000 -> yesterday (3,000) + today (3,000) + prepayment 2120 (6,000)
        var pay = new Payment { VehicleId = veh.Id, DriverId = drv.Id, Amount = 12000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(pay);
        await db.SaveChangesAsync();
        await allocSvc.AutoAllocatePaymentAsync(pay.Id);

        var prep = await db.VehiclePrepayments.SingleAsync(vp => vp.SourcePaymentId == pay.Id);
        await prepSvc.AllocatePrepaymentToRemittanceAsync(new AllocatePrepaymentRequestDto(prep.Id, rTomorrow.Id, 3000m), "Owner", today);
        await prepSvc.AllocatePrepaymentToRemittanceAsync(new AllocatePrepaymentRequestDto(prep.Id, rDayAfter.Id, 3000m), "Owner", today);

        // Before maturity: 4010 = 6,000, 2120 = 6,000
        var recon1 = await jrnSvc.ReconcileSubledgersAsync(today);
        Assert.True(recon1.AllReconciled);
        Assert.Equal(6000m, recon1.Items.Single(i => i.AccountCode == AccountingCodes.OperatingRemittanceRevenue).GeneralLedgerBalance);
        Assert.Equal(6000m, recon1.Items.Single(i => i.AccountCode == AccountingCodes.VehiclePrepaymentLiability).GeneralLedgerBalance);

        // Mature tomorrow -> 4010 = 9,000, 2120 = 3,000
        await prepSvc.MatureEligiblePrepaymentsAsync(tomorrow, veh.Id, "System");
        var recon2 = await jrnSvc.ReconcileSubledgersAsync(tomorrow);
        Assert.True(recon2.AllReconciled);
        Assert.Equal(9000m, recon2.Items.Single(i => i.AccountCode == AccountingCodes.OperatingRemittanceRevenue).GeneralLedgerBalance);
        Assert.Equal(3000m, recon2.Items.Single(i => i.AccountCode == AccountingCodes.VehiclePrepaymentLiability).GeneralLedgerBalance);

        // Late exemption on tomorrow -> 4010 drops to 6,000, 2120 returns to 6,000
        await remSvc.SetRemittanceExemptStatusAsync(new ExemptRemittanceDto(rTomorrow.Id, "Late exemption"));
        var recon3 = await jrnSvc.ReconcileSubledgersAsync(tomorrow);
        Assert.True(recon3.AllReconciled);
        Assert.Equal(6000m, recon3.Items.Single(i => i.AccountCode == AccountingCodes.OperatingRemittanceRevenue).GeneralLedgerBalance);
        Assert.Equal(6000m, recon3.Items.Single(i => i.AccountCode == AccountingCodes.VehiclePrepaymentLiability).GeneralLedgerBalance);

        // Allocation correction on today's regular allocation (no cash refund) -> 4010 drops to 3,000, Cash stays 12,000
        var todayAlloc = await db.PaymentAllocations.Include(a => a.DailyRemittance).SingleAsync(a => a.PaymentId == pay.Id && a.DailyRemittance.RemittanceDate == today);
        await revSvc.ReversePaymentAllocationAsync(todayAlloc.Id, null, ReversalReasonCategory.IncorrectDate, "Allocation correction", "REV_ALLOC_1");
        var glCash = await jrnSvc.GetGeneralLedgerAsync(AccountingCodes.CashOnHand);
        Assert.Equal(12000m, glCash.Value!.ClosingBalance);

        // Actual payment reversal -> reverses remaining cash and clears 2120 and 4010
        await revSvc.ReversePaymentAsync(pay.Id, null, ReversalReasonCategory.Other, "Actual reversal", "REV_PAY_1");
        var reconFinal = await jrnSvc.ReconcileSubledgersAsync(tomorrow);
        Assert.True(reconFinal.AllReconciled);
        Assert.Equal(0m, reconFinal.Items.Single(i => i.AccountCode == AccountingCodes.OperatingRemittanceRevenue).GeneralLedgerBalance);
        Assert.Equal(0m, reconFinal.Items.Single(i => i.AccountCode == AccountingCodes.VehiclePrepaymentLiability).GeneralLedgerBalance);
        Assert.Equal(0m, (await jrnSvc.GetGeneralLedgerAsync(AccountingCodes.CashOnHand)).Value!.ClosingBalance);
    }

    [Fact]
    public async Task Phase2_14_15_16_17_18_19_20_21_22_23_Subledgers_Expenses_Assets_And_Statements()
    {
        using var db = CreateInMemoryDb(nameof(Phase2_14_15_16_17_18_19_20_21_22_23_Subledgers_Expenses_Assets_And_Statements));
        var (jrnSvc, subSvc, remSvc, allocSvc, _, expSvc, revSvc) = CreateServices(db);
        var (veh, drv) = await SeedVehicleAndDriverAsync(db, 3000m);
        var today = BusinessTime.GetCurrentBusinessDateEat();

        // Owner capital 100,000 (Bank)
        await jrnSvc.PostJournalAsync(new PostJournalRequestDto(
            today, "Initial Owner Capital", AccountingSourceType.Manual, "INIT-CAP",
            [new(AccountingCodes.BankAccount, 100000m, 0m), new(AccountingCodes.OwnerCapital, 0m, 100000m)], "CAP-INIT"));

        // Operating remittance revenue 3,000 (Cash)
        await remSvc.GetOrCreateDailyRemittancesForDateAsync(today);
        var pay = new Payment { VehicleId = veh.Id, DriverId = drv.Id, Amount = 3000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(pay);
        await db.SaveChangesAsync();
        await allocSvc.AutoAllocatePaymentAsync(pay.Id);

        // 14. Driver savings contribution 2,000 & withdrawal 500 (Liability 2130 = 1,500)
        await subSvc.RecordSavingsContributionAsync(new DriverSavingsRequestDto(drv.Id, 2000m, today, "Cash"));
        await subSvc.RecordSavingsWithdrawalAsync(new DriverSavingsRequestDto(drv.Id, 500m, today, "Cash"));

        // 15 & 16. Driver loan disbursement 5,000 & repayment 2,000 principal + 200 interest (Receivable 1130 = 3,000, OtherIncome 4020 = 200)
        var dLoan = (await subSvc.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(drv.Id, 5000m, 10m, today, "Cash"))).Value!;
        await subSvc.RecordDriverLoanRepaymentAsync(new DriverLoanRepaymentRequestDto(dLoan.Id, 2000m, 200m, today, "Cash"));

        // 17 & 18. Business loan proceeds 40,000 (Bank) & repayment 5,000 principal + 400 interest (Payable 2210 = 35,000, InterestExp 5310 = 400)
        var bLoan = (await subSvc.RecordBusinessLoanProceedsAsync(new CreateBusinessLoanRequestDto("KCB Asset Finance", 40000m, 12m, today, veh.Id, "Bank"))).Value!;
        await subSvc.RecordBusinessLoanRepaymentAsync(new BusinessLoanRepaymentRequestDto(bLoan.Id, 5000m, 400m, today, "Bank"));

        // 19 & 20. Expense 1,500 Fuel + Supplier Refund 300 (Net Fuel Expense 5010 = 1,200, never revenue)
        var exp = (await expSvc.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.Vehicle, veh.Id, ExpenseCategory.Fuel, 1500m, today, "Diesel", "Cash"))).Value!;
        await revSvc.RecordSupplierRefundAsync(new SupplierRefundRequestDto(exp.Id, 300m, ReversalReasonCategory.SupplierRefund, "Overcharge refund", "SUP_REF_1", RefundDate: today, ReferenceNumber: "REF-1"));

        // 21, 22, 23. Fixed asset acquisition 60,000, depreciation 2,000, disposal for 59,000 (NBV 58,000 -> Gain 1,000)
        var asset = (await subSvc.AcquireFixedAssetAsync(new AcquireFixedAssetRequestDto("Hiace Van", 60000m, 5000m, 60, today, veh.Id, "Bank"))).Value!;
        await subSvc.RecordDepreciationAsync(new RecordDepreciationRequestDto(asset.Id, 2000m, today));
        await subSvc.DisposeFixedAssetAsync(new DisposeFixedAssetRequestDto(asset.Id, today, 59000m, "Bank"));

        // 24. Trial Balance equality
        var tb = await jrnSvc.GetTrialBalanceAsync(today);
        Assert.True(tb.IsBalanced);
        Assert.Equal(tb.TotalDebits, tb.TotalCredits);

        // 25. Income Statement: Revenue = 3,000 (Op) + 200 (Int) + 1,000 (Gain) = 4,200; Expenses = 1,200 (Fuel) + 2,000 (Dep) + 400 (Int) = 3,600; Net Profit = 600
        var pl = await jrnSvc.GetIncomeStatementAsync(today, today);
        Assert.Equal(3000m, pl.OperatingRevenue);
        Assert.Equal(1200m, pl.OtherRevenue);
        Assert.Equal(4200m, pl.TotalRevenue);
        Assert.Equal(1200m, pl.DirectOperatingExpenses);
        Assert.Equal(2000m, pl.DepreciationExpenses);
        Assert.Equal(400m, pl.InterestExpenses);
        Assert.Equal(600m, pl.NetProfitLoss);

        // 26. Balance Sheet equation: Assets == Liabilities + Equity
        var bs = await jrnSvc.GetBalanceSheetAsync(today);
        Assert.True(bs.IsBalanced);
        Assert.Equal(bs.TotalAssets, bs.TotalLiabilities + bs.TotalEquity);

        // 27. Cash Flow Statement reconciliation
        var cf = await jrnSvc.GetCashFlowStatementAsync(today, today);
        Assert.True(cf.IsReconciled);
        Assert.Equal(cf.NetCashChange, cf.GlCashAndBankChange);

        // 28. Subledger reconciliation
        var recon = await jrnSvc.ReconcileSubledgersAsync(today);
        Assert.True(recon.AllReconciled);
    }

    [Fact]
    public async Task Phase2_29_30_31_32_MySql_Concurrency_Rollback_AndBackupRestore()
    {
        var dbName = NewEphemeralName("fl_phase2");
        string? backupDir = null;
        await CreateEphemeralDatabaseAsync(dbName);
        try
        {
            await using (var setupDb = CreateMySqlContext(dbName))
            {
                await setupDb.Database.MigrateAsync();
                await DatabaseInitializer.InitializeAsync(setupDb, seedSampleData: false);
                var (jrnSetup, _, _, _, _, _, _) = CreateServices(setupDb);
                await jrnSetup.EnsureSystemAccountsSeededAsync();
            }

            var today = BusinessTime.GetCurrentBusinessDateEat();

            // 29. Concurrent duplicate journal posting with same IdempotencyKey on separate MySQL contexts
            var t1 = Task.Run(async () =>
            {
                await using var db1 = CreateMySqlContext(dbName);
                var (j1, _, _, _, _, _, _) = CreateServices(db1);
                return await j1.PostJournalAsync(new PostJournalRequestDto(
                    today, "Concurrent Capital", AccountingSourceType.Manual, "CONC-1",
                    [new(AccountingCodes.BankAccount, 25000m, 0m), new(AccountingCodes.OwnerCapital, 0m, 25000m)],
                    IdempotencyKey: "CONC_JRN_KEY_1"), "Worker1");
            });
            var t2 = Task.Run(async () =>
            {
                await using var db2 = CreateMySqlContext(dbName);
                var (j2, _, _, _, _, _, _) = CreateServices(db2);
                return await j2.PostJournalAsync(new PostJournalRequestDto(
                    today, "Concurrent Capital", AccountingSourceType.Manual, "CONC-1",
                    [new(AccountingCodes.BankAccount, 25000m, 0m), new(AccountingCodes.OwnerCapital, 0m, 25000m)],
                    IdempotencyKey: "CONC_JRN_KEY_1"), "Worker2");
            });

            await Task.WhenAll(t1, t2);
            await using (var verifyDb = CreateMySqlContext(dbName))
            {
                var matchingJournals = await verifyDb.JournalEntries.Where(j => j.IdempotencyKey == "CONC_JRN_KEY_1").ToListAsync();
                Assert.Single(matchingJournals);

                // 30. Transaction rollback: invalid subledger operation (closed period) leaves no partial DriverLoan row
                var (jrnVerify, subVerify, _, _, _, _, _) = CreateServices(verifyDb);
                var (_, drv) = await SeedVehicleAndDriverAsync(verifyDb);
                var period = await verifyDb.AccountingPeriods.FirstAsync();
                var closeRes = await jrnVerify.CloseAccountingPeriodAsync(period.Id, "Owner");
                Assert.True(closeRes.IsSuccess);

                var failLoan = await subVerify.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(drv.Id, 4000m, 5m, today, "Cash"));
                Assert.False(failLoan.IsSuccess);
                Assert.Equal(0, await verifyDb.DriverLoans.CountAsync());
            }

            // 31 & 32. Backup & Restore preserves accounting tables and passes RestoreValidationService
            backupDir = Path.Combine(Path.GetTempPath(), $"fl_2_bak_{Guid.NewGuid():N}");
            Directory.CreateDirectory(backupDir);
            Environment.SetEnvironmentVariable("FLEETLEDGER_BACKUP_DIR", backupDir);

            string backupFile;
            await using (var bakDb = CreateMySqlContext(dbName))
            {
                var bakSvc = new BackupService(bakDb, new NullLogger(), new AuditService(bakDb));
                var backup = await bakSvc.CreateBackupAsync(new CreateBackupRequestDto { BackupType = BackupType.FullManual, CreatedBy = "Phase2Test" });
                backupFile = backup.FullPath;
            }

            await using (var resDb = CreateMySqlContext(dbName))
            {
                var bakSvc = new BackupService(resDb, new NullLogger(), new AuditService(resDb));
                var restoreRes = await bakSvc.RestoreBackupAsync(new RestoreBackupRequestDto
                {
                    BackupFilePath = backupFile,
                    CreateSafetySnapshot = true,
                    RestoredBy = "Phase2Test"
                });
                Assert.True(restoreRes.Success, restoreRes.Message);
                Assert.True(restoreRes.Validation?.IsValid);
            }

            await using (var postRestoreDb = CreateMySqlContext(dbName))
            {
                Assert.Equal(1, await postRestoreDb.JournalEntries.CountAsync(j => j.IdempotencyKey == "CONC_JRN_KEY_1"));
                Assert.True(await postRestoreDb.ChartOfAccounts.CountAsync() >= 28);
                var tb = await CreateServices(postRestoreDb).JournalSvc.GetTrialBalanceAsync(today);
                Assert.True(tb.IsBalanced);
                Assert.Equal(25000m, tb.TotalDebits);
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
