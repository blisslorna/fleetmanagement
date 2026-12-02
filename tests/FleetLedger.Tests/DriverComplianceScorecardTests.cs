using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;

namespace FleetLedger.Tests;

public class DriverComplianceScorecardTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;

        return new FleetLedgerDbContext(options);
    }

    [Fact]
    public async Task ComplianceRateCalculatesAgainstEligibleOperatingDaysOnly()
    {
        using var db = CreateInMemoryDbContext("driver_compliance_eligible_days");
        var reportService = new ReportService(db);

        var driver = new Driver { Id = 1, FullName = "John Mwangi", NationalId = "11223344", PhoneNumber = "0711000111" };
        var vehicle = new Vehicle { Id = 1, RegistrationNumber = "KDH 701A", Make = "Toyota", Model = "HiAce" };
        db.Drivers.Add(driver);
        db.Vehicles.Add(vehicle);

        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            Id = 1,
            DriverId = 1,
            VehicleId = 1,
            StartDate = new DateTime(2026, 9, 1),
            DailyTarget = 3000m,
            IsActive = true
        });

        // Day 1: Target Met (3000)
        var r1 = new DailyRemittance { Id = 1, DriverId = 1, VehicleId = 1, RemittanceDate = new DateTime(2026, 9, 1), ExpectedAmount = 3000m, Status = DailyRemittanceStatus.FullyPaid };
        // Day 2: Target Met (3000)
        var r2 = new DailyRemittance { Id = 2, DriverId = 1, VehicleId = 1, RemittanceDate = new DateTime(2026, 9, 2), ExpectedAmount = 3000m, Status = DailyRemittanceStatus.FullyPaid };
        // Day 3: Underpaid (2000 of 3000)
        var r3 = new DailyRemittance { Id = 3, DriverId = 1, VehicleId = 1, RemittanceDate = new DateTime(2026, 9, 3), ExpectedAmount = 3000m, Status = DailyRemittanceStatus.Underpaid };
        // Day 4: No Remittance (0 of 3000)
        var r4 = new DailyRemittance { Id = 4, DriverId = 1, VehicleId = 1, RemittanceDate = new DateTime(2026, 9, 4), ExpectedAmount = 3000m, Status = DailyRemittanceStatus.Pending };
        db.DailyRemittances.AddRange(r1, r2, r3, r4);

        var p1 = new Payment { Id = 1, VehicleId = 1, Amount = 8000m, PaymentDate = new DateTime(2026, 9, 1), Status = PaymentStatus.Confirmed };
        db.Payments.Add(p1);

        db.PaymentAllocations.Add(new PaymentAllocation { Id = 1, DailyRemittanceId = 1, PaymentId = 1, AllocatedAmount = 3000m, Status = PaymentAllocationStatus.Active });
        db.PaymentAllocations.Add(new PaymentAllocation { Id = 2, DailyRemittanceId = 2, PaymentId = 1, AllocatedAmount = 3000m, Status = PaymentAllocationStatus.Active });
        db.PaymentAllocations.Add(new PaymentAllocation { Id = 3, DailyRemittanceId = 3, PaymentId = 1, AllocatedAmount = 2000m, Status = PaymentAllocationStatus.Active });

        await db.SaveChangesAsync();

        var scorecards = await reportService.GetDriverComplianceScorecardsAsync(new DateTime(2026, 9, 1), new DateTime(2026, 9, 10), driverId: 1);
        Assert.Single(scorecards);

        var sc = scorecards[0];
        Assert.Equal(4, sc.EligibleOperatingDays);
        Assert.Equal(3, sc.DaysMetTarget); // 3 days with payments remitted
        Assert.Equal(0, sc.DaysUnderpaid); // No driver-level underpaid shortfalls
        Assert.Equal(1, sc.DaysNoRemittance); // 1 day without remittances
        Assert.Equal(75.0m, sc.ComplianceRatePercentage); // 3 out of 4 days active = 75%
        Assert.Equal(0m, sc.CumulativeTarget); // Rule: Drivers do not have individual remittance targets
        Assert.Equal(8000m, sc.CumulativeRemitted);
        Assert.Equal(0m, sc.TotalArrears); // Rule: Vehicle deficits are never converted into driver personal debt
        Assert.Equal(DriverReliabilityTier.Fair, sc.ReliabilityTier); // >= 75%
    }

    [Fact]
    public async Task ExemptDaysAreExcludedFromEligibleDays()
    {
        using var db = CreateInMemoryDbContext("driver_compliance_exempt_days");
        var reportService = new ReportService(db);

        var driver = new Driver { Id = 1, FullName = "Peter Kamau", NationalId = "22334455", PhoneNumber = "0722000222" };
        var vehicle = new Vehicle { Id = 1, RegistrationNumber = "KDJ 802B", Make = "Toyota", Model = "HiAce" };
        db.Drivers.Add(driver);
        db.Vehicles.Add(vehicle);

        db.DriverVehicleAssignments.Add(new DriverVehicleAssignment { Id = 1, DriverId = 1, VehicleId = 1, StartDate = new DateTime(2026, 9, 1), DailyTarget = 3000m, IsActive = true });

        // Day 1: Target Met (3000)
        var r1 = new DailyRemittance { Id = 1, DriverId = 1, VehicleId = 1, RemittanceDate = new DateTime(2026, 9, 1), ExpectedAmount = 3000m, Status = DailyRemittanceStatus.FullyPaid };
        // Day 2: Exempted (e.g. Major mechanical breakdown)
        var r2 = new DailyRemittance { Id = 2, DriverId = 1, VehicleId = 1, RemittanceDate = new DateTime(2026, 9, 2), ExpectedAmount = 0m, Status = DailyRemittanceStatus.Exempted };
        db.DailyRemittances.AddRange(r1, r2);

        var p = new Payment { Id = 1, VehicleId = 1, Amount = 3000m, PaymentDate = new DateTime(2026, 9, 1), Status = PaymentStatus.Confirmed };
        db.Payments.Add(p);
        db.PaymentAllocations.Add(new PaymentAllocation { Id = 1, DailyRemittanceId = 1, PaymentId = 1, AllocatedAmount = 3000m, Status = PaymentAllocationStatus.Active });

        await db.SaveChangesAsync();

        var scorecards = await reportService.GetDriverComplianceScorecardsAsync(new DateTime(2026, 9, 1), new DateTime(2026, 9, 10), driverId: 1);
        Assert.Single(scorecards);

        var sc = scorecards[0];
        // Invariant: Exempted days must be excluded from eligible days
        Assert.Equal(1, sc.EligibleOperatingDays);
        Assert.Equal(1, sc.DaysMetTarget);
        Assert.Equal(100.0m, sc.ComplianceRatePercentage);
        Assert.Equal(DriverReliabilityTier.Reliable, sc.ReliabilityTier); // >= 90%
    }

    [Theory]
    [InlineData(95.0, DriverReliabilityTier.Reliable)]
    [InlineData(90.0, DriverReliabilityTier.Reliable)]
    [InlineData(89.9, DriverReliabilityTier.Fair)]
    [InlineData(75.0, DriverReliabilityTier.Fair)]
    [InlineData(74.9, DriverReliabilityTier.HighRisk)]
    [InlineData(0.0, DriverReliabilityTier.HighRisk)]
    public void DriverReliabilityTierIsCorrectlyDerivedFromComplianceRate(decimal rate, DriverReliabilityTier expectedTier)
    {
        var scorecard = new FleetLedger.Application.DTOs.DriverComplianceScorecardDto(
            DriverId: 1,
            DriverName: "Test Driver",
            PhoneNumber: "0700000000",
            AssignedVehicleRegistration: "KDA 001A",
            EligibleOperatingDays: 10,
            DaysMetTarget: 9,
            DaysUnderpaid: 1,
            DaysNoRemittance: 0,
            ComplianceRatePercentage: rate,
            CumulativeTarget: 30000m,
            CumulativeRemitted: 28000m,
            TotalArrears: 2000m
        );

        Assert.Equal(expectedTier, scorecard.ReliabilityTier);
    }
}
