using System;
using System.Collections.Generic;
using System.Linq;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

public class Payment : BaseEntity
{
    public int? BankTransactionId { get; set; }
    public BankTransaction? BankTransaction { get; set; }

    public int DriverId { get; set; }
    public Driver Driver { get; set; } = null!;

    public int VehicleId { get; set; }
    public Vehicle Vehicle { get; set; } = null!;

    public decimal Amount { get; set; }
    public DateTime PaymentDate { get; set; }
    public PaymentMatchingMethod MatchingMethod { get; set; } = PaymentMatchingMethod.ExactName;
    public MatchConfidence MatchingConfidence { get; set; } = MatchConfidence.High;
    public PaymentStatus Status { get; set; } = PaymentStatus.Confirmed;
    public string? Notes { get; set; }

    public ICollection<PaymentAllocation> Allocations { get; set; } = [];

    /// <summary>
    /// Computes the authoritative total amount actively allocated from this payment.
    /// Excludes reversed allocations.
    /// </summary>
    public decimal GetAllocatedAmount()
    {
        return Allocations?.Where(a => a.Status == PaymentAllocationStatus.Active).Sum(a => a.AllocatedAmount) ?? 0m;
    }

    /// <summary>
    /// Computes the authoritative unallocated amount remaining from this payment.
    /// If payment is reversed, remaining amount is zero.
    /// Invariant: remaining = (Status == Reversed ? 0 : Amount) - sum(Active Allocations).
    /// </summary>
    public decimal GetRemainingUnallocatedAmount()
    {
        if (Status == PaymentStatus.Reversed)
            return 0m;

        return Math.Max(0m, Amount - GetAllocatedAmount());
    }
}
