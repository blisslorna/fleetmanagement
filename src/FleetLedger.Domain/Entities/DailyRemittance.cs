using System;
using System.Collections.Generic;
using System.Linq;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

public class DailyRemittance : BaseEntity
{
    public int VehicleId { get; set; }
    public Vehicle Vehicle { get; set; } = null!;

    public int? DriverId { get; set; }
    public Driver? Driver { get; set; }

    public DateTime RemittanceDate { get; set; }
    public decimal OriginalTarget { get; set; }
    public decimal ExpectedAmount { get; set; }

    public DailyRemittanceDayStatus DayStatus { get; set; } = DailyRemittanceDayStatus.Open;

    /// <summary>
    /// Auxiliary read-cache only. Never treated as the authoritative source of truth.
    /// Updated transactionally whenever allocations change. Can be rebuilt from active payment_allocations at any time.
    /// </summary>
    public decimal CachedAllocatedAmount { get; set; }

    /// <summary>
    /// Actual collections remitted for this date, including voluntary collections on Exempted (KES 0 target) holiday shifts.
    /// </summary>
    public decimal ActualRemittedAmount { get; set; }

    public bool IsHolidayDecisionPending { get; set; }

    public DailyRemittanceStatus Status { get; set; } = DailyRemittanceStatus.Pending;
    public string? Notes { get; set; }

    public ICollection<PaymentAllocation> Allocations { get; set; } = [];
    public ICollection<DailyRemittanceAdjustment> Adjustments { get; set; } = [];
    public ICollection<DailyRemittanceDriverShift> DriverShifts { get; set; } = [];

    /// <summary>
    /// Sum of all active working shift portions (excluding day off).
    /// </summary>
    public decimal GetTotalWorkingShiftPortions()
    {
        return DriverShifts?.Where(s => !s.IsDayOff).Sum(s => s.IndicativeTarget) ?? 0m;
    }

    /// <summary>
    /// Computes the non-negative effective target: OriginalTarget + sum(Adjustments).
    /// Returns 0m when Status is Exempted or when a Public Holiday decision is still pending.
    /// </summary>
    public decimal GetEffectiveTarget()
    {
        if (Status == DailyRemittanceStatus.Exempted || Status == DailyRemittanceStatus.PendingHolidayDecision || IsHolidayDecisionPending)
            return 0m;

        var adjustmentsSum = Adjustments?.Sum(a => a.AmountAdjustment) ?? 0m;
        if (adjustmentsSum != 0m && OriginalTarget > 0m)
        {
            return Math.Max(0m, OriginalTarget + adjustmentsSum);
        }

        return Math.Max(0m, ExpectedAmount);
    }

    /// <summary>
    /// Authoritative total amount received, dynamically calculated from active payment allocations
    /// or voluntary remitted amounts when no standard target allocations apply.
    /// </summary>
    public decimal GetAuthoritativeAllocatedAmount()
    {
        if (Allocations != null && Allocations.Count > 0)
        {
            var activeSum = Allocations.Where(a => a.Status == PaymentAllocationStatus.Active).Sum(a => a.AllocatedAmount);
            return Status == DailyRemittanceStatus.Exempted
                ? Math.Max(activeSum, ActualRemittedAmount)
                : activeSum;
        }

        return Status == DailyRemittanceStatus.Exempted
            ? Math.Max(CachedAllocatedAmount, ActualRemittedAmount)
            : CachedAllocatedAmount;
    }

    /// <summary>
    /// Authoritative balance (outstanding deficit) if effective target > allocated received.
    /// If Status is Exempted or a holiday decision is pending, there is no outstanding deficit.
    /// </summary>
    public decimal GetAuthoritativeBalance()
    {
        if (Status == DailyRemittanceStatus.Exempted || Status == DailyRemittanceStatus.PendingHolidayDecision || IsHolidayDecisionPending)
            return 0m;

        var target = GetEffectiveTarget();
        var allocated = GetAuthoritativeAllocatedAmount();
        return allocated < target ? target - allocated : 0m;
    }

    /// <summary>
    /// Authoritative surplus if allocated received > effective target.
    /// Voluntary collections on Exempted (KES 0) or pending holiday shifts do not inflate overpayment balances.
    /// </summary>
    public decimal GetAuthoritativeSurplus()
    {
        if (Status == DailyRemittanceStatus.Exempted || Status == DailyRemittanceStatus.PendingHolidayDecision || IsHolidayDecisionPending)
            return 0m;

        var target = GetEffectiveTarget();
        var allocated = GetAuthoritativeAllocatedAmount();
        return allocated > target ? allocated - target : 0m;
    }

    /// <summary>
    /// Recomputes and updates the remittance status based on current authoritative allocation, day completion, and effective target.
    /// </summary>
    public void RecalculateStatus()
    {
        if (Status == DailyRemittanceStatus.Exempted)
        {
            var collected = GetAuthoritativeAllocatedAmount();
            if (collected > ActualRemittedAmount)
                ActualRemittedAmount = collected;
            ExpectedAmount = 0m;
            return;
        }

        if (Status == DailyRemittanceStatus.PendingHolidayDecision || IsHolidayDecisionPending)
        {
            Status = DailyRemittanceStatus.PendingHolidayDecision;
            IsHolidayDecisionPending = true;
            ExpectedAmount = 0m;
            return;
        }

        var target = GetEffectiveTarget();
        ExpectedAmount = target;
        var allocated = GetAuthoritativeAllocatedAmount();
        ActualRemittedAmount = allocated;

        if (DayStatus == DailyRemittanceDayStatus.Open)
        {
            if (allocated == 0m)
            {
                Status = target == 0m ? DailyRemittanceStatus.FullyPaid : DailyRemittanceStatus.Pending;
            }
            else if (allocated == target)
            {
                Status = DailyRemittanceStatus.FullyPaid;
            }
            else if (allocated < target)
            {
                Status = DailyRemittanceStatus.Underpaid;
            }
            else
            {
                Status = DailyRemittanceStatus.Overpaid;
            }
        }
        else // Closed
        {
            if (allocated == target)
            {
                Status = DailyRemittanceStatus.FullyPaid;
            }
            else if (allocated < target)
            {
                Status = DailyRemittanceStatus.Underpaid;
            }
            else
            {
                Status = DailyRemittanceStatus.Overpaid;
            }
        }
    }
}
