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

public class PaymentResolutionDateBoundaryTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    [Theory]
    [InlineData("2026-03-01", true, "Start date inclusive")]
    [InlineData("2026-04-15", true, "Mid-range date")]
    [InlineData("2026-05-31", true, "End date inclusive")]
    [InlineData("2026-02-28", false, "Day before start date")]
    [InlineData("2026-06-01", false, "Day after end date")]
    public async Task HistoricalAssignment_BoundaryDates_ResolvedAccurately(string testDateStr, bool shouldResolveVehicle, string reason)
    {
        var testDate = DateTime.Parse(testDateStr);
        using var context = CreateInMemoryDbContext($"BoundaryTest_{testDateStr}_{Guid.NewGuid()}");
        var audit = new AuditService(context);
        var assignmentService = new DriverAssignmentService(context, audit);
        var resolutionService = new PaymentResolutionService(context, assignmentService, audit);

        var driver = new Driver { Id = 1, FullName = "Kipchoge Keino", NationalId = "999888", PhoneNumber = "07999888" };
        var vehicle = new Vehicle { Id = 10, RegistrationNumber = "KBA 001A", Make = "Nissan", Model = "Urvan", ExpectedDailyRemittance = 4000m };
        context.Drivers.Add(driver);
        context.Vehicles.Add(vehicle);

        context.DriverPaymentNames.Add(new DriverPaymentName
        {
            DriverId = driver.Id,
            RecognizedName = "KIPCHOGE KEINO",
            NormalizedName = "KIPCHOGE KEINO",
            IsPrimary = true
        });

        // Assignment strictly bounded: 2026-03-01 to 2026-05-31
        context.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = new DateTime(2026, 3, 1),
            EndDate = new DateTime(2026, 5, 31),
            DailyTarget = 4000m,
            IsActive = false
        });

        await context.SaveChangesAsync();

        var request = new PaymentResolutionRequestDto(
            BankTransactionId: 50,
            TransactionDate: testDate,
            Amount: 4000m,
            DepositorName: "KIPCHOGE KEINO"
        );

        var result = await resolutionService.ResolvePaymentAsync(request);

        if (shouldResolveVehicle)
        {
            Assert.True(result.Status == PaymentResolutionStatus.Matched, $"{reason}: Expected Matched for {testDateStr}");
            Assert.Equal(vehicle.Id, result.VehicleId);
            Assert.Equal("KBA 001A", result.VehicleRegistrationNumber);
        }
        else
        {
            Assert.True(result.Status == PaymentResolutionStatus.DriverMatchedVehicleUnresolved, $"{reason}: Expected DriverMatchedVehicleUnresolved for {testDateStr}");
            Assert.Null(result.VehicleId);
        }
    }

    [Fact]
    public async Task OpenEndedAssignment_ResolvesForAnyDateOnOrAfterStart()
    {
        using var context = CreateInMemoryDbContext(nameof(OpenEndedAssignment_ResolvesForAnyDateOnOrAfterStart));
        var audit = new AuditService(context);
        var assignmentService = new DriverAssignmentService(context, audit);
        var resolutionService = new PaymentResolutionService(context, assignmentService, audit);

        var driver = new Driver { Id = 2, FullName = "Hassan Ali", NationalId = "777666", PhoneNumber = "0777666" };
        var vehicle = new Vehicle { Id = 20, RegistrationNumber = "KCC 777C", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 5000m };
        context.Drivers.Add(driver);
        context.Vehicles.Add(vehicle);

        context.DriverPaymentNames.Add(new DriverPaymentName
        {
            DriverId = driver.Id,
            RecognizedName = "HASSAN ALI",
            NormalizedName = "HASSAN ALI",
            IsPrimary = true
        });

        // Open-ended assignment starting 2026-06-01
        context.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = new DateTime(2026, 6, 1),
            EndDate = null,
            DailyTarget = 5000m,
            IsActive = true
        });

        await context.SaveChangesAsync();

        var requestFuture = new PaymentResolutionRequestDto(
            BankTransactionId: 60,
            TransactionDate: new DateTime(2027, 2, 14),
            Amount: 5000m,
            DepositorName: "HASSAN ALI"
        );

        var result = await resolutionService.ResolvePaymentAsync(requestFuture);
        Assert.Equal(PaymentResolutionStatus.Matched, result.Status);
        Assert.Equal(vehicle.Id, result.VehicleId);
    }
}
