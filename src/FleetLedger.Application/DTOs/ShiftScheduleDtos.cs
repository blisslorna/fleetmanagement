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
    string? PublicHolidayName = null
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
    decimal IndicativeTarget = 0m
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
