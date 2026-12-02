using System;
using System.Collections.Generic;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

public class VehiclePrepayment : BaseEntity
{
    public string PrepaymentReference { get; set; } = string.Empty;

    public int VehicleId { get; set; }
    public Vehicle Vehicle { get; set; } = null!;

    public int? DriverId { get; set; }
    public Driver? Driver { get; set; }

    public int? SourcePaymentId { get; set; }
    public Payment? SourcePayment { get; set; }

    public string PaymentMethod { get; set; } = "Bank";

    public decimal OriginalAmount { get; set; }
    public decimal AvailableAmount { get; set; }
    public decimal AppliedAmount { get; set; }
    public decimal RecognizedAmount { get; set; }
    public decimal RefundedAmount { get; set; }
    public decimal ReversedAmount { get; set; }

    /// <summary>
    /// Authoritative unearned prepayment liability (GL Account 2120) = AvailableAmount + AppliedAmount.
    /// </summary>
    public decimal LiabilityBalance { get; set; }

    public string Currency { get; set; } = "KES";
    public PrepaymentStatus Status { get; set; } = PrepaymentStatus.Available;

    public string LiabilityAccountCode { get; set; } = "2120";
    public string RevenueAccountCode { get; set; } = "4010";

    public string? Notes { get; set; }
    public string CreatedBy { get; set; } = "System";

    /// <summary>
    /// Optimistic concurrency version incremented on every balance mutation.
    /// </summary>
    public int Version { get; set; } = 1;

    public ICollection<PrepaymentMovement> Movements { get; set; } = [];
    public ICollection<PaymentAllocation> Allocations { get; set; } = [];

    /// <summary>
    /// Recomputes LiabilityBalance and Status deterministically from the underlying monetary balances.
    /// Status is never allowed to contradict the monetary balances.
    /// </summary>
    public void RecalculateStatusAndLiability()
    {
        LiabilityBalance = AvailableAmount + AppliedAmount;

        if (AvailableAmount < 0m || AppliedAmount < 0m || RecognizedAmount < 0m ||
            RefundedAmount < 0m || ReversedAmount < 0m || LiabilityBalance < 0m)
        {
            throw new InvalidOperationException(
                $"Prepayment {PrepaymentReference} has invalid negative balance state " +
                $"(Available={AvailableAmount:N2}, Applied={AppliedAmount:N2}, Recognized={RecognizedAmount:N2}, Refunded={RefundedAmount:N2}, Reversed={ReversedAmount:N2}).");
        }

        decimal totalAccounted = LiabilityBalance + RecognizedAmount + RefundedAmount + ReversedAmount;
        if (totalAccounted != OriginalAmount)
        {
            throw new InvalidOperationException(
                $"Prepayment {PrepaymentReference} conservation invariant violated: " +
                $"Original={OriginalAmount:N2} vs Accounted={totalAccounted:N2}.");
        }

        if (ReversedAmount > 0m && AvailableAmount == 0m && AppliedAmount == 0m && RecognizedAmount == 0m && RefundedAmount == 0m)
        {
            Status = PrepaymentStatus.Reversed;
        }
        else if (RefundedAmount > 0m && AvailableAmount == 0m && AppliedAmount == 0m && RecognizedAmount == 0m)
        {
            Status = PrepaymentStatus.FullyRefunded;
        }
        else if (RefundedAmount > 0m)
        {
            Status = PrepaymentStatus.PartiallyRefunded;
        }
        else if (RecognizedAmount > 0m && AvailableAmount == 0m && AppliedAmount == 0m && ReversedAmount == 0m)
        {
            Status = PrepaymentStatus.FullyRecognized;
        }
        else if (RecognizedAmount > 0m)
        {
            Status = PrepaymentStatus.PartiallyRecognized;
        }
        else if (AppliedAmount > 0m && AvailableAmount == 0m)
        {
            Status = PrepaymentStatus.FullyApplied;
        }
        else if (AppliedAmount > 0m)
        {
            Status = PrepaymentStatus.PartiallyApplied;
        }
        else if (ReversedAmount > 0m)
        {
            Status = PrepaymentStatus.Reversed;
        }
        else
        {
            Status = PrepaymentStatus.Available;
        }
    }
}
