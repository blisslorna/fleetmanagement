using System;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

public class DriverRouteAssignment : BaseEntity
{
    public int DriverId { get; set; }
    public Driver Driver { get; set; } = null!;

    public int RouteId { get; set; }
    public Route Route { get; set; } = null!;

    public int? VehicleId { get; set; }
    public Vehicle? Vehicle { get; set; }

    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Notes { get; set; }
}

public class DriverIncident : BaseEntity
{
    public int DriverId { get; set; }
    public Driver Driver { get; set; } = null!;

    public int? VehicleId { get; set; }
    public Vehicle? Vehicle { get; set; }

    public DateOnly IncidentDate { get; set; }
    public DriverIncidentCategory Category { get; set; } = DriverIncidentCategory.Other;
    public DriverIncidentSeverity Severity { get; set; } = DriverIncidentSeverity.Minor;
    public string Description { get; set; } = string.Empty;
    public DriverIncidentAction ActionTaken { get; set; } = DriverIncidentAction.Warning;
    public int DeductionPoints { get; set; }
    public decimal FineOrDamageAmount { get; set; }
    public bool ChargeToDriverRecoverable { get; set; }
    public bool IsResolved { get; set; }
    public string? ResolutionNotes { get; set; }
    public int? JournalEntryId { get; set; }
    public string CreatedBy { get; set; } = "Owner";
}

public class VehicleMileageLog : BaseEntity
{
    public int VehicleId { get; set; }
    public Vehicle Vehicle { get; set; } = null!;

    public DateOnly WeekStartDate { get; set; }
    public DateOnly WeekEndDate { get; set; }
    public decimal OpeningOdometerKm { get; set; }
    public decimal ClosingOdometerKm { get; set; }
    public decimal DistanceCoveredKm { get; set; }

    public int? PrimaryDriverId { get; set; }
    public Driver? PrimaryDriver { get; set; }

    public string? Notes { get; set; }
    public string RecordedBy { get; set; } = "Owner";
}
