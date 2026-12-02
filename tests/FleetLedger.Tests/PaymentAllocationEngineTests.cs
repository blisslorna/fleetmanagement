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

public class PaymentAllocationEngineTests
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
    public async Task PaymentCannotAllocateToDifferentVehicle()
    {
        using var db = CreateInMemoryDbContext("alloc_diff_vehicle_fail");
        var (remittanceService, allocationService, _) = CreateServices(db);

        var v1 = new Vehicle { RegistrationNumber = "KDA 111A", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var v2 = new Vehicle { RegistrationNumber = "KDA 222B", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver One", NationalId = "11112222", PhoneNumber = "0711111111", Status = DriverStatus.Active };
        db.Vehicles.AddRange(v1, v2);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var remV2 = remittances.First(r => r.VehicleId == v2.Id);

        // Payment created for Vehicle 1
        var p1 = new Payment { VehicleId = v1.Id, DriverId = driver.Id, Amount = 3000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(p1);
        await db.SaveChangesAsync();

        // Attempt to manually allocate Vehicle 1's payment to Vehicle 2's remittance
        var result = await allocationService.AllocatePaymentAsync(p1.Id, remV2.Id, 3000m);

        Assert.False(result.IsSuccess);
        Assert.Contains("Cannot allocate payment to a different vehicle", result.ErrorMessage);
    }

    [Fact]
    public async Task PaymentCannotBeAllocatedAboveAmount()
    {
        using var db = CreateInMemoryDbContext("alloc_over_amount_fail");
        var (remittanceService, allocationService, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 333C", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver Two", NationalId = "22223333", PhoneNumber = "0722222222", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances[0];

        var payment = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 2000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        // Attempt to allocate 3,000 from a 2,000 payment
        var result = await allocationService.AllocatePaymentAsync(payment.Id, rem.Id, 3000m);

        Assert.False(result.IsSuccess);
        Assert.Contains("Remaining unallocated payment is only KES 2,000.00", result.ErrorMessage);
    }

    [Fact]
    public async Task PaymentCanBePartiallyAllocated()
    {
        using var db = CreateInMemoryDbContext("alloc_partial");
        var (remittanceService, allocationService, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 444D", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver Three", NationalId = "33334444", PhoneNumber = "0733333333", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances[0];

        var payment = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 5000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        // Allocate 2,000
        var result = await allocationService.AllocatePaymentAsync(payment.Id, rem.Id, 2000m);

        Assert.True(result.IsSuccess);
        Assert.Equal(3000m, result.Value!.RemainingPaymentAmount);
        Assert.Equal(2000m, result.Value.RemittanceAuthoritativeTotalReceived);
        Assert.Equal(1000m, result.Value.RemittanceBalance);
        Assert.Equal(DailyRemittanceStatus.Underpaid, result.Value.RemittanceStatus);

        decimal remainingInDb = await allocationService.GetRemainingPaymentAmountAsync(payment.Id);
        Assert.Equal(3000m, remainingInDb);
    }

    [Fact]
    public async Task PaymentCanBeAllocatedAcrossMultipleDaysFIFO()
    {
        using var db = CreateInMemoryDbContext("alloc_fifo_multiple_days");
        var (remittanceService, allocationService, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 555E", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver Four", NationalId = "44445555", PhoneNumber = "0744444444", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        // 2 days ago: target 3,000, received 1,000 -> deficit 2,000
        var dayAgo2 = DateTime.Today.AddDays(-2);
        var r1 = new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = dayAgo2,
            OriginalTarget = 3000m,
            ExpectedAmount = 3000m,
            DayStatus = DailyRemittanceDayStatus.Closed,
            Status = DailyRemittanceStatus.Underpaid,
            CachedAllocatedAmount = 1000m
        };
        db.DailyRemittances.Add(r1);
        db.PaymentAllocations.Add(new PaymentAllocation { Payment = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 1000m, PaymentDate = dayAgo2, Status = PaymentStatus.Confirmed }, DailyRemittance = r1, AllocatedAmount = 1000m, Status = PaymentAllocationStatus.Active });

        // 1 day ago: target 3,000, received 0 -> deficit 3,000
        var dayAgo1 = DateTime.Today.AddDays(-1);
        var r2 = new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = dayAgo1,
            OriginalTarget = 3000m,
            ExpectedAmount = 3000m,
            DayStatus = DailyRemittanceDayStatus.Closed,
            Status = DailyRemittanceStatus.Underpaid,
            CachedAllocatedAmount = 0m
        };
        db.DailyRemittances.Add(r2);

        // Today: target 3,000, received 0
        var today = DateTime.Today;
        var rToday = new DailyRemittance
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            RemittanceDate = today,
            OriginalTarget = 3000m,
            ExpectedAmount = 3000m,
            DayStatus = DailyRemittanceDayStatus.Open,
            Status = DailyRemittanceStatus.Pending,
            CachedAllocatedAmount = 0m
        };
        db.DailyRemittances.Add(rToday);
        await db.SaveChangesAsync();

        // Today's payment = KES 5,000
        // Expected Phase 1D Arrears-First FIFO Allocation:
        // 1. Oldest arrears (dayAgo2) gets 2,000 -> FullyPaid
        // 2. Next oldest arrears (dayAgo1) gets 3,000 -> FullyPaid
        // 3. Today remains untouched (0 received, Pending) until settled by subsequent funds
        var payment = new Payment
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            Amount = 5000m,
            PaymentDate = today,
            Status = PaymentStatus.Confirmed
        };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        var autoAllocResult = await allocationService.AutoAllocatePaymentAsync(payment.Id);
        Assert.True(autoAllocResult.IsSuccess);
        Assert.Equal(0m, autoAllocResult.Value!.RemainingPaymentAmount);

        // Verify dayAgo2: Received = 1,000 + 2,000 = 3,000, FullyPaid
        var refDay2 = await db.DailyRemittances.FindAsync(r1.Id);
        Assert.Equal(3000m, refDay2!.GetAuthoritativeAllocatedAmount());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, refDay2.Status);

        // Verify dayAgo1: Received = 3,000, FullyPaid
        var refDay1 = await db.DailyRemittances.FindAsync(r2.Id);
        Assert.Equal(3000m, refDay1!.GetAuthoritativeAllocatedAmount());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, refDay1.Status);

        // Verify Today: untouched, still 0 received and Pending
        var refToday = await db.DailyRemittances.FindAsync(rToday.Id);
        Assert.Equal(0m, refToday!.GetAuthoritativeAllocatedAmount());
        Assert.Equal(DailyRemittanceStatus.Pending, refToday.Status);
    }

    [Fact]
    public async Task AutoAllocatePaymentIsIdempotent()
    {
        using var db = CreateInMemoryDbContext("alloc_idempotent");
        var (remittanceService, allocationService, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 666F", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver Five", NationalId = "55556666", PhoneNumber = "0755555555", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);

        var payment = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 3000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        // First auto-allocation run
        var res1 = await allocationService.AutoAllocatePaymentAsync(payment.Id);
        Assert.True(res1.IsSuccess);

        var allocCount1 = await db.PaymentAllocations.CountAsync(a => a.PaymentId == payment.Id && a.Status == PaymentAllocationStatus.Active);
        Assert.Equal(1, allocCount1);

        // Second auto-allocation run on the same payment
        var res2 = await allocationService.AutoAllocatePaymentAsync(payment.Id);
        Assert.True(res2.IsSuccess);

        var allocCount2 = await db.PaymentAllocations.CountAsync(a => a.PaymentId == payment.Id && a.Status == PaymentAllocationStatus.Active);
        Assert.Equal(1, allocCount2); // Did not duplicate allocation!
    }

    [Fact]
    public async Task PaymentCannotAllocateToExemptRemittance()
    {
        using var db = CreateInMemoryDbContext("alloc_exempt_fail");
        var (remittanceService, allocationService, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 777G", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.UnderMaintenance };
        var driver = new Driver { FullName = "Driver Six", NationalId = "66667777", PhoneNumber = "0766666666", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var rem = remittances[0];
        Assert.Equal(DailyRemittanceStatus.Exempted, rem.Status);

        var payment = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 3000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        var result = await allocationService.AllocatePaymentAsync(payment.Id, rem.Id, 3000m);
        Assert.False(result.IsSuccess);
        Assert.Contains("exempted remittance", result.ErrorMessage);
    }

    [Fact]
    public async Task ReversedPaymentMarksAllocationsAsReversed()
    {
        using var db = CreateInMemoryDbContext("alloc_reversal_status");
        var (remittanceService, allocationService, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 888H", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver Seven", NationalId = "77778888", PhoneNumber = "0777777777", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);

        var payment = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 3000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        await allocationService.AutoAllocatePaymentAsync(payment.Id);

        var activeAllocs = await db.PaymentAllocations.Where(a => a.PaymentId == payment.Id && a.Status == PaymentAllocationStatus.Active).ToListAsync();
        Assert.Single(activeAllocs);

        // Reversal cascade
        var revResult = await allocationService.ReversePaymentAllocationsAsync(payment.Id, "Bank bounced cheque", "Admin");
        Assert.True(revResult.IsSuccess);

        // Allocation record still exists in DB (not physically deleted!)
        var allAllocs = await db.PaymentAllocations.Where(a => a.PaymentId == payment.Id).ToListAsync();
        Assert.Single(allAllocs);
        Assert.Equal(PaymentAllocationStatus.Reversed, allAllocs[0].Status);
        Assert.Equal("Bank bounced cheque", allAllocs[0].ReversalReason);
        Assert.Equal("Admin", allAllocs[0].ReversedBy);
        Assert.NotNull(allAllocs[0].ReversedAt);
    }

    [Fact]
    public async Task ReversedAllocationsExcludedFromAuthoritativeTotals()
    {
        using var db = CreateInMemoryDbContext("alloc_reversal_totals");
        var (remittanceService, allocationService, _) = CreateServices(db);

        var vehicle = new Vehicle { RegistrationNumber = "KDA 999I", ExpectedDailyRemittance = 3000m, Status = VehicleStatus.Active };
        var driver = new Driver { FullName = "Driver Eight", NationalId = "88889999", PhoneNumber = "0788888888", Status = DriverStatus.Active };
        db.Vehicles.Add(vehicle);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync();

        var today = DateTime.Today;
        var remittances = await remittanceService.GetOrCreateDailyRemittancesForDateAsync(today);
        var item = remittances[0];

        var payment = new Payment { VehicleId = vehicle.Id, DriverId = driver.Id, Amount = 3000m, PaymentDate = today, Status = PaymentStatus.Confirmed };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        await allocationService.AutoAllocatePaymentAsync(payment.Id);

        var beforeRev = await db.DailyRemittances.FindAsync(item.Id);
        Assert.Equal(3000m, beforeRev!.GetAuthoritativeAllocatedAmount());
        Assert.Equal(DailyRemittanceStatus.FullyPaid, beforeRev.Status);

        // Reverse allocations
        await allocationService.ReversePaymentAllocationsAsync(payment.Id, "Chargeback reversal");

        var afterRev = await db.DailyRemittances.FindAsync(item.Id);
        Assert.Equal(0m, afterRev!.GetAuthoritativeAllocatedAmount());
        Assert.Equal(0m, afterRev.CachedAllocatedAmount);
        Assert.Equal(DailyRemittanceStatus.Pending, afterRev.Status);
    }
}
