using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Application.Services;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Tests;

public class PaymentMatchingEngineTests
{
    private readonly MockDriverAssignmentService _assignmentService;
    private readonly PaymentMatchingService _matchingService;
    private readonly List<Driver> _drivers;

    public PaymentMatchingEngineTests()
    {
        _assignmentService = new MockDriverAssignmentService();
        _matchingService = new PaymentMatchingService(_assignmentService);

        var driverKamau = new Driver
        {
            Id = 1,
            FullName = "John Kamau",
            NationalId = "28475910",
            PhoneNumber = "0712345678",
            Status = DriverStatus.Active,
            PaymentNames =
            [
                new() { Id = 1, DriverId = 1, RecognizedName = "JOHN KAMAU", NormalizedName = "JOHN KAMAU", IsPrimary = true },
                new() { Id = 2, DriverId = 1, RecognizedName = "J KAMAU", NormalizedName = "J KAMAU", IsPrimary = false },
                new() { Id = 3, DriverId = 1, RecognizedName = "KAMAU JOHN", NormalizedName = "KAMAU JOHN", IsPrimary = false }
            ]
        };

        var driverMwangi = new Driver
        {
            Id = 2,
            FullName = "Peter Mwangi",
            NationalId = "29384756",
            PhoneNumber = "0723456789",
            Status = DriverStatus.Active,
            PaymentNames =
            [
                new() { Id = 4, DriverId = 2, RecognizedName = "PETER MWANGI", NormalizedName = "PETER MWANGI", IsPrimary = true },
                new() { Id = 5, DriverId = 2, RecognizedName = "P MWANGI", NormalizedName = "P MWANGI", IsPrimary = false }
            ]
        };

        _drivers = [driverKamau, driverMwangi];

        // Setup default assignment for Kamau on 2026-09-22: KDA 123A
        _assignmentService.Assignments.Add(new DriverVehicleAssignment
        {
            Id = 101,
            DriverId = 1,
            VehicleId = 201,
            Vehicle = new Vehicle { Id = 201, RegistrationNumber = "KDA 123A" },
            StartDate = new DateTime(2026, 1, 1),
            EndDate = new DateTime(2026, 9, 30),
            DailyTarget = 10000m
        });
    }

    [Fact]
    public async Task Level1_ExactNameMatch_AutomaticallyMatches()
    {
        // Arrange
        var tx = new BankTransaction
        {
            ExternalTransactionReference = "TX1001",
            TransactionDate = new DateTime(2026, 9, 22),
            Amount = 10000m,
            DepositorName = "John Kamau"
        };

        // Act
        var result = await _matchingService.EvaluateTransactionMatchAsync(tx, _drivers);

        // Assert
        Assert.True(result.HasMatch);
        Assert.Equal(1, result.MatchedDriverId);
        Assert.Equal("John Kamau", result.MatchedDriverName);
        Assert.Equal("KDA 123A", result.MatchedVehicleReg);
        Assert.Equal(BankTransactionStatus.Matched, result.ResultingStatus);
        Assert.Equal(PaymentMatchingMethod.ExactName, result.MatchingMethod);
    }

    [Fact]
    public async Task Level2_NormalizedNameMatch_IgnoresExtraSpacesAndPunctuation()
    {
        // Arrange: lowercase, multiple spaces, period
        var tx = new BankTransaction
        {
            ExternalTransactionReference = "TX1002",
            TransactionDate = new DateTime(2026, 9, 22),
            Amount = 8500m,
            DepositorName = "  john   kamau. "
        };

        // Act
        var result = await _matchingService.EvaluateTransactionMatchAsync(tx, _drivers);

        // Assert
        Assert.True(result.HasMatch);
        Assert.Equal(1, result.MatchedDriverId);
        Assert.Equal("KDA 123A", result.MatchedVehicleReg);
        Assert.Equal(BankTransactionStatus.Matched, result.ResultingStatus);
        Assert.Equal(PaymentMatchingMethod.NormalizedName, result.MatchingMethod);
    }

    [Fact]
    public async Task Level3_RegisteredAliasMatch_MatchesAliasCorrectly()
    {
        // Arrange: Depositor name is registered alias "J KAMAU"
        var tx = new BankTransaction
        {
            ExternalTransactionReference = "TX1003",
            TransactionDate = new DateTime(2026, 9, 22),
            Amount = 10000m,
            DepositorName = "J KAMAU"
        };

        // Act
        var result = await _matchingService.EvaluateTransactionMatchAsync(tx, _drivers);

        // Assert
        Assert.True(result.HasMatch);
        Assert.Equal(1, result.MatchedDriverId);
        Assert.Equal("John Kamau", result.MatchedDriverName);
        Assert.Equal("KDA 123A", result.MatchedVehicleReg);
        Assert.Equal(BankTransactionStatus.Matched, result.ResultingStatus);
        Assert.Equal(PaymentMatchingMethod.Alias, result.MatchingMethod);
    }

    [Fact]
    public async Task Level4_FuzzyMatch_FlagsAsPendingReview()
    {
        // Arrange: Minor typo in bank deposit ("J KAMU" instead of "J KAMAU")
        var tx = new BankTransaction
        {
            ExternalTransactionReference = "TX1004",
            TransactionDate = new DateTime(2026, 9, 22),
            Amount = 8500m,
            DepositorName = "J KAMU"
        };

        // Act
        var result = await _matchingService.EvaluateTransactionMatchAsync(tx, _drivers);

        // Assert
        Assert.False(result.HasMatch); // Not automatically assigned!
        Assert.Equal(BankTransactionStatus.PendingReview, result.ResultingStatus);
        Assert.NotNull(result.Candidate);
        Assert.Equal(1, result.Candidate.DriverId);
        Assert.Equal("John Kamau", result.Candidate.FullName);
        Assert.True(result.Candidate.ConfidenceScore >= 75m);
    }

