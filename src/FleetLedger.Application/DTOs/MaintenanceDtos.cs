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
    DateTime CreatedAt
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
    bool AlsoRecordExpense = true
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
    bool AlsoRecordExpense = true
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
