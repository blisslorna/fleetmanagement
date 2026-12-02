using System;
using System.Collections.Generic;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Domain.Entities;

public class BankTransaction : BaseEntity
{
    public int? BatchId { get; set; }
    public BankImportBatch? Batch { get; set; }

    public string ExternalTransactionReference { get; set; } = string.Empty;
    public string SourceChannel { get; set; } = "Bank";
    public string TransactionFingerprint { get; set; } = string.Empty;
    public DateTime TransactionDate { get; set; }
    public TimeSpan TransactionTime { get; set; }
    public decimal Amount { get; set; }
    public decimal TransactionFee { get; set; } = 0m;
    public decimal? ExternalAccountBalance { get; set; }
    public string Currency { get; set; } = "KES";
    public TransactionDirection Direction { get; set; } = TransactionDirection.Credit;
    public BankTransactionType TransactionType { get; set; } = BankTransactionType.Deposit;
    public PaymentSourceType SourceType { get; set; } = PaymentSourceType.BankStatement;
    public string DepositorName { get; set; } = string.Empty;
    public string? OriginalDepositorName { get; set; }
    public string? NormalizedDepositorName { get; set; }
    public string? RawNarration { get; set; }
    public string? RawMessage { get; set; }
    public string BankName { get; set; } = string.Empty;
    public string? AccountNumber { get; set; }
    public BankTransactionStatus Status { get; set; } = BankTransactionStatus.Unmatched;

    // Dual resolution tracking (algorithmic vs owner finalized)
    public PaymentResolutionStatus? AutomatedResolutionStatus { get; set; }
    public PaymentResolutionStatus? FinalResolutionStatus { get; set; }
    public ReconciliationReviewReason ReviewReason { get; set; } = ReconciliationReviewReason.None;
    public string? ReviewReasonExplanation { get; set; }

    // Idempotent 0..1 authoritative Payment linkage
    public int? PaymentId { get; set; }
    public Payment? Payment { get; set; }

    // Reversal / refund tracking
    public bool IsReversal { get; set; }
    public int? RelatedTransactionId { get; set; }
    public BankTransaction? RelatedTransaction { get; set; }
    public string? ReversalReason { get; set; }

    // Manual correction audit
    public string? ManualCorrectionReason { get; set; }
    public string? OverriddenBy { get; set; }
    public DateTime? OverriddenAt { get; set; }

    public ICollection<PaymentMatchReview> Reviews { get; set; } = [];
}
