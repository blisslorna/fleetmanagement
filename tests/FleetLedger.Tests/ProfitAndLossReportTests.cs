using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class ProfitAndLossReportTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;

        return new FleetLedgerDbContext(options);
    }

    [Fact]
    public async Task VehiclePnlCalculatesAuthoritativeAllocationsMinusDirectExpenses()
    {
        using var db = CreateInMemoryDbContext("v_pnl_basic");
        var reportService = new ReportService(db);

        var vehicle = new Vehicle { Id = 1, RegistrationNumber = "KDA 100A", Make = "Toyota", Model = "HiAce" };
        db.Vehicles.Add(vehicle);

        var remittance = new DailyRemittance
        {
            Id = 1,
            VehicleId = 1,
            RemittanceDate = new DateTime(2026, 9, 10),
            ExpectedAmount = 5000m,
            OriginalTarget = 5000m,
            Status = DailyRemittanceStatus.FullyPaid
        };
        db.DailyRemittances.Add(remittance);

        var payment = new Payment
        {
            Id = 1,
            VehicleId = 1,
            Amount = 5000m,
            PaymentDate = new DateTime(2026, 9, 10),
            Status = PaymentStatus.Confirmed
        };
        db.Payments.Add(payment);

        db.PaymentAllocations.Add(new PaymentAllocation
        {
            Id = 1,
            DailyRemittanceId = 1,
            PaymentId = 1,
            AllocatedAmount = 5000m,
            Status = PaymentAllocationStatus.Active
        });

        // Direct vehicle expenses
        db.Expenses.Add(new Expense
        {
            Id = 1,
            VehicleId = 1,
            ExpenseScope = ExpenseScope.Vehicle,
            Category = ExpenseCategory.Fuel,
            Amount = 1500m,
            ExpenseDate = new DateTime(2026, 9, 10),
            Status = ExpenseStatus.Active
        });
        db.Expenses.Add(new Expense
        {
            Id = 2,
            VehicleId = 1,
            ExpenseScope = ExpenseScope.Vehicle,
            Category = ExpenseCategory.Maintenance,
            Amount = 500m,
            ExpenseDate = new DateTime(2026, 9, 10),
            Status = ExpenseStatus.Active
        });

        await db.SaveChangesAsync();

        var pnl = await reportService.GetVehicleProfitLossAsync(1, new DateTime(2026, 9, 1), new DateTime(2026, 9, 30));

        Assert.Equal(5000m, pnl.TotalAllocatedRemittances);
        Assert.Equal(2000m, pnl.DirectExpenses);
        Assert.Equal(3000m, pnl.NetOperatingResult);
        Assert.Equal(60.0m, pnl.OperatingMarginPercentage);
        Assert.Equal(1500m, pnl.FuelCost);
        Assert.Equal(500m, pnl.MaintenanceCost);
    }

    [Fact]
    public async Task FleetPnlIncludesDirectAndGeneralExpenses()
    {
        using var db = CreateInMemoryDbContext("fleet_pnl_basic");
        var reportService = new ReportService(db);

        var v1 = new Vehicle { Id = 1, RegistrationNumber = "KDA 101A", Make = "Toyota", Model = "HiAce" };
        var v2 = new Vehicle { Id = 2, RegistrationNumber = "KDB 102B", Make = "Nissan", Model = "Caravan" };
        db.Vehicles.AddRange(v1, v2);

        var r1 = new DailyRemittance { Id = 1, VehicleId = 1, RemittanceDate = new DateTime(2026, 9, 12), ExpectedAmount = 4000m, Status = DailyRemittanceStatus.FullyPaid };
        var r2 = new DailyRemittance { Id = 2, VehicleId = 2, RemittanceDate = new DateTime(2026, 9, 12), ExpectedAmount = 4500m, Status = DailyRemittanceStatus.FullyPaid };
        db.DailyRemittances.AddRange(r1, r2);

        var p1 = new Payment { Id = 1, VehicleId = 1, Amount = 4000m, PaymentDate = new DateTime(2026, 9, 12), Status = PaymentStatus.Confirmed };
        var p2 = new Payment { Id = 2, VehicleId = 2, Amount = 4500m, PaymentDate = new DateTime(2026, 9, 12), Status = PaymentStatus.Confirmed };
        db.Payments.AddRange(p1, p2);

        db.PaymentAllocations.Add(new PaymentAllocation { Id = 1, DailyRemittanceId = 1, PaymentId = 1, AllocatedAmount = 4000m, Status = PaymentAllocationStatus.Active });
        db.PaymentAllocations.Add(new PaymentAllocation { Id = 2, DailyRemittanceId = 2, PaymentId = 2, AllocatedAmount = 4500m, Status = PaymentAllocationStatus.Active });

        // Direct expenses
        db.Expenses.Add(new Expense { Id = 1, VehicleId = 1, ExpenseScope = ExpenseScope.Vehicle, Amount = 1000m, ExpenseDate = new DateTime(2026, 9, 12), Status = ExpenseStatus.Active });
        db.Expenses.Add(new Expense { Id = 2, VehicleId = 2, ExpenseScope = ExpenseScope.Vehicle, Amount = 1200m, ExpenseDate = new DateTime(2026, 9, 12), Status = ExpenseStatus.Active });

        // Fleet general expense (e.g. Sacco administration or yard rent)
        db.Expenses.Add(new Expense { Id = 3, VehicleId = null, ExpenseScope = ExpenseScope.FleetGeneral, Amount = 800m, ExpenseDate = new DateTime(2026, 9, 12), Status = ExpenseStatus.Active });

        await db.SaveChangesAsync();

        var fleetPnl = await reportService.GetFleetProfitLossSummaryAsync(new DateTime(2026, 9, 1), new DateTime(2026, 9, 30));

        Assert.Equal(8500m, fleetPnl.TotalAllocatedRemittances);
        Assert.Equal(2200m, fleetPnl.VehicleDirectExpenses);
        Assert.Equal(800m, fleetPnl.FleetGeneralExpenses);
        Assert.Equal(3000m, fleetPnl.TotalOperatingExpenses);
        Assert.Equal(5500m, fleetPnl.FleetNetOperatingResult);
        Assert.Equal(64.71m, fleetPnl.OperatingMarginPercentage);
    }

    [Fact]
    public async Task VoidedExpensesAndReversedAllocationsAreExcludedFromPnl()
    {
        using var db = CreateInMemoryDbContext("pnl_void_reversed_exclusion");
        var reportService = new ReportService(db);

        var vehicle = new Vehicle { Id = 1, RegistrationNumber = "KDC 300C", Make = "Toyota", Model = "HiAce" };
        db.Vehicles.Add(vehicle);

        var remittance = new DailyRemittance { Id = 1, VehicleId = 1, RemittanceDate = new DateTime(2026, 9, 15), ExpectedAmount = 5000m, Status = DailyRemittanceStatus.FullyPaid };
        db.DailyRemittances.Add(remittance);

        var payment = new Payment { Id = 1, VehicleId = 1, Amount = 5000m, PaymentDate = new DateTime(2026, 9, 15), Status = PaymentStatus.Confirmed };
        db.Payments.Add(payment);

        // Active allocation of 5000
        db.PaymentAllocations.Add(new PaymentAllocation { Id = 1, DailyRemittanceId = 1, PaymentId = 1, AllocatedAmount = 5000m, Status = PaymentAllocationStatus.Active });
        // Reversed allocation of 2000 (must be excluded)
        db.PaymentAllocations.Add(new PaymentAllocation { Id = 2, DailyRemittanceId = 1, PaymentId = 1, AllocatedAmount = 2000m, Status = PaymentAllocationStatus.Reversed });

        // Active expense of 1000
        db.Expenses.Add(new Expense { Id = 1, VehicleId = 1, ExpenseScope = ExpenseScope.Vehicle, Amount = 1000m, ExpenseDate = new DateTime(2026, 9, 15), Status = ExpenseStatus.Active });
        // Voided expense of 4000 (must be excluded)
        db.Expenses.Add(new Expense { Id = 2, VehicleId = 1, ExpenseScope = ExpenseScope.Vehicle, Amount = 4000m, ExpenseDate = new DateTime(2026, 9, 15), Status = ExpenseStatus.Voided });

        await db.SaveChangesAsync();

        var pnl = await reportService.GetVehicleProfitLossAsync(1, new DateTime(2026, 9, 1), new DateTime(2026, 9, 30));

        Assert.Equal(5000m, pnl.TotalAllocatedRemittances);
        Assert.Equal(1000m, pnl.DirectExpenses);
        Assert.Equal(4000m, pnl.NetOperatingResult);
    }

    [Fact]
    public async Task ZeroRemittanceDoesNotCreateInvalidMargin()
    {
        using var db = CreateInMemoryDbContext("pnl_zero_remittance");
        var reportService = new ReportService(db);

        var vehicle = new Vehicle { Id = 1, RegistrationNumber = "KDD 400D", Make = "Toyota", Model = "HiAce" };
        db.Vehicles.Add(vehicle);

        db.Expenses.Add(new Expense { Id = 1, VehicleId = 1, ExpenseScope = ExpenseScope.Vehicle, Amount = 1500m, ExpenseDate = new DateTime(2026, 9, 18), Status = ExpenseStatus.Active });
        await db.SaveChangesAsync();

        var pnl = await reportService.GetVehicleProfitLossAsync(1, new DateTime(2026, 9, 1), new DateTime(2026, 9, 30));

        Assert.Equal(0m, pnl.TotalAllocatedRemittances);
        Assert.Equal(1500m, pnl.DirectExpenses);
        Assert.Equal(-1500m, pnl.NetOperatingResult);
        Assert.Equal(0.0m, pnl.OperatingMarginPercentage); // Invariant: 0 if no remittances
    }

    [Fact]
    public async Task ReportIncludesStartDateAndEndDateBoundary()
    {
        using var db = CreateInMemoryDbContext("pnl_date_boundaries");
        var reportService = new ReportService(db);

        var vehicle = new Vehicle { Id = 1, RegistrationNumber = "KDE 500E", Make = "Toyota", Model = "HiAce" };
        db.Vehicles.Add(vehicle);

        var startDate = new DateTime(2026, 9, 5);
        var endDate = new DateTime(2026, 9, 7);

        // Record exactly on StartDate
        var rStart = new DailyRemittance { Id = 1, VehicleId = 1, RemittanceDate = startDate, ExpectedAmount = 3000m, Status = DailyRemittanceStatus.FullyPaid };
        // Record exactly on EndDate
        var rEnd = new DailyRemittance { Id = 2, VehicleId = 1, RemittanceDate = endDate, ExpectedAmount = 3000m, Status = DailyRemittanceStatus.FullyPaid };
        // Record outside range (before)
        var rBefore = new DailyRemittance { Id = 3, VehicleId = 1, RemittanceDate = startDate.AddDays(-1), ExpectedAmount = 3000m, Status = DailyRemittanceStatus.FullyPaid };
        // Record outside range (after)
        var rAfter = new DailyRemittance { Id = 4, VehicleId = 1, RemittanceDate = endDate.AddDays(1), ExpectedAmount = 3000m, Status = DailyRemittanceStatus.FullyPaid };
        db.DailyRemittances.AddRange(rStart, rEnd, rBefore, rAfter);

        var p = new Payment { Id = 1, VehicleId = 1, Amount = 12000m, PaymentDate = startDate, Status = PaymentStatus.Confirmed };
        db.Payments.Add(p);

        db.PaymentAllocations.Add(new PaymentAllocation { Id = 1, DailyRemittanceId = 1, PaymentId = 1, AllocatedAmount = 3000m, Status = PaymentAllocationStatus.Active });
        db.PaymentAllocations.Add(new PaymentAllocation { Id = 2, DailyRemittanceId = 2, PaymentId = 1, AllocatedAmount = 3000m, Status = PaymentAllocationStatus.Active });
        db.PaymentAllocations.Add(new PaymentAllocation { Id = 3, DailyRemittanceId = 3, PaymentId = 1, AllocatedAmount = 3000m, Status = PaymentAllocationStatus.Active });
        db.PaymentAllocations.Add(new PaymentAllocation { Id = 4, DailyRemittanceId = 4, PaymentId = 1, AllocatedAmount = 3000m, Status = PaymentAllocationStatus.Active });

        await db.SaveChangesAsync();

        var pnl = await reportService.GetVehicleProfitLossAsync(1, startDate, endDate);

        // Must include StartDate (3000) and EndDate (3000) = 6000; Exclude before and after
        Assert.Equal(6000m, pnl.TotalAllocatedRemittances);
    }

    [Fact]
    public async Task VehiclePnlDoesNotIncludeOtherVehicleAllocations()
    {
        using var db = CreateInMemoryDbContext("pnl_cross_vehicle_isolation");
        var reportService = new ReportService(db);

        var v1 = new Vehicle { Id = 1, RegistrationNumber = "KDF 601A", Make = "Toyota", Model = "HiAce" };
        var v2 = new Vehicle { Id = 2, RegistrationNumber = "KDG 602B", Make = "Nissan", Model = "Caravan" };
        db.Vehicles.AddRange(v1, v2);

        var r1 = new DailyRemittance { Id = 1, VehicleId = 1, RemittanceDate = new DateTime(2026, 9, 20), ExpectedAmount = 5000m, Status = DailyRemittanceStatus.FullyPaid };
        var r2 = new DailyRemittance { Id = 2, VehicleId = 2, RemittanceDate = new DateTime(2026, 9, 20), ExpectedAmount = 8000m, Status = DailyRemittanceStatus.FullyPaid };
        db.DailyRemittances.AddRange(r1, r2);

        var p1 = new Payment { Id = 1, VehicleId = 1, Amount = 5000m, PaymentDate = new DateTime(2026, 9, 20), Status = PaymentStatus.Confirmed };
        var p2 = new Payment { Id = 2, VehicleId = 2, Amount = 8000m, PaymentDate = new DateTime(2026, 9, 20), Status = PaymentStatus.Confirmed };
        db.Payments.AddRange(p1, p2);

        db.PaymentAllocations.Add(new PaymentAllocation { Id = 1, DailyRemittanceId = 1, PaymentId = 1, AllocatedAmount = 5000m, Status = PaymentAllocationStatus.Active });
        db.PaymentAllocations.Add(new PaymentAllocation { Id = 2, DailyRemittanceId = 2, PaymentId = 2, AllocatedAmount = 8000m, Status = PaymentAllocationStatus.Active });

        db.Expenses.Add(new Expense { Id = 1, VehicleId = 1, ExpenseScope = ExpenseScope.Vehicle, Amount = 1200m, ExpenseDate = new DateTime(2026, 9, 20), Status = ExpenseStatus.Active });
        db.Expenses.Add(new Expense { Id = 2, VehicleId = 2, ExpenseScope = ExpenseScope.Vehicle, Amount = 2500m, ExpenseDate = new DateTime(2026, 9, 20), Status = ExpenseStatus.Active });

        await db.SaveChangesAsync();

        var v1Pnl = await reportService.GetVehicleProfitLossAsync(1, new DateTime(2026, 9, 1), new DateTime(2026, 9, 30));

        // Vehicle 1 must be strictly isolated
        Assert.Equal(5000m, v1Pnl.TotalAllocatedRemittances);
        Assert.Equal(1200m, v1Pnl.DirectExpenses);
        Assert.Equal(3800m, v1Pnl.NetOperatingResult);
    }
}
