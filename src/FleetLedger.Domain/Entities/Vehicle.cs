using System;
using System.Collections.Generic;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

public class Vehicle : BaseEntity
{
    public string RegistrationNumber { get; set; } = string.Empty;
    public string Make { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public int Year { get; set; }
    public string? ChassisNumber { get; set; }
    public string? EngineNumber { get; set; }

    public int? RouteId { get; set; }
    public Route? Route { get; set; }

    public string? Sacco { get; set; }
    public string VehicleType { get; set; } = "14-Seater";
    public int Capacity { get; set; } = 14;
    public int CurrentMileage { get; set; }
    public decimal CurrentOdometerKm { get; set; }
    public decimal ExpectedDailyRemittance { get; set; }
    public decimal ExpectedWeeklyRemittance { get; set; }
    public VehicleStatus Status { get; set; } = VehicleStatus.Active;
    public DateTime? PurchaseDate { get; set; }
    public decimal? PurchasePrice { get; set; }
    public DateOnly? InsuranceExpiry { get; set; }
    public DateOnly? NtsaInspectionExpiry { get; set; }
    public DateOnly? PsvLicenseExpiry { get; set; }
    public DateOnly? SpeedGovernorExpiry { get; set; }
    public string? InsuranceProvider { get; set; }
    public string? PolicyNumber { get; set; }
    public string? Notes { get; set; }

    // Disposal / Sale Metadata
    public DateTime? DisposedAtUtc { get; set; }
    public DateOnly? SaleDate { get; set; }
    public decimal? SalePriceKes { get; set; }
    public string? BuyerName { get; set; }
    public string? DisposalReference { get; set; }
    public string? DisposedByUserId { get; set; }

    public ICollection<DriverVehicleAssignment> Assignments { get; set; } = [];
    public ICollection<Payment> Payments { get; set; } = [];
    public ICollection<DailyRemittance> DailyRemittances { get; set; } = [];
    public ICollection<Expense> Expenses { get; set; } = [];
    public ICollection<MaintenanceRecord> MaintenanceRecords { get; set; } = [];
    public ICollection<VehicleDocument> Documents { get; set; } = [];
    public ICollection<VehicleDowntime> Downtimes { get; set; } = [];
    public ICollection<VehicleMileageLog> MileageLogs { get; set; } = [];
}
