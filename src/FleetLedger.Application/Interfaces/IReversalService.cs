using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.Interfaces;

public interface IReversalService
{
    /// <summary>
    /// Evaluates a prospective reversal or correction and projects the financial impact
    /// across remittances, arrears, and unallocated balances without committing state changes.
    /// </summary>
    Task<Result<ReversalPreviewResponseDto>> PreviewReversalAsync(ReversalPreviewRequestDto request);

    /// <summary>
    /// Executes a universal reversal, cancellation, correction, or restoration using the generic execution model.
    /// Fully idempotent, atomic, auditable, and non-destructive.
    /// </summary>
    Task<Result<ReversalResultDto>> ExecuteReversalAsync(ExecuteReversalRequestDto request);

    /// <summary>
    /// Reverses an individual payment allocation (full or partial).
    /// RULE A: Reversing an allocation restores payment funds and recalculates remittance arrears,
    /// but NEVER reverses the underlying cash/bank receipt.
    /// </summary>
    Task<Result<ReversalResultDto>> ReversePaymentAllocationAsync(
        int allocationId,
        decimal? amount,
        ReversalReasonCategory reasonCategory,
        string reason,
        string idempotencyKey,
        string initiatedBy = "Owner",
        string? authorizedBy = null);

    /// <summary>
    /// Reverses a payment (full or partial).
    /// RULE B: Neutralizes payment contribution, cascades reversals to active allocations,
    /// recalculates every affected remittance, and updates bank transaction links.
    /// </summary>
    Task<Result<ReversalResultDto>> ReversePaymentAsync(
        int paymentId,
        decimal? amount,
        ReversalReasonCategory reasonCategory,
        string reason,
        string idempotencyKey,
        string initiatedBy = "Owner",
        string? authorizedBy = null);

    /// <summary>
    /// Reverses a bank transaction, compensating via a debit record and cascading to linked payment.
    /// </summary>
    Task<Result<ReversalResultDto>> ReverseBankTransactionAsync(
        int bankTransactionId,
        decimal? amount,
        ReversalReasonCategory reasonCategory,
        string reason,
        string idempotencyKey,
        string initiatedBy = "Owner",
        string? authorizedBy = null);

    /// <summary>
    /// Voids an expense entered in error.
    /// RULE D & F: Preserves historical audit record and retains any linked maintenance record.
    /// </summary>
    Task<Result<ReversalResultDto>> VoidExpenseAsync(
        int expenseId,
        ReversalReasonCategory reasonCategory,
        string reason,
        string idempotencyKey,
        string initiatedBy = "Owner",
        string? authorizedBy = null);

    /// <summary>
    /// Records a supplier refund against a valid expense without modifying original expense amounts.
    /// </summary>
    Task<Result<ReversalResultDto>> RecordSupplierRefundAsync(SupplierRefundRequestDto request);

    /// <summary>
    /// Cancels or corrects operational records (driver shifts, assignments, maintenance) without deleting history.
    /// </summary>
    Task<Result<OperationalCancellationResultDto>> CancelOperationalRecordAsync(OperationalCancellationRequestDto request);

    /// <summary>
    /// Queries the immutable reversal ledger.
    /// </summary>
    Task<IReadOnlyList<FinancialReversalRecord>> GetReversalHistoryAsync(ReversalEntityType? entityType = null, int? entityId = null);
}
