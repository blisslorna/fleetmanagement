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

public class CumulativeFinancialCalculationTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    [Fact]
    public async Task MultiplePaymentsOnSameDay_AccumulatesCorrectly_CalculatesOutstandingAndSurplus()
    {
        using var context = CreateInMemoryDbContext(nameof(MultiplePaymentsOnSameDay_AccumulatesCorrectly_CalculatesOutstandingAndSurplus));
        var audit = new AuditService(context);
        var vehicleService = new VehicleService(context, audit);

        var vehicle = new Vehicle
        {
            Id = 1,
            RegistrationNumber = "KBZ 999Z",
            Make = "Toyota",
            Model = "HiAce",
            ExpectedDailyRemittance = 3000m
        };
        var driver = new Driver { Id = 1, FullName = "James Karanja", NationalId = "5555", PhoneNumber = "07555" };
        context.Vehicles.Add(vehicle);
        context.Drivers.Add(driver);

        var targetDate = new DateTime(2026, 9, 22);

        // Assignment with target 3000
        context.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = new DateTime(2026, 9, 1),
            EndDate = null,
            DailyTarget = 3000m,
            IsActive = true
        });

        // First deposit: KES 1,500
        context.Payments.Add(new Payment
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            PaymentDate = targetDate,
            Amount = 1500m,
            Status = PaymentStatus.Confirmed
        });
        await context.SaveChangesAsync();

        var summaryAfterFirst = await vehicleService.GetDailyFinancialSummaryAsync(vehicle.Id, targetDate);
        Assert.Equal(3000m, summaryAfterFirst.EffectiveTarget);
        Assert.Equal(1500m, summaryAfterFirst.RecognizedPayments);
        Assert.Equal(1500m, summaryAfterFirst.Outstanding);
        Assert.Equal(0m, summaryAfterFirst.Surplus);
        Assert.Equal(1, summaryAfterFirst.PaymentCount);

        // Second deposit: KES 1,000 (Total: 2,500)
        context.Payments.Add(new Payment
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            PaymentDate = targetDate,
            Amount = 1000m,
            Status = PaymentStatus.Confirmed
        });
        await context.SaveChangesAsync();

        var summaryAfterSecond = await vehicleService.GetDailyFinancialSummaryAsync(vehicle.Id, targetDate);
        Assert.Equal(2500m, summaryAfterSecond.RecognizedPayments);
        Assert.Equal(500m, summaryAfterSecond.Outstanding);
        Assert.Equal(0m, summaryAfterSecond.Surplus);
        Assert.Equal(2, summaryAfterSecond.PaymentCount);

        // Third deposit: KES 700 (Total: 3,200) -> Surplus KES 200, Outstanding KES 0
        context.Payments.Add(new Payment
        {
            VehicleId = vehicle.Id,
            DriverId = driver.Id,
            PaymentDate = targetDate,
            Amount = 700m,
            Status = PaymentStatus.Confirmed
        });
        await context.SaveChangesAsync();

        var summaryAfterThird = await vehicleService.GetDailyFinancialSummaryAsync(vehicle.Id, targetDate);
        Assert.Equal(3200m, summaryAfterThird.RecognizedPayments);
        Assert.Equal(0m, summaryAfterThird.Outstanding);
        Assert.Equal(200m, summaryAfterThird.Surplus);
        Assert.Equal(3, summaryAfterThird.PaymentCount);
    }

    [Fact]
    public async Task EffectiveTarget_Precedence_VehicleTargetIsAuthoritative_DriversHaveNoIndividualTarget()
    {
        using var context = CreateInMemoryDbContext(nameof(EffectiveTarget_Precedence_VehicleTargetIsAuthoritative_DriversHaveNoIndividualTarget));
        var audit = new AuditService(context);
        var vehicleService = new VehicleService(context, audit);

        var vehicle = new Vehicle
        {
            Id = 2,
            RegistrationNumber = "KBA 111A",
            Make = "Toyota",
            Model = "HiAce",
            ExpectedDailyRemittance = 8000m // Authoritative vehicle target
        };
        var driver = new Driver { Id = 2, FullName = "Alex Mutua", NationalId = "6666", PhoneNumber = "07666" };
        context.Vehicles.Add(vehicle);
        context.Drivers.Add(driver);

        // Driver assignment
        context.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = new DateTime(2026, 9, 1),
            EndDate = null,
            DailyTarget = 8000m,
            IsActive = true
        });
        await context.SaveChangesAsync();

        var summary = await vehicleService.GetDailyFinancialSummaryAsync(vehicle.Id, new DateTime(2026, 9, 22));

        // Rule: The vehicle's authoritative daily remittance target governs the financial obligation (8,000)
        Assert.Equal(8000m, summary.EffectiveTarget);
        Assert.Equal(8000m, summary.Outstanding);
    }
}
