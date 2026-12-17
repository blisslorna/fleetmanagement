using System;
using System.Collections.Generic;
using System.Data;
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

public class SubledgerAccountingService(
    FleetLedgerDbContext dbContext,
    IJournalService journalService,
    IAuditService auditService) : ISubledgerAccountingService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IJournalService _journalService = journalService;
    private readonly IAuditService _auditService = auditService;

    // -------------------------------------------------------------------------
    // 1. Driver Savings (Liability Account 2130)
    // -------------------------------------------------------------------------
    public async Task<Result<DriverSavingsDto>> RecordSavingsContributionAsync(DriverSavingsRequestDto request, string actor = "Owner")
    {
        if (request.Amount <= 0m)
            return Result<DriverSavingsDto>.Failure("Savings contribution amount must be greater than zero.");

        var driver = await _dbContext.Drivers.FindAsync(request.DriverId);
        if (driver == null)
            return Result<DriverSavingsDto>.Failure($"Driver ID {request.DriverId} not found.");

        if (await IsDateInClosedPeriodAsync(request.TransactionDate))
            return Result<DriverSavingsDto>.Failure($"Cannot record driver savings for a closed accounting period ({request.TransactionDate:MMM yyyy}).");

        var isRelational = _dbContext.Database.IsRelational();
        var manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = manageTx ? await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted) : null;

        try
        {
            var refCode = string.IsNullOrWhiteSpace(request.Reference)
                ? $"SAV-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}"
                : request.Reference.Trim();

            var entity = new DriverSavingsTransaction
            {
                DriverId = driver.Id,
                MovementType = DriverSavingsMovementType.Contribution,
                Amount = request.Amount,
                TransactionDate = request.TransactionDate.Date,
                PaymentMethod = request.PaymentMethod,
                Reference = refCode,
                Notes = request.Notes?.Trim()
            };
            _dbContext.DriverSavingsTransactions.Add(entity);
            await _dbContext.SaveChangesAsync();

            var cashAcct = AccountingCodes.ResolveCashOrBankAccount(request.PaymentMethod);
            var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: request.TransactionDate.Date,
                Description: $"Driver savings contribution ({driver.FullName}) [{refCode}]",
                SourceType: AccountingSourceType.DriverSavings,
                SourceRecordId: entity.Id.ToString(),
                Lines:
                [
                    new(cashAcct, request.Amount, 0m, $"Savings receipt ({request.PaymentMethod})", null, driver.Id),
                    new(AccountingCodes.DriverSavingsLiability, 0m, request.Amount, $"Driver savings liability ({driver.FullName})", null, driver.Id)
                ],
                IdempotencyKey: $"SAV_CONT:{entity.Id}"), actor);

            if (!jrnRes.IsSuccess)
            {
                if (tx != null) await tx.RollbackAsync();
                return Result<DriverSavingsDto>.Failure(jrnRes.ErrorMessage ?? "Journal posting failed.");
            }

            entity.JournalEntryId = jrnRes.Value!.Id;
            await _dbContext.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync();

            await _auditService.LogAsync("DriverSavingsContribution", "DriverSavingsTransaction", entity.Id.ToString(), null, $"KES {request.Amount:N2}", $"Driver {driver.FullName} savings contribution");

            return Result<DriverSavingsDto>.Success(new DriverSavingsDto(
                entity.Id, driver.Id, driver.FullName, entity.MovementType, entity.Amount,
                entity.TransactionDate, entity.PaymentMethod, entity.Reference, entity.JournalEntryId));
        }
        catch (Exception ex)
        {
            if (tx != null) await tx.RollbackAsync();
            return Result<DriverSavingsDto>.Failure($"Failed to record savings contribution: {ex.Message}");
        }
    }

    public async Task<Result<DriverSavingsDto>> RecordSavingsWithdrawalAsync(DriverSavingsRequestDto request, string actor = "Owner")
    {
        if (request.Amount <= 0m)
            return Result<DriverSavingsDto>.Failure("Savings withdrawal amount must be greater than zero.");

        var driver = await _dbContext.Drivers.FindAsync(request.DriverId);
        if (driver == null)
            return Result<DriverSavingsDto>.Failure($"Driver ID {request.DriverId} not found.");

        if (await IsDateInClosedPeriodAsync(request.TransactionDate))
            return Result<DriverSavingsDto>.Failure($"Cannot withdraw driver savings for a closed accounting period ({request.TransactionDate:MMM yyyy}).");

        decimal balance = await _dbContext.DriverSavingsTransactions
            .Where(s => s.DriverId == driver.Id && !s.IsReversed)
            .SumAsync(s => s.MovementType == DriverSavingsMovementType.Withdrawal ? -s.Amount : s.Amount);

        if (request.Amount > balance)
            return Result<DriverSavingsDto>.Failure($"Insufficient driver savings balance (available: KES {balance:N2}).");

        var isRelational = _dbContext.Database.IsRelational();
        var manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = manageTx ? await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted) : null;

        try
        {
            var refCode = string.IsNullOrWhiteSpace(request.Reference)
                ? $"SAVW-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}"
                : request.Reference.Trim();

            var entity = new DriverSavingsTransaction
            {
                DriverId = driver.Id,
                MovementType = DriverSavingsMovementType.Withdrawal,
                Amount = request.Amount,
                TransactionDate = request.TransactionDate.Date,
                PaymentMethod = request.PaymentMethod,
                Reference = refCode,
                Notes = request.Notes?.Trim()
            };
            _dbContext.DriverSavingsTransactions.Add(entity);
            await _dbContext.SaveChangesAsync();

            var cashAcct = AccountingCodes.ResolveCashOrBankAccount(request.PaymentMethod);
            var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: request.TransactionDate.Date,
                Description: $"Driver savings withdrawal ({driver.FullName}) [{refCode}]",
                SourceType: AccountingSourceType.DriverSavings,
                SourceRecordId: entity.Id.ToString(),
                Lines:
                [
                    new(AccountingCodes.DriverSavingsLiability, request.Amount, 0m, $"Savings liability reduction ({driver.FullName})", null, driver.Id),
                    new(cashAcct, 0m, request.Amount, $"Savings payout ({request.PaymentMethod})", null, driver.Id)
                ],
                IdempotencyKey: $"SAV_WDR:{entity.Id}"), actor);

            if (!jrnRes.IsSuccess)
            {
                if (tx != null) await tx.RollbackAsync();
                return Result<DriverSavingsDto>.Failure(jrnRes.ErrorMessage ?? "Journal posting failed.");
            }

            entity.JournalEntryId = jrnRes.Value!.Id;
            await _dbContext.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync();

            await _auditService.LogAsync(
                action: "DriverSavingsWithdrawal",
                entity: "DriverSavingsTransaction",
                entityId: entity.Id.ToString(),
                oldValue: JsonSerializer.Serialize(new { BalanceBefore = balance }),
                newValue: JsonSerializer.Serialize(new { WithdrawnAmount = request.Amount, BalanceAfter = balance - request.Amount, entity.JournalEntryId }),
                description: $"Driver {driver.FullName} savings withdrawal of KES {request.Amount:N2} via {request.PaymentMethod}.",
                performedBy: actor);

            return Result<DriverSavingsDto>.Success(new DriverSavingsDto(
                entity.Id, driver.Id, driver.FullName, entity.MovementType, entity.Amount,
                entity.TransactionDate, entity.PaymentMethod, entity.Reference, entity.JournalEntryId));
        }
        catch (Exception ex)
        {
            if (tx != null) await tx.RollbackAsync();
            return Result<DriverSavingsDto>.Failure($"Failed to record savings withdrawal: {ex.Message}");
        }
    }

    public async Task<IReadOnlyList<DriverSavingsDto>> GetDriverSavingsAsync(int? driverId = null)
    {
        var query = _dbContext.DriverSavingsTransactions
            .AsNoTracking()
            .Include(s => s.Driver)
            .Where(s => !s.IsReversed);

        if (driverId.HasValue)
            query = query.Where(s => s.DriverId == driverId.Value);

        return await query
            .OrderByDescending(s => s.TransactionDate)
            .ThenByDescending(s => s.Id)
            .Select(s => new DriverSavingsDto(
                s.Id, s.DriverId, s.Driver.FullName, s.MovementType, s.Amount,
                s.TransactionDate, s.PaymentMethod, s.Reference, s.JournalEntryId))
            .ToListAsync();
    }

    public async Task<IReadOnlyList<LiquidAccountBalanceDto>> GetLiquidAccountBalancesAsync(DateTime? asOfDate = null)
    {
        await _journalService.EnsureSystemAccountsSeededAsync();

        var liquidCodes = new[]
        {
            AccountingCodes.CashOnHand,
            AccountingCodes.BankAccount,
            AccountingCodes.MpesaClearing
        };

        var accounts = await _dbContext.ChartOfAccounts
            .AsNoTracking()
            .Where(a => liquidCodes.Contains(a.Code))
            .OrderBy(a => a.Code)
            .ToListAsync();

        var lineQuery = _dbContext.JournalEntryLines
            .AsNoTracking()
            .Where(l => liquidCodes.Contains(l.Account.Code)
                     && (l.JournalEntry.Status == JournalEntryStatus.Posted || l.JournalEntry.Status == JournalEntryStatus.Reversed));

        if (asOfDate.HasValue)
        {
            var cutoff = asOfDate.Value.Date;
            lineQuery = lineQuery.Where(l => l.JournalEntry.AccountingDate <= cutoff);
        }

        var totals = await lineQuery
            .GroupBy(l => l.AccountId)
            .Select(g => new { AccountId = g.Key, Debits = g.Sum(x => x.DebitAmount), Credits = g.Sum(x => x.CreditAmount) })
            .ToDictionaryAsync(x => x.AccountId);

        return [.. accounts.Select(a =>
        {
            decimal debits = totals.TryGetValue(a.Id, out var t) ? t.Debits : 0m;
            decimal credits = totals.TryGetValue(a.Id, out var t2) ? t2.Credits : 0m;
            decimal bal = a.NormalBalance == NormalBalance.Debit ? debits - credits : credits - debits;
            return new LiquidAccountBalanceDto(a.Code, a.Name, bal);
        })];
    }

    private async Task<Result<(string AccountCode, string PaymentMethodLabel, decimal AvailableBalance)>> ResolveAndCheckLiquidSourceAsync(
        string? sourceAccountCode,
        string? paymentMethod,
        decimal requiredAmount,
        DateTime asOfDate,
        bool enforceBalance,
        bool allowOverdraft,
        string operationVerb)
    {
        string accountCode;
        if (!string.IsNullOrWhiteSpace(sourceAccountCode))
        {
            accountCode = sourceAccountCode.Trim();
            if (!AccountingCodes.IsLiquidAssetAccount(accountCode))
            {
                return Result<(string, string, decimal)>.Failure(
                    "Funding source account must be Cash (1010), Bank (1020), or M-Pesa (1030).");
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(paymentMethod))
            {
                return Result<(string, string, decimal)>.Failure(
                    "A liquid funding source account (Cash 1010, Bank 1020, or M-Pesa 1030) is required.");
            }
            if (AccountingCodes.IsUnpaidOrCreditMethod(paymentMethod) || !AccountingCodes.TryResolveExplicitLiquidAccount(paymentMethod, out accountCode))
            {
                return Result<(string, string, decimal)>.Failure(
                    $"Invalid funding source '{paymentMethod}'. Choose Cash (1010), Bank (1020), or M-Pesa (1030).");
            }
        }

        string methodLabel = AccountingCodes.GetDefaultPaymentMethodForAccount(accountCode);
        var balances = await GetLiquidAccountBalancesAsync(asOfDate);
        decimal availableBalance = balances.FirstOrDefault(b => b.AccountCode == accountCode)?.AvailableBalance ?? 0m;

        if (enforceBalance && !allowOverdraft && availableBalance < requiredAmount)
        {
            string acctName = AccountingCodes.GetAccountDisplayName(accountCode);
            return Result<(string, string, decimal)>.Failure(
                $"Insufficient balance in {acctName} ({availableBalance:N2} KES) to {operationVerb} {requiredAmount:N2} KES.");
        }

        return Result<(string, string, decimal)>.Success((accountCode, methodLabel, availableBalance));
    }

    // -------------------------------------------------------------------------
    // 2. Driver Loans (Receivable Asset Account 1130)
    // -------------------------------------------------------------------------
    public async Task<Result<DriverLoanDto>> DisburseDriverLoanAsync(DisburseDriverLoanRequestDto request, string actor = "Owner")
    {
        if (request.PrincipalAmount <= 0m)
            return Result<DriverLoanDto>.Failure("Loan principal must be greater than zero.");

        if (!string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            string reqKey = $"DLN_REQ:{request.IdempotencyKey.Trim()}";
            var existingJrn = await _dbContext.JournalEntries
                .AsNoTracking()
                .FirstOrDefaultAsync(j => j.IdempotencyKey == reqKey && j.Status == JournalEntryStatus.Posted);
            if (existingJrn != null && int.TryParse(existingJrn.SourceRecordId, out int existingLoanId))
            {
                var existingLoan = await _dbContext.DriverLoans
                    .AsNoTracking()
                    .Include(l => l.Driver)
                    .FirstOrDefaultAsync(l => l.Id == existingLoanId);
                if (existingLoan != null)
                {
                    return Result<DriverLoanDto>.Success(new DriverLoanDto(
                        existingLoan.Id, existingLoan.LoanReference, existingLoan.DriverId, existingLoan.Driver.FullName,
                        existingLoan.PrincipalAmount, existingLoan.InterestRatePercent, existingLoan.OutstandingPrincipal,
                        existingLoan.DisbursementDate, existingLoan.Status, existingLoan.JournalEntryId));
                }
            }
        }

        var driver = await _dbContext.Drivers.FindAsync(request.DriverId);
        if (driver == null)
            return Result<DriverLoanDto>.Failure($"Driver ID {request.DriverId} not found.");

        if (await IsDateInClosedPeriodAsync(request.DisbursementDate))
            return Result<DriverLoanDto>.Failure($"Cannot disburse driver loan into a closed accounting period ({request.DisbursementDate:MMM yyyy}).");

        if (request.IsNonCashConversion)
        {
            return Result<DriverLoanDto>.Failure(
                "Driver loans (1130) must be disbursed from an explicit liquid account (1010 Cash, 1020 Bank, or 1030 M-Pesa). Daily remittance shortfalls remain in Daily Remittances and cannot be converted into driver loans.");
        }

        bool enforceBalance = request.ValidateSourceBalance || !string.IsNullOrWhiteSpace(request.SourceAccountCode);
        var sourceCheck = await ResolveAndCheckLiquidSourceAsync(
            request.SourceAccountCode,
            request.PaymentMethod,
            request.PrincipalAmount,
            request.DisbursementDate,
            enforceBalance,
            request.AllowOverdraft,
            "disburse");

        if (!sourceCheck.IsSuccess)
            return Result<DriverLoanDto>.Failure(sourceCheck.ErrorMessage ?? "Invalid funding source.");

        string creditAcct = sourceCheck.Value.AccountCode;
        string paymentMethodToSave = sourceCheck.Value.PaymentMethodLabel;
        string creditLineDesc = $"Loan disbursement ({AccountingCodes.GetAccountDisplayName(creditAcct)})";

        var isRelational = _dbContext.Database.IsRelational();
        var manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = manageTx ? await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted) : null;

        try
        {
            var loanRef = $"DLN-{request.DisbursementDate:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
            var loan = new DriverLoan
            {
                LoanReference = loanRef,
                DriverId = driver.Id,
                PrincipalAmount = request.PrincipalAmount,
                InterestRatePercent = request.InterestRatePercent,
                OutstandingPrincipal = request.PrincipalAmount,
                DisbursementDate = request.DisbursementDate.Date,
                PaymentMethod = paymentMethodToSave,
                Status = LoanStatus.Active,
                Notes = request.Notes?.Trim()
            };
            _dbContext.DriverLoans.Add(loan);
            await _dbContext.SaveChangesAsync();

            string jrnIdempKey = !string.IsNullOrWhiteSpace(request.IdempotencyKey)
                ? $"DLN_REQ:{request.IdempotencyKey.Trim()}"
                : $"DLN_DISB:{loan.Id}";

            var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: request.DisbursementDate.Date,
                Description: $"Driver loan disbursement ({driver.FullName}) [{loanRef}]",
                SourceType: AccountingSourceType.DriverLoan,
                SourceRecordId: loan.Id.ToString(),
                Lines:
                [
                    new(AccountingCodes.DriverLoansReceivable, request.PrincipalAmount, 0m, $"Driver loan receivable ({driver.FullName})", null, driver.Id),
                    new(creditAcct, 0m, request.PrincipalAmount, creditLineDesc, null, driver.Id)
                ],
                IdempotencyKey: jrnIdempKey), actor);

            if (!jrnRes.IsSuccess)
            {
                if (tx != null)
                {
                    await tx.RollbackAsync();
                }
                else
                {
                    _dbContext.DriverLoans.Remove(loan);
                    await _dbContext.SaveChangesAsync();
                }
                return Result<DriverLoanDto>.Failure(jrnRes.ErrorMessage ?? "Journal posting failed.");
            }

            loan.JournalEntryId = jrnRes.Value!.Id;
            if (request.AutoDeductLoanOnSurplusKes.HasValue && request.AutoDeductLoanOnSurplusKes.Value >= 0m)
            {
                driver.AutoDeductLoanAmount = request.AutoDeductLoanOnSurplusKes.Value;
                driver.UpdatedAt = DateTime.UtcNow;
            }
            await _dbContext.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync();

            await _auditService.LogAsync(
                action: "DriverLoanDisbursed",
                entity: "DriverLoan",
                entityId: loan.Id.ToString(),
                oldValue: JsonSerializer.Serialize(new
                {
                    LiquidAccount = creditAcct,
                    LiquidBalanceBefore = sourceCheck.Value.AvailableBalance,
                    OutstandingBefore = 0m
                }),
                newValue: JsonSerializer.Serialize(new
                {
                    loan.LoanReference,
                    LiquidAccount = creditAcct,
                    LiquidBalanceAfter = sourceCheck.Value.AvailableBalance - loan.PrincipalAmount,
                    OutstandingAfter = loan.OutstandingPrincipal,
                    loan.JournalEntryId
                }),
                description: $"Disbursed driver loan {loan.LoanReference} of KES {loan.PrincipalAmount:N2} to {driver.FullName} from {creditAcct} ({paymentMethodToSave}).",
                performedBy: actor);

            return Result<DriverLoanDto>.Success(new DriverLoanDto(
                loan.Id, loan.LoanReference, driver.Id, driver.FullName,
                loan.PrincipalAmount, loan.InterestRatePercent, loan.OutstandingPrincipal,
                loan.DisbursementDate, loan.Status, loan.JournalEntryId));
        }
        catch (Exception ex)
        {
            if (tx != null) await tx.RollbackAsync();
            return Result<DriverLoanDto>.Failure($"Driver loan disbursement failed: {ex.Message}");
        }
    }

    public async Task<Result<DriverLoanDto>> RecordDriverLoanRepaymentAsync(DriverLoanRepaymentRequestDto request, string actor = "Owner")
    {
        if (request.PrincipalPaid < 0m || request.InterestPaid < 0m)
            return Result<DriverLoanDto>.Failure("Principal and interest paid cannot be negative.");

        if (request.PrincipalPaid <= 0m && request.InterestPaid <= 0m)
            return Result<DriverLoanDto>.Failure("Principal or interest paid must be greater than zero.");

        if (await IsDateInClosedPeriodAsync(request.PaymentDate))
            return Result<DriverLoanDto>.Failure($"Cannot record driver loan repayment in a closed accounting period ({request.PaymentDate:MMM yyyy}).");

        var isRelational = _dbContext.Database.IsRelational();
        var manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = manageTx ? await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted) : null;

        try
        {
            var loan = await _dbContext.DriverLoans
                .Include(l => l.Driver)
                .FirstOrDefaultAsync(l => l.Id == request.DriverLoanId);

            if (loan == null)
                return Result<DriverLoanDto>.Failure($"Driver loan ID {request.DriverLoanId} not found.");

            if (request.ExpectedDriverId.HasValue && loan.DriverId != request.ExpectedDriverId.Value)
                return Result<DriverLoanDto>.Failure($"Selected driver loan [{loan.LoanReference}] does not belong to the selected driver.");

            if (loan.Status != LoanStatus.Active || loan.OutstandingPrincipal <= 0m)
                return Result<DriverLoanDto>.Failure($"Driver loan [{loan.LoanReference}] has no pending balance to pay (Status: {loan.Status}, Outstanding: KES {loan.OutstandingPrincipal:N2}).");

            if (request.PrincipalPaid > loan.OutstandingPrincipal)
                return Result<DriverLoanDto>.Failure($"Principal paid (KES {request.PrincipalPaid:N2}) exceeds outstanding principal (KES {loan.OutstandingPrincipal:N2}).");

            var refCode = string.IsNullOrWhiteSpace(request.Reference)
                ? $"DLR-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}"
                : request.Reference.Trim();

            var repayment = new DriverLoanRepayment
            {
                DriverLoanId = loan.Id,
                PaymentDate = request.PaymentDate.Date,
                PrincipalPaid = request.PrincipalPaid,
                InterestPaid = request.InterestPaid,
                PaymentMethod = request.PaymentMethod,
                Reference = refCode
            };
            _dbContext.DriverLoanRepayments.Add(repayment);

            decimal outstandingBefore = loan.OutstandingPrincipal;
            var statusBefore = loan.Status;
            loan.OutstandingPrincipal -= request.PrincipalPaid;
            if (loan.OutstandingPrincipal == 0m)
                loan.Status = LoanStatus.PaidOff;
            await _dbContext.SaveChangesAsync();

            var cashAcct = AccountingCodes.ResolveCashOrBankAccount(request.PaymentMethod);
            decimal totalPaid = request.PrincipalPaid + request.InterestPaid;
            var lines = new List<JournalLineInputDto>
            {
                new(cashAcct, totalPaid, 0m, $"Driver loan repayment ({request.PaymentMethod})", null, loan.DriverId)
            };
            if (request.PrincipalPaid > 0m)
                lines.Add(new(AccountingCodes.DriverLoansReceivable, 0m, request.PrincipalPaid, $"Principal reduction [{loan.LoanReference}]", null, loan.DriverId));
            if (request.InterestPaid > 0m)
                lines.Add(new(AccountingCodes.OtherOperatingIncome, 0m, request.InterestPaid, $"Loan interest income [{loan.LoanReference}]", null, loan.DriverId));

            var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: request.PaymentDate.Date,
                Description: $"Driver loan repayment [{loan.LoanReference}]",
                SourceType: AccountingSourceType.DriverLoan,
                SourceRecordId: repayment.Id.ToString(),
                Lines: lines,
                IdempotencyKey: $"DLN_REP:{repayment.Id}"), actor);

            if (!jrnRes.IsSuccess)
            {
                if (tx != null)
                {
                    await tx.RollbackAsync();
                }
                else
                {
                    _dbContext.DriverLoanRepayments.Remove(repayment);
                    loan.OutstandingPrincipal = outstandingBefore;
                    loan.Status = statusBefore;
                    await _dbContext.SaveChangesAsync();
                }
                return Result<DriverLoanDto>.Failure(jrnRes.ErrorMessage ?? "Journal posting failed.");
            }

            repayment.JournalEntryId = jrnRes.Value!.Id;
            await _dbContext.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync();

            await _auditService.LogAsync(
                action: "DriverLoanRepaymentRecorded",
                entity: "DriverLoan",
                entityId: loan.Id.ToString(),
                oldValue: JsonSerializer.Serialize(new { OutstandingBefore = outstandingBefore }),
                newValue: JsonSerializer.Serialize(new
                {
                    loan.LoanReference,
                    request.PrincipalPaid,
                    request.InterestPaid,
                    OutstandingAfter = loan.OutstandingPrincipal,
                    LiquidAccount = cashAcct,
                    repayment.JournalEntryId
                }),
                description: $"Recorded driver loan repayment for {loan.LoanReference} ({loan.Driver.FullName}): Principal KES {request.PrincipalPaid:N2}, Interest KES {request.InterestPaid:N2}, Outstanding KES {outstandingBefore:N2} -> KES {loan.OutstandingPrincipal:N2}.",
                performedBy: actor);

            return Result<DriverLoanDto>.Success(new DriverLoanDto(
                loan.Id, loan.LoanReference, loan.DriverId, loan.Driver.FullName,
                loan.PrincipalAmount, loan.InterestRatePercent, loan.OutstandingPrincipal,
                loan.DisbursementDate, loan.Status, loan.JournalEntryId));
        }
        catch (Exception ex)
        {
            if (tx != null) await tx.RollbackAsync();
            return Result<DriverLoanDto>.Failure($"Driver loan repayment failed: {ex.Message}");
        }
    }

    public async Task<IReadOnlyList<DriverLoanDto>> GetDriverLoansAsync(int? driverId = null)
    {
        var query = _dbContext.DriverLoans.AsNoTracking().Include(l => l.Driver).AsQueryable();
        if (driverId.HasValue)
            query = query.Where(l => l.DriverId == driverId.Value);

        return await query
            .OrderByDescending(l => l.DisbursementDate)
            .Select(l => new DriverLoanDto(
                l.Id, l.LoanReference, l.DriverId, l.Driver.FullName,
                l.PrincipalAmount, l.InterestRatePercent, l.OutstandingPrincipal,
                l.DisbursementDate, l.Status, l.JournalEntryId))
            .ToListAsync();
    }

    // -------------------------------------------------------------------------
    // 3. Business Loans & Vehicle Financing (Liability Account 2210)
    // -------------------------------------------------------------------------
    public async Task<Result<BusinessLoanDto>> RecordBusinessLoanProceedsAsync(CreateBusinessLoanRequestDto request, string actor = "Owner")
    {
        if (request.PrincipalAmount <= 0m)
            return Result<BusinessLoanDto>.Failure("Loan principal must be greater than zero.");
        if (string.IsNullOrWhiteSpace(request.LenderName))
            return Result<BusinessLoanDto>.Failure("Lender name is required.");

        if (await IsDateInClosedPeriodAsync(request.StartDate))
            return Result<BusinessLoanDto>.Failure($"Cannot record business loan proceeds in a closed accounting period ({request.StartDate:MMM yyyy}).");

        if (!string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            string reqKey = $"BLN_REQ:{request.IdempotencyKey.Trim()}";
            var existingJrn = await _dbContext.JournalEntries
                .AsNoTracking()
                .FirstOrDefaultAsync(j => j.IdempotencyKey == reqKey && j.Status == JournalEntryStatus.Posted);
            if (existingJrn != null && int.TryParse(existingJrn.SourceRecordId, out int existingLoanId))
            {
                var existingLoan = await _dbContext.BusinessLoans.AsNoTracking().FirstOrDefaultAsync(l => l.Id == existingLoanId);
                if (existingLoan != null)
                {
                    return Result<BusinessLoanDto>.Success(new BusinessLoanDto(
                        existingLoan.Id, existingLoan.LoanReference, existingLoan.LenderName, existingLoan.VehicleId,
                        existingLoan.PrincipalAmount, existingLoan.OutstandingPrincipal, existingLoan.InterestRatePercent,
                        existingLoan.StartDate, existingLoan.Status, existingLoan.JournalEntryId));
                }
            }
        }

        bool isDirectVehicleAsset = request.PaidDirectlyToVehicleAsset
            || string.Equals(request.DebitAccountCode?.Trim(), AccountingCodes.VehicleFixedAssets, StringComparison.OrdinalIgnoreCase)
            || string.Equals(request.PaymentMethod?.Trim(), "DirectVehiclePurchase", StringComparison.OrdinalIgnoreCase);

        string debitAcct;
        string paymentMethodToSave;
        if (isDirectVehicleAsset)
        {
            debitAcct = AccountingCodes.VehicleFixedAssets;
            paymentMethodToSave = "Financed";
        }
        else if (!string.IsNullOrWhiteSpace(request.DebitAccountCode))
        {
            debitAcct = request.DebitAccountCode.Trim();
            if (!AccountingCodes.IsLiquidAssetAccount(debitAcct))
                return Result<BusinessLoanDto>.Failure("Destination account must be Cash (1010), Bank (1020), M-Pesa (1030), or Vehicles (1510).");
            paymentMethodToSave = AccountingCodes.GetDefaultPaymentMethodForAccount(debitAcct);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.PaymentMethod)
                || AccountingCodes.IsUnpaidOrCreditMethod(request.PaymentMethod)
                || !AccountingCodes.TryResolveExplicitLiquidAccount(request.PaymentMethod, out debitAcct))
            {
                return Result<BusinessLoanDto>.Failure("A valid destination account (Cash 1010, Bank 1020, M-Pesa 1030, or Vehicles 1510) is required.");
            }
            paymentMethodToSave = AccountingCodes.GetDefaultPaymentMethodForAccount(debitAcct);
        }

        Vehicle? linkedVehicle = null;
        if (request.VehicleId.HasValue)
        {
            linkedVehicle = await _dbContext.Vehicles.FindAsync(request.VehicleId.Value);
            if (linkedVehicle == null)
                return Result<BusinessLoanDto>.Failure($"Vehicle ID {request.VehicleId.Value} not found.");
        }

        if (isDirectVehicleAsset && linkedVehicle == null)
            return Result<BusinessLoanDto>.Failure("A linked vehicle must be selected when loan proceeds are paid directly toward a vehicle purchase (1510 Vehicles).");

        var isRelational = _dbContext.Database.IsRelational();
        var manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = manageTx ? await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted) : null;

        try
        {

            var loanRef = $"BLN-{request.StartDate:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
            var loan = new BusinessLoan
            {
                LoanReference = loanRef,
                LenderName = request.LenderName.Trim(),
                VehicleId = request.VehicleId,
                PrincipalAmount = request.PrincipalAmount,
                OutstandingPrincipal = request.PrincipalAmount,
                InterestRatePercent = request.InterestRatePercent,
                StartDate = request.StartDate.Date,
                PaymentMethod = paymentMethodToSave,
                Status = LoanStatus.Active,
                Notes = request.Notes?.Trim()
            };
            _dbContext.BusinessLoans.Add(loan);
            await _dbContext.SaveChangesAsync();

            FixedAsset? financedAsset = null;
            if (isDirectVehicleAsset && linkedVehicle != null)
            {
                var assetCode = $"AST-{request.StartDate:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
                financedAsset = new FixedAsset
                {
                    AssetCode = assetCode,
                    Name = $"{linkedVehicle.RegistrationNumber} ({linkedVehicle.Make} {linkedVehicle.Model})".Trim(),
                    VehicleId = linkedVehicle.Id,
                    AcquisitionDate = request.StartDate.Date,
                    AcquisitionCost = request.PrincipalAmount,
                    SalvageValue = 0m,
                    UsefulLifeMonths = 60,
                    AccumulatedDepreciation = 0m,
                    PaymentMethod = "Financed",
                    Status = FixedAssetStatus.Active
                };
                _dbContext.FixedAssets.Add(financedAsset);
                await _dbContext.SaveChangesAsync();
            }

            string jrnIdempKey = !string.IsNullOrWhiteSpace(request.IdempotencyKey)
                ? $"BLN_REQ:{request.IdempotencyKey.Trim()}"
                : $"BLN_PROC:{loan.Id}";

            string debitDesc = isDirectVehicleAsset
                ? $"Direct vehicle asset financing ({linkedVehicle!.RegistrationNumber})"
                : $"Loan proceeds ({AccountingCodes.GetAccountDisplayName(debitAcct)})";

            var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: request.StartDate.Date,
                Description: $"Business loan proceeds from {loan.LenderName} [{loanRef}]",
                SourceType: AccountingSourceType.BusinessLoan,
                SourceRecordId: loan.Id.ToString(),
                Lines:
                [
                    new(debitAcct, request.PrincipalAmount, 0m, debitDesc, request.VehicleId),
                    new(AccountingCodes.BusinessLoansPayable, 0m, request.PrincipalAmount, $"Loan payable to {loan.LenderName}", request.VehicleId)
                ],
                IdempotencyKey: jrnIdempKey), actor);

            if (!jrnRes.IsSuccess)
            {
                if (tx != null)
                {
                    await tx.RollbackAsync();
                }
                else
                {
                    if (financedAsset != null) _dbContext.FixedAssets.Remove(financedAsset);
                    _dbContext.BusinessLoans.Remove(loan);
                    await _dbContext.SaveChangesAsync();
                }
                return Result<BusinessLoanDto>.Failure(jrnRes.ErrorMessage ?? "Journal posting failed.");
            }

            loan.JournalEntryId = jrnRes.Value!.Id;
            if (financedAsset != null)
                financedAsset.AcquisitionJournalEntryId = jrnRes.Value.Id;
            await _dbContext.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync();

            await _auditService.LogAsync(
                action: "BusinessLoanCreated",
                entity: "BusinessLoan",
                entityId: loan.Id.ToString(),
                oldValue: JsonSerializer.Serialize(new { OutstandingBefore = 0m }),
                newValue: JsonSerializer.Serialize(new
                {
                    loan.LoanReference,
                    loan.LenderName,
                    DebitAccount = debitAcct,
                    loan.PrincipalAmount,
                    OutstandingAfter = loan.OutstandingPrincipal,
                    loan.VehicleId,
                    loan.JournalEntryId
                }),
                description: $"Recorded business loan {loan.LoanReference} ({loan.LenderName}) for KES {loan.PrincipalAmount:N2} debited to {debitAcct}.",
                performedBy: actor);

            return Result<BusinessLoanDto>.Success(new BusinessLoanDto(
                loan.Id, loan.LoanReference, loan.LenderName, loan.VehicleId,
                loan.PrincipalAmount, loan.OutstandingPrincipal, loan.InterestRatePercent,
                loan.StartDate, loan.Status, loan.JournalEntryId));
        }
        catch (Exception ex)
        {
            if (tx != null) await tx.RollbackAsync();
            return Result<BusinessLoanDto>.Failure($"Business loan creation failed: {ex.Message}");
        }
    }

    public async Task<Result<BusinessLoanDto>> RecordBusinessLoanRepaymentAsync(BusinessLoanRepaymentRequestDto request, string actor = "Owner")
    {
        if (request.PrincipalPaid < 0m || request.InterestPaid < 0m)
            return Result<BusinessLoanDto>.Failure("Principal and interest paid cannot be negative.");

        if (request.PrincipalPaid <= 0m && request.InterestPaid <= 0m)
            return Result<BusinessLoanDto>.Failure("Principal or interest paid must be greater than zero.");

        if (await IsDateInClosedPeriodAsync(request.PaymentDate))
            return Result<BusinessLoanDto>.Failure($"Cannot record business loan repayment in a closed accounting period ({request.PaymentDate:MMM yyyy}).");

        if (!string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            string reqKey = $"BLN_REP_REQ:{request.IdempotencyKey.Trim()}";
            var existingJrn = await _dbContext.JournalEntries
                .AsNoTracking()
                .FirstOrDefaultAsync(j => j.IdempotencyKey == reqKey && j.Status == JournalEntryStatus.Posted);
            if (existingJrn != null)
            {
                var existingLoan = await _dbContext.BusinessLoans.AsNoTracking().FirstOrDefaultAsync(l => l.Id == request.BusinessLoanId);
                if (existingLoan != null)
                {
                    return Result<BusinessLoanDto>.Success(new BusinessLoanDto(
                        existingLoan.Id, existingLoan.LoanReference, existingLoan.LenderName, existingLoan.VehicleId,
                        existingLoan.PrincipalAmount, existingLoan.OutstandingPrincipal, existingLoan.InterestRatePercent,
                        existingLoan.StartDate, existingLoan.Status, existingLoan.JournalEntryId));
                }
            }
        }

        decimal totalPaid = request.PrincipalPaid + request.InterestPaid;
        bool enforceBalance = request.ValidateSourceBalance || !string.IsNullOrWhiteSpace(request.SourceAccountCode);
        var sourceCheck = await ResolveAndCheckLiquidSourceAsync(
            request.SourceAccountCode,
            request.PaymentMethod,
            totalPaid,
            request.PaymentDate,
            enforceBalance,
            request.AllowOverdraft,
            "pay");
        if (!sourceCheck.IsSuccess)
            return Result<BusinessLoanDto>.Failure(sourceCheck.ErrorMessage ?? "Invalid payment account.");

        var isRelational = _dbContext.Database.IsRelational();
        var manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = manageTx ? await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted) : null;

        try
        {
            var loan = await _dbContext.BusinessLoans.FindAsync(request.BusinessLoanId);
            if (loan == null)
                return Result<BusinessLoanDto>.Failure($"Business loan ID {request.BusinessLoanId} not found.");

            if (request.ExpectedVehicleId.HasValue && loan.VehicleId.HasValue && loan.VehicleId.Value != request.ExpectedVehicleId.Value)
                return Result<BusinessLoanDto>.Failure($"Selected business loan [{loan.LoanReference}] is not linked to the selected vehicle.");

            if (loan.Status != LoanStatus.Active || loan.OutstandingPrincipal <= 0m)
                return Result<BusinessLoanDto>.Failure($"Business loan [{loan.LoanReference}] has no pending balance to pay (Status: {loan.Status}, Outstanding: KES {loan.OutstandingPrincipal:N2}).");

            if (request.PrincipalPaid > loan.OutstandingPrincipal)
                return Result<BusinessLoanDto>.Failure($"Principal paid (KES {request.PrincipalPaid:N2}) exceeds outstanding principal (KES {loan.OutstandingPrincipal:N2}).");

            var refCode = string.IsNullOrWhiteSpace(request.Reference)
                ? $"BLR-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}"
                : request.Reference.Trim();

            var repayment = new BusinessLoanRepayment
            {
                BusinessLoanId = loan.Id,
                PaymentDate = request.PaymentDate.Date,
                PrincipalPaid = request.PrincipalPaid,
                InterestPaid = request.InterestPaid,
                PaymentMethod = sourceCheck.Value.PaymentMethodLabel,
                Reference = refCode
            };
            _dbContext.BusinessLoanRepayments.Add(repayment);

            decimal outstandingBefore = loan.OutstandingPrincipal;
            loan.OutstandingPrincipal -= request.PrincipalPaid;
            if (loan.OutstandingPrincipal == 0m)
                loan.Status = LoanStatus.PaidOff;
            await _dbContext.SaveChangesAsync();

            var cashAcct = sourceCheck.Value.AccountCode;
            var lines = new List<JournalLineInputDto>();
            if (request.PrincipalPaid > 0m)
                lines.Add(new(AccountingCodes.BusinessLoansPayable, request.PrincipalPaid, 0m, $"Loan principal repayment [{loan.LoanReference}]", loan.VehicleId));
            if (request.InterestPaid > 0m)
                lines.Add(new(AccountingCodes.LoanInterestExpense, request.InterestPaid, 0m, $"Loan interest expense [{loan.LoanReference}]", loan.VehicleId));
            lines.Add(new(cashAcct, 0m, totalPaid, $"Loan repayment ({AccountingCodes.GetAccountDisplayName(cashAcct)})", loan.VehicleId));

            string jrnIdempKey = !string.IsNullOrWhiteSpace(request.IdempotencyKey)
                ? $"BLN_REP_REQ:{request.IdempotencyKey.Trim()}"
                : $"BLN_REP:{repayment.Id}";

            var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: request.PaymentDate.Date,
                Description: $"Business loan repayment to {loan.LenderName} [{loan.LoanReference}]",
                SourceType: AccountingSourceType.BusinessLoan,
                SourceRecordId: repayment.Id.ToString(),
                Lines: lines,
                IdempotencyKey: jrnIdempKey), actor);

            if (!jrnRes.IsSuccess)
            {
                if (tx != null)
                {
                    await tx.RollbackAsync();
                }
                else
                {
                    loan.OutstandingPrincipal += request.PrincipalPaid;
                    if (loan.OutstandingPrincipal > 0m) loan.Status = LoanStatus.Active;
                    _dbContext.BusinessLoanRepayments.Remove(repayment);
                    await _dbContext.SaveChangesAsync();
                }
                return Result<BusinessLoanDto>.Failure(jrnRes.ErrorMessage ?? "Journal posting failed.");
            }

            repayment.JournalEntryId = jrnRes.Value!.Id;
            await _dbContext.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync();

            await _auditService.LogAsync(
                action: "BusinessLoanRepaymentRecorded",
                entity: "BusinessLoan",
                entityId: loan.Id.ToString(),
                oldValue: JsonSerializer.Serialize(new
                {
                    OutstandingBefore = outstandingBefore,
                    LiquidAccount = cashAcct,
                    LiquidBalanceBefore = sourceCheck.Value.AvailableBalance
                }),
                newValue: JsonSerializer.Serialize(new
                {
                    loan.LoanReference,
                    request.PrincipalPaid,
                    request.InterestPaid,
                    OutstandingAfter = loan.OutstandingPrincipal,
                    LiquidAccount = cashAcct,
                    LiquidBalanceAfter = sourceCheck.Value.AvailableBalance - totalPaid,
                    repayment.JournalEntryId
                }),
                description: $"Recorded business loan repayment for {loan.LoanReference} ({loan.LenderName}): Principal KES {request.PrincipalPaid:N2}, Interest KES {request.InterestPaid:N2}, Outstanding KES {outstandingBefore:N2} -> KES {loan.OutstandingPrincipal:N2}.",
                performedBy: actor);

            return Result<BusinessLoanDto>.Success(new BusinessLoanDto(
                loan.Id, loan.LoanReference, loan.LenderName, loan.VehicleId,
                loan.PrincipalAmount, loan.OutstandingPrincipal, loan.InterestRatePercent,
                loan.StartDate, loan.Status, loan.JournalEntryId));
        }
        catch (Exception ex)
        {
            if (tx != null) await tx.RollbackAsync();
            return Result<BusinessLoanDto>.Failure($"Business loan repayment failed: {ex.Message}");
        }
    }

    public async Task<IReadOnlyList<BusinessLoanDto>> GetBusinessLoansAsync()
    {
        return await _dbContext.BusinessLoans
            .AsNoTracking()
            .OrderByDescending(l => l.StartDate)
            .Select(l => new BusinessLoanDto(
                l.Id, l.LoanReference, l.LenderName, l.VehicleId,
                l.PrincipalAmount, l.OutstandingPrincipal, l.InterestRatePercent,
                l.StartDate, l.Status, l.JournalEntryId))
            .ToListAsync();
    }

    // -------------------------------------------------------------------------
    // 4. Fixed Assets, Depreciation & Disposal (Accounts 1510, 1520, 1590, 5210)
    // -------------------------------------------------------------------------
    public async Task<Result<FixedAssetDto>> AcquireFixedAssetAsync(AcquireFixedAssetRequestDto request, string actor = "Owner")
    {
        if (request.AcquisitionCost <= 0m)
            return Result<FixedAssetDto>.Failure("Acquisition cost must be greater than zero.");
        if (string.IsNullOrWhiteSpace(request.Name))
            return Result<FixedAssetDto>.Failure("Asset name is required.");

        var isRelational = _dbContext.Database.IsRelational();
        var manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = manageTx ? await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted) : null;

        try
        {
            var code = $"AST-{request.AcquisitionDate:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
            var asset = new FixedAsset
            {
                AssetCode = code,
                Name = request.Name.Trim(),
                VehicleId = request.VehicleId,
                AcquisitionDate = request.AcquisitionDate.Date,
                AcquisitionCost = request.AcquisitionCost,
                SalvageValue = Math.Max(0m, request.SalvageValue),
                UsefulLifeMonths = Math.Max(1, request.UsefulLifeMonths),
                AccumulatedDepreciation = 0m,
                PaymentMethod = request.PaymentMethod,
                Status = FixedAssetStatus.Active
            };
            _dbContext.FixedAssets.Add(asset);
            await _dbContext.SaveChangesAsync();

            var assetAcct = request.VehicleId.HasValue ? AccountingCodes.VehicleFixedAssets : AccountingCodes.OtherFixedAssets;
            var cashAcct = AccountingCodes.ResolveCashOrBankAccount(request.PaymentMethod);
            var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: request.AcquisitionDate.Date,
                Description: $"Fixed asset acquisition: {asset.Name} [{code}]",
                SourceType: AccountingSourceType.FixedAsset,
                SourceRecordId: asset.Id.ToString(),
                Lines:
                [
                    new(assetAcct, request.AcquisitionCost, 0m, $"Capitalize {asset.Name}", request.VehicleId),
                    new(cashAcct, 0m, request.AcquisitionCost, $"Asset payment ({request.PaymentMethod})", request.VehicleId)
                ],
                IdempotencyKey: $"AST_ACQ:{asset.Id}"), actor);

            if (!jrnRes.IsSuccess)
            {
                if (tx != null) await tx.RollbackAsync();
                return Result<FixedAssetDto>.Failure(jrnRes.ErrorMessage ?? "Journal posting failed.");
            }

            asset.AcquisitionJournalEntryId = jrnRes.Value!.Id;
            await _dbContext.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync();

            return Result<FixedAssetDto>.Success(MapAssetToDto(asset));
        }
        catch (Exception ex)
        {
            if (tx != null) await tx.RollbackAsync();
            return Result<FixedAssetDto>.Failure($"Fixed asset acquisition failed: {ex.Message}");
        }
    }

    public async Task<Result<FixedAssetDto>> RecordDepreciationAsync(RecordDepreciationRequestDto request, string actor = "Owner")
    {
        if (request.Amount <= 0m)
            return Result<FixedAssetDto>.Failure("Depreciation amount must be greater than zero.");

        var isRelational = _dbContext.Database.IsRelational();
        var manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = manageTx ? await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted) : null;

        try
        {
            var asset = await _dbContext.FixedAssets.FindAsync(request.FixedAssetId);
            if (asset == null)
                return Result<FixedAssetDto>.Failure($"Fixed asset ID {request.FixedAssetId} not found.");
            if (asset.Status != FixedAssetStatus.Active)
                return Result<FixedAssetDto>.Failure("Cannot depreciate a disposed fixed asset.");

            decimal maxDepreciable = asset.AcquisitionCost - asset.SalvageValue - asset.AccumulatedDepreciation;
            if (request.Amount > maxDepreciable)
                return Result<FixedAssetDto>.Failure($"Depreciation KES {request.Amount:N2} exceeds remaining depreciable amount KES {maxDepreciable:N2}.");

            asset.AccumulatedDepreciation += request.Amount;
            await _dbContext.SaveChangesAsync();

            var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: request.DepreciationDate.Date,
                Description: $"Depreciation: {asset.Name} [{asset.AssetCode}]",
                SourceType: AccountingSourceType.Depreciation,
                SourceRecordId: $"{asset.Id}:{request.DepreciationDate:yyyyMMdd}",
                Lines:
                [
                    new(AccountingCodes.DepreciationExpense, request.Amount, 0m, request.Notes ?? $"Depreciation on {asset.Name}", asset.VehicleId),
                    new(AccountingCodes.AccumulatedDepreciation, 0m, request.Amount, $"Accumulated depreciation on {asset.Name}", asset.VehicleId)
                ],
                IdempotencyKey: $"AST_DEP:{asset.Id}:{request.DepreciationDate:yyyyMMdd}:{request.Amount:0.00}"), actor);

            if (!jrnRes.IsSuccess)
            {
                if (tx != null) await tx.RollbackAsync();
                return Result<FixedAssetDto>.Failure(jrnRes.ErrorMessage ?? "Journal posting failed.");
            }

            if (tx != null) await tx.CommitAsync();
            return Result<FixedAssetDto>.Success(MapAssetToDto(asset));
        }
        catch (Exception ex)
        {
            if (tx != null) await tx.RollbackAsync();
            return Result<FixedAssetDto>.Failure($"Depreciation failed: {ex.Message}");
        }
    }

    public async Task<Result<FixedAssetDto>> DisposeFixedAssetAsync(DisposeFixedAssetRequestDto request, string actor = "Owner")
    {
        if (request.DisposalProceeds < 0m)
            return Result<FixedAssetDto>.Failure("Disposal proceeds cannot be negative.");

        var isRelational = _dbContext.Database.IsRelational();
        var manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = manageTx ? await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted) : null;

        try
        {
            var asset = await _dbContext.FixedAssets.FindAsync(request.FixedAssetId);
            if (asset == null)
                return Result<FixedAssetDto>.Failure($"Fixed asset ID {request.FixedAssetId} not found.");
            if (asset.Status == FixedAssetStatus.Disposed)
                return Result<FixedAssetDto>.Failure("Fixed asset is already disposed.");

            decimal nbv = asset.AcquisitionCost - asset.AccumulatedDepreciation;
            decimal gainOrLoss = request.DisposalProceeds - nbv;

            var assetAcct = asset.VehicleId.HasValue ? AccountingCodes.VehicleFixedAssets : AccountingCodes.OtherFixedAssets;
            var cashAcct = AccountingCodes.ResolveCashOrBankAccount(request.PaymentMethod);
            var lines = new List<JournalLineInputDto>();

            if (request.DisposalProceeds > 0m)
                lines.Add(new(cashAcct, request.DisposalProceeds, 0m, $"Disposal proceeds [{asset.AssetCode}]", asset.VehicleId));
            if (asset.AccumulatedDepreciation > 0m)
                lines.Add(new(AccountingCodes.AccumulatedDepreciation, asset.AccumulatedDepreciation, 0m, $"Remove accumulated depreciation [{asset.AssetCode}]", asset.VehicleId));

            lines.Add(new(assetAcct, 0m, asset.AcquisitionCost, $"Derecognize asset cost [{asset.AssetCode}]", asset.VehicleId));

            if (gainOrLoss > 0m)
                lines.Add(new(AccountingCodes.GainOnAssetDisposal, 0m, gainOrLoss, $"Gain on disposal [{asset.AssetCode}]", asset.VehicleId));
            else if (gainOrLoss < 0m)
                lines.Add(new(AccountingCodes.LossOnAssetDisposal, -gainOrLoss, 0m, $"Loss on disposal [{asset.AssetCode}]", asset.VehicleId));

            var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: request.DisposalDate.Date,
                Description: $"Asset disposal: {asset.Name} [{asset.AssetCode}]",
                SourceType: AccountingSourceType.AssetDisposal,
                SourceRecordId: asset.Id.ToString(),
                Lines: lines,
                IdempotencyKey: $"AST_DISP:{asset.Id}"), actor);

            if (!jrnRes.IsSuccess)
            {
                if (tx != null) await tx.RollbackAsync();
                return Result<FixedAssetDto>.Failure(jrnRes.ErrorMessage ?? "Journal posting failed.");
            }

            asset.Status = FixedAssetStatus.Disposed;
            asset.DisposalDate = request.DisposalDate.Date;
            asset.DisposalProceeds = request.DisposalProceeds;
            asset.DisposalJournalEntryId = jrnRes.Value!.Id;
            await _dbContext.SaveChangesAsync();

            if (tx != null) await tx.CommitAsync();
            return Result<FixedAssetDto>.Success(MapAssetToDto(asset));
        }
        catch (Exception ex)
        {
            if (tx != null) await tx.RollbackAsync();
            return Result<FixedAssetDto>.Failure($"Asset disposal failed: {ex.Message}");
        }
    }

    public async Task<IReadOnlyList<FixedAssetDto>> GetFixedAssetsAsync()
    {
        return await _dbContext.FixedAssets
            .AsNoTracking()
            .OrderByDescending(f => f.AcquisitionDate)
            .Select(f => MapAssetToDto(f))
            .ToListAsync();
    }

    public async Task<Result<OwnerEquityMovementDto>> RecordOwnerEquityMovementAsync(
        OwnerEquityMovementRequestDto request,
        string actor = "Owner")
    {
        if (request.Amount <= 0m)
            return Result<OwnerEquityMovementDto>.Failure("Equity movement amount must be strictly greater than zero.");

        var acctDate = request.TransactionDate.Date;
        var cashAcct = AccountingCodes.ResolveCashOrBankAccount(request.PaymentMethod);
        string idempKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? $"EQUITY:{request.MovementType}:{acctDate:yyyyMMdd}:{Guid.NewGuid():N}"
            : request.IdempotencyKey.Trim();

        List<JournalLineInputDto> lines = request.MovementType == OwnerEquityMovementType.Contribution
            ? [
                new(cashAcct, request.Amount, 0m, request.Description ?? $"Owner contribution ({request.PaymentMethod})"),
                new(AccountingCodes.OwnerContributions, 0m, request.Amount, request.Description ?? "Owner capital contribution")
              ]
            : [
                new(AccountingCodes.OwnerWithdrawals, request.Amount, 0m, request.Description ?? "Owner capital withdrawal"),
                new(cashAcct, 0m, request.Amount, request.Description ?? $"Owner withdrawal ({request.PaymentMethod})")
              ];

        var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
            AccountingDate: acctDate,
            Description: request.Description ?? $"Owner {request.MovementType}",
            SourceType: AccountingSourceType.Manual,
            SourceRecordId: $"EQUITY-{acctDate:yyyyMMdd}",
            Lines: lines,
            IdempotencyKey: idempKey), actor);

        if (!jrnRes.IsSuccess)
            return Result<OwnerEquityMovementDto>.Failure(jrnRes.ErrorMessage ?? "Failed to post equity journal.");

        return Result<OwnerEquityMovementDto>.Success(new OwnerEquityMovementDto(
            jrnRes.Value!.Id,
            jrnRes.Value.JournalReference,
            request.MovementType,
            request.Amount,
            acctDate,
            request.PaymentMethod));
    }

    public async Task<Result<RunDepreciationResultDto>> RunMonthlyDepreciationAsync(string periodMonth, string actor = "Owner")
    {
        if (!DateTime.TryParseExact(periodMonth + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var monthStart))
            return Result<RunDepreciationResultDto>.Failure("PeriodMonth must be in YYYY-MM format.");

        var periodEnd = new DateTime(monthStart.Year, monthStart.Month, DateTime.DaysInMonth(monthStart.Year, monthStart.Month));
        var assets = await _dbContext.FixedAssets
            .Where(a => a.Status == FixedAssetStatus.Active
                     && a.UsefulLifeMonths > 0
                     && a.AcquisitionDate <= periodEnd)
            .OrderBy(a => a.Id)
            .ToListAsync();

        int evaluated = 0, depreciated = 0, skipped = 0;
        decimal totalPosted = 0m;

        await using var tx = _dbContext.Database.IsRelational() && _dbContext.Database.CurrentTransaction == null
            ? await _dbContext.Database.BeginTransactionAsync()
            : null;
        try
        {
            foreach (var asset in assets)
            {
                evaluated++;
                decimal remainingDepreciable = (asset.AcquisitionCost - asset.SalvageValue) - asset.AccumulatedDepreciation;
                if (remainingDepreciable <= 0m)
                {
                    skipped++;
                    continue;
                }

                string idempKey = $"DEPR:{asset.Id}:{periodMonth}";
                bool alreadyRun = await _dbContext.JournalEntries
                    .AsNoTracking()
                    .AnyAsync(j => j.IdempotencyKey == idempKey && j.Status == JournalEntryStatus.Posted);
                if (alreadyRun)
                {
                    skipped++;
                    continue;
                }

                decimal monthlyAmt = Math.Round((asset.AcquisitionCost - asset.SalvageValue) / asset.UsefulLifeMonths, 2);
                decimal amt = Math.Min(monthlyAmt, remainingDepreciable);
                if (amt <= 0m)
                {
                    skipped++;
                    continue;
                }

                var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                    AccountingDate: periodEnd,
                    Description: $"Monthly depreciation ({periodMonth}) for {asset.Name} [{asset.AssetCode}]",
                    SourceType: AccountingSourceType.Depreciation,
                    SourceRecordId: asset.Id.ToString(),
                    Lines:
                    [
                        new(AccountingCodes.DepreciationExpense, amt, 0m, $"Depreciation ({periodMonth}) - {asset.AssetCode}", asset.VehicleId),
                        new(AccountingCodes.AccumulatedDepreciation, 0m, amt, $"Accumulated depreciation ({periodMonth}) - {asset.AssetCode}", asset.VehicleId)
                    ],
                    IdempotencyKey: idempKey), actor);

                if (!jrnRes.IsSuccess)
                {
                    if (tx != null) await tx.RollbackAsync();
                    return Result<RunDepreciationResultDto>.Failure(jrnRes.ErrorMessage ?? "Depreciation journal failed.");
                }

                asset.AccumulatedDepreciation += amt;
                await _dbContext.SaveChangesAsync();
                depreciated++;
                totalPosted += amt;
            }

            if (tx != null) await tx.CommitAsync();
        }
        catch
        {
            if (tx != null) await tx.RollbackAsync();
            throw;
        }

        return Result<RunDepreciationResultDto>.Success(new RunDepreciationResultDto(
            periodMonth, evaluated, depreciated, skipped, totalPosted));
    }

    public async Task<IReadOnlyList<VehicleRoiItemDto>> GetVehicleRoiScorecardAsync()
    {
        var vehicles = await _dbContext.Vehicles.AsNoTracking().OrderBy(v => v.RegistrationNumber).ToListAsync();
        var assets = await _dbContext.FixedAssets.AsNoTracking().Where(a => a.VehicleId != null).ToListAsync();
        var loans = await _dbContext.BusinessLoans.AsNoTracking().Where(l => l.VehicleId != null && l.Status == LoanStatus.Active).ToListAsync();

        var glSums = await _dbContext.JournalEntryLines
            .AsNoTracking()
            .Where(l => l.VehicleId != null
                     && (l.JournalEntry.Status == JournalEntryStatus.Posted || l.JournalEntry.Status == JournalEntryStatus.Reversed))
            .GroupBy(l => new { VehicleId = l.VehicleId!.Value, l.Account.Code })
            .Select(g => new
            {
                g.Key.VehicleId,
                g.Key.Code,
                Debits = g.Sum(x => x.DebitAmount),
                Credits = g.Sum(x => x.CreditAmount)
            })
            .ToListAsync();

        var directExpCodes = new HashSet<string>
        {
            AccountingCodes.FuelAndOperatingCosts,
            AccountingCodes.RepairsAndMaintenance,
            AccountingCodes.InsuranceAndLicensing,
            AccountingCodes.VehicleOperatingExpenses
        };

        var result = new List<VehicleRoiItemDto>();
        foreach (var v in vehicles)
        {
            var vAssets = assets.Where(a => a.VehicleId == v.Id).ToList();
            decimal gl1510 = glSums.Where(x => x.VehicleId == v.Id && x.Code == AccountingCodes.VehicleFixedAssets).Sum(x => x.Debits - x.Credits);
            decimal gl1590 = glSums.Where(x => x.VehicleId == v.Id && x.Code == AccountingCodes.AccumulatedDepreciation).Sum(x => x.Credits - x.Debits);

            decimal purchaseCost = vAssets.Count > 0 ? vAssets.Sum(a => a.AcquisitionCost) : (gl1510 > 0m ? gl1510 : (v.PurchasePrice ?? 0m));
            decimal accDepr = vAssets.Count > 0 ? vAssets.Sum(a => a.AccumulatedDepreciation) : gl1590;
            decimal nbv = Math.Max(0m, purchaseCost - accDepr);

            decimal gl2210 = glSums.Where(x => x.VehicleId == v.Id && x.Code == AccountingCodes.BusinessLoansPayable).Sum(x => x.Credits - x.Debits);
            decimal loanBal = loans.Where(l => l.VehicleId == v.Id).Sum(l => l.OutstandingPrincipal);
            decimal outLoan = loanBal > 0m ? loanBal : Math.Max(0m, gl2210);

            decimal rev = glSums.Where(x => x.VehicleId == v.Id && x.Code == AccountingCodes.OperatingRemittanceRevenue).Sum(x => x.Credits - x.Debits);
            decimal directExp = glSums.Where(x => x.VehicleId == v.Id && directExpCodes.Contains(x.Code)).Sum(x => x.Debits - x.Credits);
            decimal interestPaid = glSums.Where(x => x.VehicleId == v.Id && x.Code == AccountingCodes.LoanInterestExpense).Sum(x => x.Debits - x.Credits);

            decimal netContrib = rev - directExp - interestPaid;
            decimal paybackPct = purchaseCost > 0m ? Math.Round((netContrib / purchaseCost) * 100m, 1) : 0m;

            decimal? estMonths = null;
            if (purchaseCost > 0m && netContrib > 0m && netContrib < purchaseCost)
            {
                var startDt = v.PurchaseDate ?? v.CreatedAt;
                decimal monthsActive = Math.Max(1m, (decimal)((DateTime.UtcNow.Date - startDt.Date).TotalDays / 30.0));
                decimal monthlyNet = netContrib / monthsActive;
                if (monthlyNet > 0m)
                    estMonths = Math.Round((purchaseCost - netContrib) / monthlyNet, 1);
            }
            else if (purchaseCost > 0m && netContrib >= purchaseCost)
            {
                estMonths = 0m;
            }

            result.Add(new VehicleRoiItemDto(
                v.Id, v.RegistrationNumber, purchaseCost, accDepr, nbv, outLoan,
                rev, directExp, interestPaid, netContrib, paybackPct, estMonths));
        }

        return result;
    }

    private async Task<bool> IsDateInClosedPeriodAsync(DateTime date)
    {
        var dt = date.Date;
        return await _dbContext.AccountingPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed && dt >= p.StartDate.Date && dt <= p.EndDate.Date);
    }

    private static FixedAssetDto MapAssetToDto(FixedAsset f)
        => new(f.Id, f.AssetCode, f.Name, f.VehicleId, f.AcquisitionDate, f.AcquisitionCost,
            f.SalvageValue, f.UsefulLifeMonths, f.AccumulatedDepreciation,
            f.AcquisitionCost - f.AccumulatedDepreciation, f.Status, f.DisposalDate, f.DisposalProceeds);
}
