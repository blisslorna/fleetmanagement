using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class VehicleLevelDailyRemittanceTargetTests
{
    private static FleetLedgerDbContext CreateDb(string name)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(name)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    private static (
        DailyRemittanceService RemittanceService,
        PaymentAllocationService AllocationService,
        DriverAssignmentService AssignmentService,
        ReportService ReportService,
        AuditService AuditService,
        VehicleService VehicleService)
    CreateServices(FleetLedgerDbContext db)
    {
        var audit = new AuditService(db);
        var assignment = new DriverAssignmentService(db, audit);
        var allocation = new PaymentAllocationService(db, audit);
        var remittance = new DailyRemittanceService(db, assignment, audit);
        var report = new ReportService(db);
        var vehicle = new VehicleService(db, audit);
        return (remittance, allocation, assignment, report, audit, vehicle);
    }

    [Fact]
    public async Task SingleDriver_VehicleTargetGoverns_NoDriverTargetObligation()
    {
        using var db = CreateDb("single_driver_target_governs");
        var (remittanceService, _, _, reportService, _, _) = CreateServices(db);

        var vehicle = new Vehicle
        {
            RegistrationNumber = "KDA 001A",
            Make = "Toyota",
            Model = "HiAce",
            ExpectedDailyRemittance = 4000m,
            Status = VehicleStatus.Active
        };
        var driver = new Driver
        {
            FullName = "David Ochieng",
            NationalId = "11002233",
            PhoneNumber = "0711002233",
            Status = DriverStatus.Active
        };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = DateTime.Today.AddDays(-10),
            DailyTarget = 4000m,
            IsActive = true,
            Status = AssignmentStatus.Active
        });
        await db.SaveChangesAsync();

        var date = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(date);
        var rem = remittances.Single(r => r.VehicleId == vehicle.Id);

        // Acceptance Criterion 1: Exactly one daily remittance target per vehicle/date
        Assert.Equal(4000m, rem.EffectiveTarget);
        Assert.Equal(4000m, rem.OutstandingDeficit);

        // Acceptance Criterion 3: Driver has no independent target or personal debt
        var scorecards = await reportService.GetDriverComplianceScorecardsAsync(date, date, driver.Id);
        var sc = scorecards.Single();
        Assert.Equal(0m, sc.CumulativeTarget);
        Assert.Equal(0m, sc.TotalArrears);
    }

    [Fact]
    public async Task MultiDriver_AssigningMultipleDrivers_DoesNotIncreaseVehicleDailyTarget()
    {
        using var db = CreateDb("multidriver_target_not_increased");
        var (remittanceService, _, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle
        {
            RegistrationNumber = "KDA 002B",
            Make = "Toyota",
            Model = "HiAce",
            ExpectedDailyRemittance = 5000m,
            Status = VehicleStatus.Active
        };
        var d1 = new Driver { FullName = "Driver One", NationalId = "101", PhoneNumber = "0701", Status = DriverStatus.Active };
        var d2 = new Driver { FullName = "Driver Two", NationalId = "102", PhoneNumber = "0702", Status = DriverStatus.Active };
        var d3 = new Driver { FullName = "Driver Three", NationalId = "103", PhoneNumber = "0703", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.AddRange(d1, d2, d3);
        await db.SaveChangesAsync();

        var startDate = DateTime.Today.AddDays(-5);
        db.DriverVehicleAssignments.AddRange(
            new DriverVehicleAssignment { DriverId = d1.Id, VehicleId = vehicle.Id, StartDate = startDate, DailyTarget = 5000m, IsActive = true, Status = AssignmentStatus.Active },
            new DriverVehicleAssignment { DriverId = d2.Id, VehicleId = vehicle.Id, StartDate = startDate, DailyTarget = 5000m, IsActive = true, IsCoDriver = true, Status = AssignmentStatus.Active },
            new DriverVehicleAssignment { DriverId = d3.Id, VehicleId = vehicle.Id, StartDate = startDate, DailyTarget = 5000m, IsActive = true, IsCoDriver = true, Status = AssignmentStatus.Active }
        );
        await db.SaveChangesAsync();

        var date = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(date);
        var rem = remittances.Single(r => r.VehicleId == vehicle.Id);

        // Acceptance Criterion 2: Assigning multiple drivers does NOT increase vehicle target
        Assert.Equal(5000m, rem.EffectiveTarget);
        Assert.Equal(5000m, rem.OutstandingDeficit);
    }

    [Fact]
    public async Task MultiDriver_DriverShiftsRecordedOperationally_WithoutPortionFinancialLiabilities()
    {
        using var db = CreateDb("multidriver_shifts_operational_only");
        var (remittanceService, _, _, reportService, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 003C", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var john = new Driver { FullName = "John Shift", NationalId = "301", PhoneNumber = "07301", Status = DriverStatus.Active };
        var mary = new Driver { FullName = "Mary Shift", NationalId = "302", PhoneNumber = "07302", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.AddRange(john, mary);
        await db.SaveChangesAsync();

        var date = DateTime.Today;
        var rem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(date)).Single();

        // Operational shift configuration (Morning & Evening)
        var configResult = await remittanceService.ConfigureDailyShiftsAsync(new ConfigureDailyShiftsDto(
            RemittanceId: rem.Id,
            Shifts:
            [
                new DailyShiftConfigItemDto(john.Id, ShiftType.Morning, IndicativeTarget: 0m, IsDayOff: false),
                new DailyShiftConfigItemDto(mary.Id, ShiftType.Evening, IndicativeTarget: 0m, IsDayOff: false)
            ],
            Reason: "Morning and Evening Operational Shifts",
            ConfiguredBy: "Fleet Manager"
        ));
        Assert.True(configResult.IsSuccess);

        // Vehicle has exactly one target: 3000
        var remDb = await db.DailyRemittances.Include(r => r.DriverShifts).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(3000m, remDb.GetEffectiveTarget());
        Assert.Equal(2, remDb.DriverShifts.Count);
        Assert.All(remDb.DriverShifts, s => Assert.Equal(0m, s.IndicativeTarget));

        // Neither driver has an independent financial target
        var johnCard = (await reportService.GetDriverComplianceScorecardsAsync(date, date, john.Id)).Single();
        var maryCard = (await reportService.GetDriverComplianceScorecardsAsync(date, date, mary.Id)).Single();
        Assert.Equal(0m, johnCard.CumulativeTarget);
        Assert.Equal(0m, maryCard.CumulativeTarget);
        Assert.Equal(0m, johnCard.TotalArrears);
        Assert.Equal(0m, maryCard.TotalArrears);
    }

    [Fact]
    public async Task SplitDeposits_MultipleDepositsSettleSingleVehicleTarget()
    {
        using var db = CreateDb("split_deposits_settle_vehicle_target");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 004D", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var d1 = new Driver { FullName = "Depositor A", NationalId = "401", PhoneNumber = "07401", Status = DriverStatus.Active };
        var d2 = new Driver { FullName = "Depositor B", NationalId = "402", PhoneNumber = "07402", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.AddRange(d1, d2);
        await db.SaveChangesAsync();

        var date = DateTime.Today;
        var rem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(date)).Single();

        // Two distinct confirmed payments deposited for this vehicle
        var pay1 = new Payment { VehicleId = vehicle.Id, DriverId = d1.Id, Amount = 1800m, PaymentDate = date, Status = PaymentStatus.Confirmed };
        var pay2 = new Payment { VehicleId = vehicle.Id, DriverId = d2.Id, Amount = 1200m, PaymentDate = date, Status = PaymentStatus.Confirmed };
        db.Payments.AddRange(pay1, pay2);
        await db.SaveChangesAsync();

        var alloc1 = await allocationService.AutoAllocatePaymentAsync(pay1.Id);
        var alloc2 = await allocationService.AutoAllocatePaymentAsync(pay2.Id);
        Assert.True(alloc1.IsSuccess);
        Assert.True(alloc2.IsSuccess);

        var remDb = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        // Acceptance Criterion 4: Both payments recognized exactly once
        Assert.Equal(3000m, remDb.GetAuthoritativeAllocatedAmount());
        Assert.Equal(0m, remDb.GetAuthoritativeBalance());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, remDb.Status);
    }

    [Fact]
    public async Task PartialPayments_VehicleDeficitCalculatedOnce_NeverDuplicatedAsDriverDebt()
    {
        using var db = CreateDb("partial_payment_not_duplicated_as_debt");
        var (remittanceService, allocationService, _, reportService, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 005E", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var d1 = new Driver { FullName = "Driver Alpha", NationalId = "501", PhoneNumber = "07501", Status = DriverStatus.Active };
        var d2 = new Driver { FullName = "Driver Beta", NationalId = "502", PhoneNumber = "07502", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.AddRange(d1, d2);
        await db.SaveChangesAsync();

        var date = DateTime.Today;
        var rem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(date)).Single();

        // Operational shift with both drivers
        await remittanceService.ConfigureDailyShiftsAsync(new ConfigureDailyShiftsDto(
            rem.Id,
            [
                new DailyShiftConfigItemDto(d1.Id, ShiftType.Morning, 0m, false),
                new DailyShiftConfigItemDto(d2.Id, ShiftType.Evening, 0m, false)
            ]
        ));

        // Only 2,000 remitted (1,000 deficit on vehicle)
        var pay = new Payment { VehicleId = vehicle.Id, DriverId = d1.Id, Amount = 2000m, PaymentDate = date, Status = PaymentStatus.Confirmed };
        db.Payments.Add(pay);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(pay.Id);

        // Vehicle outstanding balance is calculated once: 1,000
        var remDb = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(1000m, remDb.GetAuthoritativeBalance());
        Assert.Equal(DailyRemittanceStatus.Underpaid, remDb.Status);

        // Acceptance Criterion 5: Deficit is NEVER duplicated across drivers as personal debts
        var card1 = (await reportService.GetDriverComplianceScorecardsAsync(date, date, d1.Id)).Single();
        var card2 = (await reportService.GetDriverComplianceScorecardsAsync(date, date, d2.Id)).Single();
        Assert.Equal(0m, card1.TotalArrears);
        Assert.Equal(0m, card2.TotalArrears);
        Assert.Equal(0m, card1.TotalArrears + card2.TotalArrears);
    }

    [Fact]
    public async Task Overpayments_SurplusRecognizedAtVehicleLevel()
    {
        using var db = CreateDb("overpayments_vehicle_surplus");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 006F", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver Surplus", NationalId = "601", PhoneNumber = "07601", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var date = DateTime.Today;
        var rem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(date)).Single();

        var pay = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 4500m, PaymentDate = date, Status = PaymentStatus.Confirmed };
        db.Payments.Add(pay);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(pay.Id);

        var remDb = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(3000m, remDb.GetAuthoritativeAllocatedAmount());
        Assert.Equal(0m, remDb.GetAuthoritativeBalance());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, remDb.Status);

        var prep = await db.VehiclePrepayments.SingleAsync(vp => vp.SourcePaymentId == pay.Id);
        Assert.Equal(1500m, prep.AvailableAmount);
        Assert.Equal(1500m, prep.LiabilityBalance);
    }

    [Fact]
    public async Task HistoricalArrears_SurplusSettlesHistoricalArrearsOnSameVehicle_FIFO()
    {
        using var db = CreateDb("historical_arrears_settled_fifo");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 007G", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver FIFO", NationalId = "701", PhoneNumber = "07701", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var day1 = DateTime.Today.AddDays(-1);
        var day2 = DateTime.Today;

        // Day 1: Remittance underpaid by 1,000 (vehicle target 3,000, 2,000 paid)
        var rem1 = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(day1)).Single();
        var pDay1 = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 2000m, PaymentDate = day1, Status = PaymentStatus.Confirmed };
        db.Payments.Add(pDay1);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(pDay1.Id);

        // Day 2: Remittance target 3,000
        var rem2 = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(day2)).Single();

        // Deposit on Day 2: 4,000 (covers Day 2's 3,000 + 1,000 historical arrears on Day 1)
        var pDay2 = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 4000m, PaymentDate = day2, Status = PaymentStatus.Confirmed };
        db.Payments.Add(pDay2);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(pDay2.Id);

        var rem1Db = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem1.Id);
        var rem2Db = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem2.Id);

        // Day 1 deficit is fully settled via FIFO allocation
        Assert.Equal(3000m, rem1Db.GetAuthoritativeAllocatedAmount());
        Assert.Equal(0m, rem1Db.GetAuthoritativeBalance());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, rem1Db.Status);

        // Day 2 target is also fully settled
        Assert.Equal(3000m, rem2Db.GetAuthoritativeAllocatedAmount());
        Assert.Equal(0m, rem2Db.GetAuthoritativeBalance());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, rem2Db.Status);
    }

    [Fact]
    public async Task Reversals_ReversingAllocationRestoresVehicleDeficitAccurately()
    {
        using var db = CreateDb("reversal_restores_vehicle_deficit");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 008H", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver Reversal", NationalId = "801", PhoneNumber = "07801", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var date = DateTime.Today;
        var rem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(date)).Single();

        var pay = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 3000m, PaymentDate = date, Status = PaymentStatus.Confirmed };
        db.Payments.Add(pay);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(pay.Id);

        // Reverse the payment allocations
        var revResult = await allocationService.ReversePaymentAllocationsAsync(pay.Id, "Erroneous payment allocation reversal", "Audit Manager");
        Assert.True(revResult.IsSuccess);

        var remDb = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(0m, remDb.GetAuthoritativeAllocatedAmount());
        Assert.Equal(3000m, remDb.GetAuthoritativeBalance());
        Assert.Equal(DailyRemittanceStatus.Pending, remDb.Status);
    }

    [Fact]
    public async Task PreventDuplicateDailyRemittance_ForSameVehicleAndDate()
    {
        using var db = CreateDb("prevent_duplicate_daily_remittances");
        var (remittanceService, _, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 009I", ExpectedDailyRemittance = 3500m, Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var date = DateTime.Today;
        var firstCall = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(date);
        var secondCall = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(date);

        // Invariant: Exactly one remittance record for that vehicle and date
        Assert.Single(firstCall.Where(r => r.VehicleId == vehicle.Id));
        Assert.Single(secondCall.Where(r => r.VehicleId == vehicle.Id));
        Assert.Equal(firstCall.Single(r => r.VehicleId == vehicle.Id).Id, secondCall.Single(r => r.VehicleId == vehicle.Id).Id);

        var countInDb = await db.DailyRemittances.CountAsync(r => r.VehicleId == vehicle.Id && r.RemittanceDate == date.Date);
        Assert.Equal(1, countInDb);
    }
}
