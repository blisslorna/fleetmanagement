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

public class DriverAssignmentTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    [Fact]
    public async Task HistoricalAssignment_ResolvesCorrectVehicleBasedOnPaymentDate()
    {
        // Arrange
        using var context = CreateInMemoryDbContext("AssignmentHistoryDb");
        var audit = new AuditService(context);
        var service = new DriverAssignmentService(context, audit);

        var driver = new Driver { Id = 1, FullName = "John Kamau", NationalId = "28475910", PhoneNumber = "0712345678" };
        var vehA = new Vehicle { Id = 10, RegistrationNumber = "KDA 123A", Make = "Toyota", Model = "HiAce", Year = 2020 };
        var vehB = new Vehicle { Id = 20, RegistrationNumber = "KCB 456B", Make = "Nissan", Model = "NV350", Year = 2021 };

        context.Drivers.Add(driver);
        context.Vehicles.AddRange(vehA, vehB);

        // Assignment 1: 01/01/2026 -> 30/06/2026 (Vehicle A)
        context.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            Id = 101,
            DriverId = driver.Id,
            VehicleId = vehA.Id,
            StartDate = new DateTime(2026, 1, 1),
            EndDate = new DateTime(2026, 6, 30),
            DailyTarget = 10000m,
            IsActive = false
        });

        // Assignment 2: 01/07/2026 -> Present (Vehicle B)
        context.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            Id = 102,
            DriverId = driver.Id,
            VehicleId = vehB.Id,
            StartDate = new DateTime(2026, 7, 1),
            EndDate = null,
            DailyTarget = 9500m,
            IsActive = true
        });

        await context.SaveChangesAsync();

        // Act & Assert 1: Payment on 2026-05-15 must resolve to Vehicle A (KDA 123A), NOT current vehicle B!
        var paymentDateA = new DateTime(2026, 5, 15);
        var resolvedVehA = await service.GetAssignedVehicleAtDateAsync(driver.Id, paymentDateA);
        Assert.NotNull(resolvedVehA);
        Assert.Equal("KDA 123A", resolvedVehA.RegistrationNumber);

        // Act & Assert 2: Payment on 2026-08-10 must resolve to Vehicle B (KCB 456B)
        var paymentDateB = new DateTime(2026, 8, 10);
        var resolvedVehB = await service.GetAssignedVehicleAtDateAsync(driver.Id, paymentDateB);
        Assert.NotNull(resolvedVehB);
        Assert.Equal("KCB 456B", resolvedVehB.RegistrationNumber);

        // Act & Assert 3: Payment made before first assignment (2025-11-20) cannot be assigned to any vehicle
        var paymentDatePrior = new DateTime(2025, 11, 20);
        var resolvedPrior = await service.GetAssignedVehicleAtDateAsync(driver.Id, paymentDatePrior);
        Assert.Null(resolvedPrior);
    }

    [Fact]
    public async Task OverlappingAssignment_ForSameDriver_IsRejected()
    {
        // Arrange
        using var context = CreateInMemoryDbContext("DriverOverlapDb");
        var audit = new AuditService(context);
        var service = new DriverAssignmentService(context, audit);

        var driver = new Driver { Id = 1, FullName = "John Kamau", NationalId = "28475910", PhoneNumber = "0712345678" };
        var vehA = new Vehicle { Id = 10, RegistrationNumber = "KDA 123A", Make = "Toyota", Model = "HiAce", Year = 2020 };
        var vehB = new Vehicle { Id = 20, RegistrationNumber = "KCB 456B", Make = "Nissan", Model = "NV350", Year = 2021 };

        context.Drivers.Add(driver);
        context.Vehicles.AddRange(vehA, vehB);

        // Existing assignment: 01/01/2026 -> 31/01/2026
        context.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            Id = 1,
            DriverId = driver.Id,
            VehicleId = vehA.Id,
            StartDate = new DateTime(2026, 1, 1),
            EndDate = new DateTime(2026, 1, 31),
            DailyTarget = 10000m
        });
        await context.SaveChangesAsync();

        // Act: Attempt to assign same driver to Vehicle B from 15/01/2026 -> 15/02/2026 (overlaps existing window)
        var overlapDto = new CreateAssignmentDto(
            DriverId: driver.Id,
            VehicleId: vehB.Id,
            StartDate: new DateTime(2026, 1, 15),
            EndDate: new DateTime(2026, 2, 15),
            DailyTarget: 9500m,
            Notes: "Conflicting assignment"
        );

        var result = await service.CreateAssignmentAsync(overlapDto);

        // Assert: System must reject the overlapping assignment!
        Assert.False(result.IsSuccess);
        Assert.Contains("overlapping", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OverlappingAssignment_ForSameVehicle_IsRejected()
    {
        // Arrange
        using var context = CreateInMemoryDbContext("VehicleOverlapDb");
        var audit = new AuditService(context);
        var service = new DriverAssignmentService(context, audit);

        var driver1 = new Driver { Id = 1, FullName = "Driver One", NationalId = "11111111", PhoneNumber = "0711111111" };
        var driver2 = new Driver { Id = 2, FullName = "Driver Two", NationalId = "22222222", PhoneNumber = "0722222222" };
        var vehicle = new Vehicle { Id = 10, RegistrationNumber = "KDA 123A", Make = "Toyota", Model = "HiAce", Year = 2020 };

        context.Drivers.AddRange(driver1, driver2);
        context.Vehicles.Add(vehicle);

        // Existing assignment for Driver 1 on vehicle KDA 123A from 01/01/2026 -> ongoing (null end date)
        context.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            Id = 1,
            DriverId = driver1.Id,
            VehicleId = vehicle.Id,
            StartDate = new DateTime(2026, 1, 1),
            EndDate = null,
            DailyTarget = 10000m
        });
        await context.SaveChangesAsync();

        // Act 1: Attempt to assign Driver 2 on or before Driver 1's start date (2026-01-01) -> must be rejected
        var invalidEarlyDto = new CreateAssignmentDto(
            DriverId: driver2.Id,
            VehicleId: vehicle.Id,
            StartDate: new DateTime(2026, 1, 1),
            EndDate: null,
            DailyTarget: 10000m,
            Notes: "Attempting assignment on or before existing start date"
        );

        var earlyResult = await service.CreateAssignmentAsync(invalidEarlyDto);
        Assert.False(earlyResult.IsSuccess);
        Assert.Contains("must be after the existing assignment start date", earlyResult.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // Act 2: Assign Driver 2 starting 2026-03-01 -> automatic handover should end Driver 1 on 2026-02-28
        var handoverDto = new CreateAssignmentDto(
            DriverId: driver2.Id,
            VehicleId: vehicle.Id,
            StartDate: new DateTime(2026, 3, 1),
            EndDate: null,
            DailyTarget: 10000m,
            Notes: "Driver handover"
        );

        var handoverResult = await service.CreateAssignmentAsync(handoverDto);
        Assert.True(handoverResult.IsSuccess);

        // Verify Driver 1 assignment was ended on 2026-02-28
        var prevAssignment = await context.DriverVehicleAssignments.FindAsync(1);
        Assert.NotNull(prevAssignment);
        Assert.Equal(AssignmentStatus.Ended, prevAssignment.Status);
        Assert.Equal(new DateTime(2026, 2, 28), prevAssignment.EndDate);

        // Verify Driver 2 assignment is active
        var newAssignment = await context.DriverVehicleAssignments.FindAsync(handoverResult.Value!.Id);
        Assert.NotNull(newAssignment);
        Assert.Equal(AssignmentStatus.Active, newAssignment.Status);
        Assert.Equal(new DateTime(2026, 3, 1), newAssignment.StartDate);
    }

    [Fact]
    public async Task CoDriverAssignment_BothDriversAssignedSimultaneously_ResolvesVehicleForBoth()
    {
        // Arrange
        using var context = CreateInMemoryDbContext("CoDriverDb");
        var audit = new AuditService(context);
        var service = new DriverAssignmentService(context, audit);

        var driver1 = new Driver { Id = 1, FullName = "John Kamau", NationalId = "28475910", PhoneNumber = "0712345678" };
        var driver2 = new Driver { Id = 2, FullName = "Peter Mwangi", NationalId = "30192837", PhoneNumber = "0723456789" };
        var vehicle = new Vehicle { Id = 10, RegistrationNumber = "KDA 123A", Make = "Toyota", Model = "HiAce", Year = 2020 };
        var vehicleOther = new Vehicle { Id = 20, RegistrationNumber = "KCB 456B", Make = "Nissan", Model = "NV350", Year = 2021 };

        context.Drivers.AddRange(driver1, driver2);
        context.Vehicles.AddRange(vehicle, vehicleOther);
        await context.SaveChangesAsync();

        // Act 1: Assign Driver 1 to Vehicle 1
        var assignD1 = await service.CreateAssignmentAsync(new CreateAssignmentDto(
            DriverId: driver1.Id,
            VehicleId: vehicle.Id,
            StartDate: new DateTime(2026, 1, 1),
            EndDate: null,
            DailyTarget: 10000m
        ));
        Assert.True(assignD1.IsSuccess);

        // Act 2: Assign Driver 2 to Vehicle 1 as Co-Driver
        var assignD2 = await service.CreateAssignmentAsync(new CreateAssignmentDto(
            DriverId: driver2.Id,
            VehicleId: vehicle.Id,
            StartDate: new DateTime(2026, 1, 1),
            EndDate: null,
            DailyTarget: 10000m,
            IsCoDriver: true
        ));
        Assert.True(assignD2.IsSuccess);

        // Verify both assignments are Active
        var a1 = await context.DriverVehicleAssignments.FindAsync(assignD1.Value!.Id);
        var a2 = await context.DriverVehicleAssignments.FindAsync(assignD2.Value!.Id);
        Assert.NotNull(a1);
        Assert.NotNull(a2);
        Assert.Equal(AssignmentStatus.Active, a1.Status);
        Assert.Equal(AssignmentStatus.Active, a2.Status);

        // Verify both drivers resolve to the same vehicle on 2026-02-15
        var checkDate = new DateTime(2026, 2, 15);
        var resolvedVehD1 = await service.GetAssignedVehicleAtDateAsync(driver1.Id, checkDate);
        var resolvedVehD2 = await service.GetAssignedVehicleAtDateAsync(driver2.Id, checkDate);
        Assert.NotNull(resolvedVehD1);
        Assert.NotNull(resolvedVehD2);
        Assert.Equal("KDA 123A", resolvedVehD1.RegistrationNumber);
        Assert.Equal("KDA 123A", resolvedVehD2.RegistrationNumber);

        // Verify Driver 2 cannot be assigned to vehicleOther simultaneously (driver overlap constraint intact)
        var crossAssign = await service.CreateAssignmentAsync(new CreateAssignmentDto(
            DriverId: driver2.Id,
            VehicleId: vehicleOther.Id,
            StartDate: new DateTime(2026, 2, 1),
            EndDate: null,
            DailyTarget: 8000m
        ));
        Assert.False(crossAssign.IsSuccess);
        Assert.Contains("active or overlapping", crossAssign.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }
}

