using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;
using Xunit;

namespace FleetLedger.Tests;

public class BankStatementReconciliationTests
{
    private static FleetLedgerDbContext CreateDb(string name)
    {
        var opts = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(name)
            .Options;
        var db = new FleetLedgerDbContext(opts);
        db.ChartOfAccounts.AddRange(
            new ChartOfAccount { Code = "1010", Name = "Cash on Hand", Category = AccountCategory.Asset, NormalBalance = NormalBalance.Debit, IsActive = true },
            new ChartOfAccount { Code = "1020", Name = "Equity Bank", Category = AccountCategory.Asset, NormalBalance = NormalBalance.Debit, IsActive = true },
            new ChartOfAccount { Code = "1030", Name = "M-Pesa Paybill", Category = AccountCategory.Asset, NormalBalance = NormalBalance.Debit, IsActive = true },
            new ChartOfAccount { Code = "2110", Name = "Unallocated Payment Clearing", Category = AccountCategory.Liability, NormalBalance = NormalBalance.Credit, IsActive = true },
            new ChartOfAccount { Code = "2120", Name = "Vehicle Prepayments", Category = AccountCategory.Liability, NormalBalance = NormalBalance.Credit, IsActive = true },
            new ChartOfAccount { Code = "2140", Name = "Unapplied Cash / Suspense", Category = AccountCategory.Liability, NormalBalance = NormalBalance.Credit, IsActive = true },
            new ChartOfAccount { Code = "4010", Name = "Daily Remittance Revenue", Category = AccountCategory.Revenue, NormalBalance = NormalBalance.Credit, IsActive = true },
            new ChartOfAccount { Code = "5020", Name = "Repairs & Maintenance", Category = AccountCategory.Expense, NormalBalance = NormalBalance.Debit, IsActive = true },
            new ChartOfAccount { Code = "5120", Name = "General Overhead", Category = AccountCategory.Expense, NormalBalance = NormalBalance.Debit, IsActive = true },
            new ChartOfAccount { Code = "5130", Name = "Bank & Mobile Fees", Category = AccountCategory.Expense, NormalBalance = NormalBalance.Debit, IsActive = true }
        );
        db.SaveChanges();
        return db;
    }

    private static BankStatementReconciliationService CreateService(FleetLedgerDbContext db)
    {
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        var prepayment = new VehiclePrepaymentService(db, audit, journal);
        var allocation = new PaymentAllocationService(db, audit, prepayment, journal);
        var expense = new ExpenseService(db, audit, journal);
        return new BankStatementReconciliationService(db, allocation, expense, audit);
    }

