using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;
using FleetLedger.Web.Controllers.Api;
using FleetLedger.Web.Security;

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

    private static (Vehicle Vehicle, Driver Driver, DailyRemittance Remittance, DailyRemittanceDriverShift Shift) SeedActiveVehicleAndShift(
        FleetLedgerDbContext db,
        DateOnly date,
        decimal target = 10000m)
    {
        var vehicle = new Vehicle
        {
            RegistrationNumber = "KDM 441B",
            Make = "Toyota",
            Model = "HiAce",
            Status = VehicleStatus.Active,
            CurrentMileage = 120000,
            CurrentOdometerKm = 120000,
            ExpectedDailyRemittance = target,
            ExpectedWeeklyRemittance = target * 6m
        };
        var driver = new Driver
        {
            FullName = "Peter Kamau",
            NationalId = "29001122",
            PhoneNumber = "0712345678",
            EmploymentStartDate = date.ToDateTime(TimeOnly.MinValue),
            DriverType = DriverType.PSV,
            Status = DriverStatus.Active
        };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        db.SaveChanges();

        var assignment = new DriverVehicleAssignment
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            ShiftType = ShiftType.FullDay,
            Status = AssignmentStatus.Active,
            DailyTarget = target,
            StartDate = date.ToDateTime(TimeOnly.MinValue)
        };
        db.DriverVehicleAssignments.Add(assignment);

        var remittance = new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = date.ToDateTime(TimeOnly.MinValue),
            ExpectedAmount = target,
            OriginalTarget = target,
            ActualRemittedAmount = 0m,
            Status = DailyRemittanceStatus.Pending
        };
        db.DailyRemittances.Add(remittance);
        db.SaveChanges();

        var shift = new DailyRemittanceDriverShift
        {
            DailyRemittanceId = remittance.Id,
            DriverId = driver.Id,
            ShiftType = ShiftType.FullDay,
            ScheduleStatus = ScheduleStatus.Scheduled,
            IndicativeTarget = target,
            HolidayWorkOutcome = HolidayWorkOutcome.NotApplicable
        };
        db.DailyRemittanceDriverShifts.Add(shift);
        db.SaveChanges();

        return (vehicle, driver, remittance, shift);
    }

    [Fact]
    public async Task FullShiftExempt_InProgress_CreatesDowntime_PostsGL5020_GroundsVehicleAndExemptsShiftWithoutArrears()
    {
        using var db = CreateInMemoryDbContext(nameof(FullShiftExempt_InProgress_CreatesDowntime_PostsGL5020_GroundsVehicleAndExemptsShiftWithoutArrears));
        var d1 = new DateOnly(2026, 9, 14);
        var d2 = new DateOnly(2026, 9, 15);
        var (vehicle, _, remDay1, shiftDay1) = SeedActiveVehicleAndShift(db, d1, 10000m);

        var audit = new AuditService(db);
        var service = new MaintenanceService(db, audit);

        var created = await service.CreateMaintenanceAsync(new CreateMaintenanceDto(
            VehicleId: vehicle.Id,
            ServiceDate: d1.ToDateTime(TimeOnly.MinValue),
            MaintenanceType: MaintenanceType.EngineService,
            Description: "Clutch plate overhaul",
            Mileage: 120850,
            Cost: 14500m,
            Garage: "Thika Road Motors",
            InitialStatus: MaintenanceStatus.InProgress,
            AlsoRecordExpense: true,
            ShiftImpactMode: ShiftImpactMode.FullShiftExempt,
            ImpactStartDate: d1.ToDateTime(TimeOnly.MinValue),
            ImpactEndDate: d2.ToDateTime(TimeOnly.MinValue)));

        Assert.Equal(ShiftImpactMode.FullShiftExempt, created.ShiftImpactMode);
        Assert.NotNull(created.ExpenseId);
        Assert.NotNull(created.LinkedDowntimeId);

        var refreshedVehicle = await db.Vehicles.FindAsync(vehicle.Id);
        Assert.Equal(VehicleStatus.UnderMaintenance, refreshedVehicle!.Status);
        Assert.Equal(120850, refreshedVehicle.CurrentMileage);

        var downtime = await db.VehicleDowntimes.FindAsync(created.LinkedDowntimeId!.Value);
        Assert.NotNull(downtime);
        Assert.Equal(created.Id, downtime!.MaintenanceRecordId);
        Assert.False(downtime.IsPartialDay);
        Assert.Equal("Active", downtime.Status);

        var expense = await db.Expenses.FindAsync(created.ExpenseId!.Value);
        Assert.NotNull(expense);
        Assert.Equal(14500m, expense!.Amount);
        Assert.Equal(ExpenseStatus.Active, expense.Status);

        var glLine = await db.JournalEntryLines
            .Include(l => l.JournalEntry)
            .Include(l => l.Account)
            .FirstOrDefaultAsync(l => l.JournalEntry.SourceType == AccountingSourceType.Expense
                && l.JournalEntry.SourceRecordId == expense.Id.ToString()
                && l.Account.Code == AccountingCodes.RepairsAndMaintenance);
        Assert.NotNull(glLine);
        Assert.Equal(14500m, glLine!.DebitAmount);

        var reloadedRem1 = await db.DailyRemittances.FindAsync(remDay1.Id);
        Assert.Equal(0m, reloadedRem1!.ExpectedAmount);
        Assert.Equal(DailyRemittanceStatus.Exempted, reloadedRem1.Status);
        Assert.Equal(0m, reloadedRem1.GetAuthoritativeBalance());

        var reloadedShift1 = await db.DailyRemittanceDriverShifts.FindAsync(shiftDay1.Id);
        Assert.Equal(ScheduleStatus.VehicleOffRoad, reloadedShift1!.ScheduleStatus);
        Assert.Equal(0m, reloadedShift1.IndicativeTarget);

        var remDay2 = await db.DailyRemittances
            .Include(r => r.DriverShifts)
            .FirstOrDefaultAsync(r => r.VehicleId == vehicle.Id && r.RemittanceDate.Date == d2.ToDateTime(TimeOnly.MinValue));
        Assert.NotNull(remDay2);
        Assert.Equal(0m, remDay2!.ExpectedAmount);
        Assert.Equal(DailyRemittanceStatus.Exempted, remDay2.Status);
        Assert.Equal(0m, remDay2.GetAuthoritativeBalance());
        Assert.Contains(remDay2.DriverShifts, s => s.ScheduleStatus == ScheduleStatus.VehicleOffRoad);

        var auditEntry = await db.AuditLogs
            .OrderByDescending(a => a.Id)
            .FirstOrDefaultAsync(a => a.Action == "MaintenanceLogged" && a.EntityId == created.Id.ToString());
        Assert.NotNull(auditEntry);
        Assert.Contains("FullShiftExempt", auditEntry!.NewValue);
        Assert.Contains(created.LinkedDowntimeId.Value.ToString(), auditEntry.NewValue);
    }

    [Fact]
    public async Task PartialShiftReducedTarget_CreatesPartialDayDowntime_AdjustsTargetAndMarksPartialShift()
    {
        using var db = CreateInMemoryDbContext(nameof(PartialShiftReducedTarget_CreatesPartialDayDowntime_AdjustsTargetAndMarksPartialShift));
        var d1 = new DateOnly(2026, 9, 16);
        var (vehicle, _, remDay1, shiftDay1) = SeedActiveVehicleAndShift(db, d1, 12000m);

        var audit = new AuditService(db);
        var service = new MaintenanceService(db, audit);

        var created = await service.CreateMaintenanceAsync(new CreateMaintenanceDto(
            VehicleId: vehicle.Id,
            ServiceDate: d1.ToDateTime(TimeOnly.MinValue),
            MaintenanceType: MaintenanceType.Tyres,
            Description: "Morning tyre swap",
            Mileage: 120500,
            Cost: 4800m,
            Garage: "Express Tyre Hub",
            InitialStatus: MaintenanceStatus.InProgress,
            AlsoRecordExpense: true,
            ShiftImpactMode: ShiftImpactMode.PartialShiftReducedTarget,
            ImpactStartDate: d1.ToDateTime(TimeOnly.MinValue),
            ImpactEndDate: d1.ToDateTime(TimeOnly.MinValue),
            AdjustedExpectedAmount: 5000m));

        var downtime = await db.VehicleDowntimes.FindAsync(created.LinkedDowntimeId!.Value);
        Assert.NotNull(downtime);
        Assert.True(downtime!.IsPartialDay);
        Assert.Equal("Active", downtime.Status);

        var reloadedRem = await db.DailyRemittances.FindAsync(remDay1.Id);
        Assert.Equal(5000m, reloadedRem!.ExpectedAmount);
        Assert.Equal(5000m, reloadedRem.GetEffectiveTarget());

        reloadedRem.CachedAllocatedAmount = 5000m;
        Assert.Equal(0m, reloadedRem.GetAuthoritativeBalance());

        var reloadedShift = await db.DailyRemittanceDriverShifts.FindAsync(shiftDay1.Id);
        Assert.Equal(ScheduleStatus.PartialShift, reloadedShift!.ScheduleStatus);
        Assert.Equal(5000m, reloadedShift.IndicativeTarget);
    }

    [Fact]
    public async Task CompletingMaintenance_ResolvesDowntime_RestoresActiveVehicle_AndPreservesExemptions()
    {
        using var db = CreateInMemoryDbContext(nameof(CompletingMaintenance_ResolvesDowntime_RestoresActiveVehicle_AndPreservesExemptions));
        var d1 = new DateOnly(2026, 9, 17);
        var (vehicle, _, remDay1, shiftDay1) = SeedActiveVehicleAndShift(db, d1, 10000m);

        var audit = new AuditService(db);
        var service = new MaintenanceService(db, audit);

        var created = await service.CreateMaintenanceAsync(new CreateMaintenanceDto(
            VehicleId: vehicle.Id,
            ServiceDate: d1.ToDateTime(TimeOnly.MinValue),
            MaintenanceType: MaintenanceType.BrakeService,
            Description: "Full caliper rebuild",
            Mileage: 120900,
            Cost: 8200m,
            Garage: "Westlands Garage",
            InitialStatus: MaintenanceStatus.InProgress,
            AlsoRecordExpense: true,
            ShiftImpactMode: ShiftImpactMode.FullShiftExempt,
            ImpactStartDate: d1.ToDateTime(TimeOnly.MinValue),
            ImpactEndDate: d1.ToDateTime(TimeOnly.MinValue)));

        Assert.Equal(VehicleStatus.UnderMaintenance, (await db.Vehicles.FindAsync(vehicle.Id))!.Status);

        var transitioned = await service.TransitionStatusAsync(created.Id, MaintenanceStatus.Completed, "Road-tested and cleared");
        Assert.True(transitioned);

        Assert.Equal(VehicleStatus.Active, (await db.Vehicles.FindAsync(vehicle.Id))!.Status);

        var downtime = await db.VehicleDowntimes.FindAsync(created.LinkedDowntimeId!.Value);
        Assert.NotNull(downtime);
        Assert.Equal("Resolved", downtime!.Status);

        // Historical exemption for the grounded shift date remains preserved
        var reloadedRem = await db.DailyRemittances.FindAsync(remDay1.Id);
        Assert.Equal(0m, reloadedRem!.ExpectedAmount);
        Assert.Equal(DailyRemittanceStatus.Exempted, reloadedRem.Status);
        var reloadedShift = await db.DailyRemittanceDriverShifts.FindAsync(shiftDay1.Id);
        Assert.Equal(ScheduleStatus.VehicleOffRoad, reloadedShift!.ScheduleStatus);

        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "MaintenanceStatusTransition" && a.EntityId == created.Id.ToString()));
    }

    [Fact]
    public async Task CancellingOrClearingShiftImpact_VoidsExpense_CleansDowntime_AndRestoresOriginalTargets()
    {
        using var db = CreateInMemoryDbContext(nameof(CancellingOrClearingShiftImpact_VoidsExpense_CleansDowntime_AndRestoresOriginalTargets));
        var d1 = new DateOnly(2026, 9, 18);
        var (vehicle, _, remDay1, shiftDay1) = SeedActiveVehicleAndShift(db, d1, 11000m);

        var audit = new AuditService(db);
        var service = new MaintenanceService(db, audit);

        // 1. Log FullShiftExempt InProgress -> update to NoShiftImpact
        var created = await service.CreateMaintenanceAsync(new CreateMaintenanceDto(
            VehicleId: vehicle.Id,
            ServiceDate: d1.ToDateTime(TimeOnly.MinValue),
            MaintenanceType: MaintenanceType.Electrical,
            Description: "Alternator check",
            Mileage: 121000,
            Cost: 5500m,
            Garage: "Auto Spark",
            InitialStatus: MaintenanceStatus.InProgress,
            AlsoRecordExpense: true,
            ShiftImpactMode: ShiftImpactMode.FullShiftExempt,
            ImpactStartDate: d1.ToDateTime(TimeOnly.MinValue),
            ImpactEndDate: d1.ToDateTime(TimeOnly.MinValue)));

        int firstDowntimeId = created.LinkedDowntimeId!.Value;
        Assert.Equal(0m, (await db.DailyRemittances.FindAsync(remDay1.Id))!.ExpectedAmount);

        var updated = await service.UpdateMaintenanceAsync(new UpdateMaintenanceDto(
            Id: created.Id,
            ServiceDate: d1.ToDateTime(TimeOnly.MinValue),
            MaintenanceType: MaintenanceType.Electrical,
            Description: "Quick alternator fuse fix",
            Mileage: 121000,
            Cost: 5500m,
            Garage: "Auto Spark",
            NextServiceDate: null,
            NextServiceMileage: null,
            Status: MaintenanceStatus.InProgress,
            InvoiceNumber: null,
            TechnicianNotes: null,
            Notes: null,
            AlsoRecordExpense: true,
            ShiftImpactMode: ShiftImpactMode.NoShiftImpact));

        Assert.Null(updated.LinkedDowntimeId);
        var resolvedDt = await db.VehicleDowntimes.FindAsync(firstDowntimeId);
        Assert.NotNull(resolvedDt);
        Assert.Equal("Resolved", resolvedDt!.Status);
        Assert.Equal(VehicleStatus.Active, (await db.Vehicles.FindAsync(vehicle.Id))!.Status);
        Assert.Equal(11000m, (await db.DailyRemittances.FindAsync(remDay1.Id))!.ExpectedAmount);
        Assert.Equal(ScheduleStatus.Scheduled, (await db.DailyRemittanceDriverShifts.FindAsync(shiftDay1.Id))!.ScheduleStatus);

        // 2. Log second FullShiftExempt InProgress -> Transition to Cancelled
        var second = await service.CreateMaintenanceAsync(new CreateMaintenanceDto(
            VehicleId: vehicle.Id,
            ServiceDate: d1.ToDateTime(TimeOnly.MinValue),
            MaintenanceType: MaintenanceType.Suspension,
            Description: "Leaf spring replacement",
            Mileage: 121100,
            Cost: 9000m,
            Garage: "Spring Works",
            InitialStatus: MaintenanceStatus.InProgress,
            AlsoRecordExpense: true,
            ShiftImpactMode: ShiftImpactMode.FullShiftExempt,
            ImpactStartDate: d1.ToDateTime(TimeOnly.MinValue),
            ImpactEndDate: d1.ToDateTime(TimeOnly.MinValue)));

        int secondExpenseId = second.ExpenseId!.Value;
        int secondDowntimeId = second.LinkedDowntimeId!.Value;
        Assert.Equal(VehicleStatus.UnderMaintenance, (await db.Vehicles.FindAsync(vehicle.Id))!.Status);

        bool cancelled = await service.TransitionStatusAsync(second.Id, MaintenanceStatus.Cancelled, "Workshop closed");
        Assert.True(cancelled);

        var expense = await db.Expenses.FindAsync(secondExpenseId);
        Assert.Equal(ExpenseStatus.Voided, expense!.Status);
        var cancelledDt = await db.VehicleDowntimes.FindAsync(secondDowntimeId);
        Assert.NotNull(cancelledDt);
        Assert.Equal("Cancelled", cancelledDt!.Status);
        Assert.Equal(VehicleStatus.Active, (await db.Vehicles.FindAsync(vehicle.Id))!.Status);
        Assert.Equal(11000m, (await db.DailyRemittances.FindAsync(remDay1.Id))!.ExpectedAmount);
        Assert.Equal(ScheduleStatus.Scheduled, (await db.DailyRemittanceDriverShifts.FindAsync(shiftDay1.Id))!.ScheduleStatus);
    }

    [Fact]
    public async Task ClosedAccountingPeriod_RejectsCreateUpdateAndTransition_Returning409Conflict()
    {
        using var db = CreateInMemoryDbContext(nameof(ClosedAccountingPeriod_RejectsCreateUpdateAndTransition_Returning409Conflict));
        var dOpen = new DateOnly(2026, 9, 25);
        var dClosed = new DateOnly(2026, 10, 12);

        db.AccountingPeriods.Add(new AccountingPeriod
        {
            PeriodCode = "2026-10",
            Name = "October 2026",
            StartDate = new DateTime(2026, 10, 1),
            EndDate = new DateTime(2026, 10, 31),
            Status = AccountingPeriodStatus.Closed,
            ClosedAt = DateTime.UtcNow,
            ClosedBy = "Owner"
        });

        var vehicle = new Vehicle { RegistrationNumber = "KDN 880C", Make = "Isuzu", Model = "NMR", Status = VehicleStatus.Active, CurrentMileage = 50000 };
        db.Vehicles.Add(vehicle);
        db.SaveChanges();

        var existingInClosed = new MaintenanceRecord
        {
            VehicleId = vehicle.Id,
            ServiceDate = dClosed.ToDateTime(TimeOnly.MinValue),
            MaintenanceType = MaintenanceType.OilChange,
            Description = "Historical Oct service",
            Mileage = 49000,
            Cost = 3500m,
            Status = MaintenanceStatus.Scheduled,
            ShiftImpactMode = ShiftImpactMode.NoShiftImpact
        };
        db.MaintenanceRecords.Add(existingInClosed);
        db.SaveChanges();

        var audit = new AuditService(db);
        var service = new MaintenanceService(db, audit);
        var controller = new MaintenanceController(service);

        var createRes = await controller.Create(new CreateMaintenanceDto(
            VehicleId: vehicle.Id,
            ServiceDate: dOpen.ToDateTime(TimeOnly.MinValue),
            MaintenanceType: MaintenanceType.BrakeService,
            Description: "Bridge into closed period",
            Mileage: 50200,
            Cost: 4000m,
            Garage: "City Auto",
            InitialStatus: MaintenanceStatus.InProgress,
            AlsoRecordExpense: true,
            ShiftImpactMode: ShiftImpactMode.FullShiftExempt,
            ImpactStartDate: dClosed.ToDateTime(TimeOnly.MinValue),
            ImpactEndDate: dClosed.ToDateTime(TimeOnly.MinValue)));
        var createConflict = Assert.IsType<ConflictObjectResult>(createRes);
        Assert.Equal(409, createConflict.StatusCode);

        var updateRes = await controller.Update(existingInClosed.Id, new UpdateMaintenanceDto(
            Id: existingInClosed.Id,
            ServiceDate: dClosed.ToDateTime(TimeOnly.MinValue),
            MaintenanceType: MaintenanceType.OilChange,
            Description: "Attempt closed period edit",
            Mileage: 49100,
            Cost: 3900m,
            Garage: "City Auto",
            NextServiceDate: null,
            NextServiceMileage: null,
            Status: MaintenanceStatus.Completed,
            InvoiceNumber: null,
            TechnicianNotes: null,
            Notes: null));
        var updateConflict = Assert.IsType<ConflictObjectResult>(updateRes);
        Assert.Equal(409, updateConflict.StatusCode);

        var transitionRes = await controller.TransitionStatus(
            existingInClosed.Id,
            new TransitionMaintenanceStatusDto(MaintenanceStatus.InProgress));
        var transitionConflict = Assert.IsType<ConflictObjectResult>(transitionRes);
        Assert.Equal(409, transitionConflict.StatusCode);
    }

    [Fact]
    public async Task MaintenanceController_EnforcesPermissions_BlocksUnauthorizedRolesWith403()
    {
        using var db = CreateInMemoryDbContext(nameof(MaintenanceController_EnforcesPermissions_BlocksUnauthorizedRolesWith403));
        var audit = new AuditService(db);

        var controllerAttr = typeof(MaintenanceController).GetCustomAttribute<RequirePermissionAttribute>();
        Assert.NotNull(controllerAttr);

        foreach (string actionName in new[] { nameof(MaintenanceController.Create), nameof(MaintenanceController.Update), nameof(MaintenanceController.TransitionStatus) })
        {
            var actionAttr = typeof(MaintenanceController).GetMethod(actionName)!.GetCustomAttribute<RequirePermissionAttribute>();
            Assert.NotNull(actionAttr);
        }

        // OperationsOfficer has financial.maintenance_view (allowed GET) but lacks financial.maintenance (403 write)
        var opsViewCtx = BuildAuthFilterContext(audit, "ops.user", "OperationsOfficer", "GET", "/api/maintenance");
        await controllerAttr!.OnAuthorizationAsync(opsViewCtx);
        Assert.Null(opsViewCtx.Result);

        var editFilter = new RequirePermissionAttribute("financial.maintenance");
        var opsEditCtx = BuildAuthFilterContext(audit, "ops.user", "OperationsOfficer", "POST", "/api/maintenance");
        await editFilter.OnAuthorizationAsync(opsEditCtx);
        var opsEditResult = Assert.IsType<ObjectResult>(opsEditCtx.Result);
        Assert.Equal(403, opsEditResult.StatusCode);

        // Unknown / unprivileged role is blocked (403) on both view and edit
        var guestViewCtx = BuildAuthFilterContext(audit, "guest.user", "Unassigned", "GET", "/api/maintenance");
        await controllerAttr.OnAuthorizationAsync(guestViewCtx);
        var guestViewResult = Assert.IsType<ObjectResult>(guestViewCtx.Result);
        Assert.Equal(403, guestViewResult.StatusCode);

        // Auditor & Viewer have financial.maintenance_view (allowed read) but NOT financial.maintenance (403 write)
        var auditorViewCtx = BuildAuthFilterContext(audit, "auditor.user", "Auditor", "GET", "/api/maintenance");
        await controllerAttr.OnAuthorizationAsync(auditorViewCtx);
        Assert.Null(auditorViewCtx.Result);

        var auditorEditCtx = BuildAuthFilterContext(audit, "auditor.user", "Auditor", "PUT", "/api/maintenance/1");
        await editFilter.OnAuthorizationAsync(auditorEditCtx);
        var auditorEditResult = Assert.IsType<ObjectResult>(auditorEditCtx.Result);
        Assert.Equal(403, auditorEditResult.StatusCode);

        var viewerEditCtx = BuildAuthFilterContext(audit, "viewer.user", "Viewer", "PUT", "/api/maintenance/1");
        await editFilter.OnAuthorizationAsync(viewerEditCtx);
        var viewerEditResult = Assert.IsType<ObjectResult>(viewerEditCtx.Result);
        Assert.Equal(403, viewerEditResult.StatusCode);

        // Owner has full access
        var ownerEditCtx = BuildAuthFilterContext(audit, "owner.user", "Owner", "POST", "/api/maintenance/1/status");
        await editFilter.OnAuthorizationAsync(ownerEditCtx);
        Assert.Null(ownerEditCtx.Result);
    }

    [Fact]
    public async Task UnifiedFeed_CombinesMaintenanceAndStandaloneDowntimes_WithoutDuplicates_AndFiltersCleanly()
    {
        using var db = CreateInMemoryDbContext(nameof(UnifiedFeed_CombinesMaintenanceAndStandaloneDowntimes_WithoutDuplicates_AndFiltersCleanly));
        var d1 = DateOnly.FromDateTime(DateTime.UtcNow.Date);
        var (vehicle, _, _, _) = SeedActiveVehicleAndShift(db, d1, 10000m);

        var vehicle2 = new Vehicle
        {
            RegistrationNumber = "KDP 909Z",
            Make = "Isuzu",
            Model = "NQR",
            Status = VehicleStatus.Active,
            CurrentMileage = 60000,
            CurrentOdometerKm = 60000,
            ExpectedDailyRemittance = 14000m,
            ExpectedWeeklyRemittance = 84000m
        };
        db.Vehicles.Add(vehicle2);
        await db.SaveChangesAsync();

        var audit = new AuditService(db);
        var service = new MaintenanceService(db, audit);

        // 1. Maintenance with FullShiftExempt (creates linked VehicleDowntime - must NOT duplicate in unified feed)
        var mGrounded = await service.CreateMaintenanceAsync(new CreateMaintenanceDto(
            VehicleId: vehicle.Id,
            ServiceDate: d1.ToDateTime(TimeOnly.MinValue),
            MaintenanceType: MaintenanceType.BrakeService,
            Description: "Master cylinder repair",
            Mileage: 120500,
            Cost: 7500m,
            Garage: "Westlands Auto",
            InitialStatus: MaintenanceStatus.InProgress,
            AlsoRecordExpense: true,
            ShiftImpactMode: ShiftImpactMode.FullShiftExempt,
            ImpactStartDate: d1.ToDateTime(TimeOnly.MinValue),
            ImpactEndDate: d1.ToDateTime(TimeOnly.MinValue)));

        // 2. Maintenance with NoShiftImpact
        var mQuick = await service.CreateMaintenanceAsync(new CreateMaintenanceDto(
            VehicleId: vehicle2.Id,
            ServiceDate: d1.AddDays(-1).ToDateTime(TimeOnly.MinValue),
            MaintenanceType: MaintenanceType.OilChange,
            Description: "Routine oil change",
            Mileage: 60100,
            Cost: 3200m,
            Garage: "QuickLube",
            InitialStatus: MaintenanceStatus.Completed,
            AlsoRecordExpense: true,
            ShiftImpactMode: ShiftImpactMode.NoShiftImpact));

        // 3. Standalone Downtime (Impound -> Suspends vehicle)
        var dtImpound = await service.CreateDowntimeAsync(new CreateDowntimeDto(
            VehicleId: vehicle2.Id,
            DowntimeType: "Impound",
            Reason: "County compliance hold",
            StartDate: d1.ToDateTime(TimeOnly.MinValue),
            EndDate: d1.ToDateTime(TimeOnly.MinValue),
            ShiftImpactMode: ShiftImpactMode.FullShiftExempt));

        Assert.Equal("Downtime", dtImpound.RecordType);
        Assert.Equal(VehicleStatus.Suspended, (await db.Vehicles.FindAsync(vehicle2.Id))!.Status);

        var all = await service.GetUnifiedFeedAsync();
        Assert.Equal(3, all.Count); // Linked downtime for mGrounded does not duplicate

        var maintOnly = await service.GetUnifiedFeedAsync(category: "maintenance");
        Assert.Equal(2, maintOnly.Count);
        Assert.All(maintOnly, x => Assert.Equal("Maintenance", x.RecordType));

        var downtimeTab = await service.GetUnifiedFeedAsync(category: "downtime");
        Assert.Equal(2, downtimeTab.Count); // Both standalone Downtime AND mGrounded (with LinkedDowntimeId)
        Assert.Contains(downtimeTab, x => x.Id == mGrounded.Id && x.LinkedDowntimeId == mGrounded.LinkedDowntimeId);
        Assert.Contains(downtimeTab, x => x.Id == dtImpound.Id && x.RecordType == "Downtime");

        var activeGroundings = await service.GetUnifiedFeedAsync(category: "active-groundings");
        Assert.Equal(2, activeGroundings.Count);
        Assert.All(activeGroundings, x => Assert.True(x.IsActiveGrounding));

        var searchHits = await service.GetUnifiedFeedAsync(search: "compliance");
        Assert.Single(searchHits);
        Assert.Equal(dtImpound.Id, searchHits[0].Id);

        // Resolving Impound downtime restores vehicle2 from Suspended -> Active
        bool resolved = await service.TransitionDowntimeStatusAsync(dtImpound.Id, "Resolved", "Cleared compliance hold");
        Assert.True(resolved);
        Assert.Equal(VehicleStatus.Active, (await db.Vehicles.FindAsync(vehicle2.Id))!.Status);
    }

    [Fact]
    public async Task StandaloneDowntime_OptionalCostUpgrade_ConvertsInPlaceWithoutDuplicate_AndCancelsCleanly()
    {
        using var db = CreateInMemoryDbContext(nameof(StandaloneDowntime_OptionalCostUpgrade_ConvertsInPlaceWithoutDuplicate_AndCancelsCleanly));
        var d1 = DateOnly.FromDateTime(DateTime.UtcNow.Date);
        var (vehicle, _, remDay1, shiftDay1) = SeedActiveVehicleAndShift(db, d1, 10000m);

        var audit = new AuditService(db);
        var service = new MaintenanceService(db, audit);

        // 1. Create standalone Breakdown downtime
        var dt = await service.CreateDowntimeAsync(new CreateDowntimeDto(
            VehicleId: vehicle.Id,
            DowntimeType: "Breakdown",
            Reason: "Starter motor failed on stage",
            StartDate: d1.ToDateTime(TimeOnly.MinValue),
            EndDate: d1.ToDateTime(TimeOnly.MinValue),
            ShiftImpactMode: ShiftImpactMode.FullShiftExempt));

        Assert.Equal("Downtime", dt.RecordType);
        Assert.Equal(VehicleStatus.UnderMaintenance, (await db.Vehicles.FindAsync(vehicle.Id))!.Status);
        Assert.Equal(0m, (await db.DailyRemittances.FindAsync(remDay1.Id))!.ExpectedAmount);
        Assert.Equal(ScheduleStatus.VehicleOffRoad, (await db.DailyRemittanceDriverShifts.FindAsync(shiftDay1.Id))!.ScheduleStatus);

        // 2. Attach repair cost & GL 5020 expense cleanly to the same downtime (zero duplicates!)
        var upgraded = await service.UpdateDowntimeAsync(new UpdateDowntimeDto(
            Id: dt.Id,
            DowntimeType: "Breakdown",
            Reason: "Starter motor replaced",
            StartDate: d1.ToDateTime(TimeOnly.MinValue),
            EndDate: d1.ToDateTime(TimeOnly.MinValue),
            ShiftImpactMode: ShiftImpactMode.PartialShiftReducedTarget,
            AdjustedExpectedAmount: 4500m,
            AlsoLogMaintenanceCost: true,
            MaintenanceType: MaintenanceType.Electrical,
            Cost: 6200m,
            Mileage: 120400,
            Garage: "Stage Auto Electric",
            AlsoRecordExpense: true));

        Assert.Equal("Maintenance", upgraded.RecordType);
        Assert.Equal(dt.Id, upgraded.LinkedDowntimeId);
        Assert.NotNull(upgraded.ExpenseId);

        var feedAfterUpgrade = await service.GetUnifiedFeedAsync();
        Assert.Single(feedAfterUpgrade); // No duplicate standalone downtime row!
        Assert.Single(await db.VehicleDowntimes.ToListAsync());

        var reloadedRem = await db.DailyRemittances.FindAsync(remDay1.Id);
        Assert.Equal(4500m, reloadedRem!.ExpectedAmount);
        Assert.Equal(ScheduleStatus.PartialShift, (await db.DailyRemittanceDriverShifts.FindAsync(shiftDay1.Id))!.ScheduleStatus);

        // 3. Cancel linked maintenance -> voids GL 5020 expense and restores remittance/shift
        bool cancelled = await service.TransitionStatusAsync(upgraded.Id, MaintenanceStatus.Cancelled, "Workshop invoice reversed");
        Assert.True(cancelled);

        Assert.Equal(ExpenseStatus.Voided, (await db.Expenses.FindAsync(upgraded.ExpenseId!.Value))!.Status);
        Assert.Equal("Cancelled", (await db.VehicleDowntimes.FindAsync(dt.Id))!.Status);
        Assert.Equal(VehicleStatus.Active, (await db.Vehicles.FindAsync(vehicle.Id))!.Status);
        Assert.Equal(10000m, (await db.DailyRemittances.FindAsync(remDay1.Id))!.ExpectedAmount);
        Assert.Equal(ScheduleStatus.Scheduled, (await db.DailyRemittanceDriverShifts.FindAsync(shiftDay1.Id))!.ScheduleStatus);
    }

    [Fact]
    public async Task DowntimeEndpoints_EnforceCostPermissionAndClosedPeriodLock()
    {
        using var db = CreateInMemoryDbContext(nameof(DowntimeEndpoints_EnforceCostPermissionAndClosedPeriodLock));
        db.AccountingPeriods.Add(new AccountingPeriod
        {
            PeriodCode = "2026-10",
            Name = "October 2026",
            StartDate = new DateTime(2026, 10, 1),
            EndDate = new DateTime(2026, 10, 31),
            Status = AccountingPeriodStatus.Closed,
            ClosedAt = DateTime.UtcNow,
            ClosedBy = "Owner"
        });
        var vehicle = new Vehicle { RegistrationNumber = "KDN 303Q", Make = "Toyota", Model = "HiAce", Status = VehicleStatus.Active, CurrentMileage = 40000 };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var audit = new AuditService(db);
        var service = new MaintenanceService(db, audit);
        var controller = new MaintenanceController(service)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.Name, "ops.user"),
                        new Claim(ClaimTypes.Role, "OperationsOfficer")
                    ], "TestAuth"))
                }
            }
        };

        // OperationsOfficer (fleet.shifts) CAN log non-cost downtime in an open period
        var opsNoCost = await controller.CreateDowntime(new CreateDowntimeDto(
            VehicleId: vehicle.Id,
            DowntimeType: "Inspection",
            Reason: "NTSA inspection queue",
            StartDate: new DateTime(2026, 11, 5),
            ShiftImpactMode: ShiftImpactMode.FullShiftExempt,
            AlsoLogMaintenanceCost: false));
        Assert.IsType<OkObjectResult>(opsNoCost);

        // OperationsOfficer WITHOUT financial.maintenance CANNOT attach repair cost / GL 5020 expense -> 403
        var opsWithCost = await controller.CreateDowntime(new CreateDowntimeDto(
            VehicleId: vehicle.Id,
            DowntimeType: "Breakdown",
            Reason: "Radiator leak",
            StartDate: new DateTime(2026, 11, 6),
            ShiftImpactMode: ShiftImpactMode.FullShiftExempt,
            AlsoLogMaintenanceCost: true,
            Cost: 5000m));
        var forbidRes = Assert.IsType<ObjectResult>(opsWithCost);
        Assert.Equal(403, forbidRes.StatusCode);

        // Closed accounting period blocks downtime logging -> 409 Conflict
        var closedRes = await controller.CreateDowntime(new CreateDowntimeDto(
            VehicleId: vehicle.Id,
            DowntimeType: "Breakdown",
            Reason: "Closed month test",
            StartDate: new DateTime(2026, 10, 14),
            ShiftImpactMode: ShiftImpactMode.FullShiftExempt));
        var conflictRes = Assert.IsType<ConflictObjectResult>(closedRes);
        Assert.Equal(409, conflictRes.StatusCode);
    }

    private static AuthorizationFilterContext BuildAuthFilterContext(
        IAuditService auditService,
        string userName,
        string role,
        string method,
        string path)
    {
        var services = new ServiceCollection()
            .AddSingleton(auditService)
            .BuildServiceProvider();

        var httpContext = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, userName),
                new Claim(ClaimTypes.Role, role)
            ], "TestAuth"))
        };
        httpContext.Request.Method = method;
        httpContext.Request.Path = path;

        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());
        return new AuthorizationFilterContext(actionContext, new List<IFilterMetadata>());
    }
}
