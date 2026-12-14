using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

/// <summary>
/// Centralized Universal Reversal, Cancellation, Correction, and Restoration Service.
/// Implements idempotent, non-destructive financial operations and balance recalculation
/// according to FleetLedger domain rules.
/// </summary>
public class ReversalService(
    FleetLedgerDbContext dbContext,
    IAuditService auditService,
    IJournalService? journalService = null) : IReversalService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAuditService _auditService = auditService;
    private readonly IJournalService _journalService = journalService ?? new JournalService(dbContext, auditService);

    public async Task<Result<ReversalPreviewResponseDto>> PreviewReversalAsync(ReversalPreviewRequestDto request)
    {
        var validationErrors = new List<string>();
        var affectedVehicles = new List<string>();
        var affectedDates = new List<DateTime>();
        decimal originalAmount = 0m;
        decimal proposedReversal = 0m;
        decimal remainingEffective = 0m;
        string impactSummary = string.Empty;

        if (request.Amount.HasValue && request.Amount.Value <= 0m)
        {
            validationErrors.Add("Reversal amount must be strictly greater than zero.");
        }

        switch (request.EntityType)
        {
            case ReversalEntityType.PaymentAllocation:
                var alloc = await _dbContext.PaymentAllocations
                    .Include(a => a.DailyRemittance)
                        .ThenInclude(dr => dr.Vehicle)
                    .Include(a => a.Payment)
                    .FirstOrDefaultAsync(a => a.Id == request.EntityId);

                if (alloc == null)
                {
                    validationErrors.Add($"Payment allocation record with ID {request.EntityId} was not found.");
                    break;
                }

                if (alloc.Status == PaymentAllocationStatus.Reversed)
                {
                    validationErrors.Add($"Payment allocation ID {request.EntityId} is already reversed.");
                }

                originalAmount = alloc.AllocatedAmount;
                proposedReversal = request.Amount ?? originalAmount;

                if (proposedReversal > originalAmount)
                {
                    validationErrors.Add($"Reversal amount (KES {proposedReversal:N2}) exceeds allocated amount (KES {originalAmount:N2}).");
                }

                remainingEffective = Math.Max(0m, originalAmount - proposedReversal);

                if (alloc.DailyRemittance?.Vehicle != null)
                {
                    affectedVehicles.Add(alloc.DailyRemittance.Vehicle.RegistrationNumber);
                }
                if (alloc.DailyRemittance != null)
                {
                    affectedDates.Add(alloc.DailyRemittance.RemittanceDate);
                }

                impactSummary = $"Reversing allocation of KES {proposedReversal:N2}. " +
                                $"Vehicle remittance outstanding for {alloc.DailyRemittance?.RemittanceDate:yyyy-MM-dd} will increase by KES {proposedReversal:N2}. " +
                                $"Unallocated funds on Payment ID {alloc.PaymentId} will restore by KES {proposedReversal:N2}. Bank receipt remains confirmed.";
                break;

            case ReversalEntityType.Payment:
                var payment = await _dbContext.Payments
                    .Include(p => p.Vehicle)
                    .Include(p => p.Allocations)
                        .ThenInclude(a => a.DailyRemittance)
                    .FirstOrDefaultAsync(p => p.Id == request.EntityId);

                if (payment == null)
                {
                    validationErrors.Add($"Payment record with ID {request.EntityId} was not found.");
                    break;
                }

                if (payment.Status == PaymentStatus.Reversed)
                {
                    validationErrors.Add($"Payment ID {request.EntityId} is already fully reversed.");
                }

                originalAmount = payment.Amount;
                var priorReversalsSum = await _dbContext.FinancialReversalRecords
                    .Where(r => r.EntityType == ReversalEntityType.Payment && r.EntityId == payment.Id && r.Status == FinancialReversalStatus.Completed)
                    .SumAsync(r => r.ReversedAmount);

                decimal eligibleBalance = Math.Max(0m, originalAmount - priorReversalsSum);
                proposedReversal = request.Amount ?? eligibleBalance;

                if (proposedReversal > eligibleBalance)
                {
                    validationErrors.Add($"Reversal amount (KES {proposedReversal:N2}) exceeds remaining eligible balance (KES {eligibleBalance:N2}).");
                }

                remainingEffective = eligibleBalance - proposedReversal;

                if (payment.Vehicle != null)
                {
                    affectedVehicles.Add(payment.Vehicle.RegistrationNumber);
                }

                var activeAllocs = payment.Allocations.Where(a => a.Status == PaymentAllocationStatus.Active).ToList();
                foreach (var a in activeAllocs)
                {
                    if (a.DailyRemittance != null)
                    {
                        affectedDates.Add(a.DailyRemittance.RemittanceDate);
                    }
                }

                impactSummary = $"Reversing payment of KES {proposedReversal:N2}. " +
                                $"Recognized cash decreases by KES {proposedReversal:N2}. " +
                                $"{activeAllocs.Count} dependent active allocation(s) totaling KES {activeAllocs.Sum(a => a.AllocatedAmount):N2} will be reversed, " +
                                $"increasing outstanding remittance arrears across affected dates.";
                break;

            case ReversalEntityType.BankTransaction:
                var bankTx = await _dbContext.BankTransactions
                    .Include(bt => bt.Payment)
                    .FirstOrDefaultAsync(bt => bt.Id == request.EntityId);

                if (bankTx == null)
                {
                    validationErrors.Add($"Bank transaction ID {request.EntityId} was not found.");
                    break;
                }

                if (bankTx.Status == BankTransactionStatus.Reversed)
                {
                    validationErrors.Add($"Bank transaction ID {request.EntityId} is already reversed.");
                }

                originalAmount = bankTx.Amount;
                proposedReversal = request.Amount ?? originalAmount;
                remainingEffective = Math.Max(0m, originalAmount - proposedReversal);

                impactSummary = $"Bank receipt KES {proposedReversal:N2} will be neutralized via a compensating debit transaction. " +
                                (bankTx.PaymentId.HasValue ? $"Linked Payment ID {bankTx.PaymentId.Value} and its allocations will be cascade-reversed." : "No linked payment allocations affected.");
                break;

            case ReversalEntityType.Expense:
                var expense = await _dbContext.Expenses
                    .Include(e => e.Vehicle)
                    .FirstOrDefaultAsync(e => e.Id == request.EntityId);

                if (expense == null)
                {
                    validationErrors.Add($"Expense record with ID {request.EntityId} was not found.");
                    break;
                }

                if (expense.Status == ExpenseStatus.Voided)
                {
                    validationErrors.Add($"Expense ID {request.EntityId} is already reversed.");
                }

                originalAmount = expense.Amount;
                var priorExpenseReversals = await _dbContext.FinancialReversalRecords
                    .Where(r => (r.EntityType == ReversalEntityType.Expense || r.EntityType == ReversalEntityType.SupplierRefund)
                             && r.EntityId == expense.Id
                             && r.Status == FinancialReversalStatus.Completed)
                    .SumAsync(r => r.ReversedAmount);

                decimal eligibleExpenseBalance = Math.Max(0m, originalAmount - priorExpenseReversals);
                proposedReversal = request.Amount ?? eligibleExpenseBalance;

                if (proposedReversal <= 0m)
                {
                    validationErrors.Add("Reversal amount must be greater than zero.");
                }
                if (proposedReversal > eligibleExpenseBalance)
                {
                    validationErrors.Add($"Reversal amount (KES {proposedReversal:N2}) exceeds remaining eligible expense balance (KES {eligibleExpenseBalance:N2}).");
                }

                remainingEffective = Math.Max(0m, eligibleExpenseBalance - proposedReversal);

                if (expense.Vehicle != null)
                {
                    affectedVehicles.Add(expense.Vehicle.RegistrationNumber);
                }
                affectedDates.Add(expense.ExpenseDate);

                impactSummary = remainingEffective == 0m
                    ? $"Full expense reversal of KES {proposedReversal:N2}. Marks expense as Reversed and excludes it from fleet expenses while retaining audit history and any associated maintenance records."
                    : $"Partial expense reversal of KES {proposedReversal:N2} against Expense ID {expense.Id}. Net effective expenditure becomes KES {remainingEffective:N2}.";
                break;

            case ReversalEntityType.SupplierRefund:
                var refExpense = await _dbContext.Expenses.FindAsync(request.EntityId);
                if (refExpense == null)
                {
                    validationErrors.Add($"Expense record with ID {request.EntityId} for supplier refund was not found.");
                    break;
                }

                originalAmount = refExpense.Amount;
                proposedReversal = request.Amount ?? 0m;
                if (proposedReversal <= 0m)
                {
                    validationErrors.Add("Supplier refund amount must be greater than zero.");
                }
                if (proposedReversal > originalAmount)
                {
                    validationErrors.Add($"Refund amount (KES {proposedReversal:N2}) exceeds original expense (KES {originalAmount:N2}).");
                }

                remainingEffective = Math.Max(0m, originalAmount - proposedReversal);
                impactSummary = $"Recording supplier refund of KES {proposedReversal:N2} against Expense ID {refExpense.Id}. " +
                                $"Original expense remains intact at KES {originalAmount:N2}; net effective expenditure becomes KES {remainingEffective:N2}.";
                break;

            default:
                validationErrors.Add($"Unsupported reversal entity type: {request.EntityType}.");
                break;
        }

        bool canExecute = validationErrors.Count == 0;
        return Result<ReversalPreviewResponseDto>.Success(new ReversalPreviewResponseDto(
            CanExecute: canExecute,
            EntityType: request.EntityType,
            EntityId: request.EntityId,
            OriginalAmount: originalAmount,
            ProposedReversalAmount: proposedReversal,
            RemainingEffectiveAmount: remainingEffective,
            AffectedVehicleRegistrations: [.. affectedVehicles.Distinct()],
            AffectedRemittanceDates: [.. affectedDates.Distinct().OrderBy(d => d)],
            ImpactSummary: impactSummary,
            ValidationErrors: validationErrors
        ));
    }

    public async Task<Result<ReversalResultDto>> ExecuteReversalAsync(ExecuteReversalRequestDto request)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey))
            return Result<ReversalResultDto>.Failure("An IdempotencyKey is required for reversal operations.");

        if (string.IsNullOrWhiteSpace(request.ReasonDescription))
            return Result<ReversalResultDto>.Failure("A mandatory reason description must be provided.");

        // 1. Idempotency Check
        var existing = await _dbContext.FinancialReversalRecords
            .FirstOrDefaultAsync(r => r.IdempotencyKey == request.IdempotencyKey.Trim());

        if (existing != null)
        {
            return Result<ReversalResultDto>.Success(new ReversalResultDto(
                ReversalRecordId: existing.Id,
                ReversalReferenceNumber: existing.ReversalReferenceNumber,
                EntityType: existing.EntityType,
                EntityId: existing.EntityId,
                ActionType: existing.ActionType,
                OriginalAmount: existing.OriginalAmount,
                ReversedAmount: existing.ReversedAmount,
                RemainingEffectiveAmount: existing.RemainingEffectiveAmount,
                ReasonCategory: existing.ReasonCategory,
                ReasonDescription: existing.ReasonDescription,
                IdempotencyKey: existing.IdempotencyKey,
                ReversalDate: existing.ReversalDate,
                FinancialImpactSummary: existing.FinancialImpactSummary
            ));
        }

        switch (request.EntityType)
        {
            case ReversalEntityType.PaymentAllocation:
                return await ReversePaymentAllocationAsync(
                    request.EntityId,
                    request.Amount,
                    request.ReasonCategory,
                    request.ReasonDescription,
                    request.IdempotencyKey,
                    request.InitiatedBy,
                    request.AuthorizedBy);

            case ReversalEntityType.Payment:
                return await ReversePaymentAsync(
                    request.EntityId,
                    request.Amount,
                    request.ReasonCategory,
                    request.ReasonDescription,
                    request.IdempotencyKey,
                    request.InitiatedBy,
                    request.AuthorizedBy);

            case ReversalEntityType.BankTransaction:
                return await ReverseBankTransactionAsync(
                    request.EntityId,
                    request.Amount,
                    request.ReasonCategory,
                    request.ReasonDescription,
                    request.IdempotencyKey,
                    request.InitiatedBy,
                    request.AuthorizedBy);

            case ReversalEntityType.Expense:
                var targetExp = await _dbContext.Expenses.AsNoTracking().FirstOrDefaultAsync(e => e.Id == request.EntityId);
                if (targetExp != null && request.Amount.HasValue && request.Amount.Value > 0m)
                {
                    var priorRev = await _dbContext.FinancialReversalRecords
                        .Where(r => (r.EntityType == ReversalEntityType.Expense || r.EntityType == ReversalEntityType.SupplierRefund)
                                 && r.EntityId == targetExp.Id
                                 && r.Status == FinancialReversalStatus.Completed)
                        .SumAsync(r => r.ReversedAmount);
                    decimal remainingBefore = Math.Max(0m, targetExp.Amount - priorRev);
                    if (request.Amount.Value < remainingBefore)
                    {
                        return await RecordSupplierRefundAsync(new SupplierRefundRequestDto(
                            ExpenseId: request.EntityId,
                            RefundAmount: request.Amount.Value,
                            ReasonCategory: request.ReasonCategory,
                            ReasonDescription: request.ReasonDescription,
                            IdempotencyKey: request.IdempotencyKey,
                            RefundDate: request.EffectiveDate,
                            InitiatedBy: request.InitiatedBy
                        ));
                    }
                }
                return await VoidExpenseAsync(
                    request.EntityId,
                    request.ReasonCategory,
                    request.ReasonDescription,
                    request.IdempotencyKey,
                    request.InitiatedBy,
                    request.AuthorizedBy);

            case ReversalEntityType.SupplierRefund:
                if (!request.Amount.HasValue || request.Amount.Value <= 0m)
                    return Result<ReversalResultDto>.Failure("A refund amount greater than zero is required for supplier refunds.");

                return await RecordSupplierRefundAsync(new SupplierRefundRequestDto(
                    ExpenseId: request.EntityId,
                    RefundAmount: request.Amount.Value,
                    ReasonCategory: request.ReasonCategory,
                    ReasonDescription: request.ReasonDescription,
                    IdempotencyKey: request.IdempotencyKey,
                    RefundDate: request.EffectiveDate,
                    InitiatedBy: request.InitiatedBy
                ));

            default:
                return Result<ReversalResultDto>.Failure($"Unsupported entity type: {request.EntityType}");
        }
    }

    public async Task<Result<ReversalResultDto>> ReversePaymentAllocationAsync(
        int allocationId,
        decimal? amount,
        ReversalReasonCategory reasonCategory,
        string reason,
        string idempotencyKey,
        string initiatedBy = "Owner",
        string? authorizedBy = null)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            return Result<ReversalResultDto>.Failure("IdempotencyKey is required.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result<ReversalResultDto>.Failure("A reversal reason is mandatory.");

        // Check idempotency
        var existing = await _dbContext.FinancialReversalRecords
            .FirstOrDefaultAsync(r => r.IdempotencyKey == idempotencyKey.Trim());
        if (existing != null)
        {
            return Result<ReversalResultDto>.Success(MapToDto(existing));
        }

        var isRelational = _dbContext.Database.IsRelational();
        var shouldManageTransaction = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var transaction = shouldManageTransaction ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            var allocation = await _dbContext.PaymentAllocations
                .Include(a => a.DailyRemittance)
                .Include(a => a.Payment)
                .FirstOrDefaultAsync(a => a.Id == allocationId);

            if (allocation == null)
                return Result<ReversalResultDto>.Failure($"Payment allocation ID {allocationId} not found.");

            if (allocation.Status == PaymentAllocationStatus.Reversed)
                return Result<ReversalResultDto>.Failure($"Payment allocation ID {allocationId} is already reversed.");

            var remDate = allocation.DailyRemittance?.RemittanceDate ?? allocation.Payment?.PaymentDate;
            if (remDate.HasValue && await IsDateInClosedPeriodAsync(remDate.Value))
                return Result<ReversalResultDto>.Failure($"Cannot reverse allocation dated {remDate.Value:yyyy-MM-dd} because its accounting period is closed.");

            decimal originalAllocated = allocation.AllocatedAmount;
            decimal reversalAmount = amount ?? originalAllocated;

            if (reversalAmount <= 0m)
                return Result<ReversalResultDto>.Failure("Reversal amount must be strictly greater than zero.");

            if (reversalAmount > originalAllocated)
                return Result<ReversalResultDto>.Failure($"Reversal amount (KES {reversalAmount:N2}) cannot exceed current allocated amount (KES {originalAllocated:N2}).");

            decimal remainingEffective = originalAllocated - reversalAmount;
            var reversalRef = GenerateReversalReference();

            if (remainingEffective == 0m)
            {
                // Full allocation reversal
                allocation.Status = PaymentAllocationStatus.Reversed;
                allocation.ReversedAt = DateTime.UtcNow;
                allocation.ReversedBy = initiatedBy;
                allocation.ReversalReason = reason;
            }
            else
            {
                // Partial allocation reversal (Rule C):
                // Reduce active allocation amount to remaining effective
                allocation.AllocatedAmount = remainingEffective;
                allocation.Notes = (allocation.Notes ?? "") + $" [Partially reversed KES {reversalAmount:N2} on {DateTime.UtcNow:yyyy-MM-dd}]";

                // Insert compensating reversed record to preserve historical trace
                var compensatingReversedAlloc = new PaymentAllocation
                {
                    PaymentId = allocation.PaymentId,
                    DailyRemittanceId = allocation.DailyRemittanceId,
                    AllocatedAmount = reversalAmount,
                    Status = PaymentAllocationStatus.Reversed,
                    AllocationDate = allocation.AllocationDate,
                    ReversedAt = DateTime.UtcNow,
                    ReversedBy = initiatedBy,
                    ReversalReason = reason,
                    Notes = $"Partial reversal compensating entry from Allocation ID {allocation.Id}"
                };
                _dbContext.PaymentAllocations.Add(compensatingReversedAlloc);
            }

            await _dbContext.SaveChangesAsync();

            // Authoritatively recompute affected DailyRemittance (Rule A & Rule E)
            int remittanceId = allocation.DailyRemittanceId;
            var remittance = await _dbContext.DailyRemittances
                .Include(dr => dr.Allocations)
                .Include(dr => dr.Adjustments)
                .Include(dr => dr.Vehicle)
                .FirstOrDefaultAsync(dr => dr.Id == remittanceId);

            if (remittance != null)
            {
                var activeSum = await _dbContext.PaymentAllocations
                    .Where(a => a.DailyRemittanceId == remittanceId && a.Status == PaymentAllocationStatus.Active)
                    .SumAsync(a => a.AllocatedAmount);

                remittance.CachedAllocatedAmount = activeSum;
                remittance.RecalculateStatus();
                await _dbContext.SaveChangesAsync();
            }

            // Create FinancialReversalRecord
            var reversalRecord = new FinancialReversalRecord
            {
                ReversalReferenceNumber = reversalRef,
                EntityType = ReversalEntityType.PaymentAllocation,
                EntityId = allocation.Id,
                ActionType = ReversalActionType.Reversal,
                OriginalAmount = originalAllocated,
                ReversedAmount = reversalAmount,
                RemainingEffectiveAmount = remainingEffective,
                Currency = "KES",
                ReasonCategory = reasonCategory,
                ReasonDescription = reason,
                ReversalDate = DateTime.UtcNow,
                EffectiveAccountingDate = remittance?.RemittanceDate ?? DateTime.UtcNow.Date,
                InitiatedBy = initiatedBy,
                AuthorizedBy = authorizedBy,
                Status = FinancialReversalStatus.Completed,
                IdempotencyKey = idempotencyKey.Trim(),
                FinancialImpactSummary = $"Reversed KES {reversalAmount:N2} from Remittance on {remittance?.RemittanceDate:yyyy-MM-dd}. Remaining remittance allocated: KES {remittance?.CachedAllocatedAmount:N2}. Bank receipt remains confirmed."
            };

            _dbContext.FinancialReversalRecords.Add(reversalRecord);
            await _dbContext.SaveChangesAsync();

            if (allocation.VehiclePrepaymentId.HasValue)
            {
                await new VehiclePrepaymentService(_dbContext, _auditService, _journalService)
                    .HandleAllocationReversalAsync(allocation.Id, reversalRecord.Id, reason, initiatedBy);
            }
            else if (allocation.IsRevenueRecognized && await _dbContext.JournalEntries.AnyAsync(j => j.IdempotencyKey == $"ALLOC_REV:{allocation.Id}"))
            {
                var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                    AccountingDate: BusinessTime.GetCurrentBusinessDateEat(),
                    Description: $"Allocation correction #{reversalRecord.Id} (Allocation #{allocation.Id})",
                    SourceType: AccountingSourceType.AllocationReversal,
                    SourceRecordId: allocation.Id.ToString(),
                    Lines:
                    [
                        new(AccountingCodes.OperatingRemittanceRevenue, reversalAmount, 0m, $"Reverse operating revenue (Allocation #{allocation.Id})", allocation.Payment?.VehicleId, allocation.Payment?.DriverId),
                        new(AccountingCodes.UnallocatedPaymentClearing, 0m, reversalAmount, $"Return funds to payment #{allocation.PaymentId} clearing", allocation.Payment?.VehicleId, allocation.Payment?.DriverId)
                    ],
                    IdempotencyKey: $"ALLOC_REV_REV:{allocation.Id}"), initiatedBy);
                if (!jrnRes.IsSuccess) throw new InvalidOperationException(jrnRes.ErrorMessage);
            }

            if (transaction != null)
                await transaction.CommitAsync();

            await _auditService.LogAsync(
                action: "PaymentAllocationReversed",
                entity: "PaymentAllocation",
                entityId: allocation.Id.ToString(),
                oldValue: $"Allocated: KES {originalAllocated:N2}",
                newValue: $"Remaining: KES {remainingEffective:N2}, Reversed: KES {reversalAmount:N2}",
                description: $"Reversal {reversalRef}: {reason}");

            return Result<ReversalResultDto>.Success(MapToDto(reversalRecord));
        }
        catch (Exception ex)
        {
            if (transaction != null)
                await transaction.RollbackAsync();

            return Result<ReversalResultDto>.Failure($"Failed to reverse allocation: {ex.Message}");
        }
    }

    public async Task<Result<ReversalResultDto>> ReversePaymentAsync(
        int paymentId,
        decimal? amount,
        ReversalReasonCategory reasonCategory,
        string reason,
        string idempotencyKey,
        string initiatedBy = "Owner",
        string? authorizedBy = null)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            return Result<ReversalResultDto>.Failure("IdempotencyKey is required.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result<ReversalResultDto>.Failure("A reversal reason is mandatory.");

        // Check idempotency
        var existing = await _dbContext.FinancialReversalRecords
            .FirstOrDefaultAsync(r => r.IdempotencyKey == idempotencyKey.Trim());
        if (existing != null)
        {
            return Result<ReversalResultDto>.Success(MapToDto(existing));
        }

        var isRelational = _dbContext.Database.IsRelational();
        var shouldManageTransaction = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var transaction = shouldManageTransaction ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            var payment = await _dbContext.Payments
                .Include(p => p.Allocations)
                .Include(p => p.BankTransaction)
                .Include(p => p.Vehicle)
                .FirstOrDefaultAsync(p => p.Id == paymentId);

            if (payment == null)
                return Result<ReversalResultDto>.Failure($"Payment ID {paymentId} not found.");

            if (payment.Status == PaymentStatus.Reversed)
                return Result<ReversalResultDto>.Failure($"Payment ID {paymentId} is already fully reversed.");

            if (await IsDateInClosedPeriodAsync(payment.PaymentDate))
                return Result<ReversalResultDto>.Failure($"Cannot reverse payment dated {payment.PaymentDate:yyyy-MM-dd} because its accounting period is closed.");

            decimal originalPaymentAmount = payment.Amount;
            var priorReversalsSum = await _dbContext.FinancialReversalRecords
                .Where(r => r.EntityType == ReversalEntityType.Payment && r.EntityId == payment.Id && r.Status == FinancialReversalStatus.Completed)
                .SumAsync(r => r.ReversedAmount);

            decimal availableToReverse = Math.Max(0m, originalPaymentAmount - priorReversalsSum);
            decimal requestedReversal = amount ?? availableToReverse;

            if (requestedReversal <= 0m)
                return Result<ReversalResultDto>.Failure("Reversal amount must be strictly greater than zero.");

            if (requestedReversal > availableToReverse)
                return Result<ReversalResultDto>.Failure($"Reversal amount (KES {requestedReversal:N2}) exceeds eligible remaining balance (KES {availableToReverse:N2}).");

            decimal remainingEffectivePayment = availableToReverse - requestedReversal;
            var reversalRef = GenerateReversalReference();

            var activeAllocations = payment.Allocations
                .Where(a => a.Status == PaymentAllocationStatus.Active)
                .OrderByDescending(a => a.AllocationDate)
                .ToList();

            var touchedRemittanceIds = new HashSet<int>();

            if (remainingEffectivePayment == 0m)
            {
                // Full Payment Reversal (Rule B):
                // 1. Mark payment as Reversed
                payment.Status = PaymentStatus.Reversed;
                payment.Notes = (payment.Notes ?? "") + $" [Reversed: {reason}]";

                // 2. Cascade reverse ALL active allocations funded by this payment
                foreach (var alloc in activeAllocations)
                {
                    alloc.Status = PaymentAllocationStatus.Reversed;
                    alloc.ReversedAt = DateTime.UtcNow;
                    alloc.ReversedBy = initiatedBy;
                    alloc.ReversalReason = $"Cascaded payment reversal ({reversalRef}): {reason}";
                    touchedRemittanceIds.Add(alloc.DailyRemittanceId);
                }

                // 3. If linked to BankTransaction, neutralize bank transaction
                if (payment.BankTransactionId.HasValue)
                {
                    var bankTx = payment.BankTransaction ?? await _dbContext.BankTransactions.FindAsync(payment.BankTransactionId.Value);
                    if (bankTx != null && bankTx.Status != BankTransactionStatus.Reversed)
                    {
                        bankTx.Status = BankTransactionStatus.Reversed;
                        bankTx.ReversalReason = reason;

                        // Create a compensating debit bank transaction if one doesn't exist yet
                        var debitReversal = new BankTransaction
                        {
                            ExternalTransactionReference = $"{bankTx.ExternalTransactionReference}-REV",
                            TransactionFingerprint = $"rev_{bankTx.TransactionFingerprint}_{DateTime.UtcNow.Ticks}",
                            TransactionDate = DateTime.Today,
                            TransactionTime = DateTime.UtcNow.TimeOfDay,
                            Amount = bankTx.Amount,
                            Currency = bankTx.Currency,
                            Direction = TransactionDirection.Debit,
                            TransactionType = BankTransactionType.Reversal,
                            SourceType = bankTx.SourceType,
                            Status = BankTransactionStatus.Reversed,
                            DepositorName = $"REVERSAL - {bankTx.DepositorName}",
                            BankName = bankTx.BankName,
                            IsReversal = true,
                            RelatedTransactionId = bankTx.Id,
                            ReversalReason = reason,
                            RawNarration = $"Compensating debit for reversed receipt {bankTx.ExternalTransactionReference}"
                        };
                        _dbContext.BankTransactions.Add(debitReversal);
                    }
                }
            }
            else
            {
                // Partial Payment Reversal (Rule C):
                // Payment effective funds become remainingEffectivePayment.
                // If active allocations sum exceeds remaining effective funds, cascade-reverse excess from latest allocations
                decimal activeAllocSum = activeAllocations.Sum(a => a.AllocatedAmount);
                decimal excessAllocated = activeAllocSum - remainingEffectivePayment;

                if (excessAllocated > 0m)
                {
                    decimal toDeallocate = excessAllocated;
                    foreach (var alloc in activeAllocations)
                    {
                        if (toDeallocate <= 0m) break;

                        if (alloc.AllocatedAmount <= toDeallocate)
                        {
                            alloc.Status = PaymentAllocationStatus.Reversed;
                            alloc.ReversedAt = DateTime.UtcNow;
                            alloc.ReversedBy = initiatedBy;
                            alloc.ReversalReason = $"Partial payment reversal ({reversalRef}): {reason}";
                            toDeallocate -= alloc.AllocatedAmount;
                            touchedRemittanceIds.Add(alloc.DailyRemittanceId);
                        }
                        else
                        {
                            // Split allocation
                            decimal newAllocAmount = alloc.AllocatedAmount - toDeallocate;
                            alloc.AllocatedAmount = newAllocAmount;

                            var compAlloc = new PaymentAllocation
                            {
                                PaymentId = payment.Id,
                                DailyRemittanceId = alloc.DailyRemittanceId,
                                AllocatedAmount = toDeallocate,
                                Status = PaymentAllocationStatus.Reversed,
                                AllocationDate = alloc.AllocationDate,
                                ReversedAt = DateTime.UtcNow,
                                ReversedBy = initiatedBy,
                                ReversalReason = $"Partial payment reversal ({reversalRef}): {reason}",
                                Notes = "Partial payment reduction compensating entry"
                            };
                            _dbContext.PaymentAllocations.Add(compAlloc);
                            touchedRemittanceIds.Add(alloc.DailyRemittanceId);
                            toDeallocate = 0m;
                        }
                    }
                }
            }

            await _dbContext.SaveChangesAsync();

            // Recalculate every affected daily remittance (Rule B & Rule E)
            foreach (var remId in touchedRemittanceIds)
            {
                var rem = await _dbContext.DailyRemittances
                    .Include(dr => dr.Allocations)
                    .Include(dr => dr.Adjustments)
                    .FirstOrDefaultAsync(dr => dr.Id == remId);

                if (rem != null)
                {
                    var activeSum = await _dbContext.PaymentAllocations
                        .Where(a => a.DailyRemittanceId == remId && a.Status == PaymentAllocationStatus.Active)
                        .SumAsync(a => a.AllocatedAmount);

                    rem.CachedAllocatedAmount = activeSum;
                    rem.RecalculateStatus();
                    await _dbContext.SaveChangesAsync();
                }
            }

            var reversalRecord = new FinancialReversalRecord
            {
                ReversalReferenceNumber = reversalRef,
                EntityType = ReversalEntityType.Payment,
                EntityId = payment.Id,
                ActionType = ReversalActionType.Reversal,
                OriginalAmount = originalPaymentAmount,
                ReversedAmount = requestedReversal,
                RemainingEffectiveAmount = remainingEffectivePayment,
                Currency = "KES",
                ReasonCategory = reasonCategory,
                ReasonDescription = reason,
                ReversalDate = DateTime.UtcNow,
                EffectiveAccountingDate = payment.PaymentDate,
                InitiatedBy = initiatedBy,
                AuthorizedBy = authorizedBy,
                Status = FinancialReversalStatus.Completed,
                IdempotencyKey = idempotencyKey.Trim(),
                FinancialImpactSummary = $"Payment ID {payment.Id} reversed by KES {requestedReversal:N2}. Remaining effective: KES {remainingEffectivePayment:N2}. Touched {touchedRemittanceIds.Count} remittance(s)."
            };

            _dbContext.FinancialReversalRecords.Add(reversalRecord);
            await _dbContext.SaveChangesAsync();

            await new VehiclePrepaymentService(_dbContext, _auditService, _journalService)
                .ReversePrepaymentFromPaymentReversalAsync(payment.Id, requestedReversal, reversalRecord.Id, reason, initiatedBy);

            if (await _dbContext.JournalEntries.AnyAsync(j => j.IdempotencyKey == $"PAY_RCPT:{payment.Id}"))
            {
                var revDate = BusinessTime.GetCurrentBusinessDateEat();
                var nonPrepRecognized = payment.Allocations
                    .Where(a => !a.VehiclePrepaymentId.HasValue && a.IsRevenueRecognized && a.Status == PaymentAllocationStatus.Reversed)
                    .ToList();

                foreach (var revAlloc in nonPrepRecognized)
                {
                    if (await _dbContext.JournalEntries.AnyAsync(j => j.IdempotencyKey == $"ALLOC_REV:{revAlloc.Id}"))
                    {
                        var allocRevRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                            AccountingDate: revDate,
                            Description: $"Reverse allocation #{revAlloc.Id} on payment #{payment.Id} reversal",
                            SourceType: AccountingSourceType.AllocationReversal,
                            SourceRecordId: revAlloc.Id.ToString(),
                            Lines:
                            [
                                new(AccountingCodes.OperatingRemittanceRevenue, revAlloc.AllocatedAmount, 0m, $"Reverse operating revenue (Allocation #{revAlloc.Id})", payment.VehicleId, payment.DriverId),
                                new(AccountingCodes.UnallocatedPaymentClearing, 0m, revAlloc.AllocatedAmount, $"Return to payment #{payment.Id} clearing", payment.VehicleId, payment.DriverId)
                            ],
                            IdempotencyKey: $"ALLOC_REV_REV:{revAlloc.Id}"), initiatedBy);
                        if (!allocRevRes.IsSuccess) throw new InvalidOperationException(allocRevRes.ErrorMessage);
                    }
                }

                if (payment.BankTransactionId.HasValue && payment.BankTransaction == null)
                    await _dbContext.Entry(payment).Reference(p => p.BankTransaction).LoadAsync();

                var cashAcct = AccountingCodes.ResolveCashOrBankAccount(payment.BankTransaction?.BankName ?? "Cash");
                var payRevRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                    AccountingDate: revDate,
                    Description: $"Actual payment reversal #{reversalRecord.Id} (Payment #{payment.Id})",
                    SourceType: AccountingSourceType.PaymentReversal,
                    SourceRecordId: reversalRecord.Id.ToString(),
                    Lines:
                    [
                        new(AccountingCodes.UnallocatedPaymentClearing, requestedReversal, 0m, $"Reverse payment #{payment.Id} clearing", payment.VehicleId, payment.DriverId),
                        new(cashAcct, 0m, requestedReversal, $"Reverse cash/bank receipt ({payment.BankTransaction?.BankName ?? "Cash"})", payment.VehicleId, payment.DriverId)
                    ],
                    IdempotencyKey: $"PAY_REV:{reversalRecord.Id}"), initiatedBy);
                if (!payRevRes.IsSuccess) throw new InvalidOperationException(payRevRes.ErrorMessage);
            }

            if (transaction != null)
                await transaction.CommitAsync();

            await _auditService.LogAsync(
                action: "PaymentReversed",
                entity: "Payment",
                entityId: payment.Id.ToString(),
                oldValue: $"Amount: KES {originalPaymentAmount:N2}",
                newValue: $"Remaining: KES {remainingEffectivePayment:N2}, Reversed: KES {requestedReversal:N2}",
                description: $"Reversal {reversalRef}: {reason}");

            return Result<ReversalResultDto>.Success(MapToDto(reversalRecord));
        }
        catch (Exception ex)
        {
            if (transaction != null)
                await transaction.RollbackAsync();

            return Result<ReversalResultDto>.Failure($"Failed to reverse payment: {ex.Message}");
        }
    }

    public async Task<Result<ReversalResultDto>> ReverseBankTransactionAsync(
        int bankTransactionId,
        decimal? amount,
        ReversalReasonCategory reasonCategory,
        string reason,
        string idempotencyKey,
        string initiatedBy = "Owner",
        string? authorizedBy = null)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            return Result<ReversalResultDto>.Failure("IdempotencyKey is required.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result<ReversalResultDto>.Failure("A reversal reason is mandatory.");

        var existing = await _dbContext.FinancialReversalRecords
            .FirstOrDefaultAsync(r => r.IdempotencyKey == idempotencyKey.Trim());
        if (existing != null)
        {
            return Result<ReversalResultDto>.Success(MapToDto(existing));
        }

        var bankTx = await _dbContext.BankTransactions
            .Include(bt => bt.Payment)
            .FirstOrDefaultAsync(bt => bt.Id == bankTransactionId);

        if (bankTx == null)
            return Result<ReversalResultDto>.Failure($"Bank transaction ID {bankTransactionId} not found.");

        if (bankTx.Status == BankTransactionStatus.Reversed)
            return Result<ReversalResultDto>.Failure($"Bank transaction ID {bankTransactionId} is already reversed.");

        if (await IsDateInClosedPeriodAsync(bankTx.TransactionDate))
            return Result<ReversalResultDto>.Failure($"Cannot reverse bank transaction dated {bankTx.TransactionDate:yyyy-MM-dd} because its accounting period is closed.");

        // If an authoritative Payment was created, reverse via ReversePaymentAsync
        if (bankTx.PaymentId.HasValue)
        {
            return await ReversePaymentAsync(
                bankTx.PaymentId.Value,
                amount,
                reasonCategory,
                reason,
                idempotencyKey,
                initiatedBy,
                authorizedBy);
        }

        // Direct bank transaction without payment (e.g. unmatched or ignored)
        var reversalRef = GenerateReversalReference();
        bankTx.Status = BankTransactionStatus.Reversed;
        bankTx.ReversalReason = reason;

        var debitReversal = new BankTransaction
        {
            ExternalTransactionReference = $"{bankTx.ExternalTransactionReference}-REV",
            TransactionFingerprint = $"rev_{bankTx.TransactionFingerprint}_{DateTime.UtcNow.Ticks}",
            TransactionDate = DateTime.Today,
            TransactionTime = DateTime.UtcNow.TimeOfDay,
            Amount = bankTx.Amount,
            Currency = bankTx.Currency,
            Direction = TransactionDirection.Debit,
            TransactionType = BankTransactionType.Reversal,
            SourceType = bankTx.SourceType,
            Status = BankTransactionStatus.Reversed,
            DepositorName = $"REVERSAL - {bankTx.DepositorName}",
            BankName = bankTx.BankName,
            IsReversal = true,
            RelatedTransactionId = bankTx.Id,
            ReversalReason = reason
        };

        _dbContext.BankTransactions.Add(debitReversal);

        var reversalRecord = new FinancialReversalRecord
        {
            ReversalReferenceNumber = reversalRef,
            EntityType = ReversalEntityType.BankTransaction,
            EntityId = bankTx.Id,
            ActionType = ReversalActionType.Reversal,
            OriginalAmount = bankTx.Amount,
            ReversedAmount = bankTx.Amount,
            RemainingEffectiveAmount = 0m,
            Currency = bankTx.Currency,
            ReasonCategory = reasonCategory,
            ReasonDescription = reason,
            ReversalDate = DateTime.UtcNow,
            EffectiveAccountingDate = bankTx.TransactionDate,
            InitiatedBy = initiatedBy,
            AuthorizedBy = authorizedBy,
            Status = FinancialReversalStatus.Completed,
            IdempotencyKey = idempotencyKey.Trim(),
            FinancialImpactSummary = $"Reversed bank transaction {bankTx.ExternalTransactionReference} of KES {bankTx.Amount:N2} via compensating debit record."
        };

        _dbContext.FinancialReversalRecords.Add(reversalRecord);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "BankTransactionReversed",
            entity: "BankTransaction",
            entityId: bankTx.Id.ToString(),
            oldValue: $"Amount: KES {bankTx.Amount:N2}",
            newValue: "Status = Reversed",
            description: $"Reversal {reversalRef}: {reason}");

        return Result<ReversalResultDto>.Success(MapToDto(reversalRecord));
    }

    public async Task<Result<ReversalResultDto>> VoidExpenseAsync(
        int expenseId,
        ReversalReasonCategory reasonCategory,
        string reason,
        string idempotencyKey,
        string initiatedBy = "Owner",
        string? authorizedBy = null)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            return Result<ReversalResultDto>.Failure("IdempotencyKey is required.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result<ReversalResultDto>.Failure("A reversal reason is mandatory.");

        var existing = await _dbContext.FinancialReversalRecords
            .FirstOrDefaultAsync(r => r.IdempotencyKey == idempotencyKey.Trim());
        if (existing != null)
        {
            return Result<ReversalResultDto>.Success(MapToDto(existing));
        }

        var expense = await _dbContext.Expenses.FindAsync(expenseId);
        if (expense == null)
            return Result<ReversalResultDto>.Failure($"Expense ID {expenseId} not found.");

        if (expense.Status == ExpenseStatus.Voided)
            return Result<ReversalResultDto>.Failure($"Expense ID {expenseId} is already reversed.");

        if (await IsDateInClosedPeriodAsync(expense.ExpenseDate))
            return Result<ReversalResultDto>.Failure($"Cannot void expense dated {expense.ExpenseDate:yyyy-MM-dd} because its accounting period is closed.");

        var reversalRef = GenerateReversalReference();

        await using var tx = _dbContext.Database.IsRelational() && _dbContext.Database.CurrentTransaction == null
            ? await _dbContext.Database.BeginTransactionAsync()
            : null;
        try
        {
            var prevStatus = expense.Status;
            var prevVoidReason = expense.VoidReason;
            var prevVoidedBy = expense.VoidedBy;
            var prevVoidedAt = expense.VoidedAt;

            // 1. Mark expense as Reversed (preserving historical record - Rule D)
            expense.Status = ExpenseStatus.Voided;
            expense.VoidReason = reason;
            expense.VoidedBy = initiatedBy;
            expense.VoidedAt = DateTime.UtcNow;

            // 2. Preserve linked maintenance record without erasing history (Rule F)
            var maint = await _dbContext.MaintenanceRecords.FirstOrDefaultAsync(m => m.ExpenseId == expenseId);
            string? prevMaintNotes = maint?.Notes;
            if (maint != null)
            {
                maint.Notes = (maint.Notes ?? "") + $" [Linked expense ID {expenseId} reversed on {DateTime.UtcNow:yyyy-MM-dd}: {reason}]";
            }

            // 3. Create universal reversal record
            var reversalRecord = new FinancialReversalRecord
            {
                ReversalReferenceNumber = reversalRef,
                EntityType = ReversalEntityType.Expense,
                EntityId = expense.Id,
                ActionType = ReversalActionType.Reversal,
                OriginalAmount = expense.Amount,
                ReversedAmount = expense.Amount,
                RemainingEffectiveAmount = 0m,
                Currency = "KES",
                ReasonCategory = reasonCategory,
                ReasonDescription = reason,
                ReversalDate = DateTime.UtcNow,
                EffectiveAccountingDate = expense.ExpenseDate,
                InitiatedBy = initiatedBy,
                AuthorizedBy = authorizedBy,
                Status = FinancialReversalStatus.Completed,
                IdempotencyKey = idempotencyKey.Trim(),
                FinancialImpactSummary = $"Reversed expense ID {expense.Id} (KES {expense.Amount:N2}). Excluded from operating expenses. Maintenance history preserved."
            };

            _dbContext.FinancialReversalRecords.Add(reversalRecord);
            await _dbContext.SaveChangesAsync();

            string expAcct = expense.Category switch
            {
                ExpenseCategory.Fuel => AccountingCodes.FuelAndOperatingCosts,
                ExpenseCategory.Maintenance or ExpenseCategory.Repairs or ExpenseCategory.Tyres or ExpenseCategory.SpareParts => AccountingCodes.RepairsAndMaintenance,
                ExpenseCategory.Insurance or ExpenseCategory.Licence or ExpenseCategory.Inspection => AccountingCodes.InsuranceAndLicensing,
                ExpenseCategory.DriverAllowance or ExpenseCategory.CarWash or ExpenseCategory.Cleaning or ExpenseCategory.Parking => AccountingCodes.VehicleOperatingExpenses,
                ExpenseCategory.BankAndMobileMoneyFees => AccountingCodes.BankAndMpesaCharges,
                _ => AccountingCodes.AdministrativeExpenses
            };
            string debitAcct = AccountingCodes.IsUnpaidOrCreditMethod(expense.PaymentMethod)
                ? AccountingCodes.AccountsPayable
                : AccountingCodes.AccountsReceivable;
            var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: BusinessTime.GetCurrentBusinessDateEat(),
                Description: $"Void expense #{expense.Id}: {reason}",
                SourceType: AccountingSourceType.ExpenseVoid,
                SourceRecordId: expense.Id.ToString(),
                Lines:
                [
                    new(debitAcct, expense.Amount, 0m, $"Expense reversal without cash refund ({expense.PaymentMethod})", expense.VehicleId),
                    new(expAcct, 0m, expense.Amount, $"Voided: {expense.Description}", expense.VehicleId)
                ],
                IdempotencyKey: $"EXPENSE_VOID:{expense.Id}"), initiatedBy);
            if (!jrnRes.IsSuccess)
            {
                if (tx != null)
                {
                    await tx.RollbackAsync();
                }
                else
                {
                    expense.Status = prevStatus;
                    expense.VoidReason = prevVoidReason;
                    expense.VoidedBy = prevVoidedBy;
                    expense.VoidedAt = prevVoidedAt;
                    if (maint != null) maint.Notes = prevMaintNotes;
                    _dbContext.FinancialReversalRecords.Remove(reversalRecord);
                    await _dbContext.SaveChangesAsync();
                }
                return Result<ReversalResultDto>.Failure($"Expense void journal posting failed: {jrnRes.ErrorMessage}");
            }

            if (tx != null) await tx.CommitAsync();

            await _auditService.LogAsync(
                action: "ExpenseReversed",
                entity: "Expense",
                entityId: expenseId.ToString(),
                oldValue: $"Amount: KES {expense.Amount:N2}, Status: Active",
                newValue: "Status: Reversed",
                description: $"Reversal {reversalRef}: {reason}");

            return Result<ReversalResultDto>.Success(MapToDto(reversalRecord));
        }
        catch
        {
            if (tx != null) await tx.RollbackAsync();
            throw;
        }
    }

    public async Task<Result<ReversalResultDto>> RecordSupplierRefundAsync(SupplierRefundRequestDto request)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey))
            return Result<ReversalResultDto>.Failure("IdempotencyKey is required.");
        if (string.IsNullOrWhiteSpace(request.ReasonDescription))
            return Result<ReversalResultDto>.Failure("A refund description is mandatory.");
        if (request.RefundAmount <= 0m)
            return Result<ReversalResultDto>.Failure("Refund amount must be strictly greater than zero.");

        var existing = await _dbContext.FinancialReversalRecords
            .FirstOrDefaultAsync(r => r.IdempotencyKey == request.IdempotencyKey.Trim());
        if (existing != null)
        {
            return Result<ReversalResultDto>.Success(MapToDto(existing));
        }

        var expense = await _dbContext.Expenses.FindAsync(request.ExpenseId);
        if (expense == null)
            return Result<ReversalResultDto>.Failure($"Expense ID {request.ExpenseId} not found.");

        bool hasReceivableCredit = await _dbContext.JournalEntries
            .AnyAsync(j => j.IdempotencyKey == $"EXPENSE_VOID:{expense.Id}"
                        && j.Lines.Any(l => l.Account.Code == AccountingCodes.AccountsReceivable && l.DebitAmount > 0m));

        if (expense.Status == ExpenseStatus.Voided && !hasReceivableCredit)
            return Result<ReversalResultDto>.Failure("Cannot record a supplier refund on a voided expense.");

        // Check cumulative prior refunds
        var priorRefunds = await _dbContext.FinancialReversalRecords
            .Where(r => r.EntityType == ReversalEntityType.SupplierRefund && r.EntityId == expense.Id && r.Status == FinancialReversalStatus.Completed)
            .SumAsync(r => r.ReversedAmount);

        decimal eligibleRefund = Math.Max(0m, expense.Amount - priorRefunds);
        if (request.RefundAmount > eligibleRefund)
        {
            return Result<ReversalResultDto>.Failure(
                $"Refund amount (KES {request.RefundAmount:N2}) exceeds remaining eligible expense balance (KES {eligibleRefund:N2}).");
        }

        var reversalRef = GenerateReversalReference();
        decimal remainingEffective = eligibleRefund - request.RefundAmount;
        var effectiveRefundDate = request.RefundDate ?? BusinessTime.GetCurrentBusinessDateEat();

        if (await IsDateInClosedPeriodAsync(effectiveRefundDate))
            return Result<ReversalResultDto>.Failure($"Cannot record supplier refund on {effectiveRefundDate:yyyy-MM-dd} because that accounting period is closed.");

        await using var tx = _dbContext.Database.IsRelational() && _dbContext.Database.CurrentTransaction == null
            ? await _dbContext.Database.BeginTransactionAsync()
            : null;
        try
        {
            string? prevNotes = expense.Notes;

            // Append auditable note to expense (Rule D - preserve original expense amount and history)
            expense.Notes = (expense.Notes ?? "") +
                $" [Supplier refund KES {request.RefundAmount:N2} ({reversalRef}): {request.ReasonDescription}]";

            var reversalRecord = new FinancialReversalRecord
            {
                ReversalReferenceNumber = reversalRef,
                EntityType = ReversalEntityType.SupplierRefund,
                EntityId = expense.Id,
                ActionType = ReversalActionType.Correction,
                OriginalAmount = expense.Amount,
                ReversedAmount = request.RefundAmount,
                RemainingEffectiveAmount = remainingEffective,
                Currency = "KES",
                ReasonCategory = request.ReasonCategory,
                ReasonDescription = request.ReasonDescription,
                ReversalDate = DateTime.UtcNow,
                EffectiveAccountingDate = effectiveRefundDate,
                InitiatedBy = request.InitiatedBy,
                Status = FinancialReversalStatus.Completed,
                RelatedReversalReference = request.ReferenceNumber,
                IdempotencyKey = request.IdempotencyKey.Trim(),
                FinancialImpactSummary = $"Supplier refund of KES {request.RefundAmount:N2} for Expense ID {expense.Id}. Net expenditure becomes KES {remainingEffective:N2}."
            };

            _dbContext.FinancialReversalRecords.Add(reversalRecord);
            await _dbContext.SaveChangesAsync();

            string expAcct = expense.Category switch
            {
                ExpenseCategory.Fuel => AccountingCodes.FuelAndOperatingCosts,
                ExpenseCategory.Maintenance or ExpenseCategory.Repairs or ExpenseCategory.Tyres or ExpenseCategory.SpareParts => AccountingCodes.RepairsAndMaintenance,
                ExpenseCategory.Insurance or ExpenseCategory.Licence or ExpenseCategory.Inspection => AccountingCodes.InsuranceAndLicensing,
                ExpenseCategory.DriverAllowance or ExpenseCategory.CarWash or ExpenseCategory.Cleaning or ExpenseCategory.Parking => AccountingCodes.VehicleOperatingExpenses,
                ExpenseCategory.BankAndMobileMoneyFees => AccountingCodes.BankAndMpesaCharges,
                _ => AccountingCodes.AdministrativeExpenses
            };
            string cashAcct = AccountingCodes.ResolveCashOrBankAccount(expense.PaymentMethod);
            string creditTargetAcct = hasReceivableCredit ? AccountingCodes.AccountsReceivable : expAcct;

            var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: BusinessTime.ToBusinessDateEat(reversalRecord.EffectiveAccountingDate),
                Description: $"Supplier refund for Expense #{expense.Id}: {request.ReasonDescription}",
                SourceType: AccountingSourceType.SupplierRefund,
                SourceRecordId: reversalRecord.Id.ToString(),
                Lines:
                [
                    new(cashAcct, request.RefundAmount, 0m, $"Supplier refund receipt ({expense.PaymentMethod})", expense.VehicleId),
                    new(creditTargetAcct, 0m, request.RefundAmount, hasReceivableCredit ? $"Settle supplier credit #{expense.Id}" : $"Reduce expense #{expense.Id} ({expense.Category})", expense.VehicleId)
                ],
                IdempotencyKey: $"SUPP_REFUND:{reversalRecord.Id}"), request.InitiatedBy);
            if (!jrnRes.IsSuccess)
            {
                if (tx != null)
                {
                    await tx.RollbackAsync();
                }
                else
                {
                    expense.Notes = prevNotes;
                    _dbContext.FinancialReversalRecords.Remove(reversalRecord);
                    await _dbContext.SaveChangesAsync();
                }
                return Result<ReversalResultDto>.Failure($"Supplier refund journal posting failed: {jrnRes.ErrorMessage}");
            }

            if (tx != null) await tx.CommitAsync();

            await _auditService.LogAsync(
                action: "SupplierRefundRecorded",
                entity: "Expense",
                entityId: expense.Id.ToString(),
                oldValue: $"Original: KES {expense.Amount:N2}",
                newValue: $"Refund: KES {request.RefundAmount:N2}, Net: KES {remainingEffective:N2}",
                description: $"Reversal {reversalRef}: {request.ReasonDescription}");

            return Result<ReversalResultDto>.Success(MapToDto(reversalRecord));
        }
        catch
        {
            if (tx != null) await tx.RollbackAsync();
            throw;
        }
    }

    public async Task<Result<OperationalCancellationResultDto>> CancelOperationalRecordAsync(OperationalCancellationRequestDto request)
    {
        if (string.IsNullOrWhiteSpace(request.Reason))
            return Result<OperationalCancellationResultDto>.Failure("A cancellation reason is required.");

        switch (request.RecordType.ToLowerInvariant())
        {
            case "drivershift":
            case "shift":
                var shift = await _dbContext.DailyRemittanceDriverShifts
                    .Include(s => s.DailyRemittance)
                    .FirstOrDefaultAsync(s => s.Id == request.RecordId);

                if (shift == null)
                    return Result<OperationalCancellationResultDto>.Failure($"Driver shift ID {request.RecordId} not found.");

                shift.ScheduleStatus = ScheduleStatus.Cancelled;
                shift.Notes = (shift.Notes ?? "") + $" [Cancelled: {request.Reason}]";
                await _dbContext.SaveChangesAsync();

                await _auditService.LogAsync(
                    action: "DriverShiftCancelled",
                    entity: "DailyRemittanceDriverShift",
                    entityId: shift.Id.ToString(),
                    oldValue: "ScheduleStatus: Scheduled",
                    newValue: "ScheduleStatus: Cancelled",
                    description: $"Cancelled shift for Driver ID {shift.DriverId}. Reason: {request.Reason}");

                return Result<OperationalCancellationResultDto>.Success(new OperationalCancellationResultDto(
                    Success: true,
                    RecordType: "DriverShift",
                    RecordId: shift.Id,
                    Message: $"Shift ID {shift.Id} marked as Cancelled. Operational history preserved."
                ));

            case "assignment":
            case "driverassignment":
                var assign = await _dbContext.DriverVehicleAssignments.FindAsync(request.RecordId);
                if (assign == null)
                    return Result<OperationalCancellationResultDto>.Failure($"Driver vehicle assignment ID {request.RecordId} not found.");

                assign.Status = AssignmentStatus.Cancelled;
                assign.IsActive = false;
                assign.EndDate = DateTime.UtcNow;
                assign.Notes = (assign.Notes ?? "") + $" [Cancelled: {request.Reason}]";
                await _dbContext.SaveChangesAsync();

                await _auditService.LogAsync(
                    action: "AssignmentCancelled",
                    entity: "DriverVehicleAssignment",
                    entityId: assign.Id.ToString(),
                    oldValue: "Status: Active",
                    newValue: "Status: Cancelled",
                    description: $"Cancelled assignment for Driver ID {assign.DriverId} to Vehicle ID {assign.VehicleId}. Reason: {request.Reason}");

                return Result<OperationalCancellationResultDto>.Success(new OperationalCancellationResultDto(
                    Success: true,
                    RecordType: "DriverVehicleAssignment",
                    RecordId: assign.Id,
                    Message: $"Assignment ID {assign.Id} marked as Cancelled. Historical association preserved."
                ));

            case "maintenance":
            case "maintenancerecord":
                var maint = await _dbContext.MaintenanceRecords.FindAsync(request.RecordId);
                if (maint == null)
                    return Result<OperationalCancellationResultDto>.Failure($"Maintenance record ID {request.RecordId} not found.");

                maint.Status = MaintenanceStatus.Cancelled;
                maint.Notes = (maint.Notes ?? "") + $" [Cancelled: {request.Reason}]";
                await _dbContext.SaveChangesAsync();

                await _auditService.LogAsync(
                    action: "MaintenanceCancelled",
                    entity: "MaintenanceRecord",
                    entityId: maint.Id.ToString(),
                    oldValue: "Status: Scheduled",
                    newValue: "Status: Cancelled",
                    description: $"Cancelled maintenance ID {maint.Id}. Reason: {request.Reason}");

                return Result<OperationalCancellationResultDto>.Success(new OperationalCancellationResultDto(
                    Success: true,
                    RecordType: "MaintenanceRecord",
                    RecordId: maint.Id,
                    Message: $"Maintenance ID {maint.Id} marked as Cancelled. Maintenance history preserved."
                ));

            default:
                return Result<OperationalCancellationResultDto>.Failure($"Unsupported operational record type: {request.RecordType}");
        }
    }

    public async Task<IReadOnlyList<FinancialReversalRecord>> GetReversalHistoryAsync(ReversalEntityType? entityType = null, int? entityId = null)
    {
        var query = _dbContext.FinancialReversalRecords.AsNoTracking().AsQueryable();

        if (entityType.HasValue)
            query = query.Where(r => r.EntityType == entityType.Value);

        if (entityId.HasValue)
            query = query.Where(r => r.EntityId == entityId.Value);

        return await query.OrderByDescending(r => r.ReversalDate).ToListAsync();
    }

    private async Task<bool> IsDateInClosedPeriodAsync(DateTime date)
    {
        var day = date.Date;
        return await _dbContext.AccountingPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed
                        && p.StartDate <= day
                        && p.EndDate >= day);
    }

    private static string GenerateReversalReference()
    {
        return $"REV-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
    }

    private static ReversalResultDto MapToDto(FinancialReversalRecord r)
    {
        return new ReversalResultDto(
            ReversalRecordId: r.Id,
            ReversalReferenceNumber: r.ReversalReferenceNumber,
            EntityType: r.EntityType,
            EntityId: r.EntityId,
            ActionType: r.ActionType,
            OriginalAmount: r.OriginalAmount,
            ReversedAmount: r.ReversedAmount,
            RemainingEffectiveAmount: r.RemainingEffectiveAmount,
            ReasonCategory: r.ReasonCategory,
            ReasonDescription: r.ReasonDescription,
            IdempotencyKey: r.IdempotencyKey,
            ReversalDate: r.ReversalDate,
            FinancialImpactSummary: r.FinancialImpactSummary
        );
    }
}
