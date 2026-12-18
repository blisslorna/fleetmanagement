using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

public class JournalService(
    FleetLedgerDbContext dbContext,
    IAuditService auditService) : IJournalService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAuditService _auditService = auditService;
    private static readonly SemaphoreSlim SeedLock = new(1, 1);

    private static bool IsEffectivePosted(JournalEntryStatus status)
        => status == JournalEntryStatus.Posted || status == JournalEntryStatus.Reversed;

    public async Task EnsureSystemAccountsSeededAsync()
    {
        if (await _dbContext.ChartOfAccounts.AnyAsync(a => a.Code == AccountingCodes.BankAndMpesaCharges))
            return;

        await SeedLock.WaitAsync();
        try
        {
            var existingCodes = await _dbContext.ChartOfAccounts
                .AsNoTracking()
                .Select(a => a.Code)
                .ToListAsync();
            var existingSet = new HashSet<string>(existingCodes, StringComparer.OrdinalIgnoreCase);

            var systemAccounts = GetSystemAccountDefinitions();
            var toAdd = systemAccounts.Where(a => !existingSet.Contains(a.Code)).ToList();
            if (toAdd.Count > 0)
            {
                _dbContext.ChartOfAccounts.AddRange(toAdd);
                await _dbContext.SaveChangesAsync();
            }
        }
        finally
        {
            SeedLock.Release();
        }
    }

    public async Task<Result<JournalEntryDto>> PostJournalAsync(PostJournalRequestDto request, string actor = "System")
    {
        if (request.Lines == null || request.Lines.Count < 2)
            return Result<JournalEntryDto>.Failure("A journal entry must contain at least two lines.");

        if (string.IsNullOrWhiteSpace(request.Description))
            return Result<JournalEntryDto>.Failure("Journal entry description is required.");

        if (string.IsNullOrWhiteSpace(request.SourceRecordId))
            return Result<JournalEntryDto>.Failure(request.SourceType == AccountingSourceType.Manual
                ? "Reference / Voucher # is required for manual journal entries."
                : "Source record identifier is required.");

        var roundedLines = new List<(JournalLineInputDto Input, decimal Debit, decimal Credit)>(request.Lines.Count);
        foreach (var line in request.Lines)
        {
            if (line.DebitAmount < 0m || line.CreditAmount < 0m)
                return Result<JournalEntryDto>.Failure("Debit and credit amounts cannot be negative.");

            decimal debit = Math.Round(line.DebitAmount, 2, MidpointRounding.AwayFromZero);
            decimal credit = Math.Round(line.CreditAmount, 2, MidpointRounding.AwayFromZero);

            if (debit > 0m && credit > 0m)
                return Result<JournalEntryDto>.Failure($"Journal line for account {line.AccountCode} cannot have both positive debit and positive credit.");
            if (debit == 0m && credit == 0m)
                return Result<JournalEntryDto>.Failure($"Journal line for account {line.AccountCode} must have a positive debit or credit.");

            roundedLines.Add((line, debit, credit));
        }

        decimal totalDebits = roundedLines.Sum(l => l.Debit);
        decimal totalCredits = roundedLines.Sum(l => l.Credit);
        if (totalDebits <= 0m || totalDebits != totalCredits)
        {
            return Result<JournalEntryDto>.Failure(
                $"Unbalanced journal rejected: Total Debits (KES {totalDebits:N2}) != Total Credits (KES {totalCredits:N2}).");
        }

        await EnsureSystemAccountsSeededAsync();

        if (!string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            var existing = await _dbContext.JournalEntries
                .AsNoTracking()
                .Include(j => j.AccountingPeriod)
                .Include(j => j.Lines).ThenInclude(l => l.Account)
                .FirstOrDefaultAsync(j => j.IdempotencyKey == request.IdempotencyKey);

            if (existing != null)
                return Result<JournalEntryDto>.Success(MapToDto(existing));
        }

        var isRelational = _dbContext.Database.IsRelational();
        var shouldManageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = shouldManageTx ? await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted) : null;

        try
        {
            var acctDate = request.AccountingDate.Date;

            var period = await ResolveOrCreatePeriodForDateAsync(acctDate, request.AllowAdjustmentPeriod);
            if (period == null)
            {
                if (tx != null) await tx.RollbackAsync();
                return Result<JournalEntryDto>.Failure(
                    $"Accounting period covering {acctDate:yyyy-MM-dd} is closed. Posting into a closed period is prohibited.");
            }

            var requestedCodes = request.Lines.Select(l => l.AccountCode.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var accounts = await _dbContext.ChartOfAccounts
                .Where(a => requestedCodes.Contains(a.Code))
                .ToDictionaryAsync(a => a.Code, StringComparer.OrdinalIgnoreCase);

            foreach (var code in requestedCodes)
            {
                if (!accounts.TryGetValue(code, out var acct))
                {
                    if (tx != null) await tx.RollbackAsync();
                    return Result<JournalEntryDto>.Failure($"Chart of Accounts code '{code}' does not exist.");
                }
                if (!acct.IsActive)
                {
                    if (tx != null) await tx.RollbackAsync();
                    return Result<JournalEntryDto>.Failure($"Chart of Accounts code '{code}' is inactive.");
                }
            }

            var nowUtc = DateTime.UtcNow;
            var journal = new JournalEntry
            {
                JournalReference = $"JRN-{acctDate:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
                AccountingDate = acctDate,
                Description = request.Description.Trim(),
                SourceType = request.SourceType,
                SourceRecordId = request.SourceRecordId.Trim(),
                IdempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim(),
                Status = JournalEntryStatus.Posted,
                AccountingPeriodId = period.Id,
                CreatedBy = actor,
                PostedBy = actor,
                PostedAt = nowUtc,
                CreatedAt = nowUtc,
                Version = 1
            };

            int lineNum = 1;
            foreach (var (lineInput, roundedDebit, roundedCredit) in roundedLines)
            {
                var acct = accounts[lineInput.AccountCode.Trim()];
                journal.Lines.Add(new JournalEntryLine
                {
                    LineNumber = lineNum++,
                    AccountId = acct.Id,
                    Account = acct,
                    DebitAmount = roundedDebit,
                    CreditAmount = roundedCredit,
                    Description = lineInput.Description?.Trim() ?? request.Description.Trim(),
                    VehicleId = lineInput.VehicleId,
                    DriverId = lineInput.DriverId
                });
            }

            _dbContext.JournalEntries.Add(journal);
            await _dbContext.SaveChangesAsync();

            if (tx != null)
                await tx.CommitAsync();

            journal.AccountingPeriod = period;
            return Result<JournalEntryDto>.Success(MapToDto(journal));
        }
        catch (Exception ex)
        {
            if (tx != null)
                await tx.RollbackAsync();
            return Result<JournalEntryDto>.Failure($"Failed to post journal entry: {ex.Message}");
        }
    }

    public async Task<Result<JournalEntryDto>> ReverseJournalAsync(
        int journalEntryId,
        string reason,
        string idempotencyKey,
        string actor = "Owner")
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result<JournalEntryDto>.Failure("Reversal reason is required.");

        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            var existing = await _dbContext.JournalEntries
                .AsNoTracking()
                .Include(j => j.AccountingPeriod)
                .Include(j => j.Lines).ThenInclude(l => l.Account)
                .FirstOrDefaultAsync(j => j.IdempotencyKey == idempotencyKey);

            if (existing != null)
                return Result<JournalEntryDto>.Success(MapToDto(existing));
        }

        var isRelational = _dbContext.Database.IsRelational();
        var shouldManageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = shouldManageTx ? await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted) : null;

        try
        {
            var original = await _dbContext.JournalEntries
                .Include(j => j.AccountingPeriod)
                .Include(j => j.Lines).ThenInclude(l => l.Account)
                .FirstOrDefaultAsync(j => j.Id == journalEntryId);

            if (original == null)
                return Result<JournalEntryDto>.Failure($"Journal entry ID {journalEntryId} not found.");

            if (original.Status == JournalEntryStatus.Reversed)
                return Result<JournalEntryDto>.Failure("Journal entry has already been reversed.");

            if (original.Status != JournalEntryStatus.Posted)
                return Result<JournalEntryDto>.Failure($"Only posted journal entries can be reversed (current status: {original.Status}).");

            var reversalDate = BusinessTime.GetCurrentBusinessDateEat();
            var period = await ResolveOrCreatePeriodForDateAsync(reversalDate, allowAdjustmentPeriod: true);
            if (period == null)
            {
                if (tx != null) await tx.RollbackAsync();
                return Result<JournalEntryDto>.Failure($"Cannot post reversal: period for {reversalDate:yyyy-MM-dd} is closed.");
            }

            var nowUtc = DateTime.UtcNow;
            var reversal = new JournalEntry
            {
                JournalReference = $"REV-{reversalDate:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
                AccountingDate = reversalDate,
                Description = $"Reversal of {original.JournalReference}: {reason.Trim()}",
                SourceType = AccountingSourceType.JournalReversal,
                SourceRecordId = original.Id.ToString(),
                IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey) ? $"REV_JRN:{original.Id}" : idempotencyKey.Trim(),
                Status = JournalEntryStatus.Posted,
                AccountingPeriodId = period.Id,
                ReversedJournalEntryId = original.Id,
                ReversalReason = reason.Trim(),
                CreatedBy = actor,
                PostedBy = actor,
                PostedAt = nowUtc,
                CreatedAt = nowUtc,
                Version = 1
            };

            int lineNum = 1;
            foreach (var origLine in original.Lines.OrderBy(l => l.LineNumber))
            {
                reversal.Lines.Add(new JournalEntryLine
                {
                    LineNumber = lineNum++,
                    AccountId = origLine.AccountId,
                    Account = origLine.Account,
                    DebitAmount = origLine.CreditAmount,
                    CreditAmount = origLine.DebitAmount,
                    Description = $"Reversal: {origLine.Description}",
                    VehicleId = origLine.VehicleId,
                    DriverId = origLine.DriverId
                });
            }

            original.Status = JournalEntryStatus.Reversed;
            original.ReversalReason = reason.Trim();
            original.Version++;
            original.UpdatedAt = nowUtc;

            _dbContext.JournalEntries.Add(reversal);
            await _dbContext.SaveChangesAsync();

            if (tx != null)
                await tx.CommitAsync();

            await _auditService.LogAsync(
                action: "JournalReversed",
                entity: "JournalEntry",
                entityId: original.Id.ToString(),
                oldValue: original.JournalReference,
                newValue: reversal.JournalReference,
                description: $"Reversed journal {original.JournalReference} via {reversal.JournalReference}. Reason: {reason}");

            reversal.AccountingPeriod = period;
            return Result<JournalEntryDto>.Success(MapToDto(reversal));
        }
        catch (Exception ex)
        {
            if (tx != null) await tx.RollbackAsync();
            return Result<JournalEntryDto>.Failure($"Journal reversal failed: {ex.Message}");
        }
    }

    public async Task<IReadOnlyList<ChartOfAccountDto>> GetChartOfAccountsAsync()
    {
        await EnsureSystemAccountsSeededAsync();

        var accounts = await _dbContext.ChartOfAccounts
            .AsNoTracking()
            .OrderBy(a => a.Code)
            .ToListAsync();

        var totals = await _dbContext.JournalEntryLines
            .AsNoTracking()
            .Where(l => l.JournalEntry.Status == JournalEntryStatus.Posted || l.JournalEntry.Status == JournalEntryStatus.Reversed)
            .GroupBy(l => l.AccountId)
            .Select(g => new { AccountId = g.Key, Debits = g.Sum(x => x.DebitAmount), Credits = g.Sum(x => x.CreditAmount) })
            .ToDictionaryAsync(x => x.AccountId);

        return [.. accounts.Select(a =>
        {
            decimal debits = totals.TryGetValue(a.Id, out var t) ? t.Debits : 0m;
            decimal credits = totals.TryGetValue(a.Id, out var t2) ? t2.Credits : 0m;
            decimal bal = a.NormalBalance == NormalBalance.Debit ? debits - credits : credits - debits;
            return new ChartOfAccountDto(
                a.Id, a.Code, a.Name, a.Category, a.SubCategory, a.NormalBalance,
                a.IsSystemAccount, a.IsActive, a.Description, bal);
        })];
    }

    public async Task<Result<ChartOfAccountDto>> CreateAccountAsync(CreateChartOfAccountRequestDto request, string actor = "Owner")
    {
        await EnsureSystemAccountsSeededAsync();
        if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name))
            return Result<ChartOfAccountDto>.Failure("Account code and name are required.");

        var code = request.Code.Trim();
        if (await _dbContext.ChartOfAccounts.AnyAsync(a => a.Code == code))
            return Result<ChartOfAccountDto>.Failure($"Account code '{code}' already exists.");

        var acct = new ChartOfAccount
        {
            Code = code,
            Name = request.Name.Trim(),
            Category = request.Category,
            SubCategory = string.IsNullOrWhiteSpace(request.SubCategory) ? request.Category.ToString() : request.SubCategory.Trim(),
            NormalBalance = request.NormalBalance,
            IsSystemAccount = false,
            IsActive = true,
            Description = request.Description?.Trim()
        };

        _dbContext.ChartOfAccounts.Add(acct);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync("AccountCreated", "ChartOfAccount", acct.Id.ToString(), null, $"{acct.Code} - {acct.Name}", $"Created GL account {acct.Code}");
        return Result<ChartOfAccountDto>.Success(new ChartOfAccountDto(
            acct.Id, acct.Code, acct.Name, acct.Category, acct.SubCategory, acct.NormalBalance,
            acct.IsSystemAccount, acct.IsActive, acct.Description, 0m));
    }

    public async Task<IReadOnlyList<JournalEntryDto>> GetJournalEntriesAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        AccountingSourceType? sourceType = null,
        JournalEntryStatus? status = null,
        int? vehicleId = null)
    {
        var query = _dbContext.JournalEntries
            .AsNoTracking()
            .Include(j => j.AccountingPeriod)
            .Include(j => j.Lines).ThenInclude(l => l.Account)
            .AsQueryable();

        if (fromDate.HasValue)
            query = query.Where(j => j.AccountingDate >= fromDate.Value.Date);
        if (toDate.HasValue)
            query = query.Where(j => j.AccountingDate <= toDate.Value.Date);
        if (sourceType.HasValue)
            query = query.Where(j => j.SourceType == sourceType.Value);
        if (status.HasValue)
            query = query.Where(j => j.Status == status.Value);
        if (vehicleId.HasValue)
            query = query.Where(j => j.Lines.Any(l => l.VehicleId == vehicleId.Value));

        var list = await query
            .OrderByDescending(j => j.AccountingDate)
            .ThenByDescending(j => j.Id)
            .ToListAsync();

        return [.. list.Select(MapToDto)];
    }

    public async Task<JournalPagedResultDto> GetJournalEntriesPagedAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        AccountingSourceType? sourceType = null,
        JournalEntryStatus? status = null,
        int? vehicleId = null,
        string? accountCode = null,
        string? reference = null,
        int page = 1,
        int pageSize = 25)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);

        var query = _dbContext.JournalEntries
            .AsNoTracking()
            .Include(j => j.AccountingPeriod)
            .Include(j => j.Lines).ThenInclude(l => l.Account)
            .AsQueryable();

        if (fromDate.HasValue)
            query = query.Where(j => j.AccountingDate >= fromDate.Value.Date);
        if (toDate.HasValue)
            query = query.Where(j => j.AccountingDate <= toDate.Value.Date);
        if (sourceType.HasValue)
            query = query.Where(j => j.SourceType == sourceType.Value);
        if (status.HasValue)
            query = query.Where(j => j.Status == status.Value);
        if (vehicleId.HasValue)
            query = query.Where(j => j.Lines.Any(l => l.VehicleId == vehicleId.Value));
        if (!string.IsNullOrWhiteSpace(accountCode))
        {
            var code = accountCode.Trim();
            query = query.Where(j => j.Lines.Any(l => l.Account.Code == code));
        }
        if (!string.IsNullOrWhiteSpace(reference))
        {
            var refTerm = reference.Trim();
            query = query.Where(j => j.JournalReference.Contains(refTerm) || j.SourceRecordId.Contains(refTerm) || j.Description.Contains(refTerm));
        }

        int totalCount = await query.CountAsync();
        var items = await query
            .OrderByDescending(j => j.AccountingDate)
            .ThenByDescending(j => j.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        return new JournalPagedResultDto([.. items.Select(MapToDto)], totalCount, page, pageSize);
    }

    public async Task<Result<GeneralLedgerReportDto>> GetGeneralLedgerAsync(
        string accountCode,
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int? vehicleId = null)
    {
        await EnsureSystemAccountsSeededAsync();
        var account = await _dbContext.ChartOfAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Code == accountCode);
        if (account == null)
            return Result<GeneralLedgerReportDto>.Failure($"Account '{accountCode}' not found.");

        var query = _dbContext.JournalEntryLines
            .AsNoTracking()
            .Include(l => l.JournalEntry)
            .Where(l => l.AccountId == account.Id && (l.JournalEntry.Status == JournalEntryStatus.Posted || l.JournalEntry.Status == JournalEntryStatus.Reversed));

        if (vehicleId.HasValue)
            query = query.Where(l => l.VehicleId == vehicleId.Value);

        var allLines = await query
            .OrderBy(l => l.JournalEntry.AccountingDate)
            .ThenBy(l => l.JournalEntryId)
            .ThenBy(l => l.LineNumber)
            .ToListAsync();

        decimal opening = 0m;
        if (fromDate.HasValue)
        {
            var start = fromDate.Value.Date;
            foreach (var l in allLines.Where(x => x.JournalEntry.AccountingDate < start))
            {
                opening += account.NormalBalance == NormalBalance.Debit
                    ? l.DebitAmount - l.CreditAmount
                    : l.CreditAmount - l.DebitAmount;
            }
            allLines = [.. allLines.Where(x => x.JournalEntry.AccountingDate >= start)];
        }

        if (toDate.HasValue)
        {
            var end = toDate.Value.Date;
            allLines = [.. allLines.Where(x => x.JournalEntry.AccountingDate <= end)];
        }

        decimal running = opening;
        var rows = new List<GeneralLedgerLineDto>();
        foreach (var l in allLines)
        {
            running += account.NormalBalance == NormalBalance.Debit
                ? l.DebitAmount - l.CreditAmount
                : l.CreditAmount - l.DebitAmount;

            rows.Add(new GeneralLedgerLineDto(
                l.JournalEntryId,
                l.JournalEntry.JournalReference,
                l.JournalEntry.AccountingDate,
                l.JournalEntry.SourceType,
                l.JournalEntry.SourceRecordId,
                l.Description ?? l.JournalEntry.Description,
                l.DebitAmount,
                l.CreditAmount,
                running,
                l.VehicleId));
        }

        return Result<GeneralLedgerReportDto>.Success(new GeneralLedgerReportDto(
            account.Code,
            account.Name,
            account.Category,
            account.NormalBalance,
            fromDate?.Date,
            toDate?.Date,
            opening,
            allLines.Sum(l => l.DebitAmount),
            allLines.Sum(l => l.CreditAmount),
            running,
            rows));
    }

    public async Task<TrialBalanceDto> GetTrialBalanceAsync(DateTime? asOfDate = null, int? vehicleId = null)
    {
        await EnsureSystemAccountsSeededAsync();
        var cutoff = (asOfDate ?? BusinessTime.GetCurrentBusinessDateEat()).Date;

        var accounts = await _dbContext.ChartOfAccounts.AsNoTracking().OrderBy(a => a.Code).ToListAsync();

        var lineQuery = _dbContext.JournalEntryLines
            .AsNoTracking()
            .Where(l => l.JournalEntry.AccountingDate <= cutoff
                     && (l.JournalEntry.Status == JournalEntryStatus.Posted || l.JournalEntry.Status == JournalEntryStatus.Reversed));

        if (vehicleId.HasValue)
            lineQuery = lineQuery.Where(l => l.VehicleId == vehicleId.Value);

        var sums = await lineQuery
            .GroupBy(l => l.AccountId)
            .Select(g => new { AccountId = g.Key, Debits = g.Sum(x => x.DebitAmount), Credits = g.Sum(x => x.CreditAmount) })
            .ToDictionaryAsync(x => x.AccountId);

        var rows = new List<TrialBalanceRowDto>();
        decimal totalDebits = 0m;
        decimal totalCredits = 0m;

        foreach (var a in accounts)
        {
            if (!sums.TryGetValue(a.Id, out var s))
                continue;

            decimal net = s.Debits - s.Credits;
            if (net == 0m) continue;

            decimal db = net > 0m ? net : 0m;
            decimal cr = net < 0m ? -net : 0m;
            totalDebits += db;
            totalCredits += cr;
            rows.Add(new TrialBalanceRowDto(a.Code, a.Name, a.Category, db, cr));
        }

        return new TrialBalanceDto(cutoff, totalDebits, totalCredits, totalDebits == totalCredits, rows);
    }

    public async Task<IncomeStatementDto> GetIncomeStatementAsync(DateTime fromDate, DateTime toDate, int? vehicleId = null)
    {
        await EnsureSystemAccountsSeededAsync();
        var start = fromDate.Date;
        var end = toDate.Date;

        var accounts = await _dbContext.ChartOfAccounts
            .AsNoTracking()
            .Where(a => a.Category == AccountCategory.Revenue || a.Category == AccountCategory.Expense)
            .OrderBy(a => a.Code)
            .ToListAsync();

        var lineQuery = _dbContext.JournalEntryLines
            .AsNoTracking()
            .Where(l => l.JournalEntry.AccountingDate >= start
                     && l.JournalEntry.AccountingDate <= end
                     && (l.JournalEntry.Status == JournalEntryStatus.Posted || l.JournalEntry.Status == JournalEntryStatus.Reversed));

        if (vehicleId.HasValue)
            lineQuery = lineQuery.Where(l => l.VehicleId == vehicleId.Value);

        var sums = await lineQuery
            .GroupBy(l => l.AccountId)
            .Select(g => new { AccountId = g.Key, Debits = g.Sum(x => x.DebitAmount), Credits = g.Sum(x => x.CreditAmount) })
            .ToDictionaryAsync(x => x.AccountId);

        var revLines = new List<FinancialStatementLineDto>();
        var expLines = new List<FinancialStatementLineDto>();
        decimal opRev = 0m, otherRev = 0m, directExp = 0m, adminExp = 0m, depExp = 0m, intExp = 0m;

        foreach (var a in accounts)
        {
            if (!sums.TryGetValue(a.Id, out var s)) continue;

            if (a.Category == AccountCategory.Revenue)
            {
                decimal amt = s.Credits - s.Debits;
                if (amt == 0m) continue;
                revLines.Add(new FinancialStatementLineDto(a.Code, a.Name, a.SubCategory, amt));
                if (string.Equals(a.SubCategory, "OperatingRevenue", StringComparison.OrdinalIgnoreCase))
                    opRev += amt;
                else
                    otherRev += amt;
            }
            else
            {
                decimal amt = s.Debits - s.Credits;
                if (amt == 0m) continue;
                expLines.Add(new FinancialStatementLineDto(a.Code, a.Name, a.SubCategory, amt));
                switch (a.SubCategory)
                {
                    case "DirectOperatingExpense": directExp += amt; break;
                    case "DepreciationExpense": depExp += amt; break;
                    case "InterestExpense": intExp += amt; break;
                    default: adminExp += amt; break;
                }
            }
        }

        decimal totalRev = opRev + otherRev;
        decimal totalExp = directExp + adminExp + depExp + intExp;

        return new IncomeStatementDto(
            start, end, opRev, otherRev, totalRev,
            directExp, adminExp, depExp, intExp, totalExp,
            totalRev - totalExp, revLines, expLines);
    }

    public async Task<BalanceSheetDto> GetBalanceSheetAsync(DateTime? asOfDate = null, int? vehicleId = null)
    {
        await EnsureSystemAccountsSeededAsync();
        var cutoff = (asOfDate ?? BusinessTime.GetCurrentBusinessDateEat()).Date;

        var accounts = await _dbContext.ChartOfAccounts.AsNoTracking().OrderBy(a => a.Code).ToListAsync();
        var bsQuery = _dbContext.JournalEntryLines
            .AsNoTracking()
            .Where(l => l.JournalEntry.AccountingDate <= cutoff
                     && (l.JournalEntry.Status == JournalEntryStatus.Posted || l.JournalEntry.Status == JournalEntryStatus.Reversed));
        if (vehicleId.HasValue && vehicleId.Value > 0)
            bsQuery = bsQuery.Where(l => l.VehicleId == vehicleId.Value);

        var sums = await bsQuery
            .GroupBy(l => l.AccountId)
            .Select(g => new { AccountId = g.Key, Debits = g.Sum(x => x.DebitAmount), Credits = g.Sum(x => x.CreditAmount) })
            .ToDictionaryAsync(x => x.AccountId);

        var assetLines = new List<FinancialStatementLineDto>();
        var liabLines = new List<FinancialStatementLineDto>();
        var equityLines = new List<FinancialStatementLineDto>();
        decimal totalAssets = 0m, totalLiab = 0m, totalEquityBase = 0m, earnings = 0m;

        foreach (var a in accounts)
        {
            if (!sums.TryGetValue(a.Id, out var s)) continue;

            if (a.Category == AccountCategory.Asset)
            {
                // Contra-asset (e.g. 1590 Accumulated Depreciation) has NormalBalance.Credit -> negative asset value
                decimal amt = s.Debits - s.Credits;
                if (amt == 0m) continue;
                totalAssets += amt;
                assetLines.Add(new FinancialStatementLineDto(a.Code, a.Name, a.SubCategory, amt));
            }
            else if (a.Category == AccountCategory.Liability)
            {
                decimal amt = s.Credits - s.Debits;
                if (amt == 0m) continue;
                totalLiab += amt;
                liabLines.Add(new FinancialStatementLineDto(a.Code, a.Name, a.SubCategory, amt));
            }
            else if (a.Category == AccountCategory.Equity)
            {
                decimal amt = s.Credits - s.Debits;
                if (amt == 0m) continue;
                totalEquityBase += amt;
                equityLines.Add(new FinancialStatementLineDto(a.Code, a.Name, a.SubCategory, amt));
            }
            else if (a.Category == AccountCategory.Revenue)
            {
                earnings += s.Credits - s.Debits;
            }
            else if (a.Category == AccountCategory.Expense)
            {
                earnings -= s.Debits - s.Credits;
            }
        }

        if (earnings != 0m)
        {
            equityLines.Add(new FinancialStatementLineDto("3999", "Current & Retained Earnings (Derived)", "Equity", earnings));
        }

        decimal totalEquity = totalEquityBase + earnings;
        return new BalanceSheetDto(
            cutoff, totalAssets, totalLiab, totalEquity, earnings,
            totalAssets == totalLiab + totalEquity,
            assetLines, liabLines, equityLines);
    }

    public async Task<CashFlowStatementDto> GetCashFlowStatementAsync(DateTime fromDate, DateTime toDate, int? vehicleId = null)
    {
        await EnsureSystemAccountsSeededAsync();
        var start = fromDate.Date;
        var end = toDate.Date;

        var cashAccountCodes = new[] { AccountingCodes.CashOnHand, AccountingCodes.BankAccount, AccountingCodes.MpesaClearing };
        var cashAccountIds = await _dbContext.ChartOfAccounts
            .AsNoTracking()
            .Where(a => cashAccountCodes.Contains(a.Code))
            .Select(a => a.Id)
            .ToListAsync();

        var openQuery = _dbContext.JournalEntryLines
            .AsNoTracking()
            .Where(l => cashAccountIds.Contains(l.AccountId)
                     && l.JournalEntry.AccountingDate < start
                     && (l.JournalEntry.Status == JournalEntryStatus.Posted || l.JournalEntry.Status == JournalEntryStatus.Reversed));
        if (vehicleId.HasValue && vehicleId.Value > 0)
            openQuery = openQuery.Where(l => l.VehicleId == vehicleId.Value);

        decimal openingCash = await openQuery.SumAsync(l => l.DebitAmount - l.CreditAmount);

        var periodQuery = _dbContext.JournalEntries
            .AsNoTracking()
            .Include(j => j.Lines).ThenInclude(jl => jl.Account)
            .Where(j => j.AccountingDate >= start
                     && j.AccountingDate <= end
                     && (j.Status == JournalEntryStatus.Posted || j.Status == JournalEntryStatus.Reversed)
                     && j.Lines.Any(l => cashAccountIds.Contains(l.AccountId)
                                      && (!vehicleId.HasValue || vehicleId.Value <= 0 || l.VehicleId == vehicleId.Value)));

        var periodJournals = await periodQuery.ToListAsync();

        decimal opIn = 0m, opOut = 0m, invIn = 0m, invOut = 0m, finIn = 0m, finOut = 0m;
        decimal glChange = 0m;

        foreach (var journal in periodJournals)
        {
            var src = journal.SourceType;

            // Explicitly exclude non-cash depreciation journals (1510/1590/5210) and pure cash-to-cash internal contra transfers (1010 <-> 1020 <-> 1030)
            if (src == AccountingSourceType.Depreciation) continue;
            if (journal.Lines.Count > 0 && journal.Lines.All(l => cashAccountIds.Contains(l.AccountId)))
                continue;

            bool isFinancing = src == AccountingSourceType.BusinessLoan
                || journal.Lines.Any(ol =>
                    ol.Account.Code == AccountingCodes.OwnerCapital ||
                    ol.Account.Code == AccountingCodes.OwnerContributions ||
                    ol.Account.Code == AccountingCodes.OwnerWithdrawals);

            bool isInvesting = src == AccountingSourceType.FixedAsset || src == AccountingSourceType.AssetDisposal;

            foreach (var line in journal.Lines.Where(l => cashAccountIds.Contains(l.AccountId)))
            {
                decimal net = line.DebitAmount - line.CreditAmount;
                glChange += net;

                if (isInvesting)
                {
                    if (net >= 0m) invIn += net; else invOut += -net;
                }
                else if (isFinancing)
                {
                    if (net >= 0m) finIn += net; else finOut += -net;
                }
                else
                {
                    if (net >= 0m) opIn += net; else opOut += -net;
                }
            }
        }

        decimal netOp = opIn - opOut;
        decimal netInv = invIn - invOut;
        decimal netFin = finIn - finOut;
        decimal netChange = netOp + netInv + netFin;

        return new CashFlowStatementDto(
            start, end,
            opIn, opOut, netOp,
            invIn, invOut, netInv,
            finIn, finOut, netFin,
            netChange,
            openingCash,
            openingCash + netChange,
            glChange,
            netChange == glChange);
    }

    public async Task<SubledgerReconciliationReportDto> ReconcileSubledgersAsync(DateTime? asOfDate = null)
    {
        await EnsureSystemAccountsSeededAsync();
        var cutoff = (asOfDate ?? BusinessTime.GetCurrentBusinessDateEat()).Date;

        var accounts = await _dbContext.ChartOfAccounts.AsNoTracking().ToDictionaryAsync(a => a.Code);
        var glSums = await _dbContext.JournalEntryLines
            .AsNoTracking()
            .Where(l => l.JournalEntry.AccountingDate <= cutoff
                     && (l.JournalEntry.Status == JournalEntryStatus.Posted || l.JournalEntry.Status == JournalEntryStatus.Reversed))
            .GroupBy(l => l.AccountId)
            .Select(g => new { AccountId = g.Key, Debits = g.Sum(x => x.DebitAmount), Credits = g.Sum(x => x.CreditAmount) })
            .ToDictionaryAsync(x => x.AccountId);

        decimal GetGlBalance(string code)
        {
            if (!accounts.TryGetValue(code, out var acct)) return 0m;
            if (!glSums.TryGetValue(acct.Id, out var s)) return 0m;
            return acct.NormalBalance == NormalBalance.Debit ? s.Debits - s.Credits : s.Credits - s.Debits;
        }

        var items = new List<SubledgerReconciliationItemDto>();

        // 1. Vehicle Prepayments vs Account 2120 (historical balance as of cutoff via PrepaymentMovements)
        var cutoffEnd = cutoff.AddDays(1).AddTicks(-1);
        var prepMovementsAsOf = await _dbContext.PrepaymentMovements
            .AsNoTracking()
            .Where(m => m.MovementDate <= cutoffEnd)
            .Select(m => new { m.VehiclePrepaymentId, m.MovementSequence, m.Id, m.LiabilityAfter })
            .ToListAsync();

        decimal subPrepayments;
        if (prepMovementsAsOf.Count > 0)
        {
            subPrepayments = prepMovementsAsOf
                .GroupBy(m => m.VehiclePrepaymentId)
                .Sum(g => g.OrderByDescending(m => m.MovementSequence).ThenByDescending(m => m.Id).First().LiabilityAfter);
        }
        else
        {
            // Fallback for test fixtures that seed VehiclePrepayments directly without movement rows
            subPrepayments = await _dbContext.VehiclePrepayments
                .AsNoTracking()
                .Where(vp => vp.CreatedAt <= cutoffEnd)
                .SumAsync(vp => vp.LiabilityBalance);
        }

        decimal gl2120 = GetGlBalance(AccountingCodes.VehiclePrepaymentLiability);
        items.Add(new SubledgerReconciliationItemDto(
            "Vehicle Prepayments (Account 2120)", AccountingCodes.VehiclePrepaymentLiability,
            subPrepayments, gl2120, subPrepayments - gl2120, subPrepayments == gl2120,
            subPrepayments == gl2120 ? 0 : 1,
            "Historical VehiclePrepayments liability as of cutoff vs GL 2120"));

        // 2. Recognized Remittance Revenue vs Account 4010
        decimal subRecognizedRev = await _dbContext.PaymentAllocations
            .AsNoTracking()
            .Where(a => a.Status == PaymentAllocationStatus.Active && a.IsRevenueRecognized)
            .SumAsync(a => a.AllocatedAmount);
        decimal gl4010 = GetGlBalance(AccountingCodes.OperatingRemittanceRevenue);
        items.Add(new SubledgerReconciliationItemDto(
            "Operating Remittance Revenue (Account 4010)", AccountingCodes.OperatingRemittanceRevenue,
            subRecognizedRev, gl4010, subRecognizedRev - gl4010, subRecognizedRev == gl4010,
            subRecognizedRev == gl4010 ? 0 : 1,
            "Active revenue-recognized PaymentAllocations vs GL 4010"));

        // 3. Driver Savings vs Account 2130
        decimal subSavings = await _dbContext.DriverSavingsTransactions
            .AsNoTracking()
            .Where(s => !s.IsReversed && s.TransactionDate <= cutoff)
            .SumAsync(s => s.MovementType == DriverSavingsMovementType.Withdrawal ? -s.Amount : s.Amount);
        decimal gl2130 = GetGlBalance(AccountingCodes.DriverSavingsLiability);
        items.Add(new SubledgerReconciliationItemDto(
            "Driver Savings Liability (Account 2130)", AccountingCodes.DriverSavingsLiability,
            subSavings, gl2130, subSavings - gl2130, subSavings == gl2130,
            subSavings == gl2130 ? 0 : 1,
            "DriverSavingsTransactions net balance vs GL 2130"));

        // 4. Driver Loans vs Account 1130 (historical principal disbursed <= cutoff minus repayments <= cutoff)
        var driverLoansAsOf = await _dbContext.DriverLoans
            .AsNoTracking()
            .Include(l => l.Repayments)
            .Where(l => l.Status != LoanStatus.Reversed && l.DisbursementDate <= cutoff)
            .ToListAsync();
        decimal subDriverLoans = 0m;
        foreach (var l in driverLoansAsOf)
        {
            decimal repaid = 0m;
            foreach (var r in l.Repayments)
            {
                if (!r.IsReversed && r.PaymentDate <= cutoff)
                    repaid += r.PrincipalPaid;
            }
            subDriverLoans += Math.Max(0m, l.PrincipalAmount - repaid);
        }
        decimal gl1130 = GetGlBalance(AccountingCodes.DriverLoansReceivable);
        items.Add(new SubledgerReconciliationItemDto(
            "Driver Loans Receivable (Account 1130)", AccountingCodes.DriverLoansReceivable,
            subDriverLoans, gl1130, subDriverLoans - gl1130, subDriverLoans == gl1130,
            subDriverLoans == gl1130 ? 0 : 1,
            "Historical DriverLoans principal net of repayments as of cutoff vs GL 1130"));

        // 5. Business Loans vs Account 2210 (historical principal <= cutoff minus repayments <= cutoff)
        var bizLoansAsOf = await _dbContext.BusinessLoans
            .AsNoTracking()
            .Include(l => l.Repayments)
            .Where(l => l.Status != LoanStatus.Reversed && l.StartDate <= cutoff)
            .ToListAsync();
        decimal subBizLoans = 0m;
        foreach (var l in bizLoansAsOf)
        {
            decimal repaid = 0m;
            foreach (var r in l.Repayments)
            {
                if (!r.IsReversed && r.PaymentDate <= cutoff)
                    repaid += r.PrincipalPaid;
            }
            subBizLoans += Math.Max(0m, l.PrincipalAmount - repaid);
        }
        decimal gl2210 = GetGlBalance(AccountingCodes.BusinessLoansPayable);
        items.Add(new SubledgerReconciliationItemDto(
            "Business Loans Payable (Account 2210)", AccountingCodes.BusinessLoansPayable,
            subBizLoans, gl2210, subBizLoans - gl2210, subBizLoans == gl2210,
            subBizLoans == gl2210 ? 0 : 1,
            "Historical BusinessLoans principal net of repayments as of cutoff vs GL 2210"));

        // 6. Fixed Assets Gross Cost vs Account 1510 + 1520
        decimal subAssets = await _dbContext.FixedAssets
            .AsNoTracking()
            .Where(f => f.Status == FixedAssetStatus.Active && f.AcquisitionDate <= cutoff)
            .SumAsync(f => f.AcquisitionCost);
        decimal glAssets = GetGlBalance(AccountingCodes.VehicleFixedAssets) + GetGlBalance(AccountingCodes.OtherFixedAssets);
        items.Add(new SubledgerReconciliationItemDto(
            "Fixed Assets Cost (Accounts 1510+1520)", "1510+1520",
            subAssets, glAssets, subAssets - glAssets, subAssets == glAssets,
            subAssets == glAssets ? 0 : 1,
            "Active FixedAssets.AcquisitionCost vs GL 1510+1520"));

        // 7, 8, 9. Cash (1010), Bank (1020), M-Pesa (1030) operational cash flows vs GL
        var allPayments = await _dbContext.Payments.AsNoTracking().Include(p => p.BankTransaction).Where(p => p.PaymentDate <= cutoff).ToListAsync();
        var allExpenses = await _dbContext.Expenses.AsNoTracking().Where(e => e.ExpenseDate <= cutoff).ToListAsync();
        var allReversals = await _dbContext.FinancialReversalRecords.AsNoTracking().Where(r => r.Status == FinancialReversalStatus.Completed).ToListAsync();
        var allPrepRefunds = await _dbContext.PrepaymentMovements.AsNoTracking().Include(m => m.VehiclePrepayment).Where(m => m.MovementType == PrepaymentMovementType.RefundIssued).ToListAsync();
        var allSavings = await _dbContext.DriverSavingsTransactions.AsNoTracking().Where(s => !s.IsReversed && s.TransactionDate <= cutoff).ToListAsync();
        var allDriverLoans = await _dbContext.DriverLoans.AsNoTracking().Include(l => l.Repayments).Where(l => l.Status != LoanStatus.Reversed && l.DisbursementDate <= cutoff).ToListAsync();
        var allBizLoans = await _dbContext.BusinessLoans.AsNoTracking().Include(l => l.Repayments).Where(l => l.Status != LoanStatus.Reversed && l.StartDate <= cutoff).ToListAsync();
        var allFixedAssets = await _dbContext.FixedAssets.AsNoTracking().Where(f => f.AcquisitionDate <= cutoff).ToListAsync();
        var manualCashAdjustments = await _dbContext.JournalEntryLines
            .AsNoTracking()
            .Where(l => l.JournalEntry.AccountingDate <= cutoff
                     && (l.JournalEntry.Status == JournalEntryStatus.Posted || l.JournalEntry.Status == JournalEntryStatus.Reversed)
                     && (l.JournalEntry.SourceType == AccountingSourceType.Manual || l.JournalEntry.SourceType == AccountingSourceType.JournalReversal)
                     && (l.Account.Code == AccountingCodes.CashOnHand || l.Account.Code == AccountingCodes.BankAccount || l.Account.Code == AccountingCodes.MpesaClearing))
            .Select(l => new { l.Account.Code, Net = l.DebitAmount - l.CreditAmount })
            .ToListAsync();

        var voidJournalCashCredits = await _dbContext.JournalEntryLines
            .AsNoTracking()
            .Where(l => l.JournalEntry.AccountingDate <= cutoff
                     && l.JournalEntry.SourceType == AccountingSourceType.ExpenseVoid
                     && (l.JournalEntry.Status == JournalEntryStatus.Posted || l.JournalEntry.Status == JournalEntryStatus.Reversed)
                     && (l.Account.Code == AccountingCodes.CashOnHand || l.Account.Code == AccountingCodes.BankAccount || l.Account.Code == AccountingCodes.MpesaClearing))
            .Select(l => new { l.Account.Code, Net = l.DebitAmount - l.CreditAmount })
            .ToListAsync();

        var paymentRevByPayId = allReversals.Where(r => r.EntityType == ReversalEntityType.Payment).GroupBy(r => r.EntityId).ToDictionary(g => g.Key, g => g.Sum(x => x.ReversedAmount));
        var suppRefundByExpId = allReversals.Where(r => r.EntityType == ReversalEntityType.SupplierRefund).GroupBy(r => r.EntityId).ToDictionary(g => g.Key, g => g.Sum(x => x.ReversedAmount));

        foreach (var (label, code) in new[] { ("Cash on Hand (Account 1010)", AccountingCodes.CashOnHand), ("Bank Accounts (Account 1020)", AccountingCodes.BankAccount), ("M-Pesa Clearing (Account 1030)", AccountingCodes.MpesaClearing) })
        {
            decimal expected = 0m;
            foreach (var p in allPayments.Where(p => AccountingCodes.ResolveCashOrBankAccount(p.BankTransaction?.BankName ?? "Cash") == code))
            {
                decimal rev = paymentRevByPayId.TryGetValue(p.Id, out var rAmt) ? rAmt : 0m;
                expected += p.Amount - rev;
            }
            foreach (var pr in allPrepRefunds.Where(m => AccountingCodes.ResolveCashOrBankAccount(m.VehiclePrepayment.PaymentMethod) == code))
                expected -= pr.Amount;
            foreach (var e in allExpenses.Where(e => !AccountingCodes.IsUnpaidOrCreditMethod(e.PaymentMethod) && AccountingCodes.ResolveCashOrBankAccount(e.PaymentMethod) == code))
            {
                expected -= e.Amount;
                if (suppRefundByExpId.TryGetValue(e.Id, out var sr)) expected += sr;
            }
            expected += voidJournalCashCredits.Where(v => v.Code == code).Sum(v => v.Net);
            foreach (var s in allSavings.Where(s => !string.Equals(s.PaymentMethod, "Clearing", StringComparison.OrdinalIgnoreCase) && AccountingCodes.ResolveCashOrBankAccount(s.PaymentMethod) == code))
                expected += s.MovementType == DriverSavingsMovementType.Withdrawal ? -s.Amount : s.Amount;
            foreach (var dl in allDriverLoans)
            {
                if (!AccountingCodes.IsNonCashSettlementMethod(dl.PaymentMethod) && AccountingCodes.ResolveCashOrBankAccount(dl.PaymentMethod) == code)
                    expected -= dl.PrincipalAmount;
                foreach (var rep in dl.Repayments.Where(r => !r.IsReversed && r.PaymentDate <= cutoff && !AccountingCodes.IsNonCashSettlementMethod(r.PaymentMethod) && AccountingCodes.ResolveCashOrBankAccount(r.PaymentMethod) == code))
                    expected += rep.PrincipalPaid + rep.InterestPaid;
            }
            foreach (var bl in allBizLoans)
            {
                if (!AccountingCodes.IsNonCashSettlementMethod(bl.PaymentMethod) && AccountingCodes.ResolveCashOrBankAccount(bl.PaymentMethod) == code)
                    expected += bl.PrincipalAmount;
                foreach (var rep in bl.Repayments.Where(r => !r.IsReversed && r.PaymentDate <= cutoff && !AccountingCodes.IsNonCashSettlementMethod(r.PaymentMethod) && AccountingCodes.ResolveCashOrBankAccount(r.PaymentMethod) == code))
                    expected -= rep.PrincipalPaid + rep.InterestPaid;
            }
            foreach (var fa in allFixedAssets)
            {
                if (!AccountingCodes.IsNonCashSettlementMethod(fa.PaymentMethod) && AccountingCodes.ResolveCashOrBankAccount(fa.PaymentMethod) == code)
                    expected -= fa.AcquisitionCost;
                if (fa.Status == FixedAssetStatus.Disposed && fa.DisposalDate <= cutoff && fa.DisposalProceeds.HasValue && !AccountingCodes.IsNonCashSettlementMethod(fa.PaymentMethod) && AccountingCodes.ResolveCashOrBankAccount(fa.PaymentMethod) == code)
                    expected += fa.DisposalProceeds.Value;
            }
            expected += manualCashAdjustments.Where(m => m.Code == code).Sum(m => m.Net);

            decimal glBal = GetGlBalance(code);
            items.Add(new SubledgerReconciliationItemDto(
                label, code, expected, glBal, expected - glBal, expected == glBal,
                expected == glBal ? 0 : 1,
                $"Operational {label} net cash movements vs GL {code}"));
        }

        // 10. Unallocated Payment Clearing vs Account 2110
        var activeNonPrepRecog = await _dbContext.PaymentAllocations
            .AsNoTracking()
            .Where(a => a.Status == PaymentAllocationStatus.Active && a.IsRevenueRecognized && !a.VehiclePrepaymentId.HasValue)
            .SumAsync(a => a.AllocatedAmount);
        var activePrepNet = await _dbContext.VehiclePrepayments
            .AsNoTracking()
            .SumAsync(vp => vp.OriginalAmount - vp.ReversedAmount);
        decimal clearingTransfers =
            allDriverLoans.SelectMany(l => l.Repayments)
                .Where(r => !r.IsReversed && r.PaymentDate <= cutoff && string.Equals(r.PaymentMethod, "Clearing", StringComparison.OrdinalIgnoreCase))
                .Sum(r => r.PrincipalPaid + r.InterestPaid)
            + allSavings
                .Where(s => string.Equals(s.PaymentMethod, "Clearing", StringComparison.OrdinalIgnoreCase) && s.MovementType == DriverSavingsMovementType.Contribution)
                .Sum(s => s.Amount);
        decimal expected2110 = allPayments.Sum(p => p.Amount - (paymentRevByPayId.TryGetValue(p.Id, out var rAmt) ? rAmt : 0m)) - activeNonPrepRecog - activePrepNet - clearingTransfers;
        decimal gl2110 = GetGlBalance(AccountingCodes.UnallocatedPaymentClearing);
        items.Add(new SubledgerReconciliationItemDto(
            "Unallocated Payment Clearing (Account 2110)", AccountingCodes.UnallocatedPaymentClearing,
            expected2110, gl2110, expected2110 - gl2110, expected2110 == gl2110,
            expected2110 == gl2110 ? 0 : 1,
            "Confirmed payments net of allocations, prepayments & reversals vs GL 2110"));

        // 11. Supplier Liabilities & Carry-Forward Unapplied Cash vs Account 2140
        var cutoffDateOnly = DateOnly.FromDateTime(cutoff);
        var openCfLines = await _dbContext.BankStatementLines
            .AsNoTracking()
            .Where(l => l.Direction == StatementLineDirection.Credit
                     && l.MatchStatus == StatementLineMatchStatus.CarryForward
                     && l.LinkedJournalEntryId.HasValue
                     && l.TransactionDate <= cutoffDateOnly)
            .Select(l => new { l.Id, l.AmountKes })
            .ToListAsync();

        decimal carryForward2140 = 0m;
        if (openCfLines.Count > 0)
        {
            var clearKeys = openCfLines.Select(l => $"STMT_CF_OPEN_CLR:{l.Id}").ToList();
            var clearedKeysAsOfCutoff = new HashSet<string>(
                await _dbContext.JournalEntries
                    .AsNoTracking()
                    .Where(j => j.IdempotencyKey != null
                             && clearKeys.Contains(j.IdempotencyKey)
                             && j.AccountingDate <= cutoff
                             && (j.Status == JournalEntryStatus.Posted || j.Status == JournalEntryStatus.Reversed))
                    .Select(j => j.IdempotencyKey!)
                    .ToListAsync(),
                StringComparer.OrdinalIgnoreCase);

            carryForward2140 = openCfLines
                .Where(l => !clearedKeysAsOfCutoff.Contains($"STMT_CF_OPEN_CLR:{l.Id}"))
                .Sum(l => l.AmountKes);
        }

        decimal expected2140 = allExpenses
            .Where(e => e.Status == ExpenseStatus.Active && AccountingCodes.IsUnpaidOrCreditMethod(e.PaymentMethod))
            .Sum(e => e.Amount - (suppRefundByExpId.TryGetValue(e.Id, out var sr) ? sr : 0m))
            + carryForward2140;
        decimal gl2140 = GetGlBalance(AccountingCodes.AccountsPayable);
        items.Add(new SubledgerReconciliationItemDto(
            "Supplier Liabilities & Unapplied Cash (Account 2140)", AccountingCodes.AccountsPayable,
            expected2140, gl2140, expected2140 - gl2140, expected2140 == gl2140,
            expected2140 == gl2140 ? 0 : 1,
            "Unpaid/credit active expenses + Carry-Forward unapplied cash vs GL 2140"));

        // 12. Refunds & Reversals GL Completeness, Duplicate, Orphan & Over-Reversal Check
        var revJournals = await _dbContext.JournalEntries
            .AsNoTracking()
            .Where(j => j.Status == JournalEntryStatus.Posted || j.Status == JournalEntryStatus.Reversed)
            .Select(j => new { j.Id, j.SourceType, j.SourceRecordId, j.IdempotencyKey, j.Status })
            .ToListAsync();

        var keySet = new HashSet<string>(revJournals.Where(j => j.IdempotencyKey != null).Select(j => j.IdempotencyKey!), StringComparer.OrdinalIgnoreCase);
        var revIssues = new List<string>();

        foreach (var sr in allReversals.Where(r => r.EntityType == ReversalEntityType.SupplierRefund))
        {
            if (!keySet.Contains($"SUPP_REFUND:{sr.Id}"))
                revIssues.Add($"Missing:SupplierRefund:{sr.Id}");
        }
        foreach (var pr in allReversals.Where(r => r.EntityType == ReversalEntityType.Payment))
        {
            if (keySet.Contains($"PAY_RCPT:{pr.EntityId}") && !keySet.Contains($"PAY_REV:{pr.Id}"))
                revIssues.Add($"Missing:PaymentReversal:{pr.Id}");
        }
        foreach (var pm in allPrepRefunds)
        {
            if (!keySet.Contains($"PREP_REFUND:{pm.VehiclePrepaymentId}:{pm.MovementSequence}"))
                revIssues.Add($"Missing:PrepaymentRefund:{pm.VehiclePrepaymentId}:{pm.MovementSequence}");
        }

        // Check for over-reversals in FinancialReversalRecords
        foreach (var grp in allReversals.GroupBy(r => new { r.EntityType, r.EntityId }))
        {
            decimal maxOrig = grp.Max(x => x.OriginalAmount);
            decimal sumRev = grp.Sum(x => x.ReversedAmount);
            if (sumRev > maxOrig)
                revIssues.Add($"OverReversal:{grp.Key.EntityType}:{grp.Key.EntityId}");
        }

        // Check for duplicate active Posted journals for the same refund/reversal source
        var dupRevJournals = revJournals
            .Where(j => j.Status == JournalEntryStatus.Posted
                     && (j.SourceType == AccountingSourceType.SupplierRefund
                      || j.SourceType == AccountingSourceType.PaymentReversal
                      || j.SourceType == AccountingSourceType.PrepaymentRefund))
            .GroupBy(j => new { j.SourceType, j.SourceRecordId })
            .Where(g => g.Count() > 1);
        foreach (var dup in dupRevJournals)
            revIssues.Add($"Duplicate:{dup.Key.SourceType}:{dup.Key.SourceRecordId}");

        // Check for orphaned refund/reversal GL journals without operational source
        var validSrIds = new HashSet<string>(allReversals.Where(r => r.EntityType == ReversalEntityType.SupplierRefund).Select(r => r.Id.ToString()));
        var validPayRevIds = new HashSet<string>(allReversals.Where(r => r.EntityType == ReversalEntityType.Payment).Select(r => r.Id.ToString()));
        var validPrepRefIds = new HashSet<string>(allPrepRefunds.Select(m => $"{m.VehiclePrepaymentId}:{m.MovementSequence}"));

        foreach (var j in revJournals.Where(x => x.Status == JournalEntryStatus.Posted))
        {
            if (j.SourceType == AccountingSourceType.SupplierRefund && !validSrIds.Contains(j.SourceRecordId))
                revIssues.Add($"Orphaned:SupplierRefund:{j.SourceRecordId}");
            else if (j.SourceType == AccountingSourceType.PaymentReversal && !validPayRevIds.Contains(j.SourceRecordId))
                revIssues.Add($"Orphaned:PaymentReversal:{j.SourceRecordId}");
            else if (j.SourceType == AccountingSourceType.PrepaymentRefund && !validPrepRefIds.Contains(j.SourceRecordId))
                revIssues.Add($"Orphaned:PrepaymentRefund:{j.SourceRecordId}");
        }

        int totalCheckedRevs = allReversals.Count(r => r.EntityType is ReversalEntityType.SupplierRefund or ReversalEntityType.Payment) + allPrepRefunds.Count;
        items.Add(new SubledgerReconciliationItemDto(
            "Refunds & Reversals Integrity", "GL-REV",
            totalCheckedRevs,
            Math.Max(0, totalCheckedRevs - revIssues.Count),
            revIssues.Count,
            revIssues.Count == 0,
            revIssues.Count,
            revIssues.Count == 0 ? "All refunds/reversals complete with no duplicates, orphans, or over-reversals." : $"Found {revIssues.Count} refund/reversal integrity issue(s).",
            0m,
            revIssues));

        return new SubledgerReconciliationReportDto(cutoff, items.All(i => i.IsReconciled), items);
    }

    public async Task<IReadOnlyList<AccountingPeriodDto>> GetAccountingPeriodsAsync()
    {
        var list = await _dbContext.AccountingPeriods
            .AsNoTracking()
            .OrderByDescending(p => p.StartDate)
            .ToListAsync();

        return [.. list.Select(p => new AccountingPeriodDto(
            p.Id, p.PeriodCode, p.Name, p.StartDate, p.EndDate,
            p.Status, p.IsAdjustmentPeriod, p.ClosedAt, p.ClosedBy,
            p.ReopenedAt, p.ReopenedBy, p.Notes))];
    }

    public async Task<Result<AccountingPeriodDto>> CreateAccountingPeriodAsync(CreateAccountingPeriodRequestDto request, string actor = "Owner")
    {
        if (string.IsNullOrWhiteSpace(request.PeriodCode) || string.IsNullOrWhiteSpace(request.Name))
            return Result<AccountingPeriodDto>.Failure("Period code and name are required.");

        if (request.EndDate.Date < request.StartDate.Date)
            return Result<AccountingPeriodDto>.Failure("Period end date cannot precede start date.");

        var code = request.PeriodCode.Trim();
        if (await _dbContext.AccountingPeriods.AnyAsync(p => p.PeriodCode == code))
            return Result<AccountingPeriodDto>.Failure($"Accounting period '{code}' already exists.");

        var start = request.StartDate.Date;
        var end = request.EndDate.Date;
        bool overlaps = await _dbContext.AccountingPeriods.AnyAsync(p =>
            p.IsAdjustmentPeriod == request.IsAdjustmentPeriod &&
            p.StartDate <= end &&
            p.EndDate >= start);
        if (overlaps)
            return Result<AccountingPeriodDto>.Failure($"Accounting period dates ({start:yyyy-MM-dd} to {end:yyyy-MM-dd}) overlap with an existing period.");

        var period = new AccountingPeriod
        {
            PeriodCode = code,
            Name = request.Name.Trim(),
            StartDate = request.StartDate.Date,
            EndDate = request.EndDate.Date,
            Status = AccountingPeriodStatus.Open,
            IsAdjustmentPeriod = request.IsAdjustmentPeriod,
            Notes = request.Notes?.Trim()
        };

        _dbContext.AccountingPeriods.Add(period);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync("AccountingPeriodCreated", "AccountingPeriod", period.Id.ToString(), null, period.PeriodCode, $"Created period {period.PeriodCode}");
        return Result<AccountingPeriodDto>.Success(MapPeriodToDto(period));
    }

    public Task<Result<AccountingPeriodDto>> CloseAccountingPeriodAsync(int periodId, string actor = "Owner")
        => CloseAccountingPeriodAsync(periodId, actor, enforceChecklist: false, allowOverride: false, overrideReason: null);

    public async Task<Result<AccountingPeriodDto>> CloseAccountingPeriodAsync(
        int periodId,
        string actor,
        bool enforceChecklist,
        bool allowOverride = false,
        string? overrideReason = null)
    {
        var period = await _dbContext.AccountingPeriods.FindAsync(periodId);
        if (period == null)
            return Result<AccountingPeriodDto>.Failure($"Accounting period ID {periodId} not found.");

        if (period.Status == AccountingPeriodStatus.Closed)
            return Result<AccountingPeriodDto>.Success(MapPeriodToDto(period));

        string? trimmedOverrideReason = string.IsNullOrWhiteSpace(overrideReason) ? null : overrideReason.Trim();
        bool usedOverride = false;

        if (enforceChecklist)
        {
            var checklist = await GetMonthEndChecklistAsync(periodId);
            if (!checklist.TrialBalanceBalanced)
            {
                return Result<AccountingPeriodDto>.Failure(
                    $"Cannot close period {period.PeriodCode}: Trial Balance is out of balance " +
                    $"(Debits KES {checklist.TrialBalanceTotalDebits:N2}, Credits KES {checklist.TrialBalanceTotalCredits:N2}).");
            }

            var blockers = new List<string>();
            if (checklist.PendingBankTransactionsCount > 0)
                blockers.Add($"{checklist.PendingBankTransactionsCount} pending Bank/M-Pesa transaction(s) (KES {checklist.PendingBankTransactionsAmount:N2})");
            if (checklist.UnallocatedPaymentsCount > 0)
                blockers.Add($"{checklist.UnallocatedPaymentsCount} unallocated confirmed payment inflow(s) (KES {checklist.UnallocatedPaymentsAmount:N2})");
            if (checklist.UnresolvedHolidayDecisionsCount > 0)
                blockers.Add($"{checklist.UnresolvedHolidayDecisionsCount} unresolved Public Holiday target decision(s)");
            if (checklist.OpenMaintenanceDowntimeCount > 0)
                blockers.Add($"{checklist.OpenMaintenanceDowntimeCount} open Maintenance / active Downtime grounding(s)");
            if (!checklist.DepreciationRunCompleted)
                blockers.Add("monthly depreciation has not been run for all active depreciable assets");
            if (!checklist.AllReconciled)
            {
                var mismatches = string.Join(", ", checklist.FailedReconciliations.Select(i => $"{i.SubledgerName} ({i.AccountCode}) diff={i.Difference:N2}"));
                blockers.Add($"subledger discrepancies remain ({mismatches})");
            }

            if (blockers.Count > 0)
            {
                if (!allowOverride)
                {
                    return Result<AccountingPeriodDto>.Failure(
                        $"Cannot close period {period.PeriodCode}: {string.Join("; ", blockers)}. " +
                        "Complete all checklist steps first or have an Owner close with a documented override reason.");
                }

                if (string.IsNullOrWhiteSpace(trimmedOverrideReason))
                {
                    return Result<AccountingPeriodDto>.Failure(
                        $"Cannot override close for period {period.PeriodCode}: a documented Owner override reason is required.");
                }

                usedOverride = true;
                var overrideNote = $"[Owner Override by {actor} at {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC] Reason: {trimmedOverrideReason} (Bypassed: {string.Join("; ", blockers)})";
                period.Notes = string.IsNullOrWhiteSpace(period.Notes)
                    ? overrideNote
                    : $"{period.Notes}\n{overrideNote}";
            }
        }
        else
        {
            var tb = await GetTrialBalanceAsync(period.EndDate);
            if (!tb.IsBalanced)
                return Result<AccountingPeriodDto>.Failure($"Cannot close period {period.PeriodCode}: Trial Balance is out of balance.");

            var recon = await ReconcileSubledgersAsync(period.EndDate);
            if (!recon.AllReconciled)
            {
                var mismatches = string.Join(", ", recon.Items.Where(i => !i.IsReconciled).Select(i => $"{i.SubledgerName} diff={i.Difference:N2}"));
                return Result<AccountingPeriodDto>.Failure($"Cannot close period {period.PeriodCode}: Subledger discrepancies remain ({mismatches}).");
            }
        }

        period.Status = AccountingPeriodStatus.Closed;
        period.ClosedAt = DateTime.UtcNow;
        period.ClosedBy = actor;
        period.UpdatedAt = DateTime.UtcNow;
        await _dbContext.SaveChangesAsync();

        var auditAction = usedOverride ? "AccountingPeriodClosedOverride" : "AccountingPeriodClosed";
        var auditSummary = usedOverride
            ? $"Closed accounting period {period.PeriodCode} by {actor} with Owner override: {trimmedOverrideReason}"
            : $"Closed accounting period {period.PeriodCode} by {actor}";
        await _auditService.LogAsync(auditAction, "AccountingPeriod", period.Id.ToString(), "Open", "Closed", auditSummary);
        return Result<AccountingPeriodDto>.Success(MapPeriodToDto(period));
    }

    public async Task<Result<AccountingPeriodDto>> ReopenAccountingPeriodAsync(int periodId, string reason, string actor = "Owner")
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result<AccountingPeriodDto>.Failure("Reopening a closed accounting period requires a reason.");

        var period = await _dbContext.AccountingPeriods.FindAsync(periodId);
        if (period == null)
            return Result<AccountingPeriodDto>.Failure($"Accounting period ID {periodId} not found.");

        period.Status = AccountingPeriodStatus.Open;
        period.ReopenedAt = DateTime.UtcNow;
        period.ReopenedBy = actor;
        period.Notes = reason.Trim();
        period.UpdatedAt = DateTime.UtcNow;
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync("AccountingPeriodReopened", "AccountingPeriod", period.Id.ToString(), "Closed", "Open", $"Reopened period {period.PeriodCode}: {reason}");
        return Result<AccountingPeriodDto>.Success(MapPeriodToDto(period));
    }

    public async Task<int> AutoLockEligiblePeriodsAsync(
        int autoLockAfterDays,
        DateTime? asOfBusinessDateEat = null,
        string actor = "System")
    {
        if (autoLockAfterDays <= 0)
            return 0;

        var todayEat = (asOfBusinessDateEat ?? BusinessTime.GetCurrentBusinessDateEat()).Date;
        var candidates = await _dbContext.AccountingPeriods
            .AsNoTracking()
            .Where(p => p.Status == AccountingPeriodStatus.Open && !p.IsAdjustmentPeriod)
            .OrderBy(p => p.EndDate)
            .ToListAsync();

        int lockedCount = 0;
        foreach (var candidate in candidates)
        {
            if (candidate.EndDate.Date.AddDays(autoLockAfterDays) > todayEat)
                continue;

            var closeRes = await CloseAccountingPeriodAsync(
                candidate.Id,
                actor,
                enforceChecklist: true,
                allowOverride: false,
                overrideReason: null);

            if (closeRes.IsSuccess)
            {
                lockedCount++;
                await _auditService.LogAsync(
                    action: "AccountingPeriodAutoLocked",
                    entity: "AccountingPeriod",
                    entityId: candidate.Id.ToString(),
                    oldValue: "Open",
                    newValue: $"Closed (AutoLockAfterDays={autoLockAfterDays})",
                    description: $"Automatically locked open period {candidate.PeriodCode} ended {candidate.EndDate:yyyy-MM-dd} after {autoLockAfterDays}-day grace window.",
                    performedBy: actor);
            }
        }

        return lockedCount;
    }

    public async Task<HistoricalInitializationPreviewDto> GetHistoricalInitializationPreviewAsync()
    {
        await EnsureSystemAccountsSeededAsync();
        var existingKeys = new HashSet<string>(
            await _dbContext.JournalEntries.AsNoTracking().Where(j => j.IdempotencyKey != null).Select(j => j.IdempotencyKey!).ToListAsync(),
            StringComparer.OrdinalIgnoreCase);

        var payments = await _dbContext.Payments.AsNoTracking().Select(p => new { p.Id, p.Amount }).ToListAsync();
        var allocs = await _dbContext.PaymentAllocations.AsNoTracking()
            .Where(a => a.IsRevenueRecognized && !a.VehiclePrepaymentId.HasValue && a.Status == PaymentAllocationStatus.Active)
            .Select(a => new { a.Id, a.AllocatedAmount }).ToListAsync();
        var preps = await _dbContext.VehiclePrepayments.AsNoTracking().Select(vp => new { vp.Id, vp.OriginalAmount }).ToListAsync();
        var expenses = await _dbContext.Expenses.AsNoTracking().Select(e => new { e.Id, e.Amount }).ToListAsync();
        var reversals = await _dbContext.FinancialReversalRecords.AsNoTracking()
            .Where(r => r.Status == FinancialReversalStatus.Completed && (r.EntityType == ReversalEntityType.SupplierRefund || r.EntityType == ReversalEntityType.Payment))
            .Select(r => new { r.Id, r.EntityType, r.ReversedAmount }).ToListAsync();

        var unpPayList = payments.Where(p => !existingKeys.Contains($"PAY_RCPT:{p.Id}")).ToList();
        var unpAllocList = allocs.Where(a => !existingKeys.Contains($"ALLOC_REV:{a.Id}")).ToList();
        var unpPrepList = preps.Where(vp => !existingKeys.Contains($"PREP_CREATE:{vp.Id}")).ToList();
        var unpExpList = expenses.Where(e => !existingKeys.Contains($"EXPENSE:{e.Id}")).ToList();
        var unpRevList = reversals.Where(r =>
            (r.EntityType == ReversalEntityType.SupplierRefund && !existingKeys.Contains($"SUPP_REFUND:{r.Id}")) ||
            (r.EntityType == ReversalEntityType.Payment && !existingKeys.Contains($"PAY_REV:{r.Id}"))).ToList();

        int unpostedPayments = unpPayList.Count;
        int unpostedAllocs = unpAllocList.Count;
        int unpostedPreps = unpPrepList.Count;
        int unpostedExpenses = unpExpList.Count;
        int unpostedReversals = unpRevList.Count;

        int alreadyPosted = (payments.Count - unpostedPayments)
            + (allocs.Count - unpostedAllocs)
            + (preps.Count - unpostedPreps)
            + (expenses.Count - unpostedExpenses)
            + (reversals.Count - unpostedReversals);

        var categories = new List<HistoricalPreviewCategoryDto>
        {
            new("Vehicle Payment Receipts", unpostedPayments, payments.Count - unpostedPayments, unpostedPayments, unpPayList.Sum(x => x.Amount)),
            new("Remittance Revenue Allocations", unpostedAllocs, allocs.Count - unpostedAllocs, unpostedAllocs, unpAllocList.Sum(x => x.AllocatedAmount)),
            new("Vehicle Prepayments", unpostedPreps, preps.Count - unpostedPreps, unpostedPreps, unpPrepList.Sum(x => x.OriginalAmount)),
            new("Operating Expenses", unpostedExpenses, expenses.Count - unpostedExpenses, unpostedExpenses, unpExpList.Sum(x => x.Amount)),
            new("Refunds & Payment Reversals", unpostedReversals, reversals.Count - unpostedReversals, unpostedReversals, unpRevList.Sum(x => x.ReversedAmount))
        };

        return new HistoricalInitializationPreviewDto(
            unpostedPayments, unpostedAllocs, unpostedPreps, unpostedExpenses, unpostedReversals,
            alreadyPosted,
            (unpostedPayments + unpostedAllocs + unpostedPreps + unpostedExpenses + unpostedReversals) > 0,
            categories.Sum(c => c.TotalAmount),
            categories);
    }

    public async Task<MonthEndStatusDto> GetMonthEndStatusAsync(DateTime? asOfDate = null)
    {
        var businessTodayEat = (asOfDate ?? BusinessTime.GetCurrentBusinessDateEat()).Date;
        var eligiblePreps = await _dbContext.PaymentAllocations
            .AsNoTracking()
            .Where(a => a.Status == PaymentAllocationStatus.Active
                     && a.VehiclePrepaymentId.HasValue
                     && !a.IsRevenueRecognized
                     && a.DailyRemittance.RemittanceDate <= businessTodayEat)
            .Select(a => a.AllocatedAmount)
            .ToListAsync();

        var recon = await ReconcileSubledgersAsync(businessTodayEat);
        var tb = await GetTrialBalanceAsync(businessTodayEat);
        int failedRecon = recon.Items.Count(i => !i.IsReconciled);

        return new MonthEndStatusDto(
            businessTodayEat,
            eligiblePreps.Count,
            eligiblePreps.Sum(),
            recon.AllReconciled,
            failedRecon,
            tb.IsBalanced,
            tb.TotalDebits,
            tb.TotalCredits,
            recon.AllReconciled && tb.IsBalanced);
    }

    public async Task<MonthEndChecklistDto> GetMonthEndChecklistAsync(int? periodId = null)
    {
        AccountingPeriod? period;
        if (periodId.HasValue)
        {
            period = await _dbContext.AccountingPeriods
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == periodId.Value);

            if (period == null)
            {
                var eatNow = BusinessTime.GetCurrentBusinessDateEat().Date;
                return new MonthEndChecklistDto(
                    null,
                    string.Empty,
                    $"Period #{periodId.Value} Not Found",
                    eatNow,
                    eatNow,
                    null,
                    0, 0m,
                    false, false, 0, 0, 0m,
                    false, 0m, 0m,
                    false, 0, [],
                    false, false,
                    []);
            }
        }
        else
        {
            period = await _dbContext.AccountingPeriods
                .AsNoTracking()
                .Where(p => p.Status == AccountingPeriodStatus.Open && !p.IsAdjustmentPeriod)
                .OrderBy(p => p.StartDate)
                .FirstOrDefaultAsync();

            period ??= await _dbContext.AccountingPeriods
                .AsNoTracking()
                .Where(p => p.Status == AccountingPeriodStatus.Open)
                .OrderBy(p => p.StartDate)
                .FirstOrDefaultAsync();

            period ??= await _dbContext.AccountingPeriods
                .AsNoTracking()
                .OrderByDescending(p => p.EndDate)
                .FirstOrDefaultAsync();
        }

        var fallbackDate = BusinessTime.GetCurrentBusinessDateEat().Date;
        DateTime start = period?.StartDate.Date ?? new DateTime(fallbackDate.Year, fallbackDate.Month, 1);
        DateTime end = period?.EndDate.Date ?? start.AddMonths(1).AddDays(-1);
        string periodCode = period?.PeriodCode ?? $"{start:yyyy-MM}";
        string periodName = period?.Name ?? $"{start:MMMM yyyy}";
        string periodMonth = $"{end:yyyy-MM}";

        // Step 1: Pending Bank & M-Pesa Deposits in [start .. end]
        var periodExclusiveEnd = end.AddDays(1);
        var pendingBankTxs = await _dbContext.BankTransactions
            .AsNoTracking()
            .Where(b => b.TransactionDate >= start
                     && b.TransactionDate < periodExclusiveEnd
                     && (b.Status == BankTransactionStatus.Imported
                         || b.Status == BankTransactionStatus.MatchedPendingConfirmation
                         || b.Status == BankTransactionStatus.NeedsReview
                         || b.Status == BankTransactionStatus.Unmatched))
            .OrderBy(b => b.TransactionDate)
            .Select(b => new
            {
                b.TransactionDate,
                b.SourceChannel,
                b.ExternalTransactionReference,
                b.DepositorName,
                b.Amount,
                b.Status
            })
            .ToListAsync();

        int pendingBankCount = pendingBankTxs.Count;
        decimal pendingBankAmount = pendingBankTxs.Sum(x => x.Amount);

        var periodPayments = await _dbContext.Payments
            .AsNoTracking()
            .Where(p => p.PaymentDate >= start && p.PaymentDate < periodExclusiveEnd && p.Status == PaymentStatus.Confirmed)
            .Select(p => new
            {
                p.Id,
                p.Amount,
                p.PaymentDate,
                Allocated = p.Allocations.Where(a => a.Status == PaymentAllocationStatus.Active).Sum(a => a.AllocatedAmount)
            })
            .ToListAsync();

        int unallocatedPaymentsCount = 0;
        decimal unallocatedPaymentsAmount = 0m;
        if (periodPayments.Count > 0)
        {
            var payIds = periodPayments.Select(p => p.Id).ToList();
            var prepByPayment = await _dbContext.VehiclePrepayments
                .AsNoTracking()
                .Where(vp => vp.SourcePaymentId.HasValue
                          && payIds.Contains(vp.SourcePaymentId.Value)
                          && vp.Status != PrepaymentStatus.Reversed)
                .GroupBy(vp => vp.SourcePaymentId!.Value)
                .Select(g => new { PaymentId = g.Key, Amount = g.Sum(x => x.OriginalAmount) })
                .ToDictionaryAsync(x => x.PaymentId, x => x.Amount);

            foreach (var p in periodPayments)
            {
                decimal prepAmt = prepByPayment.TryGetValue(p.Id, out var pa) ? pa : 0m;
                decimal remUnalloc = p.Amount - p.Allocated - prepAmt;
                if (remUnalloc > 0.01m)
                {
                    unallocatedPaymentsCount++;
                    unallocatedPaymentsAmount += remUnalloc;
                }
            }
        }

        bool step1Passed = pendingBankCount == 0 && unallocatedPaymentsCount == 0;
        var step1Details = pendingBankTxs
            .Take(5)
            .Select(x => $"{x.TransactionDate:yyyy-MM-dd} • {x.SourceChannel} • {x.ExternalTransactionReference} ({x.DepositorName}): KES {x.Amount:N2} [{x.Status}]")
            .ToList();
        if (pendingBankCount > 5)
            step1Details.Add($"...and {pendingBankCount - 5} more pending transaction(s).");
        if (unallocatedPaymentsCount > 0)
            step1Details.Add($"{unallocatedPaymentsCount} confirmed payment(s) retain KES {unallocatedPaymentsAmount:N2} in Unallocated Payment Clearing (2110).");

        // Step 2: Monthly Depreciation Run for periodMonth (yyyy-MM)
        var activeAssets = await _dbContext.FixedAssets
            .AsNoTracking()
            .Where(a => a.Status == FixedAssetStatus.Active
                     && a.UsefulLifeMonths > 0
                     && a.AcquisitionDate <= end)
            .Select(a => new
            {
                a.Id,
                a.AssetCode,
                a.Name,
                Remaining = (a.AcquisitionCost - a.SalvageValue) - a.AccumulatedDepreciation
            })
            .ToListAsync();

        string deprSuffix = $":{periodMonth}";
        var postedDeprEntries = await _dbContext.JournalEntries
            .AsNoTracking()
            .Where(j => j.Status == JournalEntryStatus.Posted
                     && j.SourceType == AccountingSourceType.Depreciation
                     && j.IdempotencyKey != null
                     && j.IdempotencyKey.EndsWith(deprSuffix))
            .Select(j => new
            {
                j.IdempotencyKey,
                Amount = j.Lines.Where(l => l.DebitAmount > 0m).Sum(l => l.DebitAmount)
            })
            .ToListAsync();

        var postedAssetKeys = postedDeprEntries
            .Where(x => !string.IsNullOrEmpty(x.IdempotencyKey))
            .Select(x => x.IdempotencyKey!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var unrunAssets = activeAssets
            .Where(a => a.Remaining > 0m && !postedAssetKeys.Contains($"DEPR:{a.Id}:{periodMonth}"))
            .ToList();

        int eligibleAssetCount = activeAssets.Count(a => a.Remaining > 0m || postedAssetKeys.Contains($"DEPR:{a.Id}:{periodMonth}"));
        bool hasDepreciableAssets = eligibleAssetCount > 0 || postedDeprEntries.Count > 0;
        bool depreciationRunCompleted = unrunAssets.Count == 0;
        decimal postedDeprAmount = postedDeprEntries.Sum(x => x.Amount);

        var step2Details = unrunAssets
            .Take(5)
            .Select(a => $"{a.AssetCode} ({a.Name}): Remaining depreciable KES {a.Remaining:N2}")
            .ToList();
        if (unrunAssets.Count > 5)
            step2Details.Add($"...and {unrunAssets.Count - 5} more asset(s) awaiting depreciation.");

        // Step 3: Subledger-to-GL Reconciliation & Balanced Trial Balance
        var recon = await ReconcileSubledgersAsync(end);
        var tb = await GetTrialBalanceAsync(end);
        var failedReconItems = recon.Items.Where(i => !i.IsReconciled).ToList();
        bool step3Passed = recon.AllReconciled && tb.IsBalanced;

        var step3Details = new List<string>();
        if (!tb.IsBalanced)
        {
            step3Details.Add($"Trial Balance out of balance: Debits KES {tb.TotalDebits:N2} vs Credits KES {tb.TotalCredits:N2} (Period cannot close until balanced).");
        }
        foreach (var item in failedReconItems)
        {
            step3Details.Add($"{item.SubledgerName} ({item.AccountCode}): Subledger KES {item.ExpectedSubledgerBalance:N2} vs GL KES {item.GeneralLedgerBalance:N2} (Diff KES {item.Difference:N2})");
        }

        // Step 5 Checks: Unresolved Public Holidays & Open Maintenance / Active Downtime inside [start .. end]
        var startOnly = DateOnly.FromDateTime(start);
        var endOnly = DateOnly.FromDateTime(end);
        int pendingHolidayDecCount = await _dbContext.PublicHolidayOccurrenceDecisions
            .AsNoTracking()
            .CountAsync(d => d.DecisionStatus == HolidayDecisionStatus.Pending
                          && d.HolidayDate >= startOnly
                          && d.HolidayDate <= endOnly);
        int pendingHolidayRemCount = await _dbContext.DailyRemittances
            .AsNoTracking()
            .CountAsync(r => r.RemittanceDate >= start
                          && r.RemittanceDate < periodExclusiveEnd
                          && (r.IsHolidayDecisionPending || r.Status == DailyRemittanceStatus.PendingHolidayDecision));
        int unresolvedHolidayDecisionsCount = Math.Max(pendingHolidayDecCount, pendingHolidayRemCount > 0 ? 1 : 0);

        int openMaintCount = await _dbContext.MaintenanceRecords
            .AsNoTracking()
            .CountAsync(m => (m.Status == MaintenanceStatus.Scheduled || m.Status == MaintenanceStatus.InProgress)
                          && m.ServiceDate >= start
                          && m.ServiceDate < periodExclusiveEnd);
        int activeDowntimeCount = await _dbContext.VehicleDowntimes
            .AsNoTracking()
            .CountAsync(d => d.Status == "Active"
                          && d.MaintenanceRecordId == null
                          && d.StartDate < periodExclusiveEnd
                          && (d.EndDate == null || d.EndDate >= start));
        int openMaintenanceDowntimeCount = openMaintCount + activeDowntimeCount;
        bool step5Passed = unresolvedHolidayDecisionsCount == 0 && openMaintenanceDowntimeCount == 0;

        var step5Details = new List<string>();
        if (unresolvedHolidayDecisionsCount > 0)
            step5Details.Add($"{unresolvedHolidayDecisionsCount} unresolved public holiday decision(s) ({pendingHolidayRemCount} pending vehicle shift(s)) inside period.");
        if (openMaintCount > 0)
            step5Details.Add($"{openMaintCount} open Scheduled/InProgress maintenance record(s) inside period.");
        if (activeDowntimeCount > 0)
            step5Details.Add($"{activeDowntimeCount} active unresolved vehicle downtime grounding(s) overlapping period.");

        // Step 4: Lock & Close Period
        bool isClosed = period?.Status == AccountingPeriodStatus.Closed;
        bool canCloseSafely = period != null && !isClosed && step1Passed && depreciationRunCompleted && step3Passed && step5Passed;
        bool canOwnerOverride = period != null && !isClosed && !canCloseSafely && tb.IsBalanced;

        var steps = new List<MonthEndChecklistStepDto>
        {
            new(
                StepKey: "bank-deposits",
                StepNumber: 1,
                Title: "Pending Bank & M-Pesa Deposits",
                Description: "Verify zero unreviewed bank/M-Pesa transactions or unallocated inflows remain within the period dates.",
                Status: step1Passed ? "pass" : "warning",
                Passed: step1Passed,
                BlocksClose: !step1Passed,
                SummaryMetric: step1Passed
                    ? "0 pending transactions"
                    : pendingBankCount > 0 && unallocatedPaymentsCount > 0
                        ? $"{pendingBankCount} pending (KES {pendingBankAmount:N2}) • {unallocatedPaymentsCount} unallocated (KES {unallocatedPaymentsAmount:N2})"
                        : pendingBankCount > 0
                            ? $"{pendingBankCount} pending (KES {pendingBankAmount:N2})"
                            : $"{unallocatedPaymentsCount} unallocated inflow(s) (KES {unallocatedPaymentsAmount:N2})",
                ActionLabel: step1Passed ? null : "Go to Bank Reconciliation",
                ActionKey: step1Passed ? null : "open-bank-recon",
                Details: step1Details
            ),
            new(
                StepKey: "depreciation",
                StepNumber: 2,
                Title: "Monthly Depreciation Run",
                Description: $"Confirm straight-line depreciation (5210 / 1590) has been posted for {periodMonth}.",
                Status: depreciationRunCompleted ? "pass" : "action_required",
                Passed: depreciationRunCompleted,
                BlocksClose: !depreciationRunCompleted,
                SummaryMetric: !hasDepreciableAssets
                    ? "No active depreciable assets"
                    : depreciationRunCompleted
                        ? $"{postedDeprEntries.Count} entry(ies) posted (KES {postedDeprAmount:N2})"
                        : $"{unrunAssets.Count} asset(s) pending {periodMonth} run",
                ActionLabel: depreciationRunCompleted ? null : $"Run Depreciation ({periodMonth})",
                ActionKey: depreciationRunCompleted ? null : "run-depreciation",
                Details: step2Details
            ),
            new(
                StepKey: "reconciliation",
                StepNumber: 3,
                Title: "Subledger-to-GL Reconciliation",
                Description: "Verify 0.00 variance across control accounts (2110, 2120, 2130, 1130, 2210, 1510) and balanced journals.",
                Status: step3Passed ? "pass" : "warning",
                Passed: step3Passed,
                BlocksClose: !step3Passed,
                SummaryMetric: step3Passed
                    ? $"All {recon.Items.Count} subledgers reconciled • TB Balanced (KES {tb.TotalDebits:N2})"
                    : $"{failedReconItems.Count} mismatch(es) • TB {(tb.IsBalanced ? "Balanced" : "UNBALANCED")}",
                ActionLabel: step3Passed ? null : "Inspect Subledger Reconciliations",
                ActionKey: step3Passed ? null : "open-reconciliation",
                Details: step3Details
            ),
            new(
                StepKey: "lock-period",
                StepNumber: 4,
                Title: "Lock & Close Period",
                Description: "Lock the accounting period to block backdated postings once checks pass (or Owner override with reason).",
                Status: isClosed ? "pass" : (canCloseSafely ? "action_required" : "warning"),
                Passed: isClosed,
                BlocksClose: false,
                SummaryMetric: period == null
                    ? "No accounting period record found"
                    : isClosed
                        ? $"Closed by {period.ClosedBy ?? "Owner"}"
                        : canCloseSafely
                            ? $"Ready to close {periodCode}"
                            : tb.IsBalanced
                                ? "Prerequisites incomplete (Owner override allowed with reason)"
                                : "Blocked: Trial Balance unbalanced",
                ActionLabel: period == null || isClosed
                    ? null
                    : canCloseSafely
                        ? $"Close Period {periodCode}"
                        : canOwnerOverride
                            ? $"Owner Override Close ({periodCode})"
                            : null,
                ActionKey: period == null || isClosed
                    ? null
                    : canCloseSafely
                        ? "close-period"
                        : canOwnerOverride
                            ? "override-close-period"
                            : null,
                Details: isClosed && !string.IsNullOrWhiteSpace(period?.Notes) ? [period!.Notes!] : []
            ),
            new(
                StepKey: "operational-locks",
                StepNumber: 5,
                Title: "Holidays, Maintenance & Downtime",
                Description: "Confirm zero unresolved public holiday target decisions and zero open maintenance or active downtime items in the period.",
                Status: step5Passed ? "pass" : "warning",
                Passed: step5Passed,
                BlocksClose: !step5Passed,
                SummaryMetric: step5Passed
                    ? "0 unresolved holidays • 0 open maintenance/downtime"
                    : $"{unresolvedHolidayDecisionsCount} holiday(s) • {openMaintenanceDowntimeCount} open maintenance/downtime",
                ActionLabel: step5Passed ? null : "Review Holidays & Maintenance",
                ActionKey: step5Passed ? null : "open-operational-locks",
                Details: step5Details
            )
        };

        return new MonthEndChecklistDto(
            period?.Id,
            periodCode,
            periodName,
            start,
            end,
            period?.Status,
            pendingBankCount,
            pendingBankAmount,
            hasDepreciableAssets,
            depreciationRunCompleted,
            eligibleAssetCount,
            postedDeprEntries.Count,
            postedDeprAmount,
            tb.IsBalanced,
            tb.TotalDebits,
            tb.TotalCredits,
            recon.AllReconciled,
            failedReconItems.Count,
            failedReconItems,
            canCloseSafely,
            canOwnerOverride,
            steps,
            unallocatedPaymentsCount,
            unallocatedPaymentsAmount,
            unresolvedHolidayDecisionsCount,
            openMaintenanceDowntimeCount);
    }

    public async Task<Result<AccountingExportFileDto>> ExportReportAsync(
        string reportType,
        string format,
        DateTime? fromDate = null,
        DateTime? toDate = null,
        DateTime? asOfDate = null,
        string? accountCode = null,
        int? vehicleId = null)
    {
        var type = (reportType ?? string.Empty).Trim().ToLowerInvariant();
        var fmt = (format ?? "csv").Trim().ToLowerInvariant();
        var start = (fromDate ?? new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1)).Date;
        var end = (toDate ?? asOfDate ?? BusinessTime.GetCurrentBusinessDateEat()).Date;

        var rows = new List<string[]>();
        string title;
        string[] headers;

        switch (type)
        {
            case "trial-balance":
                var tb = await GetTrialBalanceAsync(end, vehicleId);
                title = $"Trial Balance as of {tb.AsOfDate:yyyy-MM-dd}";
                headers = ["Code", "Account", "Category", "Debit (KES)", "Credit (KES)"];
                rows.AddRange(tb.Rows.Select(r => new[] { r.AccountCode, r.AccountName, r.Category.ToString(), r.DebitBalance.ToString("0.00"), r.CreditBalance.ToString("0.00") }));
                rows.Add(["TOTAL", string.Empty, tb.IsBalanced ? "Balanced" : "Unbalanced", tb.TotalDebits.ToString("0.00"), tb.TotalCredits.ToString("0.00")]);
                break;

            case "income-statement":
                var pl = await GetIncomeStatementAsync(start, end, vehicleId);
                title = $"Income Statement ({pl.FromDate:yyyy-MM-dd} to {pl.ToDate:yyyy-MM-dd})";
                headers = ["Section", "Code", "Account", "Amount (KES)"];
                rows.AddRange(pl.RevenueLines.Select(l => new[] { "Revenue", l.AccountCode, l.AccountName, l.Amount.ToString("0.00") }));
                rows.Add(["Total Revenue", string.Empty, string.Empty, pl.TotalRevenue.ToString("0.00")]);
                rows.AddRange(pl.ExpenseLines.Select(l => new[] { "Expense", l.AccountCode, l.AccountName, l.Amount.ToString("0.00") }));
                rows.Add(["Total Expenses", string.Empty, string.Empty, pl.TotalExpenses.ToString("0.00")]);
                rows.Add(["Net Profit / Loss", string.Empty, string.Empty, pl.NetProfitLoss.ToString("0.00")]);
                break;

            case "balance-sheet":
                var bs = await GetBalanceSheetAsync(end);
                title = $"Balance Sheet as of {bs.AsOfDate:yyyy-MM-dd}";
                headers = ["Section", "Code", "Account", "Balance (KES)"];
                rows.AddRange(bs.AssetLines.Select(l => new[] { "Asset", l.AccountCode, l.AccountName, l.Amount.ToString("0.00") }));
                rows.Add(["Total Assets", string.Empty, string.Empty, bs.TotalAssets.ToString("0.00")]);
                rows.AddRange(bs.LiabilityLines.Select(l => new[] { "Liability", l.AccountCode, l.AccountName, l.Amount.ToString("0.00") }));
                rows.Add(["Total Liabilities", string.Empty, string.Empty, bs.TotalLiabilities.ToString("0.00")]);
                rows.AddRange(bs.EquityLines.Select(l => new[] { "Equity", l.AccountCode, l.AccountName, l.Amount.ToString("0.00") }));
                rows.Add(["Total Liabilities + Equity", string.Empty, bs.IsBalanced ? "Balanced" : "Unbalanced", (bs.TotalLiabilities + bs.TotalEquity).ToString("0.00")]);
                break;

            case "cash-flow":
                var cf = await GetCashFlowStatementAsync(start, end);
                title = $"Cash Flow Statement ({cf.FromDate:yyyy-MM-dd} to {cf.ToDate:yyyy-MM-dd})";
                headers = ["Cash Flow Category", "Amount (KES)"];
                rows.Add(["Operating Cash Inflows", cf.OperatingCashInflows.ToString("0.00")]);
                rows.Add(["Operating Cash Outflows", (-cf.OperatingCashOutflows).ToString("0.00")]);
                rows.Add(["Net Operating Cash Flow", cf.NetOperatingCashFlow.ToString("0.00")]);
                rows.Add(["Net Investing Cash Flow", cf.NetInvestingCashFlow.ToString("0.00")]);
                rows.Add(["Net Financing Cash Flow", cf.NetFinancingCashFlow.ToString("0.00")]);
                rows.Add(["Opening Cash Balance", cf.OpeningCashBalance.ToString("0.00")]);
                rows.Add(["Net Cash Change", cf.NetCashChange.ToString("0.00")]);
                rows.Add(["Closing Cash Balance", cf.ClosingCashBalance.ToString("0.00")]);
                rows.Add(["GL Cash & Bank Change", cf.GlCashAndBankChange.ToString("0.00")]);
                break;

            case "general-ledger":
                if (string.IsNullOrWhiteSpace(accountCode))
                    return Result<AccountingExportFileDto>.Failure("Account code is required for General Ledger export.");
                var glRes = await GetGeneralLedgerAsync(accountCode, start, end, vehicleId);
                if (!glRes.IsSuccess) return Result<AccountingExportFileDto>.Failure(glRes.ErrorMessage ?? "GL export failed.");
                var gl = glRes.Value!;
                title = $"General Ledger {gl.AccountCode} - {gl.AccountName} ({start:yyyy-MM-dd} to {end:yyyy-MM-dd})";
                headers = ["Date", "Journal Ref", "Source", "Description", "Debit (KES)", "Credit (KES)", "Running Balance (KES)"];
                rows.Add([start.ToString("yyyy-MM-dd"), "OPENING", string.Empty, "Opening Balance", "0.00", "0.00", gl.OpeningBalance.ToString("0.00")]);
                rows.AddRange(gl.Transactions.Select(t => new[] { t.AccountingDate.ToString("yyyy-MM-dd"), t.JournalReference, t.SourceType.ToString(), t.Description, t.DebitAmount.ToString("0.00"), t.CreditAmount.ToString("0.00"), t.RunningBalance.ToString("0.00") }));
                rows.Add([end.ToString("yyyy-MM-dd"), "CLOSING", string.Empty, "Closing Balance", gl.TotalDebits.ToString("0.00"), gl.TotalCredits.ToString("0.00"), gl.ClosingBalance.ToString("0.00")]);
                break;

            default:
                return Result<AccountingExportFileDto>.Failure($"Unsupported accounting report type '{reportType}'.");
        }

        string safeSlug = type.Replace("-", "_");
        if (fmt == "xlsx" || fmt == "excel")
        {
            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add("Report");
            ws.Cell(1, 1).Value = title;
            ws.Cell(1, 1).Style.Font.Bold = true;
            ws.Cell(2, 1).Value = $"Generated (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} | Currency: KES";
            for (int c = 0; c < headers.Length; c++)
            {
                ws.Cell(4, c + 1).Value = headers[c];
                ws.Cell(4, c + 1).Style.Font.Bold = true;
            }
            for (int r = 0; r < rows.Count; r++)
            {
                for (int c = 0; c < headers.Length; c++)
                {
                    ws.Cell(5 + r, c + 1).Value = rows[r][c];
                }
            }
            ws.Columns().AdjustToContents();
            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return Result<AccountingExportFileDto>.Success(new AccountingExportFileDto(
                ms.ToArray(),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"fleetledger_{safeSlug}_{end:yyyyMMdd}.xlsx"));
        }
        else
        {
            var sb = new StringBuilder();
            sb.AppendLine($"\"{title.Replace("\"", "\"\"")}\"");
            sb.AppendLine($"\"Generated (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} | Currency: KES\"");
            sb.AppendLine(string.Join(",", headers.Select(h => $"\"{h.Replace("\"", "\"\"")}\"")));
            foreach (var row in rows)
                sb.AppendLine(string.Join(",", row.Select(v => $"\"{(v ?? string.Empty).Replace("\"", "\"\"")}\"")));
            return Result<AccountingExportFileDto>.Success(new AccountingExportFileDto(
                Encoding.UTF8.GetBytes(sb.ToString()),
                "text/csv; charset=utf-8",
                $"fleetledger_{safeSlug}_{end:yyyyMMdd}.csv"));
        }
    }

    public async Task<Result<HistoricalInitializationResultDto>> InitializeHistoricalAccountingAsync(
        HistoricalInitializationRequestDto request,
        string actor = "Owner")
    {
        await EnsureSystemAccountsSeededAsync();

        if (request.ApprovedOpeningBalances != null && request.ApprovedOpeningBalances.Count > 0)
        {
            decimal obDebits = request.ApprovedOpeningBalances.Sum(l => l.DebitAmount);
            decimal obCredits = request.ApprovedOpeningBalances.Sum(l => l.CreditAmount);
            if (obDebits <= 0m || obDebits != obCredits)
            {
                return Result<HistoricalInitializationResultDto>.Failure(
                    $"Approved opening balances do not balance: Debits (KES {obDebits:N2}) != Credits (KES {obCredits:N2}). Arbitrary balancing entries are prohibited.");
            }
        }

        var isRelational = _dbContext.Database.IsRelational();
        var manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = manageTx ? await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted) : null;

        try
        {
            var existingKeys = new HashSet<string>(
                await _dbContext.JournalEntries.AsNoTracking().Where(j => j.IdempotencyKey != null).Select(j => j.IdempotencyKey!).ToListAsync(),
                StringComparer.OrdinalIgnoreCase);

            int alreadyPostedCount = 0;
            int newlyPostedCount = 0;
            int? openingBalanceJournalId = null;

            if (request.ApprovedOpeningBalances != null && request.ApprovedOpeningBalances.Count > 0)
            {
                string obKey = $"HIST_OPENING:{request.OpeningBalanceDate:yyyyMMdd}";
                if (existingKeys.Contains(obKey))
                {
                    alreadyPostedCount++;
                    var existingOb = await _dbContext.JournalEntries.AsNoTracking().FirstOrDefaultAsync(j => j.IdempotencyKey == obKey);
                    openingBalanceJournalId = existingOb?.Id;
                }
                else
                {
                    var obRes = await PostJournalAsync(new PostJournalRequestDto(
                        AccountingDate: request.OpeningBalanceDate.Date,
                        Description: $"Approved Historical Opening Balances ({request.SourceReference ?? "Owner Approved"})",
                        SourceType: AccountingSourceType.Manual,
                        SourceRecordId: request.SourceReference ?? $"OPENING-{request.OpeningBalanceDate:yyyyMMdd}",
                        Lines: [.. request.ApprovedOpeningBalances.Select(l => new JournalLineInputDto(
                            l.AccountCode, l.DebitAmount, l.CreditAmount, l.Description ?? "Opening balance", l.VehicleId))],
                        IdempotencyKey: obKey,
                        AllowAdjustmentPeriod: request.AllowAdjustmentPeriod), actor);

                    if (!obRes.IsSuccess)
                    {
                        if (tx != null) await tx.RollbackAsync();
                        return Result<HistoricalInitializationResultDto>.Failure(obRes.ErrorMessage ?? "Opening balance posting failed.");
                    }

                    openingBalanceJournalId = obRes.Value!.Id;
                    newlyPostedCount++;
                    existingKeys.Add(obKey);
                }
            }

            if (request.IncludeUnpostedOperationalHistory)
            {
                // 1. Historical Payments
                var payments = await _dbContext.Payments
                    .Include(p => p.BankTransaction)
                    .OrderBy(p => p.PaymentDate).ThenBy(p => p.Id)
                    .ToListAsync();

                foreach (var p in payments)
                {
                    string key = $"PAY_RCPT:{p.Id}";
                    if (existingKeys.Contains(key)) { alreadyPostedCount++; continue; }

                    var payDate = BusinessTime.ToBusinessDateEat(p.PaymentDate);
                    var cashAcct = AccountingCodes.ResolveCashOrBankAccount(p.BankTransaction?.BankName ?? "Cash");
                    var res = await PostJournalAsync(new PostJournalRequestDto(
                        payDate, $"Historical vehicle payment receipt #{p.Id}",
                        AccountingSourceType.PaymentReceipt, p.Id.ToString(),
                        [
                            new(cashAcct, p.Amount, 0m, $"Historical receipt ({p.BankTransaction?.BankName ?? "Cash"})", p.VehicleId, p.DriverId),
                            new(AccountingCodes.UnallocatedPaymentClearing, 0m, p.Amount, $"Unallocated payment clearing #{p.Id}", p.VehicleId, p.DriverId)
                        ],
                        key, request.AllowAdjustmentPeriod), actor);

                    if (!res.IsSuccess) { if (tx != null) await tx.RollbackAsync(); return Result<HistoricalInitializationResultDto>.Failure(res.ErrorMessage!); }
                    newlyPostedCount++;
                    existingKeys.Add(key);
                }

                // 2. Historical Recognized Non-Prepayment Allocations
                var allocs = await _dbContext.PaymentAllocations
                    .Include(a => a.Payment)
                    .Where(a => a.Status == PaymentAllocationStatus.Active && a.IsRevenueRecognized && !a.VehiclePrepaymentId.HasValue)
                    .OrderBy(a => a.Id)
                    .ToListAsync();

                foreach (var a in allocs)
                {
                    string key = $"ALLOC_REV:{a.Id}";
                    if (existingKeys.Contains(key)) { alreadyPostedCount++; continue; }

                    var res = await PostJournalAsync(new PostJournalRequestDto(
                        BusinessTime.ToBusinessDateEat(a.Payment.PaymentDate),
                        $"Historical remittance revenue (Allocation #{a.Id})",
                        AccountingSourceType.PaymentAllocation, a.Id.ToString(),
                        [
                            new(AccountingCodes.UnallocatedPaymentClearing, a.AllocatedAmount, 0m, $"Clear payment #{a.PaymentId}", a.Payment.VehicleId, a.Payment.DriverId),
                            new(AccountingCodes.OperatingRemittanceRevenue, 0m, a.AllocatedAmount, "Operating remittance revenue", a.Payment.VehicleId, a.Payment.DriverId)
                        ],
                        key, request.AllowAdjustmentPeriod), actor);

                    if (!res.IsSuccess) { if (tx != null) await tx.RollbackAsync(); return Result<HistoricalInitializationResultDto>.Failure(res.ErrorMessage!); }
                    newlyPostedCount++;
                    existingKeys.Add(key);
                }

                // 3. Historical Prepayments & Prepayment Maturity
                var preps = await _dbContext.VehiclePrepayments
                    .Include(vp => vp.SourcePayment)
                    .OrderBy(vp => vp.Id)
                    .ToListAsync();

                foreach (var vp in preps)
                {
                    string key = $"PREP_CREATE:{vp.Id}";
                    if (existingKeys.Contains(key)) { alreadyPostedCount++; continue; }

                    var dt = vp.SourcePayment != null ? BusinessTime.ToBusinessDateEat(vp.SourcePayment.PaymentDate) : vp.CreatedAt.Date;
                    var res = await PostJournalAsync(new PostJournalRequestDto(
                        dt, $"Historical vehicle prepayment {vp.PrepaymentReference}",
                        AccountingSourceType.PrepaymentCreated, vp.Id.ToString(),
                        [
                            new(AccountingCodes.UnallocatedPaymentClearing, vp.OriginalAmount, 0m, $"Transfer excess to prepayment {vp.PrepaymentReference}", vp.VehicleId, vp.DriverId),
                            new(AccountingCodes.VehiclePrepaymentLiability, 0m, vp.OriginalAmount, $"Unearned prepayment liability {vp.PrepaymentReference}", vp.VehicleId, vp.DriverId)
                        ],
                        key, request.AllowAdjustmentPeriod), actor);

                    if (!res.IsSuccess) { if (tx != null) await tx.RollbackAsync(); return Result<HistoricalInitializationResultDto>.Failure(res.ErrorMessage!); }
                    newlyPostedCount++;
                    existingKeys.Add(key);
                }

                // 3b. Historical Matured Prepayment Allocations (Dr 2120 / Cr 4010)
                var prepAllocs = await _dbContext.PaymentAllocations
                    .Include(a => a.VehiclePrepayment)
                    .Include(a => a.DailyRemittance)
                    .Where(a => a.VehiclePrepaymentId.HasValue && a.Status == PaymentAllocationStatus.Active && a.IsRevenueRecognized)
                    .OrderBy(a => a.Id)
                    .ToListAsync();

                foreach (var pa in prepAllocs)
                {
                    string key = $"PREP_MATURE:{pa.Id}";
                    if (existingKeys.Contains(key)) { alreadyPostedCount++; continue; }

                    var vp = pa.VehiclePrepayment!;
                    var dt = pa.DailyRemittance != null ? pa.DailyRemittance.RemittanceDate.Date : BusinessTime.ToBusinessDateEat(pa.RecognizedAtUtc ?? pa.AllocationDate);
                    var res = await PostJournalAsync(new PostJournalRequestDto(
                        dt, $"Historical prepayment {vp.PrepaymentReference} maturity",
                        AccountingSourceType.PrepaymentMaturity, pa.Id.ToString(),
                        [
                            new(AccountingCodes.VehiclePrepaymentLiability, pa.AllocatedAmount, 0m, $"Mature prepayment {vp.PrepaymentReference}", vp.VehicleId, vp.DriverId),
                            new(AccountingCodes.OperatingRemittanceRevenue, 0m, pa.AllocatedAmount, $"Earned operating revenue", vp.VehicleId, vp.DriverId)
                        ],
                        key, request.AllowAdjustmentPeriod), actor);

                    if (!res.IsSuccess) { if (tx != null) await tx.RollbackAsync(); return Result<HistoricalInitializationResultDto>.Failure(res.ErrorMessage!); }
                    newlyPostedCount++;
                    existingKeys.Add(key);
                }

                // 3c. Historical Prepayment Refunds (Dr 2120 / Cr Cash/Bank)
                var prepRefunds = await _dbContext.PrepaymentMovements
                    .Include(m => m.VehiclePrepayment)
                    .Where(m => m.MovementType == PrepaymentMovementType.RefundIssued)
                    .OrderBy(m => m.Id)
                    .ToListAsync();

                foreach (var pm in prepRefunds)
                {
                    string key = $"PREP_REFUND:{pm.VehiclePrepaymentId}:{pm.MovementSequence}";
                    if (existingKeys.Contains(key)) { alreadyPostedCount++; continue; }

                    var vp = pm.VehiclePrepayment;
                    var cashAcct = AccountingCodes.ResolveCashOrBankAccount(vp.PaymentMethod);
                    var res = await PostJournalAsync(new PostJournalRequestDto(
                        BusinessTime.ToBusinessDateEat(pm.MovementDate),
                        $"Historical prepayment refund {vp.PrepaymentReference}",
                        AccountingSourceType.PrepaymentRefund, $"{pm.VehiclePrepaymentId}:{pm.MovementSequence}",
                        [
                            new(AccountingCodes.VehiclePrepaymentLiability, pm.Amount, 0m, $"Refund prepayment {vp.PrepaymentReference}", vp.VehicleId, vp.DriverId),
                            new(cashAcct, 0m, pm.Amount, $"Refund payout ({vp.PaymentMethod})", vp.VehicleId, vp.DriverId)
                        ],
                        key, request.AllowAdjustmentPeriod), actor);

                    if (!res.IsSuccess) { if (tx != null) await tx.RollbackAsync(); return Result<HistoricalInitializationResultDto>.Failure(res.ErrorMessage!); }
                    newlyPostedCount++;
                    existingKeys.Add(key);
                }

                // 4. Historical Expenses
                var expenses = await _dbContext.Expenses.OrderBy(e => e.ExpenseDate).ThenBy(e => e.Id).ToListAsync();
                foreach (var e in expenses)
                {
                    string key = $"EXPENSE:{e.Id}";
                    if (existingKeys.Contains(key)) { alreadyPostedCount++; continue; }

                    string expAcct = e.Category switch
                    {
                        ExpenseCategory.Fuel => AccountingCodes.FuelAndOperatingCosts,
                        ExpenseCategory.Maintenance or ExpenseCategory.Repairs or ExpenseCategory.Tyres or ExpenseCategory.SpareParts => AccountingCodes.RepairsAndMaintenance,
                        ExpenseCategory.Insurance or ExpenseCategory.Licence or ExpenseCategory.Inspection => AccountingCodes.InsuranceAndLicensing,
                        ExpenseCategory.DriverAllowance or ExpenseCategory.CarWash or ExpenseCategory.Cleaning or ExpenseCategory.Parking => AccountingCodes.VehicleOperatingExpenses,
                        ExpenseCategory.BankAndMobileMoneyFees => AccountingCodes.BankAndMpesaCharges,
                        _ => AccountingCodes.AdministrativeExpenses
                    };
                    string creditAcct = AccountingCodes.IsUnpaidOrCreditMethod(e.PaymentMethod)
                        ? AccountingCodes.AccountsPayable
                        : AccountingCodes.ResolveCashOrBankAccount(e.PaymentMethod);

                    var res = await PostJournalAsync(new PostJournalRequestDto(
                        BusinessTime.ToBusinessDateEat(e.ExpenseDate),
                        $"Historical expense: {e.Description}",
                        AccountingSourceType.Expense, e.Id.ToString(),
                        [
                            new(expAcct, e.Amount, 0m, e.Description, e.VehicleId),
                            new(creditAcct, 0m, e.Amount, $"Settled via {e.PaymentMethod}", e.VehicleId)
                        ],
                        key, request.AllowAdjustmentPeriod), actor);

                    if (!res.IsSuccess) { if (tx != null) await tx.RollbackAsync(); return Result<HistoricalInitializationResultDto>.Failure(res.ErrorMessage!); }
                    newlyPostedCount++;
                    existingKeys.Add(key);
                }

                // 5. Historical Supplier Refunds
                var refunds = await _dbContext.FinancialReversalRecords
                    .Where(r => r.EntityType == ReversalEntityType.SupplierRefund && r.Status == FinancialReversalStatus.Completed)
                    .OrderBy(r => r.Id)
                    .ToListAsync();
                foreach (var r in refunds)
                {
                    string key = $"SUPP_REFUND:{r.Id}";
                    if (existingKeys.Contains(key)) { alreadyPostedCount++; continue; }

                    var exp = await _dbContext.Expenses.FindAsync(r.EntityId);
                    if (exp == null) continue;

                    string expAcct = exp.Category switch
                    {
                        ExpenseCategory.Fuel => AccountingCodes.FuelAndOperatingCosts,
                        ExpenseCategory.Maintenance or ExpenseCategory.Repairs or ExpenseCategory.Tyres or ExpenseCategory.SpareParts => AccountingCodes.RepairsAndMaintenance,
                        ExpenseCategory.Insurance or ExpenseCategory.Licence or ExpenseCategory.Inspection => AccountingCodes.InsuranceAndLicensing,
                        ExpenseCategory.DriverAllowance or ExpenseCategory.CarWash or ExpenseCategory.Cleaning or ExpenseCategory.Parking => AccountingCodes.VehicleOperatingExpenses,
                        ExpenseCategory.BankAndMobileMoneyFees => AccountingCodes.BankAndMpesaCharges,
                        _ => AccountingCodes.AdministrativeExpenses
                    };
                    string cashAcct = AccountingCodes.ResolveCashOrBankAccount(exp.PaymentMethod);
                    var res = await PostJournalAsync(new PostJournalRequestDto(
                        BusinessTime.ToBusinessDateEat(r.EffectiveAccountingDate),
                        $"Historical supplier refund for Expense #{exp.Id}",
                        AccountingSourceType.SupplierRefund, r.Id.ToString(),
                        [
                            new(cashAcct, r.ReversedAmount, 0m, $"Supplier refund receipt ({exp.PaymentMethod})", exp.VehicleId),
                            new(expAcct, 0m, r.ReversedAmount, $"Reduce expense #{exp.Id}", exp.VehicleId)
                        ],
                        key, request.AllowAdjustmentPeriod), actor);

                    if (!res.IsSuccess) { if (tx != null) await tx.RollbackAsync(); return Result<HistoricalInitializationResultDto>.Failure(res.ErrorMessage!); }
                    newlyPostedCount++;
                    existingKeys.Add(key);
                }
            }

            if (tx != null)
                await tx.CommitAsync();

            var recon = await ReconcileSubledgersAsync();
            await _auditService.LogAsync("HistoricalAccountingInitialized", "JournalEntry", openingBalanceJournalId?.ToString() ?? "Batch", null, $"NewlyPosted={newlyPostedCount}, AlreadyPosted={alreadyPostedCount}", $"Historical GL initialization by {actor}");

            return Result<HistoricalInitializationResultDto>.Success(new HistoricalInitializationResultDto(
                alreadyPostedCount, newlyPostedCount, openingBalanceJournalId, recon));
        }
        catch (Exception ex)
        {
            if (tx != null) await tx.RollbackAsync();
            return Result<HistoricalInitializationResultDto>.Failure($"Historical initialization failed: {ex.Message}");
        }
    }

    private async Task<AccountingPeriod?> ResolveOrCreatePeriodForDateAsync(DateTime acctDate, bool allowAdjustmentPeriod)
    {
        var matchingPeriods = await _dbContext.AccountingPeriods
            .Where(p => p.StartDate <= acctDate && p.EndDate >= acctDate)
            .OrderBy(p => p.IsAdjustmentPeriod)
            .ToListAsync();

        if (matchingPeriods.Count > 0)
        {
            var openRegular = matchingPeriods.FirstOrDefault(p => !p.IsAdjustmentPeriod && p.Status == AccountingPeriodStatus.Open);
            if (openRegular != null)
                return openRegular;

            if (allowAdjustmentPeriod)
            {
                var openAdj = matchingPeriods.FirstOrDefault(p => p.IsAdjustmentPeriod && p.Status == AccountingPeriodStatus.Open);
                if (openAdj != null)
                    return openAdj;
            }

            return null;
        }

        var start = new DateTime(acctDate.Year, acctDate.Month, 1);
        var end = start.AddMonths(1).AddDays(-1);
        var periodCode = $"{acctDate:yyyy-MM}";

        var existingByCode = await _dbContext.AccountingPeriods.FirstOrDefaultAsync(p => p.PeriodCode == periodCode);
        if (existingByCode != null)
            return existingByCode.Status == AccountingPeriodStatus.Open ? existingByCode : null;

        var created = new AccountingPeriod
        {
            PeriodCode = periodCode,
            Name = $"{acctDate:MMMM yyyy}",
            StartDate = start,
            EndDate = end,
            Status = AccountingPeriodStatus.Open,
            IsAdjustmentPeriod = false
        };
        _dbContext.AccountingPeriods.Add(created);
        await _dbContext.SaveChangesAsync();
        return created;
    }

    private static JournalEntryDto MapToDto(JournalEntry j)
    {
        var lines = j.Lines.OrderBy(l => l.LineNumber).Select(l => new JournalEntryLineDto(
            l.Id, l.LineNumber, l.AccountId, l.Account?.Code ?? string.Empty, l.Account?.Name ?? string.Empty,
            l.DebitAmount, l.CreditAmount, l.Description, l.VehicleId, l.DriverId)).ToList();

        return new JournalEntryDto(
            j.Id, j.JournalReference, j.AccountingDate, j.Description, j.SourceType, j.SourceRecordId,
            j.IdempotencyKey, j.Status, j.AccountingPeriodId, j.AccountingPeriod?.PeriodCode,
            j.ReversedJournalEntryId, j.ReversalReason, j.CreatedBy, j.PostedBy, j.PostedAt,
            lines.Sum(l => l.DebitAmount), lines.Sum(l => l.CreditAmount), lines);
    }

    private static AccountingPeriodDto MapPeriodToDto(AccountingPeriod p)
        => new(p.Id, p.PeriodCode, p.Name, p.StartDate, p.EndDate, p.Status, p.IsAdjustmentPeriod,
            p.ClosedAt, p.ClosedBy, p.ReopenedAt, p.ReopenedBy, p.Notes);

    private static List<ChartOfAccount> GetSystemAccountDefinitions() =>
    [
        // Assets
        new() { Code = AccountingCodes.CashOnHand, Name = "Cash on Hand", Category = AccountCategory.Asset, SubCategory = "CashAndBank", NormalBalance = NormalBalance.Debit, IsSystemAccount = true },
        new() { Code = AccountingCodes.BankAccount, Name = "Bank Accounts", Category = AccountCategory.Asset, SubCategory = "CashAndBank", NormalBalance = NormalBalance.Debit, IsSystemAccount = true },
        new() { Code = AccountingCodes.MpesaClearing, Name = "M-Pesa Payment Clearing", Category = AccountCategory.Asset, SubCategory = "CashAndBank", NormalBalance = NormalBalance.Debit, IsSystemAccount = true },
        new() { Code = AccountingCodes.AccountsReceivable, Name = "Accounts Receivable", Category = AccountCategory.Asset, SubCategory = "Receivables", NormalBalance = NormalBalance.Debit, IsSystemAccount = true },
        new() { Code = AccountingCodes.DriverLoansReceivable, Name = "Driver Loans Receivable", Category = AccountCategory.Asset, SubCategory = "Receivables", NormalBalance = NormalBalance.Debit, IsSystemAccount = true },
        new() { Code = AccountingCodes.VehicleFixedAssets, Name = "Vehicle Fixed Assets", Category = AccountCategory.Asset, SubCategory = "FixedAssets", NormalBalance = NormalBalance.Debit, IsSystemAccount = true },
        new() { Code = AccountingCodes.OtherFixedAssets, Name = "Other Business Assets", Category = AccountCategory.Asset, SubCategory = "FixedAssets", NormalBalance = NormalBalance.Debit, IsSystemAccount = true },
        new() { Code = AccountingCodes.AccumulatedDepreciation, Name = "Accumulated Depreciation", Category = AccountCategory.Asset, SubCategory = "AccumulatedDepreciation", NormalBalance = NormalBalance.Credit, IsSystemAccount = true },

        // Liabilities
        new() { Code = AccountingCodes.UnallocatedPaymentClearing, Name = "Unallocated Payment Clearing", Category = AccountCategory.Liability, SubCategory = "CurrentLiabilities", NormalBalance = NormalBalance.Credit, IsSystemAccount = true },
        new() { Code = AccountingCodes.VehiclePrepaymentLiability, Name = "Unearned Vehicle Prepayments", Category = AccountCategory.Liability, SubCategory = "CurrentLiabilities", NormalBalance = NormalBalance.Credit, IsSystemAccount = true },
        new() { Code = AccountingCodes.DriverSavingsLiability, Name = "Driver Savings Liabilities", Category = AccountCategory.Liability, SubCategory = "CurrentLiabilities", NormalBalance = NormalBalance.Credit, IsSystemAccount = true },
        new() { Code = AccountingCodes.AccountsPayable, Name = "Accounts Payable & Accrued Liabilities", Category = AccountCategory.Liability, SubCategory = "CurrentLiabilities", NormalBalance = NormalBalance.Credit, IsSystemAccount = true },
        new() { Code = AccountingCodes.BusinessLoansPayable, Name = "Business Loans & Vehicle Financing", Category = AccountCategory.Liability, SubCategory = "LongTermLiabilities", NormalBalance = NormalBalance.Credit, IsSystemAccount = true },

        // Equity
        new() { Code = AccountingCodes.OwnerCapital, Name = "Owner Capital", Category = AccountCategory.Equity, SubCategory = "Equity", NormalBalance = NormalBalance.Credit, IsSystemAccount = true },
        new() { Code = AccountingCodes.OwnerContributions, Name = "Owner Contributions", Category = AccountCategory.Equity, SubCategory = "Equity", NormalBalance = NormalBalance.Credit, IsSystemAccount = true },
        new() { Code = AccountingCodes.OwnerWithdrawals, Name = "Owner Withdrawals", Category = AccountCategory.Equity, SubCategory = "Equity", NormalBalance = NormalBalance.Debit, IsSystemAccount = true },
        new() { Code = AccountingCodes.RetainedEarnings, Name = "Retained Earnings", Category = AccountCategory.Equity, SubCategory = "Equity", NormalBalance = NormalBalance.Credit, IsSystemAccount = true },

        // Revenue
        new() { Code = AccountingCodes.OperatingRemittanceRevenue, Name = "Operating Remittance Revenue", Category = AccountCategory.Revenue, SubCategory = "OperatingRevenue", NormalBalance = NormalBalance.Credit, IsSystemAccount = true },
        new() { Code = AccountingCodes.OtherOperatingIncome, Name = "Loan Interest & Other Operating Income", Category = AccountCategory.Revenue, SubCategory = "OtherRevenue", NormalBalance = NormalBalance.Credit, IsSystemAccount = true },
        new() { Code = AccountingCodes.GainOnAssetDisposal, Name = "Gain on Asset Disposal", Category = AccountCategory.Revenue, SubCategory = "OtherRevenue", NormalBalance = NormalBalance.Credit, IsSystemAccount = true },

        // Expenses
        new() { Code = AccountingCodes.FuelAndOperatingCosts, Name = "Fuel and Operating Costs", Category = AccountCategory.Expense, SubCategory = "DirectOperatingExpense", NormalBalance = NormalBalance.Debit, IsSystemAccount = true },
        new() { Code = AccountingCodes.RepairsAndMaintenance, Name = "Repairs and Maintenance", Category = AccountCategory.Expense, SubCategory = "DirectOperatingExpense", NormalBalance = NormalBalance.Debit, IsSystemAccount = true },
        new() { Code = AccountingCodes.InsuranceAndLicensing, Name = "Insurance and Licensing", Category = AccountCategory.Expense, SubCategory = "DirectOperatingExpense", NormalBalance = NormalBalance.Debit, IsSystemAccount = true },
        new() { Code = AccountingCodes.VehicleOperatingExpenses, Name = "Vehicle Operating Expenses", Category = AccountCategory.Expense, SubCategory = "DirectOperatingExpense", NormalBalance = NormalBalance.Debit, IsSystemAccount = true },
        new() { Code = AccountingCodes.AdministrativeExpenses, Name = "Administrative Expenses", Category = AccountCategory.Expense, SubCategory = "AdministrativeExpense", NormalBalance = NormalBalance.Debit, IsSystemAccount = true },
        new() { Code = AccountingCodes.BankAndMpesaCharges, Name = "Bank & M-Pesa Charges", Category = AccountCategory.Expense, SubCategory = "AdministrativeExpense", NormalBalance = NormalBalance.Debit, IsSystemAccount = true },
        new() { Code = AccountingCodes.DepreciationExpense, Name = "Depreciation Expense", Category = AccountCategory.Expense, SubCategory = "DepreciationExpense", NormalBalance = NormalBalance.Debit, IsSystemAccount = true },
        new() { Code = AccountingCodes.LoanInterestExpense, Name = "Loan Interest Expense", Category = AccountCategory.Expense, SubCategory = "InterestExpense", NormalBalance = NormalBalance.Debit, IsSystemAccount = true },
        new() { Code = AccountingCodes.LossOnAssetDisposal, Name = "Loss on Asset Disposal", Category = AccountCategory.Expense, SubCategory = "AdministrativeExpense", NormalBalance = NormalBalance.Debit, IsSystemAccount = true }
    ];
}
