using System;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

/// <summary>
/// Strictly append-only subledger movement for a VehiclePrepayment.
/// Historical movement rows must never be updated or deleted; corrections use compensating movements.
/// </summary>
public class PrepaymentMovement : BaseEntity
{
    public int VehiclePrepaymentId { get; set; }
    public VehiclePrepayment VehiclePrepayment { get; set; } = null!;

    public int MovementSequence { get; set; }
    public PrepaymentMovementType MovementType { get; set; }

    public decimal Amount { get; set; }

    public decimal AvailableAfter { get; set; }
    public decimal AppliedAfter { get; set; }
    public decimal RecognizedAfter { get; set; }
    public decimal RefundedAfter { get; set; }
    public decimal ReversedAfter { get; set; }
    public decimal LiabilityAfter { get; set; }

    public string? DebitAccountCode { get; set; }
    public string? CreditAccountCode { get; set; }

    public DateTime MovementDate { get; set; } = DateTime.UtcNow;
    public DateTime? EffectiveOperatingDate { get; set; }

    public int? RelatedPaymentId { get; set; }
    public Payment? RelatedPayment { get; set; }

    public int? RelatedPaymentAllocationId { get; set; }
    public PaymentAllocation? RelatedPaymentAllocation { get; set; }

    public int? RelatedDailyRemittanceId { get; set; }
    public DailyRemittance? RelatedDailyRemittance { get; set; }

    public int? RelatedReversalId { get; set; }
    public FinancialReversalRecord? RelatedReversal { get; set; }

    public string? Reference { get; set; }
    public string Explanation { get; set; } = string.Empty;
    public string Actor { get; set; } = "System";
    public string? IdempotencyKey { get; set; }
}
