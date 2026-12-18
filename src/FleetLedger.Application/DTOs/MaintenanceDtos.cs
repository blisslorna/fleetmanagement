using System;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.DTOs;

public record MaintenanceRecordDto(
    int Id,
    int VehicleId,
    string VehicleRegistration,
    DateTime ServiceDate,
    MaintenanceType MaintenanceType,
    string Description,
    int Mileage,
    decimal Cost,
    string? Garage,
    DateTime? NextServiceDate,
    int? NextServiceMileage,
    MaintenanceStatus Status,
    DateTime? CompletedDate,
    string? InvoiceNumber,
    string? TechnicianNotes,
    string? Notes,
    int? ExpenseId,
    DateTime CreatedAt,
    ShiftImpactMode ShiftImpactMode = ShiftImpactMode.NoShiftImpact,
    DateTime? ImpactStartDate = null,
    DateTime? ImpactEndDate = null,
    decimal? AdjustedExpectedAmount = null,
    int? LinkedDowntimeId = null,
    string? BankReference = null,
    int? BankAccountId = null,
    int? LinkedBankStatementLineId = null
);

public record CreateMaintenanceDto(
    int VehicleId,
    DateTime ServiceDate,
    MaintenanceType MaintenanceType,
    string Description,
    int Mileage,
    decimal Cost,
    string? Garage,
    DateTime? NextServiceDate = null,
    int? NextServiceMileage = null,
    string? InvoiceNumber = null,
    string? TechnicianNotes = null,
    string? Notes = null,
    MaintenanceStatus InitialStatus = MaintenanceStatus.Completed,
    bool AlsoRecordExpense = true,
    ShiftImpactMode ShiftImpactMode = ShiftImpactMode.NoShiftImpact,
    DateTime? ImpactStartDate = null,
    DateTime? ImpactEndDate = null,
    decimal? AdjustedExpectedAmount = null,
    string? BankReference = null,
    int? BankAccountId = null
);

public record UpdateMaintenanceDto(
    int Id,
    DateTime ServiceDate,
    MaintenanceType MaintenanceType,
    string Description,
    int Mileage,
    decimal Cost,
    string? Garage,
    DateTime? NextServiceDate,
    int? NextServiceMileage,
    MaintenanceStatus Status,
    string? InvoiceNumber,
    string? TechnicianNotes,
    string? Notes,
    bool AlsoRecordExpense = true,
    ShiftImpactMode ShiftImpactMode = ShiftImpactMode.NoShiftImpact,
    DateTime? ImpactStartDate = null,
    DateTime? ImpactEndDate = null,
    decimal? AdjustedExpectedAmount = null,
    string? BankReference = null,
    int? BankAccountId = null
);

public record TransitionMaintenanceStatusDto(
    MaintenanceStatus NewStatus,
    string? Reason = null
);

public record MaintenanceAlertDto(
    int VehicleId,
    string RegistrationNumber,
    MaintenanceType MaintenanceType,
    DateTime? NextServiceDate,
    int? NextServiceMileage,
    int CurrentMileage,
    int? DaysRemaining,
    int? OverdueMileage,
    bool IsOverdue
);

public record MaintenanceFilterDto(
    int? VehicleId = null,
    MaintenanceStatus? Status = null,
    MaintenanceType? Type = null,
    DateTime? StartDate = null,
    DateTime? EndDate = null
);

public record UnifiedServiceDowntimeDto(
    int Id,
    string RecordType, // "Maintenance" | "Downtime"
    int? LinkedMaintenanceId,
    int? LinkedDowntimeId,
    int VehicleId,
    string VehicleRegistration,
    DateTime Date,
    DateTime? EndDate,
    string CategoryLabel,
    string RawCategory,
    string Description,
    string? Garage,
    int? Mileage,
    ShiftImpactMode ShiftImpactMode,
    string ShiftImpactSummary,
    decimal? AdjustedExpectedAmount,
    decimal? CostAmount,
    bool ExpensePosted,
    int? ExpenseId,
    string Status,
    bool IsActiveGrounding,
    string? Notes = null,
    string? InvoiceNumber = null,
    DateTime? NextServiceDate = null,
    int? NextServiceMileage = null
);

public record CreateDowntimeDto(
    int VehicleId,
    string DowntimeType,
    string Reason,
    DateTime StartDate,
    DateTime? EndDate = null,
    ShiftImpactMode ShiftImpactMode = ShiftImpactMode.FullShiftExempt,
    decimal? AdjustedExpectedAmount = null,
    string? Notes = null,
    bool AlsoLogMaintenanceCost = false,
    MaintenanceType? MaintenanceType = null,
    decimal? Cost = null,
    int? Mileage = null,
    string? Garage = null,
    string? InvoiceNumber = null,
    bool AlsoRecordExpense = true,
    string? BankReference = null,
    int? BankAccountId = null
);

public record UpdateDowntimeDto(
    int Id,
    string DowntimeType,
    string Reason,
    DateTime StartDate,
    DateTime? EndDate = null,
    ShiftImpactMode ShiftImpactMode = ShiftImpactMode.FullShiftExempt,
    decimal? AdjustedExpectedAmount = null,
    string? Notes = null,
    string Status = "Active",
    bool AlsoLogMaintenanceCost = false,
    MaintenanceType? MaintenanceType = null,
    decimal? Cost = null,
    int? Mileage = null,
    string? Garage = null,
    string? InvoiceNumber = null,
    bool AlsoRecordExpense = true,
    string? BankReference = null,
    int? BankAccountId = null
);

public record TransitionDowntimeStatusDto(
    string NewStatus,
    string? Reason = null
);
