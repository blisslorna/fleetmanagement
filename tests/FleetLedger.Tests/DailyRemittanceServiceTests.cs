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

public class DailyRemittanceServiceTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;

        return new FleetLedgerDbContext(options);
    }

    private static (DailyRemittanceService remittanceService, PaymentAllocationService allocationService, AuditService auditService) CreateServices(FleetLedgerDbContext db)
    {
        var auditService = new AuditService(db);
        var assignmentService = new DriverAssignmentService(db, auditService);
        var allocationService = new PaymentAllocationService(db, auditService);
        var remittanceService = new DailyRemittanceService(db, assignmentService, auditService);
        return (remittanceService, allocationService, auditService);
    }

    [Fact]
    public async Task VehicleTargetIsAuthoritativeOverAssignmentTarget()
    {
        using var db = CreateInMemoryDbContext("remittance_precedence_1");
        var (remittanceService, _, _) = CreateServices(db);

        var route = new Route { RouteName = "Route 102", StartingPoint = "CBD", Destination = "Kikuyu", StandardDailyTarget = 2500m };
        var vehicle = new Vehicle { RegistrationNumber = "KDA 101A", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 3500m, Route = route, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "John Maina", NationalId = "11223344", PhoneNumber = "0711000111", Status = DriverStatus.Active };
        db.Routes.Add(route);
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var assignment = new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = today.AddDays(-5),
            DailyTarget = 4000m // Assignment target
        };
        db.DriverVehicleAssignments.Add(assignment);
        await db.SaveChangesAsync();

        // Act
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var item = remittances.FirstOrDefault(r => r.VehicleId == vehicle.Id);

        // Assert: Under "One Vehicle, One Daily Target", the vehicle's approved target (3,500)
        // is the authoritative financial obligation.
        Assert.NotNull(item);
        Assert.Equal(3500m, item.OriginalTarget);
        Assert.Equal(3500m, item.EffectiveTarget);
    }

    [Fact]
    public async Task ZeroAssignmentTargetFallsBackToVehicleTarget()
    {
        using var db = CreateInMemoryDbContext("remittance_precedence_zero_assignment");
        var (remittanceService, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 102B", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 3500m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Peter Kamau", NationalId = "22334455", PhoneNumber = "0722000222", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var assignment = new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = today.AddDays(-1),
            DailyTarget = 0m // Zero assignment target
        };
        db.DriverVehicleAssignments.Add(assignment);
        await db.SaveChangesAsync();

        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var item = remittances.FirstOrDefault(r => r.VehicleId == vehicle.Id);

        Assert.NotNull(item);
        Assert.Equal(3500m, item.OriginalTarget);
        Assert.Equal(3500m, item.EffectiveTarget);
    }

    [Fact]
    public async Task VehicleTargetOverridesRouteTarget()
    {
        using var db = CreateInMemoryDbContext("remittance_precedence_vehicle_route");
        var (remittanceService, _, _) = CreateServices(db);

        var route = new Route { RouteName = "Route 111", StartingPoint = "Railways", Destination = "Ngong", StandardDailyTarget = 2800m };
        var vehicle = new Vehicle { RegistrationNumber = "KDA 103C", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 3200m, Route = route, Status = VehicleStatus.Active };
        db.Routes.Add(route);
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var item = remittances.FirstOrDefault(r => r.VehicleId == vehicle.Id);

        Assert.NotNull(item);
        Assert.Equal(3200m, item.OriginalTarget);
    }

    [Fact]
    public async Task ZeroVehicleTargetRemainsZero_DoesNotFallBackToRouteOrAssignmentTarget()
    {
        using var db = CreateInMemoryDbContext("remittance_sole_vehicle_target_zero");
        var (remittanceService, _, _) = CreateServices(db);

        var route = new Route { RouteName = "Route 44", StartingPoint = "Koja", Destination = "Githurai", StandardDailyTarget = 3000m };
        var vehicle = new Vehicle { RegistrationNumber = "KDA 104D", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 0m, Route = route, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "John Fallback Check", NationalId = "99887766", PhoneNumber = "0799887766", Status = DriverStatus.Active };
        db.Routes.Add(route);
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = today.AddDays(-1),
            DailyTarget = 4500m,
            Status = AssignmentStatus.Active
        });
        await db.SaveChangesAsync();

        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var item = remittances.FirstOrDefault(r => r.VehicleId == vehicle.Id);

        Assert.NotNull(item);
        Assert.Equal(0m, item.OriginalTarget);
        Assert.Equal(0m, item.EffectiveTarget);
        Assert.NotEqual(DailyRemittanceStatus.Exempted, item.Status);
    }

    [Fact]
    public async Task PaymentAllocationPaths_UseVehicleExpectedDailyRemittanceSolely_WithoutAssignmentOrRouteOverride()
    {
        using var db = CreateInMemoryDbContext("remittance_alloc_sole_vehicle_target");
        var (_, allocationService, _) = CreateServices(db);

        var route = new Route { RouteName = "Route 11", StartingPoint = "CBD", Destination = "Westlands", StandardDailyTarget = 5000m };
        var vehicle = new Vehicle { RegistrationNumber = "KDA 104Z", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 0m, Route = route, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Mary Target Check", NationalId = "88776655", PhoneNumber = "0788776655", Status = DriverStatus.Active };
        db.Routes.Add(route);
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var tomorrow = today.AddDays(1);
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = today.AddDays(-1),
            DailyTarget = 4200m,
            Status = AssignmentStatus.Active
        });

        var remToday = new DailyRemittance { VehicleId = vehicle.Id, DriverId = driver.Id, RemittanceDate = today, OriginalTarget = 0m, ExpectedAmount = 0m, Status = DailyRemittanceStatus.FullyPaid };
        var payment = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 1000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        var alloc = new PaymentAllocation { Payment = payment, DailyRemittance = remToday, AllocatedAmount = 1000m, Status = PaymentAllocationStatus.Active };
        db.DailyRemittances.Add(remToday);
        db.Payments.Add(payment);
        db.PaymentAllocations.Add(alloc);
        await db.SaveChangesAsync();

        // Trigger ReallocatePaymentDateAsync which creates the target-date DailyRemittance if missing
        var reallocResult = await allocationService.ReallocatePaymentDateAsync(alloc.Id, tomorrow, "Testing sole target rule");
        Assert.True(reallocResult.IsSuccess);
        Assert.Equal(0m, reallocResult.Value!.RemittanceExpectedAmount);

        var createdRem = await db.DailyRemittances.FirstAsync(r => r.VehicleId == vehicle.Id && r.RemittanceDate == tomorrow);
        Assert.Equal(0m, createdRem.OriginalTarget);
        Assert.Equal(0m, createdRem.ExpectedAmount);
    }

    [Fact]
    public async Task InactiveVehicleIsExempt()
    {
        using var db = CreateInMemoryDbContext("remittance_inactive_exempt");
        var (remittanceService, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 105E", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Inactive };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var item = remittances.FirstOrDefault(r => r.VehicleId == vehicle.Id);

        Assert.NotNull(item);
        Assert.Equal(DailyRemittanceStatus.Exempted, item.Status);
        Assert.Equal(0m, item.OriginalTarget);
    }

    [Fact]
    public async Task MaintenanceVehicleIsExempt()
    {
        using var db = CreateInMemoryDbContext("remittance_maint_exempt");
        var (remittanceService, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 106F", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.UnderMaintenance };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var item = remittances.FirstOrDefault(r => r.VehicleId == vehicle.Id);

        Assert.NotNull(item);
        Assert.Equal(DailyRemittanceStatus.Exempted, item.Status);
        Assert.Equal(0m, item.OriginalTarget);
    }

    [Fact]
    public async Task ActiveVehicleWithZeroTargetIsNotAutomaticallyExempt()
    {
        using var db = CreateInMemoryDbContext("remittance_zero_target_not_exempt");
        var (remittanceService, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 107G", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 0m, Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var item = remittances.FirstOrDefault(r => r.VehicleId == vehicle.Id);

        Assert.NotNull(item);
        Assert.NotEqual(DailyRemittanceStatus.Exempted, item.Status);
        Assert.Equal(0m, item.EffectiveTarget);
    }

    [Fact]
    public async Task TargetAdjustmentPreservesAuditHistory()
    {
        using var db = CreateInMemoryDbContext("remittance_target_adjustment_history");
        var (remittanceService, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 108H", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var item = remittances.First(r => r.VehicleId == vehicle.Id);

        // Adjust by -1,000 for half day
        var adjustDto = new UpdateRemittanceTargetDto(item.Id, -1000m, "Half day due to heavy rains", "Owner");
        var result = await remittanceService.AdjustDailyTargetAsync(adjustDto);

        Assert.True(result.IsSuccess);
        Assert.Equal(3000m, result.Value!.OriginalTarget);
        Assert.Equal(2000m, result.Value.EffectiveTarget);
        Assert.Equal(-1000m, result.Value.TotalAdjustments);

        // Verify detail loads the adjustment record
        var detail = await remittanceService.GetRemittanceDetailAsync(item.Id);
        Assert.True(detail.IsSuccess);
        Assert.Single(detail.Value!.Adjustments);
        Assert.Equal(-1000m, detail.Value.Adjustments[0].AmountAdjustment);
        Assert.Equal("Half day due to heavy rains", detail.Value.Adjustments[0].Reason);
    }

    [Fact]
    public async Task TargetAdjustmentCannotBeNegative()
    {
        using var db = CreateInMemoryDbContext("remittance_target_no_negative");
        var (remittanceService, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 109I", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 2000m, Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var item = remittances.First(r => r.VehicleId == vehicle.Id);

        // Attempt -2,500 adjustment which would result in negative target
        var adjustDto = new UpdateRemittanceTargetDto(item.Id, -2500m, "Extreme reduction", "Owner");
        var result = await remittanceService.AdjustDailyTargetAsync(adjustDto);

        Assert.False(result.IsSuccess);
        Assert.Contains("negative target", result.ErrorMessage);
    }

    [Fact]
    public async Task OperatingDayPendingVsUnderpaid()
    {
        using var db = CreateInMemoryDbContext("remittance_open_vs_closed");
        var (remittanceService, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 110J", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var item = remittances.First(r => r.VehicleId == vehicle.Id);

        // Day is Open: 0 received -> Pending
        Assert.Equal(DailyRemittanceDayStatus.Open, item.DayStatus);
        Assert.Equal(DailyRemittanceStatus.Pending, item.Status);

        // Close day: transitions to Underpaid
        var closeRes = await remittanceService.CloseOperatingDayAsync(today);
        Assert.True(closeRes.IsSuccess);

        var updatedRemittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var updatedItem = updatedRemittances.First(r => r.VehicleId == vehicle.Id);

        Assert.Equal(DailyRemittanceDayStatus.Closed, updatedItem.DayStatus);
        Assert.Equal(DailyRemittanceStatus.Underpaid, updatedItem.Status);
    }

    [Fact]
    public async Task ClosedDayAcceptsPaymentsWithoutTargetChange()
    {
        using var db = CreateInMemoryDbContext("remittance_closed_day_payment");
        var (remittanceService, allocationService, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 111K", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Samuel Mwangi", NationalId = "99887766", PhoneNumber = "0733000333", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var yesterday = DateTime.Today.AddDays(-1);
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(yesterday);
        var item = remittances.First(r => r.VehicleId == vehicle.Id);

        // Target was 3,000, closed yesterday
        Assert.Equal(DailyRemittanceDayStatus.Closed, item.DayStatus);
        Assert.Equal(DailyRemittanceStatus.Underpaid, item.Status);
        Assert.Equal(3000m, item.EffectiveTarget);

        // Driver pays KES 3,000 today
        var payment = new Payment
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            Amount = 3000m,
            PaymentDate = yesterday,
            Status = PaymentStatus.Confirmed
        };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        // Auto allocate to yesterday's payment
        var allocResult = await allocationService.AutoAllocatePaymentAsync(payment.Id);
        Assert.True(allocResult.IsSuccess);

        var refreshed = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(yesterday);
        var refreshedItem = refreshed.First(r => r.VehicleId == vehicle.Id);

        Assert.Equal(3000m, refreshedItem.EffectiveTarget); // Target unchanged!
        Assert.Equal(3000m, refreshedItem.AuthoritativeReceivedAmount);
        Assert.Equal(0m, refreshedItem.OutstandingDeficit);
        Assert.Equal(DailyRemittanceStatus.FullyPaid, refreshedItem.Status);
    }

    [Fact]
    public async Task CollectionRateCalculatesAccurately()
    {
        using var db = CreateInMemoryDbContext("remittance_collection_rate");
        var (remittanceService, allocationService, _) = CreateServices(db);

        var v1 = new Vehicle { RegistrationNumber = "KDA 201A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var v2 = new Vehicle { RegistrationNumber = "KDA 202B", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var vExempt = new Vehicle { RegistrationNumber = "KDA 203C", ExpectedDailyRemittance = 5000m, Status = VehicleStatus.UnderMaintenance };
        var driver = new Driver { FullName = "Driver One", NationalId = "44556677", PhoneNumber = "0744000444", Status = DriverStatus.Active };
        db.Vehicles.AddRange(v1, v2, vExempt);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);

        // v1 pays 3,000 (100%), v2 pays 1,500 (50%), vExempt is exempt (not in denominator)
        var p1 = new Payment { VehicleId = v1.Id, DriverId = driver.Id, Amount = 3000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        var p2 = new Payment { VehicleId = v2.Id, DriverId = driver.Id, Amount = 1500m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.AddRange(p1, p2);
        await db.SaveChangesAsync();

        await allocationService.AutoAllocatePaymentAsync(p1.Id);
        await allocationService.AutoAllocatePaymentAsync(p2.Id);

        var summary = await remittanceService.GetFleetDailySummaryAsync(today);

        // Total target of non-exempt operating vehicles: 3,000 + 3,000 = 6,000
        // Total collected: 3,000 + 1,500 = 4,500
        // Collection rate: 4,500 / 6,000 = 75%
        Assert.Equal(6000m, summary.TotalEffectiveTarget);
        Assert.Equal(4500m, summary.TotalAllocatedRemittance);
        Assert.Equal(1500m, summary.TotalDeficit);
        Assert.Equal(75.00m, summary.CollectionRatePercent);
        Assert.Equal(2, summary.ActiveVehiclesCount);
        Assert.Equal(1, summary.ExemptedCount);
    }

    [Fact]
    public async Task RebuildAllocationsCacheRestoresAuthoritativeTotals()
    {
        using var db = CreateInMemoryDbContext("remittance_rebuild_cache");
        var (remittanceService, allocationService, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 301A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver Rebuild", NationalId = "55667788", PhoneNumber = "0755000555", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var item = remittances.First();

        var payment = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 2500m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(payment.Id);

        // Corrupt the cached value intentionally
        var entity = await db.DailyRemittances.FindAsync(item.Id);
        Assert.NotNull(entity);
        entity.CachedAllocatedAmount = 99999m;
        await db.SaveChangesAsync();

        Assert.Equal(99999m, entity.CachedAllocatedAmount);

        // Rebuild cache
        var rebuildResult = await remittanceService.RebuildAllocationsCacheAsync();
        Assert.True(rebuildResult.IsSuccess);
        Assert.True(rebuildResult.Value >= 1);

        // Verify cache restored to authoritative 2,500
        var refreshed = await db.DailyRemittances.FindAsync(item.Id);
        Assert.Equal(2500m, refreshed!.CachedAllocatedAmount);
        Assert.Equal(DailyRemittanceStatus.Underpaid, refreshed.Status);
    }

    [Fact]
    public async Task NewlyCreatedVehicle_DoesNotGenerateBackdatedUnpaidRemittances_WhenRespectingInceptionDate()
    {
        using var db = CreateInMemoryDbContext("remittance_new_vehicle_no_backfill");
        var (remittanceService, _, _) = CreateServices(db);

        var todayEat = FleetLedger.Application.Common.BusinessTime.GetCurrentBusinessDateEat();
        var oldVehicle = new Vehicle
        {
            RegistrationNumber = "KDA 001A",
            ExpectedDailyRemittance = 10000m,
            Status = VehicleStatus.Active,
            CreatedAt = DateTime.UtcNow.AddDays(-10)
        };
        var newVehicle = new Vehicle
        {
            RegistrationNumber = "KCB 456B",
            ExpectedDailyRemittance = 18000m,
            Status = VehicleStatus.Active,
            CreatedAt = DateTime.UtcNow
        };
        db.Vehicles.AddRange(oldVehicle, newVehicle);
        await db.SaveChangesAsync();

        // Backfill the past 6 days and today with inception-date guard enabled
        for (int offset = -6; offset <= 0; offset++)
        {
            await remittanceService.GetOrCreateDailyRemittancesForDateAsync(todayEat.AddDays(offset), respectVehicleInceptionDate: true);
        }

        var newVehicleRems = await db.DailyRemittances
            .Where(r => r.VehicleId == newVehicle.Id)
            .OrderBy(r => r.RemittanceDate)
            .ToListAsync();

        Assert.Single(newVehicleRems);
        Assert.Equal(todayEat, newVehicleRems[0].RemittanceDate.Date);
        Assert.Equal(DailyRemittanceStatus.Pending, newVehicleRems[0].Status);

        var oldVehicleRemsCount = await db.DailyRemittances.CountAsync(r => r.VehicleId == oldVehicle.Id);
        Assert.Equal(7, oldVehicleRemsCount);
    }

    [Fact]
    public async Task VehicleWithExplicitHistoricalAssignment_StillGeneratesRemittancesForAssignedPastDates()
    {
        using var db = CreateInMemoryDbContext("remittance_historical_assignment_allowed");
        var (remittanceService, _, _) = CreateServices(db);

        var todayEat = FleetLedger.Application.Common.BusinessTime.GetCurrentBusinessDateEat();
        var vehicle = new Vehicle
        {
            RegistrationNumber = "KCC 789C",
            ExpectedDailyRemittance = 12000m,
            Status = VehicleStatus.Active,
            CreatedAt = DateTime.UtcNow
        };
        var driver = new Driver
        {
            FullName = "Backdated Driver",
            NationalId = "77665544",
            PhoneNumber = "0777665544",
            Status = DriverStatus.Active
        };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = todayEat.AddDays(-2),
            Status = AssignmentStatus.Active
        });
        await db.SaveChangesAsync();

        for (int offset = -5; offset <= 0; offset++)
        {
            await remittanceService.GetOrCreateDailyRemittancesForDateAsync(todayEat.AddDays(offset), respectVehicleInceptionDate: true);
        }

        var remDates = await db.DailyRemittances
            .Where(r => r.VehicleId == vehicle.Id)
            .OrderBy(r => r.RemittanceDate)
            .Select(r => r.RemittanceDate.Date)
            .ToListAsync();

        Assert.Equal(new[] { todayEat.AddDays(-2), todayEat.AddDays(-1), todayEat }, remDates);
    }
}
