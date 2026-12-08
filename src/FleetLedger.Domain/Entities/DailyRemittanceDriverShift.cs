using System;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

/// <summary>
/// Represents a driver's assigned shift or working schedule for a vehicle's operating day.
/// Individual shift targets are indicative portions of the vehicle's total obligation rather than independent targets.
/// </summary>
public class DailyRemittanceDriverShift : BaseEntity
{
    public int DailyRemittanceId { get; set; }
    public DailyRemittance DailyRemittance { get; set; } = null!;

    public int DriverId { get; set; }
    public Driver Driver { get; set; } = null!;

    public ShiftType ShiftType { get; set; } = ShiftType.FullDay;
    public ScheduleStatus ScheduleStatus { get; set; } = ScheduleStatus.Scheduled;
    public TimeSpan? StartTime { get; set; }
    public TimeSpan? EndTime { get; set; }

    /// <summary>
    /// Indicative portion of the vehicle daily target assigned to this driver's shift.
    /// Used for driver accountability; the vehicle's authoritative financial obligation is DailyRemittance.EffectiveTarget.
    /// </summary>
    public decimal IndicativeTarget { get; set; }

    /// <summary>
    /// Indicates that the driver has an approved day off.
    /// A day off for one driver does not reduce the vehicle's obligation if another driver operates the vehicle.
    /// </summary>
    public bool IsDayOff { get; set; } = false;

    /// <summary>
    /// Type of day off: "Routine" (standard rest day like Sunday), "AdHoc" (one-off request), or "Swapped".
    /// </summary>
    public string? DayOffType { get; set; }

    /// <summary>
    /// Records vehicle downtime/occurrence if the matatu was grounded on this shift (e.g. Under Maintenance, Breakdown).
    /// </summary>
    public string? OccurrenceReason { get; set; }

    /// <summary>
    /// True if the driver is operating as a temporary or replacement driver for this shift.
    /// </summary>
    public bool IsReplacementDriver { get; set; } = false;

    public HolidayWorkOutcome HolidayWorkOutcome { get; set; } = HolidayWorkOutcome.NotApplicable;

    public string? Notes { get; set; }
}
