using System;
using System.Collections.Generic;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public record ResolutionCandidateDriverDto(
    int DriverId,
    string DriverName,
    string MatchedAlias,
    int? CurrentVehicleId,
    string? CurrentVehicleRegistration
);

public record PaymentResolutionRequestDto(
    int? BankTransactionId,
    DateTime TransactionDate,
    decimal Amount,
    string DepositorName,
    string? RawTransactionReference = null
);

public record PaymentResolutionResultDto(
    PaymentResolutionStatus Status,
    int? DriverId,
    string? DriverName,
    int? DriverAliasId,
    string? MatchedAlias,
    int? VehicleId,
    string? VehicleRegistrationNumber,
    int? AssignmentId,
    decimal? EffectiveDailyTarget,
    decimal Amount,
    DateTime TransactionDate,
    DailyVehicleFinancialSummaryDto? VehicleFinancialSummary,
    string ResolutionExplanation,
    bool IsManualOverride = false,
    string? OverriddenBy = null,
    string? OverrideReason = null,
    IReadOnlyList<ResolutionCandidateDriverDto>? AmbiguousCandidates = null
);

public record ManualOverrideResolutionDto(
    int BankTransactionId,
    int DriverId,
    int VehicleId,
    string Reason,
    string OverriddenBy = "Owner"
);
