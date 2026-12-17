using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;
using Xunit;

namespace FleetLedger.Tests;

public class ReversalWorkflowTests
{
    private static FleetLedgerDbContext CreateDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;
        var db = new FleetLedgerDbContext(options);
        SeedChartOfAccounts(db);
        return db;
    }

    private static void SeedChartOfAccounts(FleetLedgerDbContext db)
    {
        if (db.ChartOfAccounts.Any()) return;
        db.ChartOfAccounts.AddRange(
            new ChartOfAccount { Code = "1010", Name = "Cash on Hand", Category = AccountCategory.Asset, NormalBalance = NormalBalance.Debit, IsActive = true },
            new ChartOfAccount { Code = "1020", Name = "Bank Account", Category = AccountCategory.Asset, NormalBalance = NormalBalance.Debit, IsActive = true },
            new ChartOfAccount { Code = "1030", Name = "M-Pesa Paybill", Category = AccountCategory.Asset, NormalBalance = NormalBalance.Debit, IsActive = true },
            new ChartOfAccount { Code = "1130", Name = "Driver Loans Receivable", Category = AccountCategory.Asset, NormalBalance = NormalBalance.Debit, IsActive = true },
            new ChartOfAccount { Code = "2110", Name = "Accounts Payable", Category = AccountCategory.Liability, NormalBalance = NormalBalance.Credit, IsActive = true },
            new ChartOfAccount { Code = "2120", Name = "Vehicle Prepayments", Category = AccountCategory.Liability, NormalBalance = NormalBalance.Credit, IsActive = true },
            new ChartOfAccount { Code = "2210", Name = "Business & Vehicle Loans", Category = AccountCategory.Liability, NormalBalance = NormalBalance.Credit, IsActive = true },
            new ChartOfAccount { Code = "4010", Name = "Daily Remittance Revenue", Category = AccountCategory.Revenue, NormalBalance = NormalBalance.Credit, IsActive = true },
            new ChartOfAccount { Code = "4020", Name = "Loan Interest Income", Category = AccountCategory.Revenue, NormalBalance = NormalBalance.Credit, IsActive = true },
            new ChartOfAccount { Code = "5010", Name = "Fuel Expense", Category = AccountCategory.Expense, NormalBalance = NormalBalance.Debit, IsActive = true },
            new ChartOfAccount { Code = "5020", Name = "Repairs & Maintenance", Category = AccountCategory.Expense, NormalBalance = NormalBalance.Debit, IsActive = true },
            new ChartOfAccount { Code = "5120", Name = "General Overhead", Category = AccountCategory.Expense, NormalBalance = NormalBalance.Debit, IsActive = true },
            new ChartOfAccount { Code = "5310", Name = "Loan Interest Expense", Category = AccountCategory.Expense, NormalBalance = NormalBalance.Debit, IsActive = true }
        );
        db.SaveChanges();
    }

    [Fact]
    public async Task ReverseVehicleDisposal_RestoresActive_ResumesTargets_LeavesDriverUnassigned_AndLogsAudit()
    {
        using var db = CreateDbContext(nameof(ReverseVehicleDisposal_RestoresActive_ResumesTargets_LeavesDriverUnassigned_AndLogsAudit));
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        var prepayment = new VehiclePrepaymentService(db, audit, journal);
        var vehicleService = new VehicleService(db, audit, journal);

        var todayEat = DateOnly.FromDateTime(BusinessTime.GetCurrentBusinessDateEat());
        var vehicle = new Vehicle
        {
            RegistrationNumber = "KDA 777R",
            Make = "Toyota",
            Model = "Hiace",
            Year = 2022,
            ExpectedDailyRemittance = 5000m,
            Status = VehicleStatus.Sold,
            SaleDate = todayEat.AddDays(-2),
            SalePriceKes = 1_450_000m,
            BuyerName = "Buyer Co",
            DisposedAtUtc = DateTime.UtcNow.AddDays(-2),
            DisposedByUserId = "owner-1"
        };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var res = await vehicleService.ReverseVehicleDisposalAsync(
            vehicle.Id,
            new ReverseVehicleDisposalRequestDto(todayEat, "Sale fell through before logbook transfer."),
            "owner-1",
            "Owner");

        Assert.True(res.IsSuccess, res.ErrorMessage);
        Assert.NotNull(res.Value);
        Assert.Equal("Sold", res.Value!.PreviousStatus);
        Assert.Equal("Active", res.Value.NewStatus);
        Assert.True(res.Value.DriverUnassigned);
        Assert.Equal(1, res.Value.ResumedRemittanceTargetsCount);

        var reloaded = await db.Vehicles.FindAsync(vehicle.Id);
        Assert.Equal(VehicleStatus.Active, reloaded!.Status);
        Assert.Null(reloaded.SaleDate);
        Assert.Null(reloaded.SalePriceKes);
        Assert.Null(reloaded.BuyerName);
        Assert.Null(reloaded.DisposedAtUtc);

        var todayRem = await db.DailyRemittances.FirstOrDefaultAsync(r => r.VehicleId == vehicle.Id && r.RemittanceDate == todayEat.ToDateTime(TimeOnly.MinValue));
        Assert.NotNull(todayRem);
        Assert.Equal(5000m, todayRem!.ExpectedAmount);
        Assert.Equal(DailyRemittanceStatus.Pending, todayRem.Status);

        var auditLog = await db.AuditLogs.FirstOrDefaultAsync(a => a.Action == "VehicleDisposalReversed" && a.EntityId == vehicle.Id.ToString());
        Assert.NotNull(auditLog);
        Assert.Contains("Fleet & Vehicles", auditLog!.Description);
    }

    [Fact]
    public async Task ReverseVehicleDowntime_MarksReversed_RestoresShiftTargets_AndVehicleActive()
    {
        using var db = CreateDbContext(nameof(ReverseVehicleDowntime_MarksReversed_RestoresShiftTargets_AndVehicleActive));
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        var prepayment = new VehiclePrepaymentService(db, audit, journal);
        var vehicleService = new VehicleService(db, audit, journal);

        var todayEat = BusinessTime.GetCurrentBusinessDateEat();
        var vehicle = new Vehicle
        {
            RegistrationNumber = "KDB 888G",
            Make = "Nissan",
            Model = "Caravan",
            Year = 2021,
            ExpectedDailyRemittance = 6000m,
            Status = VehicleStatus.UnderMaintenance
        };
        var driver = new Driver { FullName = "Samuel Mwangi", PhoneNumber = "0712000111", NationalId = "29000111", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var downtime = new VehicleDowntime
        {
            VehicleId = vehicle.Id,
            StartDate = todayEat,
            DowntimeType = "Repair",
            Reason = "Logged on wrong vehicle",
            Status = "Active"
        };
        var rem = new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = todayEat,
            OriginalTarget = 6000m,
            ExpectedAmount = 0m,
            Status = DailyRemittanceStatus.Exempted,
            DayStatus = DailyRemittanceDayStatus.Open
        };
        rem.DriverShifts.Add(new DailyRemittanceDriverShift
        {
            DriverId = driver.Id,
            ScheduleStatus = ScheduleStatus.VehicleOffRoad,
            OccurrenceReason = "Repair: Logged on wrong vehicle",
            IndicativeTarget = 0m
        });
        db.VehicleDowntimes.Add(downtime);
        db.DailyRemittances.Add(rem);
        await db.SaveChangesAsync();

        var res = await vehicleService.ReverseVehicleDowntimeAsync(
            downtime.Id,
            new ReverseVehicleDowntimeRequestDto("Wrong vehicle selected during morning dispatch."),
            "Owner");

        Assert.True(res.IsSuccess, res.ErrorMessage);
        Assert.Equal("Reversed", res.Value!.DowntimeStatus);
        Assert.Equal("Active", res.Value.VehicleStatus);
        Assert.Equal(1, res.Value.RestoredRemittancesCount);
        Assert.Equal(1, res.Value.RestoredShiftsCount);

        var dtReloaded = await db.VehicleDowntimes.FindAsync(downtime.Id);
        Assert.Equal("Reversed", dtReloaded!.Status);
        Assert.NotNull(dtReloaded.ReversedAtUtc);
        Assert.Equal("Wrong vehicle selected during morning dispatch.", dtReloaded.ReversalReason);

        var remReloaded = await db.DailyRemittances.Include(r => r.DriverShifts).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(6000m, remReloaded.ExpectedAmount);
        Assert.Equal(DailyRemittanceStatus.Pending, remReloaded.Status);
        Assert.Equal(ScheduleStatus.Scheduled, remReloaded.DriverShifts.Single().ScheduleStatus);
        Assert.Equal(6000m, remReloaded.DriverShifts.Single().IndicativeTarget);

        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "GroundingReversed" && a.EntityId == downtime.Id.ToString()));
    }

    [Fact]
    public async Task ReverseLedgerEntry_Payment_ReopensArrears_PostsOffsettingJournal_AndLogsAudit()
    {
        using var db = CreateDbContext(nameof(ReverseLedgerEntry_Payment_ReopensArrears_PostsOffsettingJournal_AndLogsAudit));
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        var ledgerReversal = new LedgerReversalService(db, journal, audit);

        var todayEat = BusinessTime.GetCurrentBusinessDateEat();
        var vehicle = new Vehicle { RegistrationNumber = "KDC 101P", Make = "Toyota", Model = "Hiace", Year = 2023, ExpectedDailyRemittance = 5000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Peter Otieno", PhoneNumber = "0712000222", NationalId = "29000222", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var rem = new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = todayEat,
            OriginalTarget = 5000m,
            ExpectedAmount = 5000m,
            CachedAllocatedAmount = 5000m,
            ActualRemittedAmount = 5000m,
            Status = DailyRemittanceStatus.FullyPaid
        };
        var payment = new Payment
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            Amount = 5000m,
            PaymentDate = todayEat,
            Status = PaymentStatus.Confirmed
        };
        db.DailyRemittances.Add(rem);
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        db.PaymentAllocations.Add(new PaymentAllocation
        {
            PaymentId = payment.Id,
            DailyRemittanceId = rem.Id,
            AllocatedAmount = 5000m,
            Status = PaymentAllocationStatus.Active,
            IsRevenueRecognized = true
        });
        await db.SaveChangesAsync();

        var res = await ledgerReversal.ReverseLedgerEntryAsync(
            payment.Id,
            new LedgerReverseRequestDto("Payment", "Duplicate cash receipt entry."),
            "Owner");

        Assert.True(res.IsSuccess, res.ErrorMessage);
        Assert.NotNull(res.Value!.ReversalEntryId);
        Assert.False(res.Value.PostedInCurrentOpenPeriod);

        var payReloaded = await db.Payments.FindAsync(payment.Id);
        Assert.Equal(PaymentStatus.Reversed, payReloaded!.Status);

        var remReloaded = await db.DailyRemittances.FindAsync(rem.Id);
        Assert.Equal(0m, remReloaded!.CachedAllocatedAmount);
        Assert.Equal(DailyRemittanceStatus.Pending, remReloaded.Status);

        var revJournal = await db.JournalEntries.Include(j => j.Lines).FirstOrDefaultAsync(j => j.Id == res.Value.ReversalEntryId);
        Assert.NotNull(revJournal);
        Assert.Equal(5000m, revJournal!.Lines.Sum(l => l.DebitAmount));
        Assert.Equal(5000m, revJournal.Lines.Sum(l => l.CreditAmount));

        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "LedgerEntryReversed" && a.EntityId == payment.Id.ToString()));
    }

    [Fact]
    public async Task ReverseLedgerEntry_ClosedOriginalPeriod_PostsCounterEntryInCurrentOpenPeriodEat()
    {
        using var db = CreateDbContext(nameof(ReverseLedgerEntry_ClosedOriginalPeriod_PostsCounterEntryInCurrentOpenPeriodEat));
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        var ledgerReversal = new LedgerReversalService(db, journal, audit);

        var todayEat = BusinessTime.GetCurrentBusinessDateEat();
        var closedMonthStart = new DateTime(todayEat.Year, todayEat.Month, 1).AddMonths(-1);
        var closedMonthEnd = new DateTime(todayEat.Year, todayEat.Month, 1).AddDays(-1);
        var closedDate = closedMonthStart.AddDays(5);

        db.AccountingPeriods.Add(new AccountingPeriod
        {
            Name = closedMonthStart.ToString("MMM yyyy"),
            StartDate = closedMonthStart,
            EndDate = closedMonthEnd,
            Status = AccountingPeriodStatus.Closed
        });

        var expense = new Expense
        {
            ExpenseDate = closedDate,
            Category = ExpenseCategory.Fuel,
            Amount = 3500m,
            PaymentMethod = "M-Pesa",
            Description = "Wrong fuel receipt",
            Status = ExpenseStatus.Active
        };
        db.Expenses.Add(expense);
        await db.SaveChangesAsync();

        var preview = await ledgerReversal.PreviewLedgerReversalAsync(expense.Id, "Expense");
        Assert.True(preview.IsSuccess, preview.ErrorMessage);
        Assert.True(preview.Value!.OriginalPeriodClosed);
        Assert.Equal(DateOnly.FromDateTime(todayEat), preview.Value.EffectivePostingDate);

        var res = await ledgerReversal.ReverseLedgerEntryAsync(
            expense.Id,
            new LedgerReverseRequestDto("Expense", "Receipt belonged to personal car, discovered after month close."),
            "Owner");

        Assert.True(res.IsSuccess, res.ErrorMessage);
        Assert.True(res.Value!.PostedInCurrentOpenPeriod);
        Assert.Equal(DateOnly.FromDateTime(todayEat), res.Value.EffectivePostingDate);

        var expReloaded = await db.Expenses.FindAsync(expense.Id);
        Assert.Equal(ExpenseStatus.Voided, expReloaded!.Status);

        var revJournal = await db.JournalEntries.FirstAsync(j => j.Id == res.Value.ReversalEntryId);
        Assert.Equal(todayEat.Date, revJournal.AccountingDate.Date);
    }

    [Fact]
    public async Task ReverseLedgerEntry_DriverLoanRepayment_Restores1130Principal_AndPostsJournal()
    {
        using var db = CreateDbContext(nameof(ReverseLedgerEntry_DriverLoanRepayment_Restores1130Principal_AndPostsJournal));
        var audit = new AuditService(db);
        var journal = new JournalService(db, audit);
        var ledgerReversal = new LedgerReversalService(db, journal, audit);

        var todayEat = BusinessTime.GetCurrentBusinessDateEat();
        var driver = new Driver { FullName = "John Kamau", PhoneNumber = "0712000333", NationalId = "29000333", Status = DriverStatus.Active };
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var loan = new DriverLoan
        {
            DriverId = driver.Id,
            LoanReference = "DL-2026-001",
            PrincipalAmount = 10000m,
            OutstandingPrincipal = 0m,
            DisbursementDate = todayEat.AddDays(-10),
            Status = LoanStatus.PaidOff
        };
        db.DriverLoans.Add(loan);
        await db.SaveChangesAsync();

        var rep = new DriverLoanRepayment
        {
            DriverLoanId = loan.Id,
            PaymentDate = todayEat,
            PrincipalPaid = 4000m,
            InterestPaid = 0m,
            PaymentMethod = "M-Pesa",
            Reference = "MPESA-REV-1",
            IsReversed = false
        };
        db.DriverLoanRepayments.Add(rep);
        await db.SaveChangesAsync();

        var res = await ledgerReversal.ReverseLedgerEntryAsync(
            rep.Id,
            new LedgerReverseRequestDto("DriverLoanRepayment", "M-Pesa repayment was reversed by Safaricom."),
            "Owner");

        Assert.True(res.IsSuccess, res.ErrorMessage);
        var loanReloaded = await db.DriverLoans.FindAsync(loan.Id);
        Assert.Equal(4000m, loanReloaded!.OutstandingPrincipal);
        Assert.Equal(LoanStatus.Active, loanReloaded.Status);

        var repReloaded = await db.DriverLoanRepayments.FindAsync(rep.Id);
        Assert.True(repReloaded!.IsReversed);
    }
}
