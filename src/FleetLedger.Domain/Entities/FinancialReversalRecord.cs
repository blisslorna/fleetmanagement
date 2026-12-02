using System;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

/// <summary>
/// Authoritative audit and tracking record for financial reversals, cancellations,
/// corrections, and restorations across FleetLedger.
/// Preserves complete historical immutability without altering or erasing original transaction records.
/// </summary>
public class FinancialReversalRecord : BaseEntity
{
    /// <summary>
    /// Unique human-readable reversal reference (e.g., REV-20261015-00123).
    /// </summary>
    public string ReversalReferenceNumber { get; set; } = string.Empty;

    /// <summary>
    /// Target entity type being reversed or corrected.
    /// </summary>
    public ReversalEntityType EntityType { get; set; }

    /// <summary>
    /// Primary key identifier of the target entity.
    /// </summary>
    public int EntityId { get; set; }

    /// <summary>
    /// Distinguishes between Reversal, Cancellation, Correction, and Restoration.
    /// </summary>
    public ReversalActionType ActionType { get; set; } = ReversalActionType.Reversal;

    /// <summary>
    /// Original gross amount of the target record prior to reversal.
    /// </summary>
    public decimal OriginalAmount { get; set; }

    /// <summary>
    /// Amount neutralized or reversed in this transaction.
    /// </summary>
    public decimal ReversedAmount { get; set; }

    /// <summary>
    /// Remaining effective financial balance of the target record following this operation.
    /// </summary>
    public decimal RemainingEffectiveAmount { get; set; }

    /// <summary>
    /// Currency code (e.g., KES).
    /// </summary>
    public string Currency { get; set; } = "KES";

    /// <summary>
    /// High-level categorization of the reversal cause.
    /// </summary>
    public ReversalReasonCategory ReasonCategory { get; set; }

    /// <summary>
    /// Detailed mandatory business justification provided by the operator.
    /// </summary>
    public string ReasonDescription { get; set; } = string.Empty;

    /// <summary>
    /// System timestamp when the reversal was recorded.
    /// </summary>
    public DateTime ReversalDate { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Effective accounting operating date impacted by this reversal.
    /// </summary>
    public DateTime EffectiveAccountingDate { get; set; }

    /// <summary>
    /// User who initiated the reversal.
    /// </summary>
    public string InitiatedBy { get; set; } = "Owner";

    /// <summary>
    /// User who authorized the reversal (if separate authorization applies).
    /// </summary>
    public string? AuthorizedBy { get; set; }

    /// <summary>
    /// Lifecycle status of the reversal record.
    /// </summary>
    public FinancialReversalStatus Status { get; set; } = FinancialReversalStatus.Completed;

    /// <summary>
    /// Cross-reference to related reversal or compensating record (e.g., debit bank tx, refund ref).
    /// </summary>
    public string? RelatedReversalReference { get; set; }

    /// <summary>
    /// Client-supplied idempotency key guaranteeing exactly-once execution.
    /// </summary>
    public string IdempotencyKey { get; set; } = string.Empty;

    /// <summary>
    /// JSON or formatted string summarizing the ripple impact across remittances, payments, and balances.
    /// </summary>
    public string? FinancialImpactSummary { get; set; }
}
