using System;
using System.Collections.Generic;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public record FleetDailySummaryDto(
    DateTime Date,
    DailyRemittanceDayStatus DayStatus,
    decimal TotalEffectiveTarget,
    decimal TotalAllocatedRemittance,
    decimal TotalDeficit,
    decimal TotalSurplus,
    decimal CollectionRatePercent,
    int ActiveVehiclesCount,
    int FullyPaidCount,
    int UnderpaidCount,
    int PendingCount,
    int OverpaidCount,
    int ExemptedCount
);

public record DriverShiftDto(
    int Id,
    int DailyRemittanceId,
    int DriverId,
    string DriverName,
    ShiftType ShiftType,
    TimeSpan? StartTime,
    TimeSpan? EndTime,
    decimal IndicativeTarget,
    bool IsDayOff,
    bool IsReplacementDriver,
    string? Notes,
    HolidayWorkOutcome HolidayWorkOutcome = HolidayWorkOutcome.NotApplicable
);

public record DailyShiftConfigItemDto(
    int DriverId,
    ShiftType ShiftType,
    decimal IndicativeTarget,
    bool IsDayOff = false,
    bool IsReplacementDriver = false,
    TimeSpan? StartTime = null,
    TimeSpan? EndTime = null,
    string? Notes = null
);

public record ConfigureDailyShiftsDto(
    int RemittanceId,
    IReadOnlyList<DailyShiftConfigItemDto> Shifts,
    string ConfiguredBy = "Owner",
    string? Reason = null
);

public record RemittanceItemDto(
    int Id,
    int VehicleId,
    string VehicleRegistration,
    int? DriverId,
    string? DriverName,
    string? RouteName,
    DateTime RemittanceDate,
    DailyRemittanceDayStatus DayStatus,
    decimal OriginalTarget,
    decimal EffectiveTarget,
    decimal TotalAdjustments,
    decimal AuthoritativeReceivedAmount,
    decimal OutstandingDeficit,
    decimal DailySurplus,
    decimal AllocatedToPriorArrears,
    DailyRemittanceStatus Status,
    string? Notes,
    IReadOnlyList<DriverShiftDto>? DriverShifts = null,
    bool IsHolidayDecisionPending = false,
    decimal ActualRemittedAmount = 0m,
    string? PublicHolidayName = null,
    int? PublicHolidayId = null,
    HolidayDecisionStatus? HolidayDecisionStatus = null
);

public record RemittanceAllocationItemDto(
    int AllocationId,
    int PaymentId,
    DateTime PaymentDate,
    PaymentSourceType SourceType,
    decimal AllocatedAmount,
    PaymentAllocationStatus Status,
    string? Notes,
    DateTime CreatedAt,
    DateTime? ReversedAt,
    string? ReversedBy,
    string? ReversalReason
);

public record RemittanceDetailDto(
    RemittanceItemDto Remittance,
    IReadOnlyList<RemittanceAllocationItemDto> Allocations,
    IReadOnlyList<DailyRemittanceAdjustmentDto> Adjustments,
    IReadOnlyList<DriverShiftDto>? DriverShifts = null
);

public record DailyRemittanceAdjustmentDto(
    int Id,
    decimal AmountAdjustment,
    string Reason,
    string AdjustedBy,
    DateTime AdjustedAt
);

public record UpdateRemittanceTargetDto(
    int RemittanceId,
    decimal AdjustmentAmount,
    string Reason,
    string AdjustedBy = "Owner"
);

public record ExemptRemittanceDto(
    int RemittanceId,
    string Reason,
    string AdjustedBy = "Owner"
);

public record AutoAllocateBatchResultDto(
    int TotalPaymentsProcessed,
    int TotalAllocationsCreated,
    decimal TotalAmountAllocated,
    int AffectedVehiclesCount
);

public record VehicleFinancialPositionDto(
    int VehicleId,
    string VehicleRegistration,
    DateTime PeriodStart,
    DateTime PeriodEnd,
    decimal TotalAllocatedRemittance,
    decimal TotalVehicleExpenses,
    decimal VehicleNetOperatingResult,
    decimal TargetAchievementPercent,
    decimal CumulativeOutstandingDeficit
);

public record FleetFinancialPositionDto(
    DateTime PeriodStart,
    DateTime PeriodEnd,
    decimal TotalAllocatedRemittance,
    decimal TotalVehicleExpenses,
    decimal TotalFleetGeneralExpenses,
    decimal FleetNetOperatingResult
);
