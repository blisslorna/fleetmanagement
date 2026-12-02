using System;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

public class DriverVehicleAssignment : BaseEntity
{
    public int DriverId { get; set; }
    public Driver Driver { get; set; } = null!;

    public int VehicleId { get; set; }
    public Vehicle Vehicle { get; set; } = null!;

    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public decimal DailyTarget { get; set; }
    public string? Notes { get; set; }
    public bool IsCoDriver { get; set; } = false;
    public ShiftType ShiftType { get; set; } = ShiftType.FullDay;
    
    public AssignmentStatus Status { get; set; } = AssignmentStatus.Active;
    
    public bool IsActive
    {
        get => Status == AssignmentStatus.Active && (!EndDate.HasValue || EndDate.Value.Date >= DateTime.UtcNow.Date);
        set
        {
            if (!value && Status == AssignmentStatus.Active)
            {
                Status = AssignmentStatus.Ended;
            }
            else if (value && Status != AssignmentStatus.Active)
            {
                Status = AssignmentStatus.Active;
            }
        }
    }

    public string? CreatedBy { get; set; }
    public string? UpdatedBy { get; set; }

    /// <summary>
    /// Checks if a given payment or operational date falls within this assignment's date range.
    /// Invariant: start_date <= date AND (end_date is null OR end_date >= date).
    /// </summary>
    public bool CoversDate(DateTime date)
    {
        if (Status == AssignmentStatus.Cancelled) return false;
        var targetDate = date.Date;
        var start = StartDate.Date;
        if (targetDate < start) return false;
        if (EndDate.HasValue && targetDate > EndDate.Value.Date) return false;
        return true;
    }

    /// <summary>
    /// Validates whether this assignment overlaps with a proposed date window.
    /// </summary>
    public bool OverlapsWith(DateTime otherStart, DateTime? otherEnd)
    {
        if (Status == AssignmentStatus.Cancelled) return false;
        var s1 = StartDate.Date;
        var e1 = EndDate?.Date ?? (Status == AssignmentStatus.Ended ? (UpdatedAt?.Date ?? StartDate.Date) : DateTime.MaxValue.Date);

        var s2 = otherStart.Date;
        var e2 = otherEnd?.Date ?? DateTime.MaxValue.Date;

        return s1 <= e2 && e1 >= s2;
    }
}
