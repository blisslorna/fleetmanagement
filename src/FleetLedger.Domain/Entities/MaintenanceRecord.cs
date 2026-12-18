using System;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

public class MaintenanceRecord : BaseEntity
{
    public int VehicleId { get; set; }
    public Vehicle Vehicle { get; set; } = null!;

    public DateTime ServiceDate { get; set; }
    public MaintenanceType MaintenanceType { get; set; } = MaintenanceType.Other;
    public string Description { get; set; } = string.Empty;
    public int Mileage { get; set; }
    public decimal Cost { get; set; }
    public string? Garage { get; set; }
    public DateTime? NextServiceDate { get; set; }
    public int? NextServiceMileage { get; set; }
    public string? Notes { get; set; }

    public MaintenanceStatus Status { get; set; }
    public DateTime? CompletedDate { get; set; }
    public string? InvoiceNumber { get; set; }
    public string? TechnicianNotes { get; set; }

    public int? ExpenseId { get; set; }
    public Expense? Expense { get; set; }

    public ShiftImpactMode ShiftImpactMode { get; set; } = ShiftImpactMode.NoShiftImpact;
    public DateTime? ImpactStartDate { get; set; }
    public DateTime? ImpactEndDate { get; set; }
    public decimal? AdjustedExpectedAmount { get; set; }
    public int? LinkedDowntimeId { get; set; }

    // Bank statement 1-to-Many reference matching (never unique)
    public string? BankReference { get; set; }
    public string? NormalizedBankReference { get; set; }
    public int? BankAccountId { get; set; }
    public int? LinkedBankStatementLineId { get; set; }
}
