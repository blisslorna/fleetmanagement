using System;
using System.Collections.Generic;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public record CreateAssignmentDto(
    int DriverId,
    int VehicleId,
    DateTime StartDate,
    DateTime? EndDate = null,
    decimal DailyTarget = 0m,
    string? Notes = null,
    string? CreatedBy = null,
    bool IsCoDriver = false,
    bool ReplacePreviousDriver = false,
    ShiftType ShiftType = ShiftType.FullDay
);

public record UpdateAssignmentDto(
    int AssignmentId,
    DateTime StartDate,
    DateTime? EndDate = null,
    decimal DailyTarget = 0m,
    AssignmentStatus Status = AssignmentStatus.Active,
    string? Notes = null,
    string? UpdatedBy = null,
    ShiftType ShiftType = ShiftType.FullDay
);

public record EndAssignmentDto(
    int AssignmentId,
    DateTime EndDate,
    string? Notes
);

public record CancelAssignmentDto(
    int AssignmentId,
    string Reason,
    string? CancelledBy = null
);

public record DriverVehicleAssignmentDto(
    int Id,
    int DriverId,
    string DriverName,
    int VehicleId,
    string VehicleRegistration,
    DateTime StartDate,
    DateTime? EndDate,
    decimal DailyTarget,
    AssignmentStatus Status,
    bool IsActive,
    string? Notes,
    string? CreatedBy = null,
    DateTime? CreatedAt = null,
    DateTime? UpdatedAt = null,
    bool IsCoDriver = false,
    ShiftType ShiftType = ShiftType.FullDay
)
{
    public IReadOnlyList<string>? Warnings { get; init; }
}

public record AssignmentResolutionDto(
    bool Found,
    int? AssignmentId,
    int? DriverId,
    string? DriverName,
    int? VehicleId,
    string? VehicleRegistration,
    decimal DailyTarget,
    string Explanation
);
