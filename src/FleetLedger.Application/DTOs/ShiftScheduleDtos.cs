using System;
using System.Collections.Generic;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public record ShiftsSummaryDto(
    int VehiclesScheduled,
    int DriversScheduled,
    int ShiftsRequiringAttention
);

public record VehicleDailyScheduleDto(
    int VehicleId,
    string VehicleRegistration,
    string VehicleMakeModel,
    VehicleStatus VehicleStatus,
    decimal EffectiveDailyTarget,
    int DailyRemittanceId,
    DailyRemittanceStatus RemittanceStatus,
    decimal AllocatedAmount,
    decimal OutstandingBalance,
    IReadOnlyList<ShiftScheduleItemDto> Shifts,
    bool IsPublicHoliday = false,
    string? PublicHolidayName = null,
    int? PublicHolidayId = null,
    HolidayDecisionStatus? HolidayDecisionStatus = null,
    bool IsHolidayDecisionPending = false,
    decimal? HolidayTargetPercentage = null,
    bool HolidayFallbackApplied = false,
    decimal ActualRemittedAmount = 0m
);

public record ShiftScheduleItemDto(
    int Id,
    int DailyRemittanceId,
    int VehicleId,
    string VehicleRegistration,
    int DriverId,
    string DriverName,
    string? DriverPhoneNumber,
    ShiftType ShiftType,
    ScheduleStatus ScheduleStatus,
    TimeSpan? StartTime,
    TimeSpan? EndTime,
    bool IsDayOff,
    bool IsReplacementDriver,
    string? Notes,
    DateTime OperatingDate,
    bool IsPublicHoliday = false,
    string? PublicHolidayName = null,
    decimal IndicativeTarget = 0m,
    HolidayWorkOutcome HolidayWorkOutcome = HolidayWorkOutcome.NotApplicable,
    HolidayDecisionStatus? HolidayDecisionStatus = null,
    bool IsHolidayDecisionPending = false
);

public record CreateOrUpdateShiftDto(
    int? Id,
    int VehicleId,
    int DriverId,
    DateTime OperatingDate,
    ShiftType ShiftType,
    ScheduleStatus? ScheduleStatus,
    TimeSpan? StartTime,
    TimeSpan? EndTime,
    bool IsDayOff,
    string? Notes,
    string? Reason,
    bool OverrideConflicts = false,
    bool ExemptVehicleTarget = false
);

public record ShiftValidationResultDto(
    bool IsValid,
    bool HasConflict,
    string? ConflictMessage,
    bool CanOverride
);

public record WeeklyDriverScheduleDto(
    int DriverId,
    string DriverName,
    string? DriverPhoneNumber,
    IReadOnlyList<WeeklyShiftCellDto> Days
);

public record WeeklyShiftCellDto(
    DateTime Date,
    int? ShiftId,
    int? VehicleId,
    string? VehicleRegistration,
    ShiftType? ShiftType,
    ScheduleStatus? ScheduleStatus,
    TimeSpan? StartTime,
    TimeSpan? EndTime,
    bool IsDayOff,
    bool HasConflict,
    bool IsPublicHoliday = false,
    string? PublicHolidayName = null
);

public record WeeklyScheduleResultDto(
    DateTime StartDate,
    DateTime EndDate,
    IReadOnlyList<WeeklyDriverScheduleDto> Drivers,
    int TotalShiftsInWeek,
    int UnassignedVehiclesCount
);

public record PublicHolidayDto(
    int Id,
    DateOnly Date,
    string Name,
    bool IsRecurringAnnual,
    string? Notes
);

public record CreatePublicHolidayDto(
    DateOnly Date,
    string Name,
    bool IsRecurringAnnual = false,
    string? Notes = null
);

public record HolidayPerDriverDecisionItemDto(
    int DriverId,
    int? ShiftId,
    bool IsWorking,
    decimal? CustomTarget = null,
    HolidayWorkOutcome? WorkOutcome = null,
    string? Notes = null
);

public record VoluntaryHolidayCollectionDto(
    int RemittanceId,
    decimal Amount,
    string? Notes = null
);

public record HolidayDecisionRequestDto(
    HolidayDecisionStatus DecisionStatus,
    decimal? TargetPercentage = null,
    DateOnly? HolidayDate = null,
    string? Notes = null,
    IReadOnlyList<HolidayPerDriverDecisionItemDto>? DriverOverrides = null,
    string? OverrideReason = null,
    string? ClientIpAddress = null
);

public record UpdateHolidayShiftOutcomeDto(
    HolidayWorkOutcome WorkOutcome,
    string? Notes = null,
    string? ClientIpAddress = null
);

public record PendingHolidayShiftItemDto(
    int? ShiftId,
    int RemittanceId,
    int VehicleId,
    string VehicleRegistration,
    int DriverId,
    string DriverName,
    ShiftType ShiftType,
    bool IsDayOff,
    decimal StandardTarget,
    decimal CurrentTarget,
    HolidayWorkOutcome WorkOutcome,
    bool IsWorking
);

public record PendingHolidayDecisionSummaryDto(
    int PublicHolidayId,
    string HolidayName,
    DateOnly HolidayDate,
    bool IsRecurringAnnual,
    HolidayDecisionStatus DecisionStatus,
    decimal? TargetPercentage,
    bool FallbackApplied,
    int TotalRemittancesCount,
    int TotalShiftsCount,
    decimal TotalStandardExpectedTarget,
    decimal TotalCurrentTarget,
    string? Notes,
    string? DecidedByUserId,
    DateTime? DecidedAtUtc,
    IReadOnlyList<PendingHolidayShiftItemDto> Shifts,
    bool IsPeriodLocked = false,
    string? LockedPeriodMessage = null,
    int DaysUntilHoliday = 0,
    bool IsWithinLeadWindow = false,
    int LeadNotificationDays = 1
);

public record OwnerNotificationDto(
    int Id,
    string NotificationType,
    string Title,
    string Message,
    NotificationSeverity Severity,
    int? PublicHolidayId,
    DateOnly? HolidayDate,
    string? ActionUrl,
    string Status,
    bool IsRead,
    DateTime CreatedAt,
    DateTime? ResolvedAtUtc
);