    [Fact]
    public async Task Level5_UnknownName_FlagsAsUnmatched()
    {
        // Arrange: Completely unknown depositor
        var tx = new BankTransaction
        {
            ExternalTransactionReference = "TX1005",
            TransactionDate = new DateTime(2026, 9, 22),
            Amount = 7000m,
            DepositorName = "UNKNOWN PERSON XYZ"
        };

        // Act
        var result = await _matchingService.EvaluateTransactionMatchAsync(tx, _drivers);

        // Assert
        Assert.False(result.HasMatch);
        Assert.Equal(BankTransactionStatus.Unmatched, result.ResultingStatus);
        Assert.Null(result.MatchedDriverId);
    }

    [Fact]
    public async Task DriverFound_WithoutVehicleAssignmentOnPaymentDate_FlagsAsPendingReview()
    {
        // Arrange: Payment made on 2026-11-15 when John Kamau has NO active assignment
        var tx = new BankTransaction
        {
            ExternalTransactionReference = "TX1006",
            TransactionDate = new DateTime(2026, 11, 15),
            Amount = 10000m,
            DepositorName = "JOHN KAMAU"
        };

        // Act
        var result = await _matchingService.EvaluateTransactionMatchAsync(tx, _drivers);

        // Assert: System recognizes the driver, but does NOT blindly assign to an old or arbitrary vehicle!
        Assert.False(result.HasMatch);
        Assert.Equal(BankTransactionStatus.PendingReview, result.ResultingStatus);
        Assert.Equal(1, result.MatchedDriverId);
        Assert.Null(result.MatchedVehicleId);
        Assert.Contains("has no vehicle assignment", result.Explanation);
    }
}

public class MockDriverAssignmentService : IDriverAssignmentService
{
    public List<DriverVehicleAssignment> Assignments { get; } = [];

    public Task<Result<DriverVehicleAssignmentDto>> CreateAssignmentAsync(CreateAssignmentDto dto) => throw new NotImplementedException();
    public Task<Result> EndAssignmentAsync(int assignmentId, DateTime endDate, string? notes = null) => throw new NotImplementedException();

    public Task<DriverVehicleAssignment?> GetAssignmentAtDateAsync(int driverId, DateTime date)
    {
        var match = Assignments.FirstOrDefault(a => a.DriverId == driverId && a.CoversDate(date));
        return Task.FromResult(match);
    }

    public Task<Vehicle?> GetAssignedVehicleAtDateAsync(int driverId, DateTime date)
    {
        var match = Assignments.FirstOrDefault(a => a.DriverId == driverId && a.CoversDate(date));
        return Task.FromResult(match?.Vehicle);
    }

    public Task<bool> HasDriverOverlapAsync(int driverId, DateTime startDate, DateTime? endDate, int? excludeAssignmentId = null)
    {
        bool overlap = Assignments.Where(a => a.DriverId == driverId && (!excludeAssignmentId.HasValue || a.Id != excludeAssignmentId.Value))
                                  .Any(a => a.OverlapsWith(startDate, endDate));
        return Task.FromResult(overlap);
    }

    public Task<bool> HasVehicleActiveOverlapAsync(int vehicleId, DateTime startDate, DateTime? endDate, int? excludeAssignmentId = null)
    {
        bool overlap = Assignments.Where(a => a.VehicleId == vehicleId && (!excludeAssignmentId.HasValue || a.Id != excludeAssignmentId.Value))
                                  .Any(a => a.OverlapsWith(startDate, endDate));
        return Task.FromResult(overlap);
    }

    public Task<IReadOnlyList<DriverVehicleAssignmentDto>> GetAllAssignmentsAsync(int? vehicleId = null, int? driverId = null, bool? activeOnly = null) => Task.FromResult<IReadOnlyList<DriverVehicleAssignmentDto>>([]);
    public Task<AssignmentResolutionDto> ResolveAssignmentOnDateAsync(int driverId, DateTime date)
    {
        var match = Assignments.FirstOrDefault(a => a.DriverId == driverId && a.CoversDate(date));
        if (match == null)
            return Task.FromResult(new AssignmentResolutionDto(false, null, driverId, null, null, null, 0m, "Not found"));
        return Task.FromResult(new AssignmentResolutionDto(true, match.Id, match.DriverId, match.Driver?.FullName, match.VehicleId, match.Vehicle?.RegistrationNumber, match.DailyTarget, "Resolved"));
    }

    public Task<IReadOnlyList<DriverVehicleAssignmentDto>> GetAssignmentHistoryForDriverAsync(int driverId) => throw new NotImplementedException();
    public Task<IReadOnlyList<DriverVehicleAssignmentDto>> GetAssignmentHistoryForVehicleAsync(int vehicleId) => throw new NotImplementedException();
    public Task<Result<DriverVehicleAssignmentDto>> UpdateAssignmentAsync(UpdateAssignmentDto dto) => throw new NotImplementedException();
    public Task<Result> CancelAssignmentAsync(int assignmentId, string reason, string? cancelledBy = null) => throw new NotImplementedException();
}
