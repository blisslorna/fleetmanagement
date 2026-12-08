using System;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

/// <summary>
/// Stores the Owner/Admin target decision for a specific calendar occurrence of a PublicHoliday.
/// Recurring annual holidays resolve cleanly per calendar year via (PublicHolidayId, HolidayDate).
/// </summary>
public class PublicHolidayOccurrenceDecision : BaseEntity
{
    public int PublicHolidayId { get; set; }
    public PublicHoliday PublicHoliday { get; set; } = null!;

    public DateOnly HolidayDate { get; set; }
    public HolidayDecisionStatus DecisionStatus { get; set; } = HolidayDecisionStatus.Pending;
    public decimal? TargetPercentage { get; set; }
    public bool FallbackApplied { get; set; }
    public string? Notes { get; set; }
    public string? DecidedByUserId { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
}
