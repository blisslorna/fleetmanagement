using System;
using System.Collections.Generic;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public record PrepaymentSummaryDto(
    decimal TotalOriginalAmount,
    decimal TotalAvailableBalance,
    decimal TotalAppliedToFutureBalance,
    decimal TotalRecognizedRevenue,
    decimal TotalRefundedOrReversed,
    decimal TotalLiabilityBalance2120,
    int ActivePrepaymentCount);

public record VehiclePrepaymentDto(
    int Id,
    string PrepaymentReference,
    int VehicleId,
    string VehicleRegistration,
    int? DriverId,
    string? DriverName,
    int? SourcePaymentId,
    string PaymentMethod,
    decimal OriginalAmount,
    decimal AvailableAmount,
    decimal AppliedAmount,
    decimal RecognizedAmount,
    decimal RefundedAmount,
    decimal ReversedAmount,
    decimal LiabilityBalance,
    string Currency,
    PrepaymentStatus Status,
    string LiabilityAccountCode,
    string RevenueAccountCode,
    string? Notes,
    string CreatedBy,
    DateTime CreatedAt);

public record PrepaymentMovementDto(
    int Id,
    int VehiclePrepaymentId,
    string PrepaymentReference,
    int VehicleId,
    string VehicleRegistration,
    int MovementSequence,
    PrepaymentMovementType MovementType,
    decimal Amount,
    decimal AvailableAfter,
    decimal AppliedAfter,
    decimal RecognizedAfter,
    decimal RefundedAfter,
    decimal ReversedAfter,
    decimal LiabilityAfter,
    string? DebitAccountCode,
    string? CreditAccountCode,
    DateTime MovementDate,
    DateTime? EffectiveOperatingDate,
    int? RelatedPaymentId,
    int? RelatedPaymentAllocationId,
    int? RelatedDailyRemittanceId,
    int? RelatedReversalId,
    string? Reference,
    string Explanation,
    string Actor);

public record PrepaymentLedgerResponseDto(
    PrepaymentSummaryDto Summary,
    IReadOnlyList<VehiclePrepaymentDto> Prepayments,
    IReadOnlyList<PrepaymentMovementDto> Movements);

public record CreatePrepaymentRequestDto(
    int PaymentId,
    decimal? Amount = null,
    string? Notes = null,
    string? IdempotencyKey = null);

public record AllocatePrepaymentRequestDto(
    int VehiclePrepaymentId,
    int DailyRemittanceId,
    decimal Amount,
    string? IdempotencyKey = null);

public record RefundPrepaymentRequestDto(
    int VehiclePrepaymentId,
    decimal Amount,
    string Reason,
    string? Reference = null,
    string? IdempotencyKey = null);

public record MaturePrepaymentsResultDto(
    DateTime AsOfBusinessDateEat,
    int AllocationsEvaluated,
    int AllocationsMatured,
    int AllocationsReleasedOnExemption,
    decimal TotalRevenueRecognized,
    decimal TotalReleasedToAvailable);
