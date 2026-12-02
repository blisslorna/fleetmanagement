using System;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public record PaymentAllocationResultDto(
    int AllocationId,
    int PaymentId,
    int DailyRemittanceId,
    decimal AllocatedAmount,
    decimal RemainingPaymentAmount,
    decimal RemittanceExpectedAmount,
    decimal RemittanceAuthoritativeTotalReceived,
    decimal RemittanceBalance,
    decimal RemittanceSurplus,
    DailyRemittanceStatus RemittanceStatus
);

public record SettledArrearItemDto(
    int DailyRemittanceId,
    DateTime Date,
    decimal Amount,
    bool IsTargetDate
);

public record ArrearsFirstAllocationResultDto(
    int PaymentId,
    decimal TotalAllocated,
    IReadOnlyList<SettledArrearItemDto> SettledItems,
    bool HasSurplus,
    decimal SurplusAmount,
    DateTime? NextOperatingDate
);

public record DailyRemittanceSummaryDto(
    int Id,
    int VehicleId,
    string VehicleRegistration,
    int? DriverId,
    string? DriverName,
    DateTime RemittanceDate,
    decimal ExpectedAmount,
    decimal AuthoritativeReceivedAmount,
    decimal Balance,
    decimal Surplus,
    DailyRemittanceStatus Status
);

public record UnallocatedPaymentItemDto(
    int PaymentId,
    int? BankTransactionId,
    int VehicleId,
    string VehicleRegistration,
    int DriverId,
    string DriverName,
    decimal TotalAmount,
    decimal AllocatedAmount,
    decimal RemainingAmount,
    DateTime PaymentDate,
    string? Notes
);

public record AllocationPreviewRequestDto(
    int PaymentId,
    int VehicleId,
    string AllocationMethod,
    DateTime? RemittanceDate = null,
    decimal? Amount = null
);

public record AllocationPreviewResultDto(
    decimal OriginalTransactionAmount,
    decimal PreviouslyAllocatedAmount,
    decimal AmountBeingAllocated,
    decimal RemainingUnallocatedAmount,
    int VehicleId,
    string VehicleRegistration,
    IReadOnlyList<DateTime> RemittanceDatesSettled,
    decimal OutstandingBalanceBefore,
    decimal ExpectedOutstandingBalanceAfter,
    decimal SurplusCreated,
    decimal HistoricalArrearsRemaining,
    bool HasOlderOutstandingRemittance,
    string? WarningMessage
);

public record SpecificDateAllocationRequestDto(
    int PaymentId,
    int VehicleId,
    DateTime RemittanceDate,
    decimal Amount,
    string? Notes = null,
    bool OverrideOlderArrearsWarning = false
);

public record FifoAllocationRequestDto(
    int PaymentId,
    int VehicleId,
    decimal? Amount = null,
    string? Notes = null
);

