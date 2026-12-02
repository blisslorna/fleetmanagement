using System;
using System.Collections.Generic;

namespace FleetLedger.Application.DTOs;

public record VehicleDowntimeDto(
    int Id,
    int VehicleId,
    string VehicleRegistration,
    DateTime StartDate,
    DateTime? EndDate,
    string DowntimeType,
    string Reason,
    bool ExemptRemittance,
    bool IsPartialDay,
    decimal ReductionPercentage,
    int? MaintenanceRecordId,
    string Status,
    DateTime? ResolvedAt,
    string? ResolvedBy,
    string? ResolutionNotes,
    string? Notes,
    DateTime CreatedAt
);

public record CreateVehicleDowntimeDto(
    int VehicleId,
    DateTime StartDate,
    DateTime? EndDate,
    string DowntimeType,
    string Reason,
    bool ExemptRemittance = true,
    bool IsPartialDay = false,
    decimal ReductionPercentage = 100m,
    int? MaintenanceRecordId = null,
    string? Notes = null
);

public record ResolveVehicleDowntimeDto(
    int Id,
    DateTime? ResolvedDate = null,
    string? ResolutionNotes = null,
    string? ResolvedBy = "Fleet Owner",
    bool RestoreVehicleStatus = true
);