    [Fact]
    public async Task DuplicateCsvAndOverlappingXlsxImport_SkipsDuplicatesViaFingerprintHash()
    {
        using var db = CreateDb(nameof(DuplicateCsvAndOverlappingXlsxImport_SkipsDuplicatesViaFingerprintHash));
        var svc = CreateService(db);
        var bankId = db.ChartOfAccounts.First(a => a.Code == "1020").Id;

        var today = DateOnly.FromDateTime(BusinessTime.GetCurrentBusinessDateEat());
        string csv =
            "Transaction Date,Description,Reference,Credit,Debit,Running Balance\n" +
            $"{today:yyyy-MM-dd},MPESA DEPOSIT JOHN KAMAU,REF-001,5000,,105000\n" +
            $"{today:yyyy-MM-dd},BANK LEDGER FEE,FEE-001,,250,104750\n";

        using var ms1 = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var first = await svc.CommitStatementImportAsync(ms1, "dec_stmt.csv", bankId, null, null, null, false, "owner-1", "Owner");
        Assert.True(first.IsSuccess, first.ErrorMessage);
        Assert.Equal(2, first.Value!.ImportedRows);
        Assert.Equal(0, first.Value.DuplicateRowsSkipped);

        // Re-upload the exact same file -> 0 new, 2 duplicates skipped
        using var ms2 = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var second = await svc.CommitStatementImportAsync(ms2, "dec_stmt.csv", bankId, null, null, null, false, "owner-1", "Owner");
        Assert.True(second.IsSuccess, second.ErrorMessage);
        Assert.Equal(0, second.Value!.ImportedRows);
        Assert.Equal(2, second.Value.DuplicateRowsSkipped);

        // Upload an overlapping .xlsx containing 1 old row + 1 brand-new row
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Statement");
        ws.Cell(1, 1).Value = "Transaction Date";
        ws.Cell(1, 2).Value = "Description";
        ws.Cell(1, 3).Value = "Reference";
        ws.Cell(1, 4).Value = "Credit";
        ws.Cell(1, 5).Value = "Debit";
        ws.Cell(1, 6).Value = "Running Balance";
        ws.Cell(2, 1).Value = today.ToString("yyyy-MM-dd");
        ws.Cell(2, 2).Value = "MPESA DEPOSIT JOHN KAMAU";
        ws.Cell(2, 3).Value = "REF-001";
        ws.Cell(2, 4).Value = 5000;
        ws.Cell(2, 6).Value = 105000;
        ws.Cell(3, 1).Value = today.ToString("yyyy-MM-dd");
        ws.Cell(3, 2).Value = "MPESA DEPOSIT MARY WANJIKU";
        ws.Cell(3, 3).Value = "REF-002";
        ws.Cell(3, 4).Value = 6000;
        ws.Cell(3, 6).Value = 110750;
        using var xlsxStream = new MemoryStream();
        wb.SaveAs(xlsxStream);
        xlsxStream.Position = 0;

        var third = await svc.CommitStatementImportAsync(xlsxStream, "dec_overlap.xlsx", bankId, null, null, null, false, "owner-1", "Owner");
        Assert.True(third.IsSuccess, third.ErrorMessage);
        Assert.Equal("XLSX", third.Value!.FileFormat);
        Assert.Equal(1, third.Value.ImportedRows);
        Assert.Equal(1, third.Value.DuplicateRowsSkipped);

        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "BankStatementImported"));
    }

    [Fact]
    public async Task CreditAutoMatchFifo_PreservesPaidOnVsSettledForDate_AndDebitBooksExpense_AndMonthlyConfirm()
    {
        using var db = CreateDb(nameof(CreditAutoMatchFifo_PreservesPaidOnVsSettledForDate_AndDebitBooksExpense_AndMonthlyConfirm));
        var svc = CreateService(db);
        var bankId = db.ChartOfAccounts.First(a => a.Code == "1020").Id;

        var todayDt = BusinessTime.GetCurrentBusinessDateEat();
        var today = DateOnly.FromDateTime(todayDt);
        var arrearsDay = todayDt.AddDays(-2);
        var arrearsDateOnly = DateOnly.FromDateTime(arrearsDay);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 555B", Make = "Toyota", Model = "Hiace", Year = 2023, ExpectedDailyRemittance = 5000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Lorna Njoki", PhoneNumber = "0712999888", NationalId = "30111222", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        db.DriverPaymentNames.Add(new DriverPaymentName { DriverId = driver.Id, RecognizedName = "LORNA NJOKI", NormalizedName = "LORNA NJOKI", IsPrimary = true });
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment { DriverId = driver.Id, VehicleId = vehicle.Id, StartDate = arrearsDay.AddDays(-5), DailyTarget = 5000m, Status = AssignmentStatus.Active });
        db.DailyRemittances.Add(new DailyRemittance { VehicleId = vehicle.Id, DriverId = driver.Id, RemittanceDate = arrearsDay, OriginalTarget = 5000m, ExpectedAmount = 5000m, Status = DailyRemittanceStatus.Underpaid, DayStatus = DailyRemittanceDayStatus.Closed });
        await db.SaveChangesAsync();

        string csv =
            "TransactionDate,Reference,CounterpartyName,Description,CreditKes,DebitKes,RunningBalanceKes\n" +
            $"{today:yyyy-MM-dd},TX-101,Lorna Njoki,PAYBILL FROM LORNA NJOKI,5000,,105000\n" +
            $"{today:yyyy-MM-dd},TX-102,Equity Bank,MONTHLY BANK CHARGE,,500,104500\n";

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var commit = await svc.CommitStatementImportAsync(ms, "monthly.csv", bankId, null, 100000m, 104500m, autoMatchHighConfidence: true, "owner-1", "Owner");
        Assert.True(commit.IsSuccess, commit.ErrorMessage);
        Assert.Equal(2, commit.Value!.ImportedRows);
        // Must NEVER auto-settle remittances or post financial entries during import commit
        Assert.Equal(0, commit.Value.AutoMatchedCount);
        Assert.Equal(2, commit.Value.UnmatchedCount);
        Assert.Empty(db.Payments);
        Assert.Empty(db.PaymentAllocations);
        Assert.Empty(db.Expenses);

        // Verify monthly summary blocks confirmation while lines are PendingMatch
        var sumBefore = await svc.GetReconciliationSummaryAsync(bankId, "monthly", null, $"{today.Year:0000}-{today.Month:00}", null, null);
        Assert.True(sumBefore.IsSuccess, sumBefore.ErrorMessage);
        Assert.False(sumBefore.Value!.MonthlySummary!.CanConfirm);
        Assert.Equal(1, sumBefore.Value.MonthlySummary.UnmatchedCreditsCount);
        Assert.Equal(1, sumBefore.Value.MonthlySummary.UnmatchedDebitsCount);

        // Verify imported credit landed as PendingMatch with suggested driver hint
        var creditLine = sumBefore.Value.Lines.Single(l => l.Direction == "Credit");
        Assert.Equal("PendingMatch", creditLine.MatchStatus);
        Assert.Equal(driver.Id, creditLine.MatchedDriverId);
        Assert.Contains("Suggested: Lorna Njoki", creditLine.AppliedToSummary);

        // Explicitly match & allocate the PendingMatch credit via FIFO -> creates PaymentAllocation (PaidOn vs SettledForDate)
        var allocRes = await svc.AllocateLineFifoAsync(
            creditLine.Id,
            new AllocateStatementLineFifoRequestDto(driver.Id, vehicle.Id, "Matched explicitly"),
            "Owner");
        Assert.True(allocRes.IsSuccess, allocRes.ErrorMessage);
        Assert.Equal("ManuallyAllocated", allocRes.Value!.MatchStatus);
        Assert.Contains(allocRes.Value.Allocations, a => a.PaidOn == today && a.SettledForDate == arrearsDateOnly && a.AmountKes == 5000m);
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "BankLineReconciled"));

        // Book the debit line as Bank & Mobile Money Fees (General Overhead)
        var debitLine = sumBefore.Value.Lines.Single(l => l.Direction == "Debit");
        Assert.Equal("PendingMatch", debitLine.MatchStatus);
        var expRes = await svc.RecordDebitAsExpenseAsync(debitLine.Id, new RecordStatementDebitExpenseRequestDto("General", null, ExpenseCategory.BankAndMobileMoneyFees, "Monthly bank charge"), "Owner");
        Assert.True(expRes.IsSuccess, expRes.ErrorMessage);

        // Now monthly summary must balance to KES 0.00 (100,000 + 5,000 - 500 = 104,500)
        var sumAfter = await svc.GetReconciliationSummaryAsync(bankId, "monthly", null, $"{today.Year:0000}-{today.Month:00}", null, null);
        Assert.True(sumAfter.Value!.MonthlySummary!.CanConfirm, string.Join("; ", sumAfter.Value.MonthlySummary.Blockers));
        Assert.Equal(0m, sumAfter.Value.MonthlySummary.DifferenceKes);
        Assert.Equal(500m, sumAfter.Value.MonthlySummary.TotalBankChargesKes);

        // Confirm Monthly Reconciliation -> writes MonthlyReconciliationCompleted audit log
        var confirmRes = await svc.ConfirmMonthlyReconciliationAsync(
            new ConfirmMonthlyReconciliationRequestDto(bankId, today.Year, today.Month, 100000m, 104500m, "Balanced to bank PDF"),
            "owner-1", "Owner");
        Assert.True(confirmRes.IsSuccess, confirmRes.ErrorMessage);
        Assert.True(confirmRes.Value!.IsConfirmedReconciled);
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "MonthlyReconciliationCompleted"));
    }
}
