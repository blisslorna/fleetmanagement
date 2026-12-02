using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;
using FleetLedger.Web.Controllers.Api;

namespace FleetLedger.Tests;

public class SingleTargetArchitectureRegressionTests
{
    private static FleetLedgerDbContext CreateDb(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    private static (
        DailyRemittanceService remittanceService,
        DriverAssignmentService assignmentService,
        ShiftsController shiftsController)
    CreateContext(FleetLedgerDbContext db)
    {
        var audit = new AuditService(db);
        var assignment = new DriverAssignmentService(db, audit);
        var remittance = new DailyRemittanceService(db, assignment, audit);
        var shifts = new ShiftsController(db, remittance, audit);
        return (remittance, assignment, shifts);
    }

    [Fact]
    public async Task DriverAssignmentService_CreateAndUpdate_IgnoreRouteAndDtoTargets()
    {
        using var db = CreateDb("single_target_assignment_no_route_or_dto");
        var (_, assignmentService, _) = CreateContext(db);

        var route = new Route { RouteName = "R1", StartingPoint = "A", Destination = "B", StandardDailyTarget = 7500m };
        var vehicle = new Vehicle { RegistrationNumber = "KDA 200A", ExpectedDailyRemittance = 0m, Route = route, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver A", NationalId = "1001001", PhoneNumber = "0700100100", Status = DriverStatus.Active };
        db.Routes.Add(route);
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var createRes = await assignmentService.CreateAssignmentAsync(new CreateAssignmentDto(
            DriverId: driver.Id,
            VehicleId: vehicle.Id,
            StartDate: DateTime.Today.AddDays(-2),
            EndDate: null,
            DailyTarget: 9900m,
            Notes: "Should not inherit DTO or route target"
        ));

        Assert.True(createRes.IsSuccess);
        Assert.Equal(0m, createRes.Value!.DailyTarget);

        var updateRes = await assignmentService.UpdateAssignmentAsync(new UpdateAssignmentDto(
            AssignmentId: createRes.Value.Id,
            StartDate: DateTime.Today.AddDays(-2),
            EndDate: null,
            DailyTarget: 8800m,
            Status: AssignmentStatus.Active,
            Notes: "Updated"
        ));

        Assert.True(updateRes.IsSuccess);
        Assert.Equal(0m, updateRes.Value!.DailyTarget);
    }

    [Fact]
    public async Task ShiftsController_DriverShiftHistoryAndCalendar_UseVehicleTargetOnly_NoHardcoded18000OrAssignmentFallback()
    {
        using var db = CreateDb("single_target_shifts_history_calendar");
        var (_, _, shiftsController) = CreateContext(db);

        var route = new Route { RouteName = "R2", StartingPoint = "CBD", Destination = "Rongai", StandardDailyTarget = 12000m };
        var vehicleZero = new Vehicle { RegistrationNumber = "KDA 201B", ExpectedDailyRemittance = 0m, Route = route, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver B", NationalId = "2002002", PhoneNumber = "0700200200", Status = DriverStatus.Active };
        db.Routes.Add(route);
        db.Vehicles.Add(vehicleZero);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.UtcNow.Date;
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicleZero.Id,
            StartDate = today.AddDays(-3),
            DailyTarget = 6500m,
            Status = AssignmentStatus.Active
        });
        await db.SaveChangesAsync();

        var actionResult = await shiftsController.GetDriverShiftHistory(driver.Id, today.Year, today.Month) as OkObjectResult;
        Assert.NotNull(actionResult);

        var dto = Assert.IsType<DriverShiftHistoryResponseDto>(actionResult!.Value);
        var todayCalendar = dto.MonthCalendar.First(c => c.Date == today.ToString("yyyy-MM-dd"));
        Assert.Equal(0m, todayCalendar.ExpectedRemittance);
    }

    [Fact]
    public async Task ShiftsController_VehicleOccurrences_NoHardcoded18000OrRouteFallback_AndUsesAdjustmentForPartialTarget()
    {
        using var db = CreateDb("single_target_occurrences_no_18k");
        var (remittanceService, _, shiftsController) = CreateContext(db);

        var route = new Route { RouteName = "R3", StartingPoint = "CBD", Destination = "Thika", StandardDailyTarget = 15000m };
        var vehicleZero = new Vehicle { RegistrationNumber = "KDA 202C", ExpectedDailyRemittance = 0m, Route = route, Status = VehicleStatus.Active };
        var vehiclePaid = new Vehicle { RegistrationNumber = "KDA 203D", ExpectedDailyRemittance = 4000m, Route = route, Status = VehicleStatus.Active };
        db.Routes.Add(route);
        db.Vehicles.AddRange(vehicleZero, vehiclePaid);
        await db.SaveChangesAsync();

        var today = DateTime.UtcNow.Date;
        var rems = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var remZero = rems.First(r => r.VehicleId == vehicleZero.Id);
        var remPaid = rems.First(r => r.VehicleId == vehiclePaid.Id);

        // Log occurrence on zero-target vehicle -> must not inject 18,000 or 15,000
        var logZeroRes = await shiftsController.LogVehicleOccurrence(new LogVehicleOccurrenceDto
        {
            VehicleId = vehicleZero.Id,
            StartDate = today.ToString("yyyy-MM-dd"),
            EndDate = today.ToString("yyyy-MM-dd"),
            OccurrenceType = "Mechanical Breakdown",
            Reason = "Clutch",
            ExemptRemittance = true,
            UpdateVehicleStatus = false
        }) as OkObjectResult;
        Assert.NotNull(logZeroRes);

        var remZeroDb = await db.DailyRemittances.FindAsync(remZero.Id);
        Assert.Equal(0m, remZeroDb!.OriginalTarget);

        // Restore occurrence on zero-target vehicle -> must stay 0m (no 18,000 or route fallback)
        var restoreZeroRes = await shiftsController.RestoreVehicleOccurrence(new RestoreVehicleOccurrenceDto
        {
            RemittanceId = remZero.Id,
            RemittanceIds = null
        }) as OkObjectResult;
        Assert.NotNull(restoreZeroRes);

        remZeroDb = await db.DailyRemittances.FindAsync(remZero.Id);
        Assert.Equal(0m, remZeroDb!.OriginalTarget);
        Assert.Equal(0m, remZeroDb.ExpectedAmount);

        // Partial occurrence on 4,000 vehicle -> must create traceable DailyRemittanceAdjustment
        var partialRes = await shiftsController.LogVehicleOccurrence(new LogVehicleOccurrenceDto
        {
            VehicleId = vehiclePaid.Id,
            StartDate = today.ToString("yyyy-MM-dd"),
            EndDate = today.ToString("yyyy-MM-dd"),
            OccurrenceType = "Mechanical Breakdown",
            Reason = "Half day repair",
            ExemptRemittance = false,
            CustomExpectedAmount = 2500m,
            UpdateVehicleStatus = false
        }) as OkObjectResult;
        Assert.NotNull(partialRes);

        var remPaidDb = await db.DailyRemittances.Include(r => r.Adjustments).FirstAsync(r => r.Id == remPaid.Id);
        Assert.Equal(4000m, remPaidDb.OriginalTarget);
        Assert.Equal(2500m, remPaidDb.GetEffectiveTarget());
        Assert.Single(remPaidDb.Adjustments);
        Assert.Equal(-1500m, remPaidDb.Adjustments.First().AmountAdjustment);
    }

    [Fact]
    public async Task ConfigureDailyShifts_RejectsNegativeIndicativeTargets()
    {
        using var db = CreateDb("shifts_reject_negative_indicative");
        var (remittanceService, _, _) = CreateContext(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 204E", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver Neg", NationalId = "3003003", PhoneNumber = "0700300300", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var rem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(DateTime.Today)).Single();

        var result = await remittanceService.ConfigureDailyShiftsAsync(new ConfigureDailyShiftsDto(
            RemittanceId: rem.Id,
            Shifts: [new DailyShiftConfigItemDto(driver.Id, ShiftType.Morning, IndicativeTarget: -500m, IsDayOff: false)]
        ));

        Assert.False(result.IsSuccess);
        Assert.Contains("negative", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ConfigureDailyShifts_MixedExplicitAndZeroPortions_AndSinglePartialShift_PreserveVehicleTarget()
    {
        using var db = CreateDb("shifts_mixed_and_single_partial");
        var (remittanceService, _, _) = CreateContext(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 205F", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var d1 = new Driver { FullName = "Driver One", NationalId = "4004001", PhoneNumber = "0700400401", Status = DriverStatus.Active };
        var d2 = new Driver { FullName = "Driver Two", NationalId = "4004002", PhoneNumber = "0700400402", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.AddRange(d1, d2);
        await db.SaveChangesAsync();

        var rem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(DateTime.Today)).Single();

        // 1. Mixed explicit (2,000) and zero (0) portions -> zero stays 0, vehicle target stays 3,000
        var mixedRes = await remittanceService.ConfigureDailyShiftsAsync(new ConfigureDailyShiftsDto(
            RemittanceId: rem.Id,
            Shifts:
            [
                new DailyShiftConfigItemDto(d1.Id, ShiftType.Morning, IndicativeTarget: 2000m, IsDayOff: false),
                new DailyShiftConfigItemDto(d2.Id, ShiftType.Evening, IndicativeTarget: 0m, IsDayOff: false)
            ]
        ));

        Assert.True(mixedRes.IsSuccess);
        Assert.Equal(3000m, mixedRes.Value!.Remittance.EffectiveTarget);
        Assert.Equal(2000m, mixedRes.Value.DriverShifts!.First(s => s.DriverId == d1.Id).IndicativeTarget);
        Assert.Equal(0m, mixedRes.Value.DriverShifts!.First(s => s.DriverId == d2.Id).IndicativeTarget);

        // 2. Single partial shift (HalfDay, 0m) -> must NOT silently reduce vehicle target from 3,000
        var singlePartialRes = await remittanceService.ConfigureDailyShiftsAsync(new ConfigureDailyShiftsDto(
            RemittanceId: rem.Id,
            Shifts: [new DailyShiftConfigItemDto(d1.Id, ShiftType.HalfDay, IndicativeTarget: 0m, IsDayOff: false)]
        ));

        Assert.True(singlePartialRes.IsSuccess);
        Assert.Equal(3000m, singlePartialRes.Value!.Remittance.EffectiveTarget);
        Assert.Equal(0m, singlePartialRes.Value.DriverShifts!.Single().IndicativeTarget);

        // 3. Date-specific reduction must go through DailyRemittanceAdjustment
        var adjRes = await remittanceService.AdjustDailyTargetAsync(new UpdateRemittanceTargetDto(
            RemittanceId: rem.Id,
            AdjustmentAmount: -1500m,
            Reason: "Authorized half-day reduction",
            AdjustedBy: "Owner"
        ));

        Assert.True(adjRes.IsSuccess);
        Assert.Equal(3000m, adjRes.Value!.OriginalTarget);
        Assert.Equal(1500m, adjRes.Value.EffectiveTarget);
        Assert.Equal(-1500m, adjRes.Value.TotalAdjustments);
    }
}
