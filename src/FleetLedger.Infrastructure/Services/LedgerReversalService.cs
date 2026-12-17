using System;
using System.Collections.Generic;
using System.Linq;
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
/// Owner-controlled, non-destructive Financial &amp; Remittance Reversal engine.
/// Preserves original rows as Reversed, never mutates closed accounting periods (automatically posting
/// offsetting counter-entries into the current open period on today's EAT date when the original period is closed),
/// re-opens settled remittance arrears, updates 1130/2210 loans &amp; 2120 prepayments, and logs LedgerEntryReversed.
/// </summary>
public class LedgerReversalService(
    FleetLedgerDbContext dbContext,
    IJournalService journalService,
    IAuditService auditService) : ILedgerReversalService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IJournalService _journalService = journalService;
    private readonly IAuditService _auditService = auditService;

    private static string NormalizeEntryType(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "JournalEntry";
        return raw.Trim().ToLowerInvariant() switch
        {
            "payment" or "remittance" => "Payment",
            "expense" => "Expense",
            "banktransaction" or "bank" or "bankallocation" => "BankTransaction",
            "driverloanrepayment" or "driverloan" => "DriverLoanRepayment",
            "businessloanrepayment" or "businessloan" => "BusinessLoanRepayment",
            "journalentry" or "journal" or "ledger" => "JournalEntry",
            _ => raw.Trim()
        };
    }

    private async Task<bool> IsDateInClosedPeriodAsync(DateTime date)
    {
        var d = date.Date;
        return await _dbContext.AccountingPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed
                        && p.StartDate <= d
                        && p.EndDate >= d);
    }

    private async Task<(DateTime PostingDate, bool PostedInCurrentOpenPeriod, string Note, string? Error)> ResolvePostingDateAsync(
        DateTime originalDate,
        DateOnly? requestedEffectiveDate)
    {
        var desired = requestedEffectiveDate.HasValue
            ? requestedEffectiveDate.Value.ToDateTime(TimeOnly.MinValue)
            : originalDate.Date;

        bool desiredClosed = await IsDateInClosedPeriodAsync(desired);
        if (!desiredClosed)
        {
            return (desired, false, $"Will post offsetting reversal on {desired:yyyy-MM-dd} (open accounting period).", null);
        }

        var todayEat = BusinessTime.GetCurrentBusinessDateEat();
        bool todayClosed = await IsDateInClosedPeriodAsync(todayEat);
        if (todayClosed)
        {
            return (todayEat, true, string.Empty,
                $"Original period ({desired:yyyy-MM-dd}) is closed and today's EAT date ({todayEat:yyyy-MM-dd}) is also inside a closed period. Open a current accounting period before posting reversals.");
        }

        return (todayEat, true,
            $"Original date ({desired:yyyy-MM-dd}) is in a closed accounting period. Reversal counter-entry will post on today's EAT date ({todayEat:yyyy-MM-dd}) in the current open period.",
            null);
    }

    private static string ResolveLiquidAccountCode(string? paymentMethod)
    {
        var m = (paymentMethod ?? string.Empty).Trim().ToLowerInvariant();
        if (m.Contains("mpesa") || m.Contains("m-pesa") || m.Contains("mobile")) return "1030";
        if (m.Contains("bank") || m.Contains("eft") || m.Contains("rtgs") || m.Contains("transfer") || m.Contains("cheque")) return "1020";
        if (m.Contains("payable") || m.Contains("credit") || m.Contains("unpaid")) return "2110";
        return "1010";
    }

    private static string ResolveExpenseAccountCode(ExpenseCategory category) => category switch
    {
        ExpenseCategory.Fuel => "5010",
        ExpenseCategory.Maintenance or ExpenseCategory.Repairs or ExpenseCategory.Tyres or ExpenseCategory.SpareParts => "5020",
        ExpenseCategory.Insurance => "5030",
        ExpenseCategory.DriverAllowance => "5040",
        ExpenseCategory.SaccoLeviesAndFees or ExpenseCategory.SaccoFee or ExpenseCategory.PermitsAndLicenses => "5110",
        ExpenseCategory.BankAndMobileMoneyFees => "5130",
        _ => "5120"
    };

    public async Task<Result<LedgerReversePreviewDto>> PreviewLedgerReversalAsync(
        int entryId,
        string? entryType,
        DateOnly? effectiveDate = null)
    {
        string kind = NormalizeEntryType(entryType);
        var warnings = new List<string>();
        DateTime originalDate;
        decimal amount;
        string reference;

        switch (kind)
        {
            case "Payment":
            {
                var p = await _dbContext.Payments.AsNoTracking()
                    .Include(x => x.Allocations)
                    .FirstOrDefaultAsync(x => x.Id == entryId);
                if (p == null) return Result<LedgerReversePreviewDto>.Failure($"Payment #{entryId} not found.");
                if (p.Status == PaymentStatus.Reversed) return Result<LedgerReversePreviewDto>.Failure($"Payment #{entryId} is already reversed.");
                originalDate = p.PaymentDate.Date;
                amount = p.Amount;
                reference = $"PAY-{p.Id}";
                int activeAllocs = p.Allocations.Count(a => a.Status == PaymentAllocationStatus.Active);
                if (activeAllocs > 0)
                    warnings.Add($"Will re-open {activeAllocs} settled remittance allocation(s) back to unpaid/shortfall status.");
                break;
            }
            case "Expense":
            {
                var e = await _dbContext.Expenses.AsNoTracking().FirstOrDefaultAsync(x => x.Id == entryId);
                if (e == null) return Result<LedgerReversePreviewDto>.Failure($"Expense #{entryId} not found.");
                if (e.Status == ExpenseStatus.Voided) return Result<LedgerReversePreviewDto>.Failure($"Expense #{entryId} is already reversed/voided.");
                originalDate = e.ExpenseDate.Date;
                amount = e.Amount;
                reference = string.IsNullOrWhiteSpace(e.Reference) ? $"EXP-{e.Id}" : e.Reference;
                break;
            }
            case "BankTransaction":
            {
                var b = await _dbContext.BankTransactions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == entryId);
                if (b == null) return Result<LedgerReversePreviewDto>.Failure($"Bank transaction #{entryId} not found.");
                if (b.Status == BankTransactionStatus.Reversed) return Result<LedgerReversePreviewDto>.Failure($"Bank transaction #{entryId} is already reversed.");
                originalDate = b.TransactionDate.Date;
                amount = b.Amount;
                reference = string.IsNullOrWhiteSpace(b.ExternalTransactionReference) ? $"BNK-{b.Id}" : b.ExternalTransactionReference;
                if (b.PaymentId.HasValue)
                    warnings.Add($"Linked Payment #{b.PaymentId.Value} and its remittance allocations will also be reversed.");
                break;
            }
            case "DriverLoanRepayment":
            {
                var r = await _dbContext.DriverLoanRepayments.AsNoTracking()
                    .Include(x => x.DriverLoan)
                    .FirstOrDefaultAsync(x => x.Id == entryId);
                if (r == null) return Result<LedgerReversePreviewDto>.Failure($"Driver loan repayment #{entryId} not found.");
                if (r.IsReversed) return Result<LedgerReversePreviewDto>.Failure($"Driver loan repayment #{entryId} is already reversed.");
                originalDate = r.PaymentDate.Date;
                amount = r.PrincipalPaid + r.InterestPaid;
                reference = string.IsNullOrWhiteSpace(r.Reference) ? $"DLR-{r.Id}" : r.Reference;
                warnings.Add($"Will restore KES {r.PrincipalPaid:N2} back to Driver Loan {r.DriverLoan.LoanReference} (GL 1130).");
                break;
            }
            case "BusinessLoanRepayment":
            {
                var r = await _dbContext.BusinessLoanRepayments.AsNoTracking()
                    .Include(x => x.BusinessLoan)
                    .FirstOrDefaultAsync(x => x.Id == entryId);
                if (r == null) return Result<LedgerReversePreviewDto>.Failure($"Business loan repayment #{entryId} not found.");
                if (r.IsReversed) return Result<LedgerReversePreviewDto>.Failure($"Business loan repayment #{entryId} is already reversed.");
                originalDate = r.PaymentDate.Date;
                amount = r.PrincipalPaid + r.InterestPaid;
                reference = string.IsNullOrWhiteSpace(r.Reference) ? $"BLR-{r.Id}" : r.Reference;
                warnings.Add($"Will restore KES {r.PrincipalPaid:N2} back to Business Loan {r.BusinessLoan.LoanReference} (GL 2210).");
                break;
            }
            case "JournalEntry":
            {
                var j = await _dbContext.JournalEntries.AsNoTracking()
                    .Include(x => x.Lines)
                    .FirstOrDefaultAsync(x => x.Id == entryId);
                if (j == null) return Result<LedgerReversePreviewDto>.Failure($"Journal entry #{entryId} not found.");
                if (j.Status == JournalEntryStatus.Reversed) return Result<LedgerReversePreviewDto>.Failure($"Journal entry #{entryId} is already reversed.");
                originalDate = j.AccountingDate.Date;
                amount = j.Lines.Sum(l => l.DebitAmount);
                reference = j.JournalReference;
                break;
            }
            default:
                return Result<LedgerReversePreviewDto>.Failure($"Unsupported ledger entry type '{entryType}'.");
        }

        var (postingDate, isClosedFallback, note, err) = await ResolvePostingDateAsync(originalDate, effectiveDate);
        if (err != null) return Result<LedgerReversePreviewDto>.Failure(err);

        return Result<LedgerReversePreviewDto>.Success(new LedgerReversePreviewDto(
            EntryType: kind,
            EntryId: entryId,
            Reference: reference,
            Amount: amount,
            OriginalDate: DateOnly.FromDateTime(originalDate),
            EffectivePostingDate: DateOnly.FromDateTime(postingDate),
            OriginalPeriodClosed: isClosedFallback,
            PostingDateNote: note,
            Warnings: warnings
        ));
    }

    public async Task<Result<LedgerReverseResultDto>> ReverseLedgerEntryAsync(
        int entryId,
        LedgerReverseRequestDto request,
        string actorUserName)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Reason))
            return Result<LedgerReverseResultDto>.Failure("A plain-English reason is required to reverse a financial entry.");

        string kind = NormalizeEntryType(request.EntryType);
        string actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        string reason = request.Reason.Trim();
        string idemKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? $"LEDGER_REV:{kind}:{entryId}"
            : request.IdempotencyKey.Trim();
        var nowUtc = DateTime.UtcNow;
        var nowEat = nowUtc.AddHours(3);
        var warnings = new List<string>();

        var isRelational = _dbContext.Database.IsRelational();
        var shouldManageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = shouldManageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            DateTime originalDate;
            DateTime postingDate;
            bool postedInCurrentOpenPeriod;
            decimal reversedAmount;
            int? reversalEntryId = null;
            string reversalRef;
            string summary;
            string beforeSnapshot;

            switch (kind)
            {
                case "JournalEntry":
                {
                    var original = await _dbContext.JournalEntries
                        .Include(j => j.Lines).ThenInclude(l => l.Account)
                        .FirstOrDefaultAsync(j => j.Id == entryId);
                    if (original == null) return Result<LedgerReverseResultDto>.Failure($"Journal entry #{entryId} not found.");
                    if (original.Status == JournalEntryStatus.Reversed)
                        return Result<LedgerReverseResultDto>.Failure($"Journal entry '{original.JournalReference}' is already reversed.");

                    originalDate = original.AccountingDate.Date;
                    var resolved = await ResolvePostingDateAsync(originalDate, request.EffectiveDate);
                    if (resolved.Error != null) return Result<LedgerReverseResultDto>.Failure(resolved.Error);
                    postingDate = resolved.PostingDate;
                    postedInCurrentOpenPeriod = resolved.PostedInCurrentOpenPeriod;
                    reversedAmount = original.Lines.Sum(l => l.DebitAmount);
                    beforeSnapshot = $"JournalRef={original.JournalReference}, Date={originalDate:yyyy-MM-dd}, Amount=KES {reversedAmount:N2}, Status={original.Status}";

                    var revLines = original.Lines.Select(l => new JournalLineInputDto(
                        AccountCode: l.Account.Code,
                        DebitAmount: l.CreditAmount,
                        CreditAmount: l.DebitAmount,
                        Description: $"Reversal: {l.Description ?? original.Description}",
                        VehicleId: l.VehicleId,
                        DriverId: l.DriverId
                    )).ToList();

                    var revPost = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                        AccountingDate: postingDate,
                        Description: $"Reversal of {original.JournalReference}: {reason}",
                        SourceType: AccountingSourceType.JournalReversal,
                        SourceRecordId: original.Id.ToString(),
                        IdempotencyKey: idemKey,
                        Lines: revLines
                    ), actor);

                    if (!revPost.IsSuccess || revPost.Value == null)
                        return Result<LedgerReverseResultDto>.Failure(revPost.ErrorMessage ?? "Failed to post offsetting journal entry.");

                    original.Status = JournalEntryStatus.Reversed;
                    original.ReversedJournalEntryId = revPost.Value.Id;
                    original.ReversalReason = reason;
                    original.UpdatedAt = nowUtc;
                    await _dbContext.SaveChangesAsync();

                    reversalEntryId = revPost.Value.Id;
                    reversalRef = revPost.Value.JournalReference;
                    summary = $"Journal {original.JournalReference} reversed via {reversalRef} on {postingDate:yyyy-MM-dd} (KES {reversedAmount:N2}).";
                    break;
                }

                case "Payment":
                {
                    var payment = await _dbContext.Payments
                        .Include(p => p.Allocations).ThenInclude(a => a.DailyRemittance)
                        .FirstOrDefaultAsync(p => p.Id == entryId);
                    if (payment == null) return Result<LedgerReverseResultDto>.Failure($"Payment #{entryId} not found.");
                    if (payment.Status == PaymentStatus.Reversed)
                        return Result<LedgerReverseResultDto>.Failure($"Payment #{entryId} has already been reversed.");

                    originalDate = payment.PaymentDate.Date;
                    var resolved = await ResolvePostingDateAsync(originalDate, request.EffectiveDate);
                    if (resolved.Error != null) return Result<LedgerReverseResultDto>.Failure(resolved.Error);
                    postingDate = resolved.PostingDate;
                    postedInCurrentOpenPeriod = resolved.PostedInCurrentOpenPeriod;
                    reversedAmount = payment.Amount;
                    beforeSnapshot = $"PaymentId={payment.Id}, Date={originalDate:yyyy-MM-dd}, Amount=KES {payment.Amount:N2}, Status={payment.Status}";

                    // 1. Mark payment Reversed (never delete)
                    payment.Status = PaymentStatus.Reversed;
                    payment.Notes = string.IsNullOrWhiteSpace(payment.Notes)
                        ? $"[REVERSED {nowEat:yyyy-MM-dd HH:mm} EAT by {actor}]: {reason}"
                        : $"{payment.Notes} | [REVERSED {nowEat:yyyy-MM-dd HH:mm} EAT by {actor}]: {reason}";
                    payment.UpdatedAt = nowUtc;

                    // 2. Re-open settled remittance arrears from active allocations
                    int reopenedCount = 0;
                    decimal revenueReversed = 0m;
                    var activeAllocs = payment.Allocations.Where(a => a.Status == PaymentAllocationStatus.Active).ToList();
                    foreach (var alloc in activeAllocs)
                    {
                        alloc.Status = PaymentAllocationStatus.Reversed;
                        alloc.UpdatedAt = nowUtc;
                        if (alloc.IsRevenueRecognized) revenueReversed += alloc.AllocatedAmount;

                        var rem = alloc.DailyRemittance;
                        if (rem != null)
                        {
                            rem.CachedAllocatedAmount = Math.Max(0m, rem.CachedAllocatedAmount - alloc.AllocatedAmount);
                            rem.ActualRemittedAmount = Math.Max(0m, rem.ActualRemittedAmount - alloc.AllocatedAmount);
                            if (rem.ExpectedAmount > 0m)
                            {
                                rem.Status = rem.CachedAllocatedAmount >= rem.ExpectedAmount
                                    ? DailyRemittanceStatus.FullyPaid
                                    : (rem.CachedAllocatedAmount > 0m ? DailyRemittanceStatus.Underpaid : DailyRemittanceStatus.Pending);
                            }
                            rem.UpdatedAt = nowUtc;
                            reopenedCount++;
                        }
                    }

                    // 3. Reverse any VehiclePrepayment (2120) funded by this payment
                    decimal prepayReversed = 0m;
                    var linkedPrepays = await _dbContext.VehiclePrepayments
                        .Where(vp => vp.SourcePaymentId == payment.Id && vp.Status != PrepaymentStatus.Reversed)
                        .ToListAsync();
                    foreach (var vp in linkedPrepays)
                    {
                        decimal held = vp.AvailableAmount + vp.AppliedAmount;
                        prepayReversed += held;
                        vp.ReversedAmount += held;
                        vp.AvailableAmount = 0m;
                        vp.AppliedAmount = 0m;
                        vp.LiabilityBalance = 0m;
                        vp.Status = PrepaymentStatus.Reversed;
                        vp.UpdatedAt = nowUtc;
                    }

                    // 4. Mark any linked BankTransaction as Reversed
                    var linkedBankTx = await _dbContext.BankTransactions.FirstOrDefaultAsync(b => b.PaymentId == payment.Id);
                    if (linkedBankTx != null && linkedBankTx.Status != BankTransactionStatus.Reversed)
                    {
                        linkedBankTx.Status = BankTransactionStatus.Reversed;
                        linkedBankTx.ReversalReason = reason;
                        linkedBankTx.UpdatedAt = nowUtc;
                    }

                    // 5. Post offsetting GL counter-entry in open period
                    string liquidCode = linkedBankTx != null
                        ? (linkedBankTx.SourceChannel?.Contains("Mpesa", StringComparison.OrdinalIgnoreCase) == true ? "1030" : "1020")
                        : "1010";

                    var lines = new List<JournalLineInputDto>();
                    decimal debitAccounted = 0m;
                    if (revenueReversed > 0m)
                    {
                        lines.Add(new JournalLineInputDto("4010", revenueReversed, 0m, $"Reverse Remittance Revenue (Payment #{payment.Id})", payment.VehicleId, payment.DriverId));
                        debitAccounted += revenueReversed;
                    }
                    if (prepayReversed > 0m)
                    {
                        lines.Add(new JournalLineInputDto("2120", prepayReversed, 0m, $"Reverse Vehicle Prepayment (Payment #{payment.Id})", payment.VehicleId, payment.DriverId));
                        debitAccounted += prepayReversed;
                    }
                    decimal unallocRemainder = Math.Round(reversedAmount - debitAccounted, 2, MidpointRounding.AwayFromZero);
                    if (unallocRemainder > 0m)
                    {
                        lines.Add(new JournalLineInputDto("4010", unallocRemainder, 0m, $"Reverse Payment #{payment.Id}", payment.VehicleId, payment.DriverId));
                    }
                    lines.Add(new JournalLineInputDto(liquidCode, 0m, reversedAmount, $"Reversal outflow ({liquidCode}) for Payment #{payment.Id}", payment.VehicleId, payment.DriverId));

                    var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                        AccountingDate: postingDate,
                        Description: $"Reversal of Payment #{payment.Id}: {reason}",
                        SourceType: AccountingSourceType.PaymentReversal,
                        SourceRecordId: payment.Id.ToString(),
                        IdempotencyKey: idemKey,
                        Lines: lines
                    ), actor);

                    if (!jrnRes.IsSuccess || jrnRes.Value == null)
                        return Result<LedgerReverseResultDto>.Failure(jrnRes.ErrorMessage ?? "Failed to post payment reversal journal.");

                    reversalEntryId = jrnRes.Value.Id;
                    reversalRef = jrnRes.Value.JournalReference;

                    _dbContext.FinancialReversalRecords.Add(new FinancialReversalRecord
                    {
                        ReversalReferenceNumber = reversalRef,
                        EntityType = ReversalEntityType.Payment,
                        EntityId = payment.Id,
                        ActionType = ReversalActionType.Reversal,
                        OriginalAmount = reversedAmount,
                        ReversedAmount = reversedAmount,
                        RemainingEffectiveAmount = 0m,
                        Currency = "KES",
                        ReasonCategory = ReversalReasonCategory.EnteredInError,
                        ReasonDescription = reason,
                        ReversalDate = nowUtc,
                        EffectiveAccountingDate = postingDate,
                        InitiatedBy = actor,
                        Status = FinancialReversalStatus.Completed,
                        IdempotencyKey = idemKey,
                        FinancialImpactSummary = $"Reversed Payment #{payment.Id} (KES {reversedAmount:N2}); re-opened {reopenedCount} remittance(s), reversed KES {prepayReversed:N2} prepayments (2120)."
                    });

                    await _dbContext.SaveChangesAsync();
                    if (reopenedCount > 0) warnings.Add($"Re-opened {reopenedCount} daily remittance target(s) back to unpaid/shortfall status.");
                    if (prepayReversed > 0m) warnings.Add($"Reversed KES {prepayReversed:N2} in vehicle prepayments (GL 2120).");
                    summary = $"Payment #{payment.Id} reversed via {reversalRef} on {postingDate:yyyy-MM-dd} (KES {reversedAmount:N2}).";
                    break;
                }

                case "Expense":
                {
                    var expense = await _dbContext.Expenses.FirstOrDefaultAsync(e => e.Id == entryId);
                    if (expense == null) return Result<LedgerReverseResultDto>.Failure($"Expense #{entryId} not found.");
                    if (expense.Status == ExpenseStatus.Voided)
                        return Result<LedgerReverseResultDto>.Failure($"Expense #{entryId} has already been reversed/voided.");

                    originalDate = expense.ExpenseDate.Date;
                    var resolved = await ResolvePostingDateAsync(originalDate, request.EffectiveDate);
                    if (resolved.Error != null) return Result<LedgerReverseResultDto>.Failure(resolved.Error);
                    postingDate = resolved.PostingDate;
                    postedInCurrentOpenPeriod = resolved.PostedInCurrentOpenPeriod;
                    reversedAmount = expense.Amount;
                    beforeSnapshot = $"ExpenseId={expense.Id}, Date={originalDate:yyyy-MM-dd}, Category={expense.Category}, Amount=KES {expense.Amount:N2}, Status={expense.Status}";

                    expense.Status = ExpenseStatus.Voided;
                    expense.VoidedAt = nowUtc;
                    expense.Notes = string.IsNullOrWhiteSpace(expense.Notes)
                        ? $"[REVERSED {nowEat:yyyy-MM-dd HH:mm} EAT by {actor}]: {reason}"
                        : $"{expense.Notes} | [REVERSED {nowEat:yyyy-MM-dd HH:mm} EAT by {actor}]: {reason}";
                    expense.UpdatedAt = nowUtc;

                    string expCode = ResolveExpenseAccountCode(expense.Category);
                    string liquidCode = ResolveLiquidAccountCode(expense.PaymentMethod);

                    var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                        AccountingDate: postingDate,
                        Description: $"Reversal of Expense #{expense.Id} ({expense.Category}): {reason}",
                        SourceType: AccountingSourceType.ExpenseVoid,
                        SourceRecordId: expense.Id.ToString(),
                        IdempotencyKey: idemKey,
                        Lines: new List<JournalLineInputDto>
                        {
                            new(liquidCode, reversedAmount, 0m, $"Reverse expense outflow ({expense.PaymentMethod})", expense.VehicleId, null),
                            new(expCode, 0m, reversedAmount, $"Reverse {expense.Category} expense #{expense.Id}", expense.VehicleId, null)
                        }
                    ), actor);

                    if (!jrnRes.IsSuccess || jrnRes.Value == null)
                        return Result<LedgerReverseResultDto>.Failure(jrnRes.ErrorMessage ?? "Failed to post expense reversal journal.");

                    reversalEntryId = jrnRes.Value.Id;
                    reversalRef = jrnRes.Value.JournalReference;

                    _dbContext.FinancialReversalRecords.Add(new FinancialReversalRecord
                    {
                        ReversalReferenceNumber = reversalRef,
                        EntityType = ReversalEntityType.Expense,
                        EntityId = expense.Id,
                        ActionType = ReversalActionType.Reversal,
                        OriginalAmount = reversedAmount,
                        ReversedAmount = reversedAmount,
                        RemainingEffectiveAmount = 0m,
                        Currency = "KES",
                        ReasonCategory = ReversalReasonCategory.EnteredInError,
                        ReasonDescription = reason,
                        ReversalDate = nowUtc,
                        EffectiveAccountingDate = postingDate,
                        InitiatedBy = actor,
                        Status = FinancialReversalStatus.Completed,
                        IdempotencyKey = idemKey,
                        FinancialImpactSummary = $"Voided Expense #{expense.Id} ({expense.Category}, KES {reversedAmount:N2}) via {reversalRef}."
                    });

                    await _dbContext.SaveChangesAsync();
                    summary = $"Expense #{expense.Id} reversed via {reversalRef} on {postingDate:yyyy-MM-dd} (KES {reversedAmount:N2}).";
                    break;
                }

                case "BankTransaction":
                {
                    var bankTx = await _dbContext.BankTransactions.FirstOrDefaultAsync(b => b.Id == entryId);
                    if (bankTx == null) return Result<LedgerReverseResultDto>.Failure($"Bank transaction #{entryId} not found.");
                    if (bankTx.Status == BankTransactionStatus.Reversed)
                        return Result<LedgerReverseResultDto>.Failure($"Bank transaction #{entryId} is already reversed.");

                    if (bankTx.PaymentId.HasValue)
                    {
                        // Delegate through the Payment reversal path so allocations, arrears, prepayments, and bankTx all stay 100% consistent
                        var payRes = await ReverseLedgerEntryAsync(
                            bankTx.PaymentId.Value,
                            new LedgerReverseRequestDto("Payment", reason, request.EffectiveDate, idemKey),
                            actor);
                        if (tx != null && payRes.IsSuccess) await tx.CommitAsync();
                        return payRes;
                    }

                    originalDate = bankTx.TransactionDate.Date;
                    var resolved = await ResolvePostingDateAsync(originalDate, request.EffectiveDate);
                    if (resolved.Error != null) return Result<LedgerReverseResultDto>.Failure(resolved.Error);
                    postingDate = resolved.PostingDate;
                    postedInCurrentOpenPeriod = resolved.PostedInCurrentOpenPeriod;
                    reversedAmount = bankTx.Amount;
                    beforeSnapshot = $"BankTxId={bankTx.Id}, Ref={bankTx.ExternalTransactionReference}, Date={originalDate:yyyy-MM-dd}, Amount=KES {bankTx.Amount:N2}, Status={bankTx.Status}";

                    bankTx.Status = BankTransactionStatus.Reversed;
                    bankTx.ReversalReason = reason;
                    bankTx.UpdatedAt = nowUtc;
                    await _dbContext.SaveChangesAsync();

                    reversalRef = $"REV-BNK-{bankTx.Id}-{nowUtc:yyyyMMdd}";
                    summary = $"Unallocated bank transaction #{bankTx.Id} ({bankTx.ExternalTransactionReference}) marked Reversed.";
                    break;
                }

                case "DriverLoanRepayment":
                {
                    var rep = await _dbContext.DriverLoanRepayments
                        .Include(r => r.DriverLoan)
                        .FirstOrDefaultAsync(r => r.Id == entryId);
                    if (rep == null) return Result<LedgerReverseResultDto>.Failure($"Driver loan repayment #{entryId} not found.");
                    if (rep.IsReversed) return Result<LedgerReverseResultDto>.Failure($"Driver loan repayment #{entryId} is already reversed.");

                    originalDate = rep.PaymentDate.Date;
                    var resolved = await ResolvePostingDateAsync(originalDate, request.EffectiveDate);
                    if (resolved.Error != null) return Result<LedgerReverseResultDto>.Failure(resolved.Error);
                    postingDate = resolved.PostingDate;
                    postedInCurrentOpenPeriod = resolved.PostedInCurrentOpenPeriod;
                    reversedAmount = rep.PrincipalPaid + rep.InterestPaid;
                    beforeSnapshot = $"DriverLoanRepaymentId={rep.Id}, Loan={rep.DriverLoan.LoanReference}, Principal=KES {rep.PrincipalPaid:N2}, Interest=KES {rep.InterestPaid:N2}, LoanOutstanding=KES {rep.DriverLoan.OutstandingPrincipal:N2}";

                    rep.IsReversed = true;
                    rep.UpdatedAt = nowUtc;
                    rep.DriverLoan.OutstandingPrincipal = Math.Round(rep.DriverLoan.OutstandingPrincipal + rep.PrincipalPaid, 2, MidpointRounding.AwayFromZero);
                    if (rep.DriverLoan.OutstandingPrincipal > 0m)
                        rep.DriverLoan.Status = LoanStatus.Active;
                    rep.DriverLoan.UpdatedAt = nowUtc;

                    string liquidCode = ResolveLiquidAccountCode(rep.PaymentMethod);
                    var lines = new List<JournalLineInputDto>();
                    if (rep.PrincipalPaid > 0m)
                        lines.Add(new JournalLineInputDto("1130", rep.PrincipalPaid, 0m, $"Restore Driver Loan {rep.DriverLoan.LoanReference} principal", null, rep.DriverLoan.DriverId));
                    if (rep.InterestPaid > 0m)
                        lines.Add(new JournalLineInputDto("4020", rep.InterestPaid, 0m, $"Reverse Driver Loan {rep.DriverLoan.LoanReference} interest", null, rep.DriverLoan.DriverId));
                    lines.Add(new JournalLineInputDto(liquidCode, 0m, reversedAmount, $"Reverse Driver Loan Repayment #{rep.Id}", null, rep.DriverLoan.DriverId));

                    var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                        AccountingDate: postingDate,
                        Description: $"Reversal of Driver Loan Repayment #{rep.Id} ({rep.DriverLoan.LoanReference}): {reason}",
                        SourceType: AccountingSourceType.JournalReversal,
                        SourceRecordId: rep.Id.ToString(),
                        IdempotencyKey: idemKey,
                        Lines: lines
                    ), actor);

                    if (!jrnRes.IsSuccess || jrnRes.Value == null)
                        return Result<LedgerReverseResultDto>.Failure(jrnRes.ErrorMessage ?? "Failed to post driver loan repayment reversal journal.");

                    reversalEntryId = jrnRes.Value.Id;
                    reversalRef = jrnRes.Value.JournalReference;
                    await _dbContext.SaveChangesAsync();

                    warnings.Add($"Driver Loan {rep.DriverLoan.LoanReference} (GL 1130) outstanding principal restored to KES {rep.DriverLoan.OutstandingPrincipal:N2}.");
                    summary = $"Driver Loan Repayment #{rep.Id} reversed via {reversalRef} on {postingDate:yyyy-MM-dd} (KES {reversedAmount:N2}).";
                    break;
                }

                case "BusinessLoanRepayment":
                {
                    var rep = await _dbContext.BusinessLoanRepayments
                        .Include(r => r.BusinessLoan)
                        .FirstOrDefaultAsync(r => r.Id == entryId);
                    if (rep == null) return Result<LedgerReverseResultDto>.Failure($"Business loan repayment #{entryId} not found.");
                    if (rep.IsReversed) return Result<LedgerReverseResultDto>.Failure($"Business loan repayment #{entryId} is already reversed.");

                    originalDate = rep.PaymentDate.Date;
                    var resolved = await ResolvePostingDateAsync(originalDate, request.EffectiveDate);
                    if (resolved.Error != null) return Result<LedgerReverseResultDto>.Failure(resolved.Error);
                    postingDate = resolved.PostingDate;
                    postedInCurrentOpenPeriod = resolved.PostedInCurrentOpenPeriod;
                    reversedAmount = rep.PrincipalPaid + rep.InterestPaid;
                    beforeSnapshot = $"BusinessLoanRepaymentId={rep.Id}, Loan={rep.BusinessLoan.LoanReference}, Principal=KES {rep.PrincipalPaid:N2}, Interest=KES {rep.InterestPaid:N2}, LoanOutstanding=KES {rep.BusinessLoan.OutstandingPrincipal:N2}";

                    rep.IsReversed = true;
                    rep.UpdatedAt = nowUtc;
                    rep.BusinessLoan.OutstandingPrincipal = Math.Round(rep.BusinessLoan.OutstandingPrincipal + rep.PrincipalPaid, 2, MidpointRounding.AwayFromZero);
                    if (rep.BusinessLoan.OutstandingPrincipal > 0m)
                        rep.BusinessLoan.Status = LoanStatus.Active;
                    rep.BusinessLoan.UpdatedAt = nowUtc;

                    string liquidCode = ResolveLiquidAccountCode(rep.PaymentMethod);
                    var lines = new List<JournalLineInputDto>
                    {
                        new(liquidCode, reversedAmount, 0m, $"Reverse Business Loan Repayment #{rep.Id}", rep.BusinessLoan.VehicleId, null)
                    };
                    if (rep.PrincipalPaid > 0m)
                        lines.Add(new JournalLineInputDto("2210", 0m, rep.PrincipalPaid, $"Restore Business Loan {rep.BusinessLoan.LoanReference} principal", rep.BusinessLoan.VehicleId, null));
                    if (rep.InterestPaid > 0m)
                        lines.Add(new JournalLineInputDto("5310", 0m, rep.InterestPaid, $"Reverse Business Loan {rep.BusinessLoan.LoanReference} interest", rep.BusinessLoan.VehicleId, null));

                    var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                        AccountingDate: postingDate,
                        Description: $"Reversal of Business Loan Repayment #{rep.Id} ({rep.BusinessLoan.LoanReference}): {reason}",
                        SourceType: AccountingSourceType.JournalReversal,
                        SourceRecordId: rep.Id.ToString(),
                        IdempotencyKey: idemKey,
                        Lines: lines
                    ), actor);

                    if (!jrnRes.IsSuccess || jrnRes.Value == null)
                        return Result<LedgerReverseResultDto>.Failure(jrnRes.ErrorMessage ?? "Failed to post business loan repayment reversal journal.");

                    reversalEntryId = jrnRes.Value.Id;
                    reversalRef = jrnRes.Value.JournalReference;
                    await _dbContext.SaveChangesAsync();

                    warnings.Add($"Business Loan {rep.BusinessLoan.LoanReference} (GL 2210) outstanding principal restored to KES {rep.BusinessLoan.OutstandingPrincipal:N2}.");
                    summary = $"Business Loan Repayment #{rep.Id} reversed via {reversalRef} on {postingDate:yyyy-MM-dd} (KES {reversedAmount:N2}).";
                    break;
                }

                default:
                    return Result<LedgerReverseResultDto>.Failure($"Unsupported ledger entry type '{request.EntryType}'.");
            }

            if (postedInCurrentOpenPeriod)
            {
                warnings.Insert(0, $"Original period ({originalDate:yyyy-MM-dd}) is closed; counter-entry posted into current open period on {postingDate:yyyy-MM-dd} (EAT).");
            }

            await _auditService.LogAsync(
                action: "LedgerEntryReversed",
                entity: kind,
                entityId: entryId.ToString(),
                oldValue: beforeSnapshot,
                newValue: $"Status=Reversed, ReversalEntryId={reversalEntryId?.ToString() ?? "N/A"}, ReversalRef={reversalRef}, PostingDate={postingDate:yyyy-MM-dd}, OpenPeriodFallback={postedInCurrentOpenPeriod}",
                description: $"[Financial & Accounting] {kind} #{entryId} reversed by {actor} at {nowEat:yyyy-MM-dd HH:mm} EAT. ReversalRef={reversalRef}. Reason: {reason}",
                performedBy: actor);

            if (tx != null)
                await tx.CommitAsync();

            return Result<LedgerReverseResultDto>.Success(new LedgerReverseResultDto(
                Success: true,
                EntryType: kind,
                OriginalEntryId: entryId,
                ReversalEntryId: reversalEntryId,
                ReversalReference: reversalRef,
                OriginalDate: DateOnly.FromDateTime(originalDate),
                EffectivePostingDate: DateOnly.FromDateTime(postingDate),
                PostedInCurrentOpenPeriod: postedInCurrentOpenPeriod,
                ReversedAmount: reversedAmount,
                Summary: summary,
                Warnings: warnings
            ));
        }
        catch (Exception ex)
        {
            if (tx != null)
                await tx.RollbackAsync();
            return Result<LedgerReverseResultDto>.Failure($"Failed to reverse ledger entry: {ex.Message}");
        }
    }
}
