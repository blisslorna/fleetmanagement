using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.BankIntegration;
using FleetLedger.Infrastructure.BankIntegration.Parsers;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class FleetLedgerFinancialSimplificationTests
{
    private class NullLogger : IAppLogger
    {
        public void LogInfo(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogWarning(string message, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogError(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
        public void LogCritical(string message, Exception? exception = null, string service = "System", string operation = "General", string? performedBy = null) { }
    }

    private static FleetLedgerDbContext CreateDb(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    private static (
        DailyRemittanceService remittanceService,
        PaymentAllocationService allocationService,
        DriverAssignmentService assignmentService,
        BankReconciliationService reconService,
        DashboardService dashboardService,
        AuditService auditService
    ) CreateServices(FleetLedgerDbContext db)
    {
        var auditService = new AuditService(db);
        var assignmentService = new DriverAssignmentService(db, auditService);
        var allocationService = new PaymentAllocationService(db, auditService);
        var remittanceService = new DailyRemittanceService(db, assignmentService, auditService);
        var driverService = new DriverService(db, auditService);
        var resolutionService = new PaymentResolutionService(db, assignmentService, auditService);
        var csvParser = new ProfileDrivenCsvParser();
        var factory = new BankStatementParserFactory(csvParser);
        var notificationService = new NotificationService(db, new NullLogger());
        var reconService = new BankReconciliationService(db, factory, resolutionService, driverService, allocationService, notificationService);
        var dashboardService = new DashboardService(db);

        return (remittanceService, allocationService, assignmentService, reconService, dashboardService, auditService);
    }

    // =========================================================================
    // CATEGORY A: VEHICLE TARGET TESTS & SHIFT MANAGEMENT
    // =========================================================================

    [Fact]
    public async Task CategoryA_01_OneVehicle_OneDriver_FullDayTarget()
    {
        // Invariant 1 & 4: Single vehicle obligation of 3,000 KES
        using var db = CreateDb("catA_01");
        var (remittanceService, _, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = today.AddDays(-1),
            ShiftType = ShiftType.FullDay,
            DailyTarget = 3000m,
            Status = AssignmentStatus.Active
        });
        await db.SaveChangesAsync();

        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances.Single(r => r.VehicleId == vehicle.Id);

        Assert.Equal(3000m, rem.OriginalTarget);
        Assert.Equal(3000m, rem.EffectiveTarget);
        Assert.Equal(3000m, rem.OutstandingDeficit);
        Assert.Equal(DailyRemittanceStatus.Pending, rem.Status);
    }

    [Fact]
    public async Task CategoryA_02_OneVehicle_TwoDrivers_SharingTarget_DoesNotDoubleObligation()
    {
        // Mandatory Rule: A vehicle's daily target must never be multiplied by the number of assigned drivers.
        using var db = CreateDb("catA_02");
        var (remittanceService, _, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var john = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        var mary = new Driver { FullName = "Mary Wanjiku", NationalId = "22222222", PhoneNumber = "0722222222", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.AddRange(john, mary);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = john.Id,
            VehicleId = vehicle.Id,
            StartDate = today.AddDays(-1),
            ShiftType = ShiftType.Morning,
            DailyTarget = 1500m,
            Status = AssignmentStatus.Active,
            IsCoDriver = false
        });
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = mary.Id,
            VehicleId = vehicle.Id,
            StartDate = today.AddDays(-1),
            ShiftType = ShiftType.Evening,
            DailyTarget = 1500m,
            Status = AssignmentStatus.Active,
            IsCoDriver = true
        });
        await db.SaveChangesAsync();

        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        
        // Assert: Exactly ONE remittance record for KDA 123A
        var remList = remittances.Where(r => r.VehicleId == vehicle.Id).ToList();
        Assert.Single(remList);

        var rem = remList[0];
        Assert.Equal(3000m, rem.OriginalTarget);
        Assert.Equal(3000m, rem.EffectiveTarget);
        Assert.Equal(2, rem.DriverShifts?.Count);
        Assert.Contains(rem.DriverShifts!, s => s.DriverId == john.Id && s.ShiftType == ShiftType.Morning);
        Assert.Contains(rem.DriverShifts!, s => s.DriverId == mary.Id && s.ShiftType == ShiftType.Evening);
    }

    [Fact]
    public async Task CategoryA_03_TwoDrivers_EqualHalfDayPortions()
    {
        using var db = CreateDb("catA_03");
        var (remittanceService, _, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var john = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        var mary = new Driver { FullName = "Mary Wanjiku", NationalId = "22222222", PhoneNumber = "0722222222", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.AddRange(john, mary);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances.Single(r => r.VehicleId == vehicle.Id);

        // Configure shifts: John 1,500, Mary 1,500
        var configDto = new ConfigureDailyShiftsDto(
            RemittanceId: rem.Id,
            Shifts:
            [
                new DailyShiftConfigItemDto(john.Id, ShiftType.HalfDay, 1500m),
                new DailyShiftConfigItemDto(mary.Id, ShiftType.HalfDay, 1500m)
            ],
            ConfiguredBy: "Owner"
        );

        var result = await remittanceService.ConfigureDailyShiftsAsync(configDto);
        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value!.DriverShifts?.Count);
        Assert.Equal(3000m, result.Value!.Remittance.EffectiveTarget);
        Assert.Equal(1500m, result.Value!.DriverShifts!.First(s => s.DriverId == john.Id).IndicativeTarget);
        Assert.Equal(1500m, result.Value!.DriverShifts!.First(s => s.DriverId == mary.Id).IndicativeTarget);
    }

    [Fact]
    public async Task CategoryA_04_TwoDrivers_UnequalApprovedPortions()
    {
        using var db = CreateDb("catA_04");
        var (remittanceService, _, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var john = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        var mary = new Driver { FullName = "Mary Wanjiku", NationalId = "22222222", PhoneNumber = "0722222222", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.AddRange(john, mary);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances.Single(r => r.VehicleId == vehicle.Id);

        // Unequal: John 2,000, Mary 1,000 (total = 3,000)
        var configDto = new ConfigureDailyShiftsDto(
            RemittanceId: rem.Id,
            Shifts:
            [
                new DailyShiftConfigItemDto(john.Id, ShiftType.Morning, 2000m),
                new DailyShiftConfigItemDto(mary.Id, ShiftType.Evening, 1000m)
            ]
        );

        var result = await remittanceService.ConfigureDailyShiftsAsync(configDto);
        Assert.True(result.IsSuccess);
        Assert.Equal(3000m, result.Value!.Remittance.EffectiveTarget);
    }

    [Fact]
    public async Task CategoryA_05_TwoDrivers_PortionsExceedVehicleTarget_Rejected()
    {
        // Rule: The combined driver portions do not exceed the approved vehicle target unless an authorized target change is recorded.
        using var db = CreateDb("catA_05");
        var (remittanceService, _, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var john = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        var mary = new Driver { FullName = "Mary Wanjiku", NationalId = "22222222", PhoneNumber = "0722222222", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.AddRange(john, mary);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances.Single(r => r.VehicleId == vehicle.Id);

        // Excess: 2,000 + 1,500 = 3,500 > 3,000
        var configDto = new ConfigureDailyShiftsDto(
            RemittanceId: rem.Id,
            Shifts:
            [
                new DailyShiftConfigItemDto(john.Id, ShiftType.Morning, 2000m),
                new DailyShiftConfigItemDto(mary.Id, ShiftType.Evening, 1500m)
            ]
        );

        var result = await remittanceService.ConfigureDailyShiftsAsync(configDto);
        Assert.False(result.IsSuccess);
        Assert.Contains("exceeds vehicle target", result.ErrorMessage);
    }

    [Fact]
    public async Task CategoryA_06_OneDriver_DayOff_WhileOtherOperates_VehicleTargetNotReduced()
    {
        // Rule: A driver day off must not automatically reduce or eliminate the vehicle target.
        using var db = CreateDb("catA_06");
        var (remittanceService, _, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var john = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        var mary = new Driver { FullName = "Mary Wanjiku", NationalId = "22222222", PhoneNumber = "0722222222", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.AddRange(john, mary);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances.Single(r => r.VehicleId == vehicle.Id);

        // Mary has DayOff (0 target), John operates full day (3,000 target)
        var configDto = new ConfigureDailyShiftsDto(
            RemittanceId: rem.Id,
            Shifts:
            [
                new DailyShiftConfigItemDto(john.Id, ShiftType.FullDay, 3000m, IsDayOff: false),
                new DailyShiftConfigItemDto(mary.Id, ShiftType.DayOff, 0m, IsDayOff: true)
            ]
        );

        var result = await remittanceService.ConfigureDailyShiftsAsync(configDto);
        Assert.True(result.IsSuccess);
        Assert.Equal(3000m, result.Value!.Remittance.EffectiveTarget);
        Assert.True(result.Value!.DriverShifts!.First(s => s.DriverId == mary.Id).IsDayOff);
    }

    [Fact]
    public async Task CategoryA_07_VehicleNotOperating_ExplicitExemptionWithReason()
    {
        // Rule: If vehicle genuinely does not operate, record non-operating exemption with reason.
        using var db = CreateDb("catA_07");
        var (remittanceService, _, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances.Single(r => r.VehicleId == vehicle.Id);

        var exemptResult = await remittanceService.SetRemittanceExemptStatusAsync(new ExemptRemittanceDto(
            RemittanceId: rem.Id,
            Reason: "Scheduled maintenance / Engine overhaul"
        ));

        Assert.True(exemptResult.IsSuccess);
        var detail = await remittanceService.GetRemittanceDetailAsync(rem.Id);
        Assert.Equal(DailyRemittanceStatus.Exempted, detail.Value!.Remittance.Status);
        Assert.Contains("Scheduled maintenance", detail.Value!.Remittance.Notes);
    }

    [Fact]
    public async Task CategoryA_08_VehicleTargetAdjustedAfterGeneration_NonDestructive()
    {
        using var db = CreateDb("catA_08");
        var (remittanceService, _, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances.Single(r => r.VehicleId == vehicle.Id);

        // Adjust target +500 due to holiday route surge
        var adjResult = await remittanceService.AdjustDailyTargetAsync(new UpdateRemittanceTargetDto(
            RemittanceId: rem.Id,
            AdjustmentAmount: 500m,
            Reason: "Holiday fare surge agreed with owner",
            AdjustedBy: "Owner"
        ));

        Assert.True(adjResult.IsSuccess);
        Assert.Equal(3000m, adjResult.Value!.OriginalTarget);
        Assert.Equal(3500m, adjResult.Value!.EffectiveTarget);
        Assert.Equal(500m, adjResult.Value!.TotalAdjustments);
        Assert.Equal(3500m, adjResult.Value!.OutstandingDeficit);
    }

    [Fact]
    public async Task CategoryA_09_RepeatedDailyGeneration_IsIdempotent()
    {
        // Invariant 1: Exactly one daily remittance per vehicle and operating date
        using var db = CreateDb("catA_09");
        var (remittanceService, _, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var run1 = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var run2 = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var run3 = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);

        Assert.Single(run1);
        Assert.Single(run2);
        Assert.Single(run3);
        Assert.Equal(run1[0].Id, run2[0].Id);
        Assert.Equal(run2[0].Id, run3[0].Id);

        var countInDb = await db.DailyRemittances.CountAsync(r => r.VehicleId == vehicle.Id && r.RemittanceDate == today);
        Assert.Equal(1, countInDb);
    }

    // =========================================================================
    // CATEGORY B: BANK DEPOSIT RECONCILIATION & DEPOSITOR ATTRIBUTION
    // =========================================================================

    [Fact]
    public async Task CategoryB_01_JohnDepositsFullTarget_VehiclePaid_MaryNotDemanded()
    {
        // Core Mandatory Scenario:
        // Vehicle target = 3,000 KES. John & Mary both work. John deposits full 3,000.
        // Expected:
        // - Bank transaction recorded once.
        // - John recorded as depositor.
        // - Vehicle outstanding balance = 0.
        // - Vehicle status = FullyPaid.
        // - Mary is NOT demanded another 1,500.
        using var db = CreateDb("catB_01");
        var (remittanceService, allocationService, _, reconService, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var john = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        var mary = new Driver { FullName = "Mary Wanjiku", NationalId = "22222222", PhoneNumber = "0722222222", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.AddRange(john, mary);
        db.DriverPaymentNames.Add(new DriverPaymentName { DriverId = john.Id, RecognizedName = "JOHN KAMAU", NormalizedName = "JOHN KAMAU" });
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances.Single();

        // Configure morning & evening shifts
        await remittanceService.ConfigureDailyShiftsAsync(new ConfigureDailyShiftsDto(
            RemittanceId: rem.Id,
            Shifts:
            [
                new DailyShiftConfigItemDto(john.Id, ShiftType.Morning, 1500m),
                new DailyShiftConfigItemDto(mary.Id, ShiftType.Evening, 1500m)
            ]
        ));

        // John deposits 3,000 KES
        var payment = new Payment
        {
            VehicleId = vehicle.Id,
            DriverId = john.Id, // Depositor is John
            Amount = 3000m,
            PaymentDate = today,
            Status = PaymentStatus.Confirmed
        };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        // Auto-allocate payment to vehicle remittance
        var allocResult = await allocationService.AutoAllocatePaymentAsync(payment.Id);
        Assert.True(allocResult.IsSuccess);

        // Check vehicle remittance
        var detail = await remittanceService.GetRemittanceDetailAsync(rem.Id);
        var updatedRem = detail.Value!.Remittance;

        Assert.Equal(3000m, updatedRem.AuthoritativeReceivedAmount);
        Assert.Equal(0m, updatedRem.OutstandingDeficit);
        Assert.Equal(DailyRemittanceStatus.FullyPaid, updatedRem.Status);

        // Verify John recorded as depositor on payment
        var dbPayment = await db.Payments.FindAsync(payment.Id);
        Assert.Equal(john.Id, dbPayment!.DriverId);

        // Verify Mary's shift is retained for accountability, but no secondary vehicle debt exists
        Assert.Equal(2, detail.Value!.DriverShifts?.Count);
        Assert.Equal(0m, updatedRem.OutstandingDeficit);
    }

    [Fact]
    public async Task CategoryB_02_JohnAndMary_EachDeposit1500_VehicleFullyPaid()
    {
        // John deposits 1,500; Mary deposits 1,500. Combined = 3,000. Balance = 0.
        using var db = CreateDb("catB_02");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var john = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        var mary = new Driver { FullName = "Mary Wanjiku", NationalId = "22222222", PhoneNumber = "0722222222", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.AddRange(john, mary);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances.Single();

        // John deposits 1,500
        var p1 = new Payment { VehicleId = vehicle.Id, DriverId = john.Id, Amount = 1500m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(p1);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(p1.Id);

        var midDetail = await remittanceService.GetRemittanceDetailAsync(rem.Id);
        Assert.Equal(1500m, midDetail.Value!.Remittance.AuthoritativeReceivedAmount);
        Assert.Equal(1500m, midDetail.Value!.Remittance.OutstandingDeficit);
        Assert.Equal(DailyRemittanceStatus.Underpaid, midDetail.Value!.Remittance.Status);

        // Mary deposits 1,500
        var p2 = new Payment { VehicleId = vehicle.Id, DriverId = mary.Id, Amount = 1500m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(p2);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(p2.Id);

        var finalDetail = await remittanceService.GetRemittanceDetailAsync(rem.Id);
        Assert.Equal(3000m, finalDetail.Value!.Remittance.AuthoritativeReceivedAmount);
        Assert.Equal(0m, finalDetail.Value!.Remittance.OutstandingDeficit);
        Assert.Equal(DailyRemittanceStatus.FullyPaid, finalDetail.Value!.Remittance.Status);
    }

    [Fact]
    public async Task CategoryB_03_JohnDeposits2000_MaryDeposits500_VehicleOutstanding500()
    {
        using var db = CreateDb("catB_03");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var john = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        var mary = new Driver { FullName = "Mary Wanjiku", NationalId = "22222222", PhoneNumber = "0722222222", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.AddRange(john, mary);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances.Single();

        var p1 = new Payment { VehicleId = vehicle.Id, DriverId = john.Id, Amount = 2000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        var p2 = new Payment { VehicleId = vehicle.Id, DriverId = mary.Id, Amount = 500m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.AddRange(p1, p2);
        await db.SaveChangesAsync();

        await allocationService.AutoAllocatePaymentAsync(p1.Id);
        await allocationService.AutoAllocatePaymentAsync(p2.Id);

        var detail = await remittanceService.GetRemittanceDetailAsync(rem.Id);
        Assert.Equal(2500m, detail.Value!.Remittance.AuthoritativeReceivedAmount);
        Assert.Equal(500m, detail.Value!.Remittance.OutstandingDeficit);
        Assert.Equal(DailyRemittanceStatus.Underpaid, detail.Value!.Remittance.Status);
    }

    [Fact]
    public async Task CategoryB_04_JohnDeposits4000_Against3000Target_SurplusTrackedExplicitly()
    {
        // Invariant 7: Excess payment is explicitly accounted for as surplus, not lost or misclassified
        using var db = CreateDb("catB_04");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var john = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(john);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances.Single();

        var payment = new Payment { VehicleId = vehicle.Id, DriverId = john.Id, Amount = 4000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        await allocationService.AutoAllocatePaymentAsync(payment.Id);

        var detail = await remittanceService.GetRemittanceDetailAsync(rem.Id);
        Assert.Equal(3000m, detail.Value!.Remittance.AuthoritativeReceivedAmount);
        Assert.Equal(0m, detail.Value!.Remittance.OutstandingDeficit);
        Assert.Equal(0m, detail.Value!.Remittance.DailySurplus);
        Assert.Equal(DailyRemittanceStatus.FullyPaid, detail.Value!.Remittance.Status);

        var prep = await db.VehiclePrepayments.SingleAsync(vp => vp.SourcePaymentId == payment.Id);
        Assert.Equal(1000m, prep.AvailableAmount);
        Assert.Equal(1000m, prep.LiabilityBalance);
        Assert.Equal(PrepaymentAccountingCodes.VehiclePrepaymentLiabilityAccount, prep.LiabilityAccountCode);
    }

    [Fact]
    public async Task CategoryB_05_DepositArrivesAfterDayClosed_SettlesHistoricalRemittance()
    {
        using var db = CreateDb("catB_05");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var john = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(john);
        await db.SaveChangesAsync();

        var pastDate = DateTime.Today.AddDays(-2);
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(pastDate);
        var rem = remittances.Single();

        // Close the operating day
        await remittanceService.CloseOperatingDayAsync(pastDate);
        var closedRem = (await remittanceService.GetRemittanceDetailAsync(rem.Id)).Value!.Remittance;
        Assert.Equal(DailyRemittanceDayStatus.Closed, closedRem.DayStatus);
        Assert.Equal(DailyRemittanceStatus.Underpaid, closedRem.Status);

        // Late payment arrives today for that past date
        var latePayment = new Payment { VehicleId = vehicle.Id, DriverId = john.Id, Amount = 3000m, PaymentDate = pastDate, Status = PaymentStatus.Confirmed };
        db.Payments.Add(latePayment);
        await db.SaveChangesAsync();

        var allocResult = await allocationService.AutoAllocatePaymentAsync(latePayment.Id);
        Assert.True(allocResult.IsSuccess);

        var updatedRem = (await remittanceService.GetRemittanceDetailAsync(rem.Id)).Value!.Remittance;
        Assert.Equal(3000m, updatedRem.AuthoritativeReceivedAmount);
        Assert.Equal(0m, updatedRem.OutstandingDeficit);
        Assert.Equal(DailyRemittanceStatus.FullyPaid, updatedRem.Status);
    }

    [Fact]
    public async Task CategoryB_06_PaymentReversal_RestoresRemittanceOutstandingBalance()
    {
        // Invariant 10: Allocation reversal restores authoritative balance non-destructively
        using var db = CreateDb("catB_06");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var john = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(john);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances.Single();

        var payment = new Payment { VehicleId = vehicle.Id, DriverId = john.Id, Amount = 3000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        var allocResult = await allocationService.AutoAllocatePaymentAsync(payment.Id);
        int allocationId = allocResult.Value!.AllocationId;

        // Vehicle is fully paid
        var paidDetail = await remittanceService.GetRemittanceDetailAsync(rem.Id);
        Assert.Equal(0m, paidDetail.Value!.Remittance.OutstandingDeficit);

        // Reverse allocation
        var revResult = await allocationService.ReversePaymentAllocationsAsync(payment.Id, "Bank deposit bounce / Chargeback", "Owner");
        Assert.True(revResult.IsSuccess);

        // Outstanding balance restored
        var restoredDetail = await remittanceService.GetRemittanceDetailAsync(rem.Id);
        Assert.Equal(0m, restoredDetail.Value!.Remittance.AuthoritativeReceivedAmount);
        Assert.Equal(3000m, restoredDetail.Value!.Remittance.OutstandingDeficit);
        Assert.Equal(DailyRemittanceStatus.Pending, restoredDetail.Value!.Remittance.Status);
    }

    // =========================================================================
    // CATEGORY C: OUTSTANDING BALANCE ACCURACY TESTS
    // =========================================================================

    [Theory]
    [InlineData(0, 3000, 0)]
    [InlineData(1000, 2000, 0)]
    [InlineData(2500, 500, 0)]
    [InlineData(3000, 0, 0)]
    [InlineData(4000, 0, 1000)]
    public async Task CategoryC_OutstandingBalanceProgression(decimal depositAmount, decimal expectedOutstanding, decimal expectedSurplus)
    {
        // Vehicle target = 3,000 KES
        using var db = CreateDb($"catC_{depositAmount}");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances.Single();

        if (depositAmount > 0)
        {
            var p = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = depositAmount, PaymentDate = today, Status = PaymentStatus.Confirmed };
            db.Payments.Add(p);
            await db.SaveChangesAsync();
            await allocationService.AutoAllocatePaymentAsync(p.Id);
        }

        var detail = await remittanceService.GetRemittanceDetailAsync(rem.Id);
        Assert.Equal(Math.Min(depositAmount, 3000m), detail.Value!.Remittance.AuthoritativeReceivedAmount);
        Assert.Equal(expectedOutstanding, detail.Value!.Remittance.OutstandingDeficit);
        Assert.Equal(0m, detail.Value!.Remittance.DailySurplus);
        if (expectedSurplus > 0m)
        {
            var prep = await db.VehiclePrepayments.SingleAsync(vp => vp.VehicleId == vehicle.Id);
            Assert.Equal(expectedSurplus, prep.AvailableAmount);
        }
    }

    // =========================================================================
    // CATEGORY D: ARREARS & HISTORICAL ALLOCATION TESTS
    // =========================================================================

    [Fact]
    public async Task CategoryD_01_DepositSettlesTodayTarget_AndSettlesOlderRemittanceFIFO()
    {
        using var db = CreateDb("catD_01");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var yesterday = DateTime.Today.AddDays(-1);
        var today = DateTime.Today;

        // Yesterday's remittance has 1,000 deficit (received 2,000)
        var remYesterday = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(yesterday)).Single();
        var pYesterday = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 2000m, PaymentDate = yesterday, Status = PaymentStatus.Confirmed };
        db.Payments.Add(pYesterday);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(pYesterday.Id);

        // Today's remittance
        var remToday = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today)).Single();

        // Today deposit of 4,000 arrived: 3,000 settles today, 1,000 settles yesterday's FIFO arrears
        var pToday = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 4000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(pToday);
        await db.SaveChangesAsync();
        var allocResult = await allocationService.AutoAllocatePaymentAsync(pToday.Id);

        Assert.True(allocResult.IsSuccess);
        var activeAllocs = await db.PaymentAllocations.Where(a => a.PaymentId == pToday.Id && a.Status == PaymentAllocationStatus.Active).ToListAsync();
        Assert.Equal(2, activeAllocs.Count);

        // Today is fully paid (0 deficit)
        var detailToday = await remittanceService.GetRemittanceDetailAsync(remToday.Id);
        Assert.Equal(3000m, detailToday.Value!.Remittance.AuthoritativeReceivedAmount);
        Assert.Equal(0m, detailToday.Value!.Remittance.OutstandingDeficit);

        // Yesterday is also fully paid (2,000 + 1,000 = 3,000)
        var detailYesterday = await remittanceService.GetRemittanceDetailAsync(remYesterday.Id);
        Assert.Equal(3000m, detailYesterday.Value!.Remittance.AuthoritativeReceivedAmount);
        Assert.Equal(0m, detailYesterday.Value!.Remittance.OutstandingDeficit);
        Assert.Equal(DailyRemittanceStatus.FullyPaid, detailYesterday.Value!.Remittance.Status);
    }

    [Fact]
    public async Task CategoryD_02_DriverChangesVehicles_ArrearsRemainOnOriginalVehicle()
    {
        // Rule: Arrears belong to the vehicle obligation, not duplicated as personal debts across vehicle switches.
        using var db = CreateDb("catD_02");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var v1 = new Vehicle { RegistrationNumber = "KDA 100A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var v2 = new Vehicle { RegistrationNumber = "KDB 200B", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        db.Vehicles.AddRange(v1, v2);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var yesterday = DateTime.Today.AddDays(-1);
        var today = DateTime.Today;

        // V1 had 3,000 deficit yesterday
        var remV1 = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(yesterday)).Single(r => r.VehicleId == v1.Id);

        // Today driver moved to V2 and deposits 3,000 for V2
        var remV2 = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today)).Single(r => r.VehicleId == v2.Id);
        var pV2 = new Payment { VehicleId = v2.Id, DriverId = driver.Id, Amount = 3000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(pV2);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(pV2.Id);

        // V2's payment settles V2's oldest unpaid obligation (yesterday) first via arrears-first FIFO
        var remV2Yesterday = await db.DailyRemittances.SingleAsync(r => r.VehicleId == v2.Id && r.RemittanceDate == yesterday);
        var detailV2Yesterday = await remittanceService.GetRemittanceDetailAsync(remV2Yesterday.Id);
        Assert.Equal(0m, detailV2Yesterday.Value!.Remittance.OutstandingDeficit);

        // V1 arrears were NOT settled by V2's payment (Vehicle isolation enforced)
        var detailV1 = await remittanceService.GetRemittanceDetailAsync(remV1.Id);
        Assert.Equal(3000m, detailV1.Value!.Remittance.OutstandingDeficit);
    }

    // =========================================================================
    // CATEGORY E: FINANCIAL REPORTS & CROSS-SCREEN CONSISTENCY
    // =========================================================================

    [Fact]
    public async Task CategoryE_CrossScreenConsistency_Dashboard_VehicleDetails_RemittanceSummary_Agree()
    {
        // Invariant 12: Every dashboard and report uses consistent financial definitions
        using var db = CreateDb("catE_01");
        var (remittanceService, allocationService, _, _, dashboardService, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.UtcNow.Date;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances.Single();

        // 2,000 deposit
        var p = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 2000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(p);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(p.Id);

        // 1. Remittance detail screen
        var remDetail = (await remittanceService.GetRemittanceDetailAsync(rem.Id)).Value!.Remittance;
        // 2. Daily summary
        var dailySummary = await remittanceService.GetFleetDailySummaryAsync(today);
        // 3. Vehicle financial position
        var vPos = await remittanceService.GetVehicleFinancialPositionAsync(vehicle.Id, today, today);
        // 4. Dashboard summary
        var dashboard = await dashboardService.GetDashboardSummaryAsync();

        // Assert: All 4 screens agree on Expected (3,000), Allocated (2,000), and Outstanding (1,000)
        Assert.Equal(3000m, remDetail.EffectiveTarget);
        Assert.Equal(2000m, remDetail.AuthoritativeReceivedAmount);
        Assert.Equal(1000m, remDetail.OutstandingDeficit);

        Assert.Equal(3000m, dailySummary.TotalEffectiveTarget);
        Assert.Equal(2000m, dailySummary.TotalAllocatedRemittance);
        Assert.Equal(1000m, dailySummary.TotalDeficit);

        Assert.Equal(2000m, vPos.TotalAllocatedRemittance);
        Assert.Equal(1000m, vPos.CumulativeOutstandingDeficit);

        var kpiReceived = dashboard.Kpis.First(k => k.Title == "TODAY'S RECEIVED").Value;
        var kpiOutstanding = dashboard.Kpis.First(k => k.Title == "OUTSTANDING").Value;
        Assert.Contains("2,000.00", kpiReceived);
        Assert.Contains("1,000.00", kpiOutstanding);
    }

    [Fact]
    public async Task CategoryE_NoDoubleCounting_UnmatchedBankTransactionsExcludedFromRemittanceRevenue()
    {
        using var db = CreateDb("catE_02");
        var (remittanceService, _, _, _, dashboardService, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var today = DateTime.UtcNow.Date;
        await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);

        // Add unmatched bank transaction
        var batch = new BankImportBatch { BatchReference = "BATCH-001", FileName = "stmt.csv", ImportDate = DateTime.UtcNow, BankName = "Coop Bank", TotalRecords = 1, Status = ImportBatchStatus.Completed };
        db.BankImportBatches.Add(batch);
        await db.SaveChangesAsync();

        db.BankTransactions.Add(new BankTransaction
        {
            BatchId = batch.Id,
            ExternalTransactionReference = "TX-UNMATCHED-1",
            TransactionDate = today,
            Amount = 3000m,
            DepositorName = "UNKNOWN PERSON",
            Status = BankTransactionStatus.Unmatched
        });
        await db.SaveChangesAsync();

        // Remittance allocated amount must remain 0 (unmatched bank transactions are NOT counted as revenue)
        var fleetSummary = await remittanceService.GetFleetDailySummaryAsync(today);
        Assert.Equal(0m, fleetSummary.TotalAllocatedRemittance);
        Assert.Equal(3000m, fleetSummary.TotalDeficit);
    }

    // =========================================================================
    // CATEGORY F: ALL 12 FINANCIAL INVARIANTS EXPLICIT VERIFICATION
    // =========================================================================

    [Fact]
    public async Task Invariant03_AllocationLimit_TotalAllocationsNeverExceedPayment()
    {
        // Invariant 3: Total active allocations against a payment cannot exceed payment amount
        using var db = CreateDb("inv_03");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 5000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var rem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today)).Single();

        var payment = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 2000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        // Allocate 2,000
        var a1 = await allocationService.AllocatePaymentAsync(payment.Id, rem.Id, 2000m);
        Assert.True(a1.IsSuccess);

        // Attempt to allocate another 500 from the same 2,000 payment -> Must fail
        var a2 = await allocationService.AllocatePaymentAsync(payment.Id, rem.Id, 500m);
        Assert.False(a2.IsSuccess);
        Assert.Contains("Remaining unallocated payment is only KES 0.00", a2.ErrorMessage);
    }

    [Fact]
    public async Task Invariant11_CacheConsistency_RebuildAllocationsCache_RestoresTrueState()
    {
        // Invariant 11: Cached allocation totals reconcile 100% with authoritative active allocation records
        using var db = CreateDb("inv_11");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "John Kamau", NationalId = "11111111", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var rem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today)).Single();

        var p = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 3000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(p);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(p.Id);

        // Simulate a corrupted cache value in the database
        var remEntity = await db.DailyRemittances.FindAsync(rem.Id);
        remEntity!.CachedAllocatedAmount = 9999m;
        await db.SaveChangesAsync();

        // Rebuild cache
        var rebuildResult = await remittanceService.RebuildAllocationsCacheAsync();
        Assert.True(rebuildResult.IsSuccess);
        Assert.Equal(1, rebuildResult.Value);

        // Cache matches authoritative sum (3,000)
        var correctedRem = await db.DailyRemittances.FindAsync(rem.Id);
        Assert.Equal(3000m, correctedRem!.CachedAllocatedAmount);
        Assert.Equal(DailyRemittanceStatus.FullyPaid, correctedRem.Status);
    }

    [Fact]
    public async Task AuditSpecialCase_Target3000_Deposit4000_CountedExactlyOnce_Surplus1000()
    {
        // Special Audit Case: KSh 3,000 vehicle target and KSh 4,000 confirmed bank deposit.
        // Expected: Bank cash received = 4,000; Target = 3,000; Outstanding = 0; Surplus = 1,000;
        // Total recognized cash in P&L = 4,000, counted exactly once.
        using var db = CreateDb("audit_special_case_3000_4000");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);
        var reportService = new ReportService(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDB 100A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "James Omondi", NationalId = "12345678", PhoneNumber = "0712345678", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances.Single();

        // Confirmed bank deposit of KSh 4,000
        var payment = new Payment
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            Amount = 4000m,
            PaymentDate = today,
            Status = PaymentStatus.Confirmed
        };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        // Auto-allocate
        var allocResult = await allocationService.AutoAllocatePaymentAsync(payment.Id);
        Assert.True(allocResult.IsSuccess);

        // Verify remittance balances (excess KES 1,000 held in Phase 1C Vehicle Prepayment 2120)
        var updatedRem = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(3000m, updatedRem.GetEffectiveTarget());
        Assert.Equal(3000m, updatedRem.GetAuthoritativeAllocatedAmount());
        Assert.Equal(0m, updatedRem.GetAuthoritativeBalance());
        Assert.Equal(0m, updatedRem.GetAuthoritativeSurplus());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, updatedRem.Status);
        Assert.Equal(0m, await allocationService.GetRemainingPaymentAmountAsync(payment.Id));

        var prep = await db.VehiclePrepayments.SingleAsync(vp => vp.SourcePaymentId == payment.Id);
        Assert.Equal(1000m, prep.AvailableAmount);
        Assert.Equal(1000m, prep.LiabilityBalance);

        // Verify P&L recognizes KSh 3,000 earned revenue (excess 1,000 remains 2120 liability)
        var pl = await reportService.GetVehicleProfitLossAsync(vehicle.Id, today, today);
        Assert.Equal(3000m, pl.TotalAllocatedRemittances);
    }

    [Fact]
    public async Task Audit_SurplusAppliedToHistoricalArrears_TraceableAndReconciled()
    {
        // Day 1 has deficit of 1,000 (Target 3,000, Paid 2,000).
        // Day 2 has target 3,000, deposit 4,000.
        // Day 2 settles Day 2 target (3,000) and FIFO clears Day 1 arrears (1,000).
        using var db = CreateDb("audit_surplus_applied_to_arrears");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);
        var reportService = new ReportService(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDC 200B", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Simon Kiptoo", NationalId = "23456789", PhoneNumber = "0723456789", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var day1 = DateTime.Today.AddDays(-1);
        var day2 = DateTime.Today;

        var rem1List = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(day1);
        var rem1 = rem1List.Single();

        // Payment 1: 2,000 on Day 1
        var p1 = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 2000m, PaymentDate = day1, Status = PaymentStatus.Confirmed };
        db.Payments.Add(p1);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(p1.Id);

        var rem1Check = await db.DailyRemittances.FindAsync(rem1.Id);
        Assert.Equal(1000m, rem1Check!.GetAuthoritativeBalance());

        // Day 2: Remittance created with target 3,000
        var rem2List = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(day2);
        var rem2 = rem2List.Single();

        // Payment 2: 4,000 on Day 2
        var p2 = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 4000m, PaymentDate = day2, Status = PaymentStatus.Confirmed };
        db.Payments.Add(p2);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(p2.Id);

        // Verification: Day 2 is fully settled (3,000)
        var updatedRem2 = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem2.Id);
        Assert.Equal(3000m, updatedRem2.GetAuthoritativeAllocatedAmount());
        Assert.Equal(0m, updatedRem2.GetAuthoritativeBalance());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, updatedRem2.Status);

        // Day 1 deficit is fully settled via FIFO (2,000 + 1,000 = 3,000)
        var updatedRem1 = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem1.Id);
        Assert.Equal(3000m, updatedRem1.GetAuthoritativeAllocatedAmount());
        Assert.Equal(0m, updatedRem1.GetAuthoritativeBalance());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, updatedRem1.Status);

        // Total cash recognized across the 2 days is 6,000 exactly
        var pl = await reportService.GetVehicleProfitLossAsync(vehicle.Id, day1, day2);
        Assert.Equal(6000m, pl.TotalAllocatedRemittances);
    }

    [Fact]
    public async Task AuditCase1_OneDeposit3000_FullySettlesTarget3000()
    {
        using var db = CreateDb("audit_case_1");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDD 301C", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver One", NationalId = "30100001", PhoneNumber = "0730100001", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var rem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today)).Single();

        var p = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 3000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(p);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(p.Id);

        var check = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(0m, check.GetAuthoritativeBalance());
        Assert.Equal(0m, check.GetAuthoritativeSurplus());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, check.Status);
    }

    [Fact]
    public async Task AuditCase2_TwoDeposits1500_SettleSameTarget()
    {
        using var db = CreateDb("audit_case_2");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDE 302D", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver Two", NationalId = "30200002", PhoneNumber = "0730200002", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var rem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today)).Single();

        var p1 = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 1500m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        var p2 = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 1500m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.AddRange(p1, p2);
        await db.SaveChangesAsync();

        await allocationService.AutoAllocatePaymentAsync(p1.Id);
        await allocationService.AutoAllocatePaymentAsync(p2.Id);

        var check = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(3000m, check.GetAuthoritativeAllocatedAmount());
        Assert.Equal(0m, check.GetAuthoritativeBalance());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, check.Status);
    }

    [Fact]
    public async Task AuditCase3_Deposits2000And500_Leave500Outstanding()
    {
        using var db = CreateDb("audit_case_3");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDF 303E", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver Three", NationalId = "30300003", PhoneNumber = "0730300003", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var rem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today)).Single();

        var p1 = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 2000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        var p2 = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 500m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.AddRange(p1, p2);
        await db.SaveChangesAsync();

        await allocationService.AutoAllocatePaymentAsync(p1.Id);
        await allocationService.AutoAllocatePaymentAsync(p2.Id);

        var check = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(2500m, check.GetAuthoritativeAllocatedAmount());
        Assert.Equal(500m, check.GetAuthoritativeBalance());
        Assert.Equal(0m, check.GetAuthoritativeSurplus());
    }

    [Fact]
    public async Task AuditCase4_LateDeposit_SettlesCorrectHistoricalRemittance()
    {
        using var db = CreateDb("audit_case_4");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDG 304F", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver Four", NationalId = "30400004", PhoneNumber = "0730400004", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var pastDate = DateTime.Today.AddDays(-3);
        var pastRem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(pastDate)).Single();

        // Late payment dated for that past day
        var latePayment = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 3000m, PaymentDate = pastDate, Status = PaymentStatus.Confirmed };
        db.Payments.Add(latePayment);
        await db.SaveChangesAsync();
        await allocationService.AutoAllocatePaymentAsync(latePayment.Id);

        var check = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == pastRem.Id);
        Assert.Equal(3000m, check.GetAuthoritativeAllocatedAmount());
        Assert.Equal(0m, check.GetAuthoritativeBalance());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, check.Status);
    }

    [Fact]
    public async Task AuditCase5_PaymentReversal_RestoresOutstandingBalance_PreservesAuditHistory()
    {
        using var db = CreateDb("audit_case_5");
        var (remittanceService, allocationService, _, reconService, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDH 305G", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver Five", NationalId = "30500005", PhoneNumber = "0730500005", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var rem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today)).Single();

        var bankTx = new BankTransaction
        {
            ExternalTransactionReference = "TX-REV-001",
            BankName = "Equity Bank",
            Amount = 3000m,
            TransactionDate = today,
            TransactionTime = TimeSpan.FromHours(10),
            TransactionFingerprint = "FP-REV-001",
            DepositorName = "Driver Five",
            NormalizedDepositorName = "DRIVER FIVE",
            Direction = TransactionDirection.Credit,
            TransactionType = BankTransactionType.Deposit,
            Status = BankTransactionStatus.MatchedPendingConfirmation
        };
        db.BankTransactions.Add(bankTx);
        await db.SaveChangesAsync();

        // Confirm transaction -> creates payment and auto-allocates
        db.PaymentMatchReviews.Add(new PaymentMatchReview
        {
            BankTransactionId = bankTx.Id,
            AssignedDriverId = driver.Id,
            AssignedVehicleId = vehicle.Id,
            ReviewType = ReviewType.ConfirmedMatch
        });
        await db.SaveChangesAsync();

        var payment = await reconService.ConfirmTransactionAsync(bankTx.Id);
        var remAfterPayment = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(0m, remAfterPayment.GetAuthoritativeBalance());

        // Reverse payment
        await reconService.RecordReversalAsync(bankTx.Id, 3000m, "Returned cheque / bounce");

        var remAfterReversal = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(3000m, remAfterReversal.GetAuthoritativeBalance());
        Assert.Equal(0m, remAfterReversal.GetAuthoritativeAllocatedAmount());

        var auditLogs = await db.AuditLogs.Where(l => l.Entity == "bank_transactions" && l.EntityId == bankTx.Id.ToString()).ToListAsync();
        Assert.Contains(auditLogs, l => l.Action == "RecordReversal");
    }

    [Fact]
    public async Task AuditCase6_DuplicateBankImports_DoNotCreateDuplicatePayments()
    {
        using var db = CreateDb("audit_case_6");
        var (_, _, _, reconService, _, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDI 306H", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver Six", NationalId = "30600006", PhoneNumber = "0730600006", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        db.DriverPaymentNames.Add(new DriverPaymentName { DriverId = driver.Id, RecognizedName = "DRIVER SIX", NormalizedName = "DRIVER SIX", IsPrimary = true });
        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment { DriverId = driver.Id, VehicleId = vehicle.Id, StartDate = DateTime.Today.AddDays(-10), IsActive = true });
        await db.SaveChangesAsync();

        var req = new IncomingBankPaymentRequest(Reference: "TX-DUP-999", Amount: 3000m, DepositorName: "DRIVER SIX", Date: DateTime.Today);

        // First import
        var res1 = await reconService.ProcessIncomingBankPaymentAsync(req);
        Assert.NotNull(res1);

        // Second import of exact same reference
        var res2 = await reconService.ProcessIncomingBankPaymentAsync(req);
        Assert.Equal("Transaction reference already processed.", res2.Message);

        // Confirm only 1 BankTransaction exists
        var count = await db.BankTransactions.CountAsync(t => t.ExternalTransactionReference == "TX-DUP-999");
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task AuditCase7_UnmatchedAndAmbiguousTransactions_NotRecognizedAsRevenue()
    {
        using var db = CreateDb("audit_case_7");
        var (remittanceService, _, _, reconService, _, _) = CreateServices(db);
        var reportService = new ReportService(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDJ 307I", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);

        // Unknown depositor
        var req = new IncomingBankPaymentRequest(Reference: "TX-UNMATCHED-1", Amount: 5000m, DepositorName: "UNKNOWN DEPOSITOR XYZ", Date: today);
        var res = await reconService.ProcessIncomingBankPaymentAsync(req);

        var tx = await db.BankTransactions.FindAsync(res.BankTransactionId);
        Assert.True(tx!.Status == BankTransactionStatus.Unmatched || tx.Status == BankTransactionStatus.NeedsReview);
        Assert.Null(tx.PaymentId);

        // Revenue is NOT recognized
        var pl = await reportService.GetVehicleProfitLossAsync(vehicle.Id, today, today);
        Assert.Equal(0m, pl.TotalAllocatedRemittances);
    }

    [Fact]
    public async Task AuditCase8_VehicleIsolation_PreventsCrossVehicleAllocation()
    {
        using var db = CreateDb("audit_case_8");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);

        var v1 = new Vehicle { RegistrationNumber = "KDK 308J", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var v2 = new Vehicle { RegistrationNumber = "KDL 309K", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var d1 = new Driver { FullName = "Driver Eight", NationalId = "30800008", PhoneNumber = "0730800008", Status = DriverStatus.Active };
        db.Vehicles.AddRange(v1, v2);
        db.Drivers.Add(d1);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var r1 = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today)).First(r => r.VehicleId == v1.Id);
        var r2 = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today)).First(r => r.VehicleId == v2.Id);

        // Payment meant for V1
        var p = new Payment { VehicleId = v1.Id, DriverId = d1.Id, Amount = 3000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(p);
        await db.SaveChangesAsync();

        // Attempt allocating V1's payment to V2's remittance -> Hard failure
        var crossAlloc = await allocationService.AllocatePaymentAsync(p.Id, r2.Id, 1000m);
        Assert.False(crossAlloc.IsSuccess);
        Assert.Contains("Cannot allocate payment to a different vehicle", crossAlloc.ErrorMessage);
    }

    [Fact]
    public async Task AuditDriverAccountability_SharedVehicleDeficit_NotDoubleCountedAcrossCoDrivers()
    {
        // John and Mary share KDA 123A (Vehicle target: 3,000).
        // John morning shift (indicative 1,500), Mary evening shift (indicative 1,500).
        // John remits 1,500. Mary remits 1,000.
        // Vehicle total paid = 2,500. Vehicle deficit = 500.
        // John met target -> Arrears = 0.
        // Mary underpaid -> Arrears = 500.
        // The system does NOT assign 500 to John AND 500 to Mary (no double-counting).
        using var db = CreateDb("audit_driver_accountability_shared");
        var (remittanceService, allocationService, _, _, _, _) = CreateServices(db);
        var reportService = new ReportService(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 123A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var john = new Driver { FullName = "John Mwangi", NationalId = "11112222", PhoneNumber = "0711112222", Status = DriverStatus.Active };
        var mary = new Driver { FullName = "Mary Wambui", NationalId = "33334444", PhoneNumber = "0733334444", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.AddRange(john, mary);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var rem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today)).Single();

        // Configure shifts
        await remittanceService.ConfigureDailyShiftsAsync(new ConfigureDailyShiftsDto(
            RemittanceId: rem.Id,
            Shifts:
            [
                new DailyShiftConfigItemDto(DriverId: john.Id, ShiftType: ShiftType.Morning, IndicativeTarget: 1500m, IsDayOff: false),
                new DailyShiftConfigItemDto(DriverId: mary.Id, ShiftType: ShiftType.Evening, IndicativeTarget: 1500m, IsDayOff: false)
            ],
            Reason: "Split shift",
            ConfiguredBy: "Owner"
        ));

        // John pays 1,500
        var pJohn = new Payment { VehicleId = vehicle.Id, DriverId = john.Id, Amount = 1500m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        // Mary pays 1,000
        var pMary = new Payment { VehicleId = vehicle.Id, DriverId = mary.Id, Amount = 1000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.AddRange(pJohn, pMary);
        await db.SaveChangesAsync();

        await allocationService.AutoAllocatePaymentAsync(pJohn.Id);
        await allocationService.AutoAllocatePaymentAsync(pMary.Id);

        // Check vehicle level
        var remCheck = await db.DailyRemittances.Include(r => r.Allocations).FirstAsync(r => r.Id == rem.Id);
        Assert.Equal(2500m, remCheck.GetAuthoritativeAllocatedAmount());
        Assert.Equal(500m, remCheck.GetAuthoritativeBalance());

        // Check scorecards
        var johnScorecard = (await reportService.GetDriverComplianceScorecardsAsync(today, today, driverId: john.Id)).Single();
        var maryScorecard = (await reportService.GetDriverComplianceScorecardsAsync(today, today, driverId: mary.Id)).Single();

        // Rule: Vehicles have daily remittance targets and deficits.
        // Drivers do not have individual daily remittance targets, nor do they inherit vehicle deficits as personal debts.
        Assert.Equal(0m, johnScorecard.CumulativeTarget);
        Assert.Equal(1500m, johnScorecard.CumulativeRemitted);
        Assert.Equal(0m, johnScorecard.TotalArrears);
        Assert.Equal(1, johnScorecard.DaysMetTarget);

        Assert.Equal(0m, maryScorecard.CumulativeTarget);
        Assert.Equal(1000m, maryScorecard.CumulativeRemitted);
        Assert.Equal(0m, maryScorecard.TotalArrears); // Vehicle deficit of 500 belongs solely to vehicle, not Mary personally
        Assert.Equal(0m, johnScorecard.TotalArrears + maryScorecard.TotalArrears); // Drivers hold no personal debt
        Assert.Equal(500m, remCheck.GetAuthoritativeBalance()); // Deficit exists solely at vehicle level
    }

    [Fact]
    public async Task AuditDriverDayOff_DoesNotReduceVehicleTargetWhenAnotherDriverOperates()
    {
        // When Mary has a Day Off and John operates the vehicle,
        // The vehicle target remains 3,000.
        // Mary's scorecard records 0 operating days (she is not marked underpaid for her day off).
        using var db = CreateDb("audit_driver_day_off");
        var (remittanceService, _, _, _, _, _) = CreateServices(db);
        var reportService = new ReportService(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDM 310L", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var john = new Driver { FullName = "John Kimani", NationalId = "55556666", PhoneNumber = "0755556666", Status = DriverStatus.Active };
        var mary = new Driver { FullName = "Mary Njeri", NationalId = "77778888", PhoneNumber = "0777778888", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.AddRange(john, mary);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var rem = (await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today)).Single();

        // Configure Mary day off, John full day
        await remittanceService.ConfigureDailyShiftsAsync(new ConfigureDailyShiftsDto(
            RemittanceId: rem.Id,
            Shifts:
            [
                new DailyShiftConfigItemDto(DriverId: mary.Id, ShiftType: ShiftType.FullDay, IndicativeTarget: 0m, IsDayOff: true),
                new DailyShiftConfigItemDto(DriverId: john.Id, ShiftType: ShiftType.FullDay, IndicativeTarget: 3000m, IsDayOff: false)
            ],
            Reason: "Mary off, John covering",
            ConfiguredBy: "Owner"
        ));

        // Vehicle target remains authoritative 3,000
        var remCheck = await db.DailyRemittances.FindAsync(rem.Id);
        Assert.Equal(3000m, remCheck!.GetEffectiveTarget());

        // Mary's scorecard has 0 eligible operating days
        var maryScorecard = (await reportService.GetDriverComplianceScorecardsAsync(today, today, driverId: mary.Id)).Single();
        Assert.Equal(0, maryScorecard.EligibleOperatingDays);
        Assert.Equal(0m, maryScorecard.TotalArrears);
    }
}
