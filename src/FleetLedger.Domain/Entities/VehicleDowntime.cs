using System;
using FleetLedger.Domain.Common;

namespace FleetLedger.Domain.Entities;

/// <summary>
/// Authoritative fleet-level record of a vehicle being off-road / grounded.
/// Tracks mechanical breakdowns, scheduled workshop maintenance, impounds, inspections, etc.
/// Automatically cascades to daily remittance targets (exemption or proportional reduction)
/// and driver shift status (drivers stand down).
/// </summary>
public class VehicleDowntime : BaseEntity
{
    public int VehicleId { get; set; }
    public Vehicle Vehicle { get; set; } = null!;

    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }

    public string DowntimeType { get; set; } = "Mechanical Breakdown";
    public string Reason { get; set; } = string.Empty;

    /// <summary>
    /// If true, remittance target is exempted (KES 0) or reduced in proportion for partial days.
    /// </summary>
    public bool ExemptRemittance { get; set; } = true;

    /// <summary>
    /// If true, represents a partial operating day rather than a full-day grounding.
    /// </summary>
    public bool IsPartialDay { get; set; } = false;

    /// <summary>
    /// Target reduction percentage (e.g. 50 for 50% discount on target). Defaults to 100% for full-day grounding.
    /// </summary>
    public decimal ReductionPercentage { get; set; } = 100m;

    /// <summary>
    /// Optional foreign key to a linked maintenance record.
    /// </summary>
    public int? MaintenanceRecordId { get; set; }
    public MaintenanceRecord? MaintenanceRecord { get; set; }

    /// <summary>
    /// "Active" while vehicle is grounded; "Resolved" once restored to road service; "Reversed" if voided as erroneous.
    /// </summary>
    public string Status { get; set; } = "Active";

    public DateTime? ResolvedAt { get; set; }
    public string? ResolvedBy { get; set; }
    public string? ResolutionNotes { get; set; }

    public DateTime? ReversedAtUtc { get; set; }
    public string? ReversedBy { get; set; }
    public string? ReversalReason { get; set; }

    public string? Notes { get; set; }
}
