using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public record CandidateDriverDto(
    int DriverId,
    string FullName,
    string MatchedNameOrAlias,
    decimal ConfidenceScore,
    MatchConfidence ConfidenceLevel,
    PaymentMatchingMethod MatchingMethod
);

public record MatchResultDto(
    bool HasMatch,
    int? MatchedDriverId,
    string? MatchedDriverName,
    int? MatchedVehicleId,
    string? MatchedVehicleReg,
    PaymentMatchingMethod MatchingMethod,
    MatchConfidence ConfidenceLevel,
    decimal ConfidenceScore,
    BankTransactionStatus ResultingStatus,
    string Explanation,
    CandidateDriverDto? Candidate = null
);
