using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class VehicleStatusStateMachineTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    [Fact]
    public async Task SoldStatus_IsTerminal_CannotTransitionToActive()
    {
        using var context = CreateInMemoryDbContext(nameof(SoldStatus_IsTerminal_CannotTransitionToActive));
        var audit = new AuditService(context);
        var vehicleService = new VehicleService(context, audit);

        var vehicle = new Vehicle
        {
            Id = 1,
            RegistrationNumber = "KBA 999A",
            Make = "Isuzu",
            Model = "NQR",
            Status = VehicleStatus.Sold
        };
        context.Vehicles.Add(vehicle);
        await context.SaveChangesAsync();

        // Attempt reactivation
        var changeResult = await vehicleService.ChangeVehicleStatusAsync(new VehicleStatusChangeDto(
            VehicleId: vehicle.Id,
            NewStatus: VehicleStatus.Active,
            EffectiveDate: DateTime.UtcNow.Date,
            Reason: "Attempting to reactivate sold bus"
        ));

        Assert.False(changeResult.IsSuccess);
        Assert.Contains("terminal state", changeResult.ErrorMessage);

        var updatedVehicle = await context.Vehicles.FindAsync(vehicle.Id);
        Assert.Equal(VehicleStatus.Sold, updatedVehicle!.Status);
    }

    [Fact]
    public async Task DriverAssignment_ToSoldVehicle_IsStrictlyRejected()
    {
        using var context = CreateInMemoryDbContext(nameof(DriverAssignment_ToSoldVehicle_IsStrictlyRejected));
        var audit = new AuditService(context);
        var assignmentService = new DriverAssignmentService(context, audit);

        var driver = new Driver { Id = 1, FullName = "Samuel Njoroge", NationalId = "123123", PhoneNumber = "07123" };
        var soldVehicle = new Vehicle
        {
            Id = 2,
            RegistrationNumber = "KBB 555B",
            Make = "Nissan",
            Model = "Urvan",
            Status = VehicleStatus.Sold
        };
        context.Drivers.Add(driver);
        context.Vehicles.Add(soldVehicle);
        await context.SaveChangesAsync();

        var assignResult = await assignmentService.CreateAssignmentAsync(new CreateAssignmentDto(
            DriverId: driver.Id,
            VehicleId: soldVehicle.Id,
            StartDate: DateTime.UtcNow.Date,
            EndDate: null,
            DailyTarget: 3000m,
            Notes: "Assigning driver"
        ));

        Assert.False(assignResult.IsSuccess);
        Assert.Contains("marked as Sold", assignResult.ErrorMessage);
    }

    [Fact]
    public async Task ChangingStatusToSold_TerminatesActiveAssignments()
    {
        using var context = CreateInMemoryDbContext(nameof(ChangingStatusToSold_TerminatesActiveAssignments));
        var audit = new AuditService(context);
        var vehicleService = new VehicleService(context, audit);

        var vehicle = new Vehicle { Id = 3, RegistrationNumber = "KCC 333C", Make = "Toyota", Model = "HiAce", Status = VehicleStatus.Active };
        var driver = new Driver { Id = 3, FullName = "Paul Omondi", NationalId = "456456", PhoneNumber = "07456" };
        context.Vehicles.Add(vehicle);
        context.Drivers.Add(driver);

        var activeAssignment = new DriverVehicleAssignment
        {
            Id = 10,
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = DateTime.UtcNow.Date.AddDays(-10),
            EndDate = null,
            IsActive = true
        };
        context.DriverVehicleAssignments.Add(activeAssignment);
        await context.SaveChangesAsync();

        // Mark vehicle as Sold
        var effectiveDate = DateTime.UtcNow.Date;
        var changeResult = await vehicleService.ChangeVehicleStatusAsync(new VehicleStatusChangeDto(
            VehicleId: vehicle.Id,
            NewStatus: VehicleStatus.Sold,
            EffectiveDate: effectiveDate,
            Reason: "Sold to another SACCO member"
        ));

        Assert.True(changeResult.IsSuccess);

        // Verify assignment was terminated the day before effective date
        var updatedAssignment = await context.DriverVehicleAssignments.FindAsync(activeAssignment.Id);
        Assert.False(updatedAssignment!.IsActive);
        Assert.NotNull(updatedAssignment.EndDate);
        Assert.Equal(effectiveDate.AddDays(-1), updatedAssignment.EndDate.Value.Date);
    }
}
