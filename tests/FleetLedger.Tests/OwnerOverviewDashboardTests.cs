using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class OwnerOverviewDashboardTests
{
    private static FleetLedgerDbContext CreateDb(string name)
    {
        var opts = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(name)
            .Options;
        return new FleetLedgerDbContext(opts);
    }

    [Fact]
    public async Task OwnerOverview_EnforcesExemptedShifts_ArrearsLoanSeparation_AndVehicleVsGeneralPnL()
    {
        using var db = CreateDb(nameof(OwnerOverview_EnforcesExemptedShifts_ArrearsLoanSeparation_AndVehicleVsGeneralPnL));
        var todayEat = BusinessTime.GetCurrentBusinessDateEat().Date;

        var v1 = new Vehicle { RegistrationNumber = "KDA 101A", Make = "Toyota", Model = "Hiace", Year = 2022, Capacity = 14, ExpectedDailyRemittance = 10000m, Status = VehicleStatus.Active, CurrentMileage = 54800 };
        var v2 = new Vehicle { RegistrationNumber = "KDA 202B", Make = "Toyota", Model = "Hiace", Year = 2021, Capacity = 14, ExpectedDailyRemittance = 10000m, Status = VehicleStatus.UnderMaintenance, CurrentMileage = 80000 };
        db.Vehicles.AddRange(v1, v2);

        var d1 = new Driver { FullName = "John Kamau", PhoneNumber = "0711000111", NationalId = "1001", Status = DriverStatus.Active, DriverType = DriverType.PSV };
        var d2 = new Driver { FullName = "Peter Otieno", PhoneNumber = "0711000222", NationalId = "1002", Status = DriverStatus.Active, DriverType = DriverType.Chauffeur };
        var d3 = new Driver { FullName = "Grace Wanjiku", PhoneNumber = "0711000333", NationalId = "1003", Status = DriverStatus.Active, DriverType = DriverType.Private };
        db.Drivers.AddRange(d1, d2, d3);
        await db.SaveChangesAsync();

        // Today: v1 active (expected 10,000, paid 6,000 => 4,000 shortfall), v2 grounded/exempted (expected 0, no shortfall)
        var r1 = new DailyRemittance { VehicleId = v1.Id, DriverId = d1.Id, RemittanceDate = todayEat, ExpectedAmount = 10000m, CachedAllocatedAmount = 6000m, Status = DailyRemittanceStatus.Underpaid };
        var r2 = new DailyRemittance { VehicleId = v2.Id, DriverId = d2.Id, RemittanceDate = todayEat, ExpectedAmount = 0m, CachedAllocatedAmount = 0m, Status = DailyRemittanceStatus.Exempted };
        db.DailyRemittances.AddRange(r1, r2);
        await db.SaveChangesAsync();

        var p1 = new Payment { VehicleId = v1.Id, DriverId = d1.Id, Amount = 6000m, PaymentDate = todayEat, Status = PaymentStatus.Confirmed, Notes = "M-Pesa Paybill" };
        db.Payments.Add(p1);
        await db.SaveChangesAsync();

        db.PaymentAllocations.Add(new PaymentAllocation { PaymentId = p1.Id, DailyRemittanceId = r1.Id, AllocatedAmount = 6000m, AllocationDate = todayEat, Status = PaymentAllocationStatus.Active });

        // Expenses: 2,000 GL 5020 repair on v1 (Vehicle scope) + 3,000 General office rent (FleetGeneral scope)
        db.Expenses.AddRange(
            new Expense { VehicleId = v1.Id, ExpenseScope = ExpenseScope.Vehicle, Category = ExpenseCategory.Repairs, Amount = 2000m, ExpenseDate = todayEat, Status = ExpenseStatus.Active, Description = "Brake pads" },
            new Expense { VehicleId = null, ExpenseScope = ExpenseScope.FleetGeneral, Category = ExpenseCategory.RentAndUtilities, Amount = 3000m, ExpenseDate = todayEat, Status = ExpenseStatus.Active, Description = "Yard rent" }
        );

        // Separate Balances: 2120 Prepayment, 1130 Driver Loan, Business Loan
        db.VehiclePrepayments.Add(new VehiclePrepayment { PrepaymentReference = "PP-1", VehicleId = v1.Id, OriginalAmount = 5000m, AvailableAmount = 5000m, LiabilityBalance = 5000m, Status = PrepaymentStatus.Available });
        db.DriverLoans.Add(new DriverLoan { DriverId = d1.Id, PrincipalAmount = 15000m, OutstandingPrincipal = 15000m, Status = LoanStatus.Active });
        db.BusinessLoans.Add(new BusinessLoan { LenderName = "Equity", VehicleId = v1.Id, PrincipalAmount = 250000m, OutstandingPrincipal = 250000m, Status = LoanStatus.Active, StartDate = todayEat });

        // Service watchlist item (v1 approaching 55,000 km within 500 km buffer)
        db.MaintenanceRecords.Add(new MaintenanceRecord { VehicleId = v1.Id, MaintenanceType = MaintenanceType.OilChange, ServiceDate = todayEat.AddDays(-20), Mileage = 50000, NextServiceMileage = 55000, Status = MaintenanceStatus.Completed, Description = "Oil service" });
        await db.SaveChangesAsync();

        var svc = new DashboardService(db);
        var overview = await svc.GetOwnerOverviewAsync("7d", includeFinancials: true);

        // SummaryStrip assertions
        Assert.Equal(10000m, overview.SummaryStrip.TodayExpectedKes);
        Assert.Equal(6000m, overview.SummaryStrip.TodayCollectedKes);
        Assert.Equal(60.0m, overview.SummaryStrip.TodayCollectionRatePct);
        Assert.Equal(1, overview.SummaryStrip.ActiveVehiclesCount);
        Assert.Equal(2, overview.SummaryStrip.TotalVehiclesCount);
        Assert.Equal(1, overview.SummaryStrip.GroundedVehiclesCount);
        Assert.Equal(0, overview.SummaryStrip.InactiveVehiclesCount);
        Assert.Equal(1, overview.SummaryStrip.GroundedExemptedCount);
        Assert.Equal(3, overview.SummaryStrip.ActiveDriversCount);
        Assert.Equal(3, overview.SummaryStrip.TotalDriversCount);
        Assert.Equal(2, overview.SummaryStrip.AssignedActiveDriversCount);
        Assert.Equal(1, overview.SummaryStrip.UnassignedActiveDriversCount);
        Assert.Equal(0, overview.SummaryStrip.UnassignedActiveVehiclesCount);
        // Arrears is ONLY 4,000 (v1 shortfall), NOT 15,000 driver loan and NOT v2 exempted shift
        Assert.Equal(4000m, overview.SummaryStrip.TotalOpenRemittanceArrearsKes);
        // MTD Net Profit = 6,000 - 2,000 (Vehicle) - 3,000 (General) = 1,000
        Assert.Equal(1000m, overview.SummaryStrip.MtdNetProfitKes);
        Assert.Equal(5000m, overview.SummaryStrip.TomorrowPrepayments2120Kes);
        Assert.Equal(15000m, overview.SummaryStrip.ActiveDriverLoans1130Kes);
        Assert.Equal(250000m, overview.SummaryStrip.BusinessLoansOutstandingKes);

        // Unified FleetRows assertions (each vehicle appears exactly once!)
        Assert.Equal(2, overview.FleetRows.Count);
        var v1Row = overview.FleetRows.Single(x => x.VehicleId == v1.Id);
        Assert.Equal("PSV", v1Row.DriverType);
        Assert.Equal("Active", v1Row.DriverStatus);
        Assert.Equal(4000m, v1Row.OpenArrearsKes);
        Assert.Equal(6000m, v1Row.MtdCollectedKes);
        Assert.Equal(2000m, v1Row.MtdDirectExpensesKes);
        Assert.Equal(4000m, v1Row.MtdNetContributionKes);
        Assert.Equal(15000m, v1Row.DriverLoan1130Kes);

        var v2Row = overview.FleetRows.Single(x => x.VehicleId == v2.Id);
        Assert.Equal("Exempted", v2Row.RemittanceStatus);
        Assert.Equal(0m, v2Row.TodayTargetKes);
        Assert.Equal(0m, v2Row.OpenArrearsKes);

        // MtdTotals assertions (General Overhead excluded from per-vehicle net, included in FleetNetProfitMtdKes)
        Assert.Equal(2000m, overview.MtdTotals.MtdDirectExpensesKes);
        Assert.Equal(4000m, overview.MtdTotals.MtdNetContributionKes);
        Assert.Equal(3000m, overview.MtdTotals.GeneralOverheadMtdKes);
        Assert.Equal(1000m, overview.MtdTotals.FleetNetProfitMtdKes);
        Assert.Equal(6000m, overview.MtdTotals.ChannelSplitMtd.MpesaKes);
    }

    [Fact]
    public async Task OwnerOverview_MasksFinancials_WhenIncludeFinancialsIsFalse()
    {
        using var db = CreateDb(nameof(OwnerOverview_MasksFinancials_WhenIncludeFinancialsIsFalse));
        var todayEat = BusinessTime.GetCurrentBusinessDateEat().Date;

        var v1 = new Vehicle { RegistrationNumber = "KDB 303C", Make = "Isuzu", Model = "NQR", Year = 2023, Capacity = 33, ExpectedDailyRemittance = 12000m, Status = VehicleStatus.Active };
        db.Vehicles.Add(v1);
        await db.SaveChangesAsync();

        db.Expenses.Add(new Expense { VehicleId = null, ExpenseScope = ExpenseScope.FleetGeneral, Category = ExpenseCategory.RentAndUtilities, Amount = 20000m, ExpenseDate = todayEat, Status = ExpenseStatus.Active, Description = "Office" });
        db.DriverLoans.Add(new DriverLoan { DriverId = 1, PrincipalAmount = 8000m, OutstandingPrincipal = 8000m, Status = LoanStatus.Active });
        await db.SaveChangesAsync();

        var svc = new DashboardService(db);
        var overview = await svc.GetOwnerOverviewAsync("mtd", includeFinancials: false);

        Assert.False(overview.CanViewFinancials);
        Assert.Equal(0m, overview.SummaryStrip.MtdNetProfitKes);
        Assert.Equal(0m, overview.SummaryStrip.ActiveDriverLoans1130Kes);
        Assert.Equal(0m, overview.MtdTotals.FleetNetProfitMtdKes);
        Assert.Single(overview.FleetRows);
        Assert.Equal(0m, overview.FleetRows[0].MtdNetContributionKes);
    }
}
