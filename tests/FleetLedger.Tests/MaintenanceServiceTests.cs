using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class MaintenanceServiceTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        return new FleetLedgerDbContext(options);
    }

    [Fact]
    public async Task MaintenanceRecordCreatesLinkedExpenseWhenRequested()
    {
        using var db = CreateInMemoryDbContext("maint_expense_created");
        var audit = new AuditService(db);
        var service = new MaintenanceService(db, audit);

        var vehicle = new Vehicle { Id = 1, RegistrationNumber = "KDK 901A", CurrentMileage = 100000, Make = "Toyota", Model = "HiAce" };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var dto = new CreateMaintenanceDto(
            VehicleId: 1,
            ServiceDate: new DateTime(2026, 9, 20),
            MaintenanceType: MaintenanceType.BrakeService,
            Description: "Brake pads replacement",
            Mileage: 105000,
            Cost: 6500m,
            Garage: "Apex Auto Care",
            AlsoRecordExpense: true
        );

        var result = await service.CreateMaintenanceAsync(dto);

        Assert.NotNull(result.ExpenseId);
        var expense = await db.Expenses.FindAsync(result.ExpenseId.Value);
        Assert.NotNull(expense);
        Assert.Equal(6500m, expense.Amount);
        Assert.Equal(ExpenseCategory.Maintenance, expense.Category);
        Assert.Equal(ExpenseStatus.Active, expense.Status);
        Assert.Equal(1, expense.VehicleId);
    }

    [Fact]
    public async Task MaintenanceCostChangeUpdatesLinkedExpense()
    {
        using var db = CreateInMemoryDbContext("maint_cost_update");
        var audit = new AuditService(db);
        var service = new MaintenanceService(db, audit);

        var vehicle = new Vehicle { Id = 1, RegistrationNumber = "KDK 902B", CurrentMileage = 100000, Make = "Toyota", Model = "HiAce" };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var createDto = new CreateMaintenanceDto(
            VehicleId: 1,
            ServiceDate: new DateTime(2026, 9, 20),
            MaintenanceType: MaintenanceType.OilChange,
            Description: "Full synthetic oil service",
            Mileage: 105000,
            Cost: 5000m,
            Garage: "Shell Garage",
            AlsoRecordExpense: true
        );

        var created = await service.CreateMaintenanceAsync(createDto);

        // Edit cost to 6200
        var updateDto = new UpdateMaintenanceDto(
            Id: created.Id,
            ServiceDate: new DateTime(2026, 9, 20),
            MaintenanceType: MaintenanceType.OilChange,
            Description: "Full synthetic oil service",
            Mileage: 105000,
            Cost: 6200m,
            Garage: "Shell Garage",
            NextServiceDate: null,
            NextServiceMileage: null,
            Status: MaintenanceStatus.Completed,
            InvoiceNumber: "INV-998",
            TechnicianNotes: null,
            Notes: null,
            AlsoRecordExpense: true
        );

        var updated = await service.UpdateMaintenanceAsync(updateDto);

        Assert.Equal(6200m, updated.Cost);
        var expense = await db.Expenses.FindAsync(updated.ExpenseId!.Value);
        Assert.NotNull(expense);
        Assert.Equal(6200m, expense.Amount);
    }

    [Fact]
    public async Task DisablingExpenseOptionVoidsLinkedExpense()
    {
        using var db = CreateInMemoryDbContext("maint_disable_expense");
        var audit = new AuditService(db);
        var service = new MaintenanceService(db, audit);

        var vehicle = new Vehicle { Id = 1, RegistrationNumber = "KDK 903C", CurrentMileage = 100000, Make = "Toyota", Model = "HiAce" };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var createDto = new CreateMaintenanceDto(
            VehicleId: 1,
            ServiceDate: new DateTime(2026, 9, 20),
            MaintenanceType: MaintenanceType.Tyres,
            Description: "New front tyre",
            Mileage: 105000,
            Cost: 8500m,
            Garage: "Tyre Centre",
            AlsoRecordExpense: true
        );

        var created = await service.CreateMaintenanceAsync(createDto);
        var expenseId = created.ExpenseId!.Value;

        // Owner toggles AlsoRecordExpense to false
        var updateDto = new UpdateMaintenanceDto(
            Id: created.Id,
            ServiceDate: new DateTime(2026, 9, 20),
            MaintenanceType: MaintenanceType.Tyres,
            Description: "New front tyre",
            Mileage: 105000,
            Cost: 8500m,
            Garage: "Tyre Centre",
            NextServiceDate: null,
            NextServiceMileage: null,
            Status: MaintenanceStatus.Completed,
            InvoiceNumber: null,
            TechnicianNotes: null,
            Notes: null,
            AlsoRecordExpense: false
        );

        await service.UpdateMaintenanceAsync(updateDto);

        var expense = await db.Expenses.FindAsync(expenseId);
        Assert.NotNull(expense);
        // Invariant: Zero deletion, status is Voided with clear reason
        Assert.Equal(ExpenseStatus.Voided, expense.Status);
        Assert.Equal("Maintenance expense synchronization disabled", expense.VoidReason);
    }

    [Fact]
    public async Task MaintenanceAdvancesVehicleMileageWhenHigherAndWritesAuditLog()
    {
        using var db = CreateInMemoryDbContext("maint_mileage_advance");
        var audit = new AuditService(db);
        var service = new MaintenanceService(db, audit);

        var vehicle = new Vehicle { Id = 1, RegistrationNumber = "KDK 904D", CurrentMileage = 120000, Make = "Toyota", Model = "HiAce" };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var dto = new CreateMaintenanceDto(
            VehicleId: 1,
            ServiceDate: new DateTime(2026, 9, 21),
            MaintenanceType: MaintenanceType.EngineService,
            Description: "Major engine tune up",
            Mileage: 124500, // Higher than 120000
            Cost: 15000m,
            Garage: "Toyota Kenya",
            AlsoRecordExpense: false
        );

        await service.CreateMaintenanceAsync(dto);

        var updatedVehicle = await db.Vehicles.FindAsync(1);
        Assert.NotNull(updatedVehicle);
        Assert.Equal(124500, updatedVehicle.CurrentMileage);

        var auditLog = await db.AuditLogs.FirstOrDefaultAsync(l => l.Action == "MileageUpdated");
        Assert.NotNull(auditLog);
        Assert.Equal("120000", auditLog.PreviousValue);
        Assert.Equal("124500", auditLog.NewValue);
    }

    [Fact]
    public async Task MaintenanceNeverDecreasesVehicleMileage()
    {
        using var db = CreateInMemoryDbContext("maint_mileage_no_decrease");
        var audit = new AuditService(db);
        var service = new MaintenanceService(db, audit);

        var vehicle = new Vehicle { Id = 1, RegistrationNumber = "KDK 905E", CurrentMileage = 150000, Make = "Toyota", Model = "HiAce" };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var dto = new CreateMaintenanceDto(
            VehicleId: 1,
            ServiceDate: new DateTime(2026, 9, 1),
            MaintenanceType: MaintenanceType.OilChange,
            Description: "Historical oil change record",
            Mileage: 142000, // Lower than CurrentMileage of 150000
            Cost: 4500m,
            Garage: "Local Garage",
            AlsoRecordExpense: false
        );

        await service.CreateMaintenanceAsync(dto);

        var updatedVehicle = await db.Vehicles.FindAsync(1);
        Assert.NotNull(updatedVehicle);
        // Invariant: Odometer must never decrease
        Assert.Equal(150000, updatedVehicle.CurrentMileage);

        // No MileageUpdated audit log should be emitted
        var auditLog = await db.AuditLogs.FirstOrDefaultAsync(l => l.Action == "MileageUpdated");
        Assert.Null(auditLog);
    }

    [Fact]
    public async Task MaintenanceStatusTransitionsAreEnforced()
    {
        using var db = CreateInMemoryDbContext("maint_status_transitions");
        var audit = new AuditService(db);
        var service = new MaintenanceService(db, audit);

        var vehicle = new Vehicle { Id = 1, RegistrationNumber = "KDK 906F", CurrentMileage = 100000, Make = "Toyota", Model = "HiAce" };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var created = await service.CreateMaintenanceAsync(new CreateMaintenanceDto(
            VehicleId: 1,
            ServiceDate: DateTime.Today.AddDays(5),
            MaintenanceType: MaintenanceType.Suspension,
            Description: "Shock absorbers overhaul",
            Mileage: 100000,
            Cost: 12000m,
            Garage: "Garage",
            InitialStatus: MaintenanceStatus.Scheduled,
            AlsoRecordExpense: false
        ));

        // Scheduled -> InProgress: valid
        var res1 = await service.TransitionStatusAsync(created.Id, MaintenanceStatus.InProgress);
        Assert.True(res1);

        // InProgress -> Completed: valid
        var res2 = await service.TransitionStatusAsync(created.Id, MaintenanceStatus.Completed);
        Assert.True(res2);

        // Completed -> InProgress: invalid (terminal)
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.TransitionStatusAsync(created.Id, MaintenanceStatus.InProgress));
    }

    [Fact]
    public async Task CancellingMaintenanceSafelyVoidsLinkedExpense()
    {
        using var db = CreateInMemoryDbContext("maint_cancel_voids_expense");
        var audit = new AuditService(db);
        var service = new MaintenanceService(db, audit);

        var vehicle = new Vehicle { Id = 1, RegistrationNumber = "KDK 907G", CurrentMileage = 100000, Make = "Toyota", Model = "HiAce" };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var created = await service.CreateMaintenanceAsync(new CreateMaintenanceDto(
            VehicleId: 1,
            ServiceDate: DateTime.Today,
            MaintenanceType: MaintenanceType.Electrical,
            Description: "Alternator repair",
            Mileage: 100000,
            Cost: 7500m,
            Garage: "Garage",
            InitialStatus: MaintenanceStatus.Scheduled,
            AlsoRecordExpense: true
        ));

        var expenseId = created.ExpenseId!.Value;

        // Cancel
        var cancelled = await service.CancelMaintenanceAsync(created.Id, "Repair cancelled by workshop");
        Assert.True(cancelled);

        var expense = await db.Expenses.FindAsync(expenseId);
        Assert.NotNull(expense);
        Assert.Equal(ExpenseStatus.Voided, expense.Status);
        Assert.Equal("Repair cancelled by workshop", expense.VoidReason);
    }
}
