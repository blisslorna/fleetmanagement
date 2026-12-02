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

public class PaymentResolutionServiceTests
{
    private static FleetLedgerDbContext CreateInMemoryDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<FleetLedgerDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        return new FleetLedgerDbContext(options);
    }

    [Fact]
    public async Task Level1_ExactAliasMatch_TakesPrecedenceAndResolvesVehicle()
    {
        using var context = CreateInMemoryDbContext(nameof(Level1_ExactAliasMatch_TakesPrecedenceAndResolvesVehicle));
        var audit = new AuditService(context);
        var assignmentService = new DriverAssignmentService(context, audit);
        var resolutionService = new PaymentResolutionService(context, assignmentService, audit);

        var driver = new Driver { Id = 1, FullName = "John Kamau", NationalId = "1111", PhoneNumber = "07111" };
        var vehicle = new Vehicle { Id = 10, RegistrationNumber = "KDA 123A", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 3000m };
        context.Drivers.Add(driver);
        context.Vehicles.Add(vehicle);

        context.DriverPaymentNames.Add(new DriverPaymentName
        {
            DriverId = driver.Id,
            RecognizedName = "KAMAU JOHN",
            NormalizedName = "KAMAU JOHN",
            IsPrimary = true
        });

        context.DriverVehicleAssignments.Add(new DriverVehicleAssignment
        {
            DriverId = driver.Id,
            VehicleId = vehicle.Id,
            StartDate = new DateTime(2026, 9, 1),
            EndDate = null,
            DailyTarget = 3000m,
            IsActive = true
        });

        await context.SaveChangesAsync();

        var request = new PaymentResolutionRequestDto(
            BankTransactionId: 100,
            TransactionDate: new DateTime(2026, 9, 22),
            Amount: 2500m,
            DepositorName: "KAMAU JOHN"
        );

        var result = await resolutionService.ResolvePaymentAsync(request);

        Assert.Equal(PaymentResolutionStatus.Matched, result.Status);
        Assert.Equal(driver.Id, result.DriverId);
        Assert.Equal("John Kamau", result.DriverName);
        Assert.Equal(vehicle.Id, result.VehicleId);
        Assert.Equal("KDA 123A", result.VehicleRegistrationNumber);
        Assert.NotNull(result.VehicleFinancialSummary);
        Assert.Equal(2500m, result.VehicleFinancialSummary!.RecognizedPayments);
        Assert.Equal(500m, result.VehicleFinancialSummary.Outstanding);
        Assert.Equal(0m, result.VehicleFinancialSummary.Surplus);
    }

    [Fact]
    public async Task Level2_AmbiguousMatch_MultipleCandidates_NeverSilentlyAssigned()
    {
        using var context = CreateInMemoryDbContext(nameof(Level2_AmbiguousMatch_MultipleCandidates_NeverSilentlyAssigned));
        var audit = new AuditService(context);
        var assignmentService = new DriverAssignmentService(context, audit);
        var resolutionService = new PaymentResolutionService(context, assignmentService, audit);

        // Two drivers with similar names/tokens under secondary matching
        var driver1 = new Driver { Id = 1, FullName = "Peter Mwangi", NationalId = "2222", PhoneNumber = "07222", Status = DriverStatus.Active };
        var driver2 = new Driver { Id = 2, FullName = "Mwangi Peter Maina", NationalId = "3333", PhoneNumber = "07333", Status = DriverStatus.Active };
        context.Drivers.AddRange(driver1, driver2);
        await context.SaveChangesAsync();

        // Depositor name without exact registered alias
        var request = new PaymentResolutionRequestDto(
            BankTransactionId: 101,
            TransactionDate: new DateTime(2026, 9, 22),
            Amount: 2000m,
            DepositorName: "MWANGI PETER"
        );

        var result = await resolutionService.ResolvePaymentAsync(request);

        Assert.Equal(PaymentResolutionStatus.Ambiguous, result.Status);
        Assert.Null(result.DriverId);
        Assert.Null(result.VehicleId);
        Assert.NotNull(result.AmbiguousCandidates);
        Assert.True(result.AmbiguousCandidates.Count >= 2);
    }

    [Fact]
    public async Task DriverRecognized_NoActiveVehicleAssignment_ReturnsVehicleUnresolved()
    {
        using var context = CreateInMemoryDbContext(nameof(DriverRecognized_NoActiveVehicleAssignment_ReturnsVehicleUnresolved));
        var audit = new AuditService(context);
        var assignmentService = new DriverAssignmentService(context, audit);
        var resolutionService = new PaymentResolutionService(context, assignmentService, audit);

        var driver = new Driver { Id = 1, FullName = "David Otieno", NationalId = "4444", PhoneNumber = "07444" };
        context.Drivers.Add(driver);
        context.DriverPaymentNames.Add(new DriverPaymentName
        {
            DriverId = driver.Id,
            RecognizedName = "DAVID OTIENO",
            NormalizedName = "DAVID OTIENO",
            IsPrimary = true
        });
        await context.SaveChangesAsync();

        var request = new PaymentResolutionRequestDto(
            BankTransactionId: 102,
            TransactionDate: new DateTime(2026, 9, 22),
            Amount: 1800m,
            DepositorName: "DAVID OTIENO"
        );

        var result = await resolutionService.ResolvePaymentAsync(request);

        Assert.Equal(PaymentResolutionStatus.DriverMatchedVehicleUnresolved, result.Status);
        Assert.Equal(driver.Id, result.DriverId);
        Assert.Null(result.VehicleId);
        Assert.Contains("no active vehicle assignment", result.ResolutionExplanation);
    }

    [Fact]
    public async Task UnmatchedDepositor_ReturnsUnmatched()
    {
        using var context = CreateInMemoryDbContext(nameof(UnmatchedDepositor_ReturnsUnmatched));
        var audit = new AuditService(context);
        var assignmentService = new DriverAssignmentService(context, audit);
        var resolutionService = new PaymentResolutionService(context, assignmentService, audit);

        var request = new PaymentResolutionRequestDto(
            BankTransactionId: 103,
            TransactionDate: new DateTime(2026, 9, 22),
            Amount: 1000m,
            DepositorName: "UNKNOWN DEPOSITOR XYZ"
        );

        var result = await resolutionService.ResolvePaymentAsync(request);

        Assert.Equal(PaymentResolutionStatus.Unmatched, result.Status);
        Assert.Null(result.DriverId);
        Assert.Null(result.VehicleId);
    }

    [Fact]
    public async Task ManualOverride_PreservesAuditAndReturnsManuallyAssignedStatus()
    {
        using var context = CreateInMemoryDbContext(nameof(ManualOverride_PreservesAuditAndReturnsManuallyAssignedStatus));
        var audit = new AuditService(context);
        var assignmentService = new DriverAssignmentService(context, audit);
        var resolutionService = new PaymentResolutionService(context, assignmentService, audit);

        var driver = new Driver { Id = 1, FullName = "John Kamau", NationalId = "1111", PhoneNumber = "07111" };
        var vehicle = new Vehicle { Id = 10, RegistrationNumber = "KDA 123A", Make = "Toyota", Model = "HiAce", ExpectedDailyRemittance = 3000m };
        var transaction = new BankTransaction
        {
            Id = 200,
            ExternalTransactionReference = "TX9999",
            TransactionDate = new DateTime(2026, 9, 22),
            Amount = 3000m,
            DepositorName = "MUMBO JUMBO DEPOSIT",
            BankName = "KCB",
            Status = BankTransactionStatus.Unmatched
        };

        context.Drivers.Add(driver);
        context.Vehicles.Add(vehicle);
        context.BankTransactions.Add(transaction);
        await context.SaveChangesAsync();

        var overrideDto = new ManualOverrideResolutionDto(
            BankTransactionId: transaction.Id,
            DriverId: driver.Id,
            VehicleId: vehicle.Id,
            Reason: "Driver confirmed deposit via phone call",
            OverriddenBy: "FleetOwner"
        );

        var result = await resolutionService.ApplyManualOverrideAsync(overrideDto);

        Assert.True(result.IsSuccess);
        var resolution = result.Value!;
        Assert.Equal(PaymentResolutionStatus.ManuallyAssigned, resolution.Status);
        Assert.True(resolution.IsManualOverride);
        Assert.Equal("FleetOwner", resolution.OverriddenBy);
        Assert.Equal("Driver confirmed deposit via phone call", resolution.OverrideReason);
        Assert.Equal(vehicle.Id, resolution.VehicleId);
        Assert.Equal(driver.Id, resolution.DriverId);

        // Verify audit log entry was created
        var auditLogs = await context.AuditLogs.ToListAsync();
        Assert.Contains(auditLogs, a => a.Action == "ManualPaymentOverride" && a.Description != null && a.Description.Contains("Driver confirmed deposit via phone call"));
    }
}
