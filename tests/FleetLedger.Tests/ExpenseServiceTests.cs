using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Services;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class ExpenseServiceTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;

        return new FleetLedgerDbContext(options);
    }

    private static (ExpenseService expenseService, DailyRemittanceService remittanceService, PaymentAllocationService allocationService, AuditService auditService) CreateServices(FleetLedgerDbContext db)
    {
        var auditService = new AuditService(db);
        var assignmentService = new DriverAssignmentService(db, auditService);
        var allocationService = new PaymentAllocationService(db, auditService);
        var remittanceService = new DailyRemittanceService(db, assignmentService, auditService);
        var expenseService = new ExpenseService(db, auditService);
        return (expenseService, remittanceService, allocationService, auditService);
    }

    [Fact]
    public async Task VehicleExpenseRequiresValidVehicleId()
    {
        using var db = CreateInMemoryDbContext("expense_vehicle_required");
        var (expenseService, _, _, _) = CreateServices(db);

        // Missing VehicleId on Vehicle scope
        var dto = new CreateExpenseDto(
            Scope: ExpenseScope.Vehicle,
            VehicleId: null,
            Category: ExpenseCategory.Fuel,
            Amount: 2000m,
            ExpenseDate: DateTime.Today,
            Description: "Diesel refill"
        );

        var result = await expenseService.RecordExpenseAsync(dto);
        Assert.False(result.IsSuccess);
        Assert.Contains("vehicle must be selected", result.ErrorMessage);
    }

    [Fact]
    public async Task FleetGeneralExpenseEnforcesNullVehicleId()
    {
        using var db = CreateInMemoryDbContext("expense_fleet_null_vehicle");
        var (expenseService, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 100A", Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        // Providing VehicleId on FleetGeneral scope
        var dto = new CreateExpenseDto(
            Scope: ExpenseScope.FleetGeneral,
            VehicleId: vehicle.Id,
            Category: ExpenseCategory.AdminOverhead,
            Amount: 5000m,
            ExpenseDate: DateTime.Today,
            Description: "Office rent"
        );

        var result = await expenseService.RecordExpenseAsync(dto);
        Assert.False(result.IsSuccess);
        Assert.Contains("VehicleId must be null", result.ErrorMessage);
    }

    [Fact]
    public async Task VoidedExpenseExcludedFromTotals()
    {
        using var db = CreateInMemoryDbContext("expense_void_excluded");
        var (expenseService, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 101B", Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var today = DateTime.Today;

        // Record 2 active expenses: 3,000 and 2,000
        var e1 = await expenseService.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.Vehicle, vehicle.Id, ExpenseCategory.Fuel, 3000m, today, "Fuel 1"));
        var e2 = await expenseService.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.Vehicle, vehicle.Id, ExpenseCategory.Tyres, 2000m, today, "Tyre repair"));
        Assert.True(e1.IsSuccess && e2.IsSuccess);

        // Total should be 5,000
        var sumBefore = await expenseService.GetExpenseSummaryAsync(today, today, vehicle.Id);
        Assert.Equal(5000m, sumBefore.TotalExpenses);

        // Void e2
        var voidRes = await expenseService.VoidExpenseAsync(new VoidExpenseDto(e2.Value!.Id, "Duplicate entry made by mistake", "Owner"));
        Assert.True(voidRes.IsSuccess);

        // Total should now be 3,000 (voided expense excluded!)
        var sumAfter = await expenseService.GetExpenseSummaryAsync(today, today, vehicle.Id);
        Assert.Equal(3000m, sumAfter.TotalExpenses);
        Assert.Equal(3000m, sumAfter.VehicleExpenses);
    }

    [Fact]
    public async Task VoidedExpenseRemainsInAuditHistory()
    {
        using var db = CreateInMemoryDbContext("expense_void_audit");
        var (expenseService, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 102C", Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var created = await expenseService.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.Vehicle, vehicle.Id, ExpenseCategory.SpareParts, 4000m, today, "Alternator replacement"));

        await expenseService.VoidExpenseAsync(new VoidExpenseDto(created.Value!.Id, "Vendor canceled bill", "AdminUser"));

        // Record still in DB with full provenance
        var entity = await db.Expenses.FindAsync(created.Value.Id);
        Assert.NotNull(entity);
        Assert.Equal(ExpenseStatus.Voided, entity.Status);
        Assert.Equal("Vendor canceled bill", entity.VoidReason);
        Assert.Equal("AdminUser", entity.VoidedBy);
        Assert.NotNull(entity.VoidedAt);

        // Audit log exists
        var audit = await db.AuditLogs.FirstOrDefaultAsync(a => a.Entity == "Expense" && a.EntityId == created.Value.Id.ToString() && a.Action == "ExpenseVoided");
        Assert.NotNull(audit);
    }

    [Fact]
    public async Task CannotEditVoidedExpense()
    {
        using var db = CreateInMemoryDbContext("expense_edit_voided_blocked");
        var (expenseService, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 103D", Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var created = await expenseService.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.Vehicle, vehicle.Id, ExpenseCategory.Cleaning, 500m, today, "Car wash"));
        await expenseService.VoidExpenseAsync(new VoidExpenseDto(created.Value!.Id, "Incorrect charge", "Owner"));

        // Attempt to edit voided expense
        var editRes = await expenseService.UpdateExpenseAsync(new UpdateExpenseDto(created.Value.Id, 600m, ExpenseCategory.Cleaning, "Car wash corrected", "Cash", null, null, null, null));

        Assert.False(editRes.IsSuccess);
        Assert.Contains("Cannot edit a voided expense", editRes.ErrorMessage);
    }

    [Fact]
    public async Task OptInMaintenanceRecordCreatedWhenChecked()
    {
        using var db = CreateInMemoryDbContext("expense_optin_maintenance");
        var (expenseService, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 104E", Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var today = DateTime.Today;

        // Check AlsoCreateMaintenanceRecord
        var dto = new CreateExpenseDto(
            Scope: ExpenseScope.Vehicle,
            VehicleId: vehicle.Id,
            Category: ExpenseCategory.Maintenance,
            Amount: 12000m,
            ExpenseDate: today,
            Description: "Full brake pad replacement and disc skimming",
            AlsoCreateMaintenanceRecord: true,
            MaintenanceType: MaintenanceType.BrakeService,
            Garage: "AutoTech Garage Nairobi",
            OdometerReading: 125400
        );

        var result = await expenseService.RecordExpenseAsync(dto);
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value!.MaintenanceRecordId);

        // Verify MaintenanceRecord in DB
        var maintRecord = await db.MaintenanceRecords.FindAsync(result.Value.MaintenanceRecordId.Value);
        Assert.NotNull(maintRecord);
        Assert.Equal(vehicle.Id, maintRecord.VehicleId);
        Assert.Equal(12000m, maintRecord.Cost);
        Assert.Equal(125400, maintRecord.Mileage);
        Assert.Equal(MaintenanceType.BrakeService, maintRecord.MaintenanceType);
        Assert.Equal("AutoTech Garage Nairobi", maintRecord.Garage);
    }

    [Fact]
    public async Task VehicleExpenseAffectsVehicleResult()
    {
        using var db = CreateInMemoryDbContext("expense_vehicle_result");
        var (expenseService, remittanceService, allocationService, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 105F", ExpectedDailyRemittance = 5000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver John", NationalId = "77112233", PhoneNumber = "0777112233", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);

        // Remittance received: 5,000
        var payment = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 5000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(payment.Id);

        // Vehicle expense: 1,500
        await expenseService.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.Vehicle, vehicle.Id, ExpenseCategory.Fuel, 1500m, today, "Diesel"));

        // Net Operating Result: 5,000 - 1,500 = 3,500
        var pos = await remittanceService.GetVehicleFinancialPositionAsync(vehicle.Id, today, today);
        Assert.Equal(5000m, pos.TotalAllocatedRemittance);
        Assert.Equal(1500m, pos.TotalVehicleExpenses);
        Assert.Equal(3500m, pos.VehicleNetOperatingResult);
    }

    [Fact]
    public async Task FleetGeneralExpenseDoesNotAffectIndividualVehicleResult()
    {
        using var db = CreateInMemoryDbContext("expense_fleet_isolation");
        var (expenseService, remittanceService, allocationService, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 106G", ExpectedDailyRemittance = 4000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver Peter", NationalId = "88223344", PhoneNumber = "0788223344", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);

        var payment = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 4000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(payment.Id);

        // Record Fleet-General expense: 10,000 (e.g. Sacco monthly fee)
        await expenseService.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.FleetGeneral, null, ExpenseCategory.SaccoFee, 10000m, today, "Fleet Sacco Registration"));

        // Individual vehicle result should NOT be affected by fleet general expense!
        var vPos = await remittanceService.GetVehicleFinancialPositionAsync(vehicle.Id, today, today);
        Assert.Equal(4000m, vPos.TotalAllocatedRemittance);
        Assert.Equal(0m, vPos.TotalVehicleExpenses);
        Assert.Equal(4000m, vPos.VehicleNetOperatingResult);
    }

    [Fact]
    public async Task FleetGeneralExpenseAffectsFleetResult()
    {
        using var db = CreateInMemoryDbContext("expense_fleet_result");
        var (expenseService, remittanceService, allocationService, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 107H", ExpectedDailyRemittance = 4000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver Mark", NationalId = "99334455", PhoneNumber = "0799334455", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);

        var payment = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 4000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(payment.Id);

        // Vehicle expense: 1,000
        await expenseService.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.Vehicle, vehicle.Id, ExpenseCategory.Fuel, 1000m, today, "Fuel"));

        // Fleet general expense: 2,000
        await expenseService.RecordExpenseAsync(new CreateExpenseDto(ExpenseScope.FleetGeneral, null, ExpenseCategory.AdminOverhead, 2000m, today, "Software fee"));

        // Fleet Net Operating Result: 4,000 - 1,000 (vehicle) - 2,000 (fleet) = 1,000
        var fleetPos = await remittanceService.GetFleetFinancialPositionAsync(today, today);
        Assert.Equal(4000m, fleetPos.TotalAllocatedRemittance);
        Assert.Equal(1000m, fleetPos.TotalVehicleExpenses);
        Assert.Equal(2000m, fleetPos.TotalFleetGeneralExpenses);
        Assert.Equal(1000m, fleetPos.FleetNetOperatingResult);
    }
}
