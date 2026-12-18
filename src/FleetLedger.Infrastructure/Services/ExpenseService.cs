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

public class ExpenseService(
    FleetLedgerDbContext dbContext,
    IAuditService auditService,
    IJournalService? journalService = null) : IExpenseService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAuditService _auditService = auditService;
    private readonly IJournalService _journalService = journalService ?? new JournalService(dbContext, auditService);

    public async Task<Result<ExpenseDto>> RecordExpenseAsync(CreateExpenseDto dto)
    {
        if (dto.Amount <= 0m)
            return Result<ExpenseDto>.Failure("Expense amount must be greater than zero.");

        var description = string.IsNullOrWhiteSpace(dto.Description)
            ? $"{dto.Category} expense"
            : dto.Description.Trim();

        // Scope validation
        if (dto.Scope == ExpenseScope.Vehicle)
        {
            if (!dto.VehicleId.HasValue)
                return Result<ExpenseDto>.Failure("A vehicle must be selected for vehicle-scoped expenses.");

            bool vehicleExists = await _dbContext.Vehicles.AnyAsync(v => v.Id == dto.VehicleId.Value);
            if (!vehicleExists)
                return Result<ExpenseDto>.Failure($"Vehicle ID {dto.VehicleId.Value} not found.");
        }
        else // FleetGeneral
        {
            if (dto.VehicleId.HasValue)
                return Result<ExpenseDto>.Failure("Fleet-general expenses must not be tied to a specific vehicle. VehicleId must be null.");
        }

        if (dto.Category == ExpenseCategory.LoanAmortization)
        {
            bool hasPendingLoan = dto.Scope == ExpenseScope.Vehicle
                ? await _dbContext.BusinessLoans.AnyAsync(l => l.Status == LoanStatus.Active && l.OutstandingPrincipal > 0m && l.VehicleId == dto.VehicleId)
                : await _dbContext.BusinessLoans.AnyAsync(l => l.Status == LoanStatus.Active && l.OutstandingPrincipal > 0m);
            if (!hasPendingLoan)
            {
                return Result<ExpenseDto>.Failure(dto.Scope == ExpenseScope.Vehicle
                    ? "There is no pending active loan for the selected vehicle."
                    : "There is no pending active business loan to pay.");
            }
        }

        var isRelational = _dbContext.Database.IsRelational();
        var manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var transaction = manageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            int? maintenanceRecordId = null;

            // Optional Maintenance Record creation
            if (dto.AlsoCreateMaintenanceRecord && dto.Scope == ExpenseScope.Vehicle && dto.VehicleId.HasValue)
            {
                var maintRecord = new MaintenanceRecord
                {
                    VehicleId = dto.VehicleId.Value,
                    ServiceDate = dto.ExpenseDate,
                    Cost = dto.Amount,
                    Mileage = dto.OdometerReading ?? 0,
                    MaintenanceType = dto.MaintenanceType ?? MaintenanceType.Other,
                    Garage = dto.Garage,
                    Description = description,
                    Notes = dto.Notes
                };

                _dbContext.MaintenanceRecords.Add(maintRecord);
                await _dbContext.SaveChangesAsync();
                maintenanceRecordId = maintRecord.Id;
            }

            var effectiveBankRef = !string.IsNullOrWhiteSpace(dto.BankReference)
                ? dto.BankReference.Trim()
                : (!string.IsNullOrWhiteSpace(dto.Reference) && !string.Equals(dto.PaymentMethod, "Cash", StringComparison.OrdinalIgnoreCase)
                    ? dto.Reference.Trim()
                    : null);
            var normalizedBankRef = BankStatementReconciliationService.NormalizeBankReference(effectiveBankRef);

            var expense = new Expense
            {
                ExpenseScope = dto.Scope,
                VehicleId = dto.Scope == ExpenseScope.Vehicle ? dto.VehicleId : null,
                Category = dto.Category,
                Amount = dto.Amount,
                ExpenseDate = dto.ExpenseDate,
                Description = description,
                PaymentMethod = dto.PaymentMethod,
                Supplier = dto.Supplier?.Trim(),
                Reference = dto.Reference?.Trim(),
                ReceiptPath = dto.ReceiptPath?.Trim(),
                Notes = dto.Notes?.Trim(),
                Status = ExpenseStatus.Active,
                OdometerReading = dto.OdometerReading,
                FuelLitres = dto.FuelLitres,
                PricePerLitre = dto.PricePerLitre,
                BankReference = effectiveBankRef,
                NormalizedBankReference = normalizedBankRef,
                BankAccountId = dto.BankAccountId
            };

            _dbContext.Expenses.Add(expense);
            await _dbContext.SaveChangesAsync();

            if (dto.VehicleId.HasValue && !string.IsNullOrWhiteSpace(dto.RenewsDocumentType) && dto.NewExpiryDate.HasValue)
            {
                var veh = await _dbContext.Vehicles.FindAsync(dto.VehicleId.Value);
                if (veh != null)
                {
                    switch (dto.RenewsDocumentType.Trim().ToLowerInvariant())
                    {
                        case "insurance":
                            veh.InsuranceExpiry = dto.NewExpiryDate.Value;
                            break;
                        case "ntsa":
                        case "ntsainspection":
                        case "ntsa inspection":
                            veh.NtsaInspectionExpiry = dto.NewExpiryDate.Value;
                            break;
                        case "psv":
                        case "psvlicense":
                        case "psv license":
                            veh.PsvLicenseExpiry = dto.NewExpiryDate.Value;
                            break;
                        case "speedgovernor":
                        case "speed governor":
                            veh.SpeedGovernorExpiry = dto.NewExpiryDate.Value;
                            break;
                    }
                    await _dbContext.SaveChangesAsync();
                }
            }

            if (maintenanceRecordId.HasValue)
            {
                var maintenance = await _dbContext.MaintenanceRecords.FindAsync(maintenanceRecordId.Value);
                if (maintenance != null)
                {
                    maintenance.ExpenseId = expense.Id;
                    await _dbContext.SaveChangesAsync();
                }
            }

            string expAcct = ResolveExpenseAccount(expense.Category);
            string creditAcct = AccountingCodes.IsUnpaidOrCreditMethod(expense.PaymentMethod)
                ? AccountingCodes.AccountsPayable
                : AccountingCodes.ResolveCashOrBankAccount(expense.PaymentMethod);
            var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: BusinessTime.ToBusinessDateEat(expense.ExpenseDate),
                Description: $"Expense: {expense.Description}",
                SourceType: AccountingSourceType.Expense,
                SourceRecordId: expense.Id.ToString(),
                Lines:
                [
                    new(expAcct, expense.Amount, 0m, expense.Description, expense.VehicleId),
                    new(creditAcct, 0m, expense.Amount, $"Settled via {expense.PaymentMethod}", expense.VehicleId)
                ],
                IdempotencyKey: $"EXPENSE:{expense.Id}"), "System");

            if (!jrnRes.IsSuccess)
            {
                if (transaction != null) await transaction.RollbackAsync();
                return Result<ExpenseDto>.Failure($"Expense journal posting failed: {jrnRes.ErrorMessage}");
            }

            if (transaction != null)
                await transaction.CommitAsync();

            string vehicleInfo = dto.VehicleId.HasValue ? $"Vehicle ID {dto.VehicleId.Value}" : "Fleet General";
            await _auditService.LogAsync(
                action: "ExpenseRecorded",
                entity: "Expense",
                entityId: expense.Id.ToString(),
                oldValue: null,
                newValue: $"KES {dto.Amount:N2} ({dto.Category})",
                description: $"Recorded {dto.Scope} expense of KES {dto.Amount:N2} for {vehicleInfo}. {dto.Description}");

            var created = await GetExpenseByIdAsync(expense.Id);
            return created;
        }
        catch (Exception ex)
        {
            if (transaction != null)
                await transaction.RollbackAsync();

            return Result<ExpenseDto>.Failure($"Failed to record expense: {ex.Message}");
        }
    }

    public async Task<Result<ExpenseDto>> UpdateExpenseAsync(UpdateExpenseDto dto)
    {
        var expense = await _dbContext.Expenses
            .Include(e => e.Vehicle)
            .FirstOrDefaultAsync(e => e.Id == dto.Id);

        if (expense == null)
            return Result<ExpenseDto>.Failure("Expense not found.");

        if (expense.Status == ExpenseStatus.Voided)
            return Result<ExpenseDto>.Failure("Cannot edit a voided expense. Voided expenses are permanently locked.");

        var expPeriodDate = BusinessTime.ToBusinessDateEat(expense.ExpenseDate);
        if (await IsDateInClosedPeriodAsync(expPeriodDate))
            return Result<ExpenseDto>.Failure($"Cannot edit expense dated {expPeriodDate:yyyy-MM-dd} because its accounting period is closed.");

        if (dto.Amount <= 0m)
            return Result<ExpenseDto>.Failure("Expense amount must be greater than zero.");

        decimal oldAmount = expense.Amount;
        expense.Amount = dto.Amount;
        expense.Category = dto.Category;
        expense.Description = dto.Description.Trim();
        expense.PaymentMethod = dto.PaymentMethod;
        expense.Supplier = dto.Supplier?.Trim();
        expense.Reference = dto.Reference?.Trim();
        expense.Notes = dto.Notes?.Trim();
        expense.OdometerReading = dto.OdometerReading;

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "ExpenseUpdated",
            entity: "Expense",
            entityId: expense.Id.ToString(),
            oldValue: $"KES {oldAmount:N2}",
            newValue: $"KES {dto.Amount:N2}",
            description: $"Updated expense ID {dto.Id}. Category: {dto.Category}, Description: {dto.Description}");

        return await GetExpenseByIdAsync(expense.Id);
    }

    /// <summary>
    /// Non-destructive voiding: marks expense as Voided, recording reason, user, and timestamp.
    /// Excludes the expense from all financial totals while preserving audit integrity.
    /// </summary>
    public async Task<Result> VoidExpenseAsync(VoidExpenseDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Reason))
            return Result.Failure("A reason is required to void an expense.");

        var expense = await _dbContext.Expenses.FindAsync(dto.ExpenseId);
        if (expense == null)
            return Result.Failure("Expense not found.");

        if (expense.Status == ExpenseStatus.Voided)
            return Result.Success(); // already voided

        var expPeriodDate = BusinessTime.ToBusinessDateEat(expense.ExpenseDate);
        if (await IsDateInClosedPeriodAsync(expPeriodDate))
            return Result.Failure($"Cannot void expense dated {expPeriodDate:yyyy-MM-dd} because its accounting period is closed.");

        var isRelational = _dbContext.Database.IsRelational();
        var manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = manageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

        expense.Status = ExpenseStatus.Voided;
        expense.VoidReason = dto.Reason.Trim();
        expense.VoidedBy = dto.VoidedBy;
        expense.VoidedAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync();

        string expAcct = ResolveExpenseAccount(expense.Category);
        var mode = dto.ReversalMode ?? (AccountingCodes.IsUnpaidOrCreditMethod(expense.PaymentMethod)
            ? ExpenseReversalMode.UnpaidCancellation
            : ExpenseReversalMode.PaidWithoutRefund);

        Result<JournalEntryDto> jrnRes;
        if (mode == ExpenseReversalMode.ErroneousRecordCorrection)
        {
            var origJournal = await _dbContext.JournalEntries
                .FirstOrDefaultAsync(j => j.IdempotencyKey == $"EXPENSE:{expense.Id}" && j.Status == JournalEntryStatus.Posted);

            if (origJournal != null)
            {
                jrnRes = await _journalService.ReverseJournalAsync(origJournal.Id, dto.Reason.Trim(), $"EXPENSE_VOID:{expense.Id}", dto.VoidedBy);
            }
            else
            {
                string origCreditAcct = AccountingCodes.IsUnpaidOrCreditMethod(expense.PaymentMethod)
                    ? AccountingCodes.AccountsPayable
                    : AccountingCodes.ResolveCashOrBankAccount(expense.PaymentMethod);
                jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                    AccountingDate: BusinessTime.GetCurrentBusinessDateEat(),
                    Description: $"Erroneous expense correction #{expense.Id}: {dto.Reason.Trim()}",
                    SourceType: AccountingSourceType.ExpenseVoid,
                    SourceRecordId: expense.Id.ToString(),
                    Lines:
                    [
                        new(origCreditAcct, expense.Amount, 0m, $"Reverse erroneous payment/payable ({expense.PaymentMethod})", expense.VehicleId),
                        new(expAcct, 0m, expense.Amount, $"Corrected erroneous expense: {expense.Description}", expense.VehicleId)
                    ],
                    IdempotencyKey: $"EXPENSE_VOID:{expense.Id}"), dto.VoidedBy);
            }
        }
        else
        {
            string debitAcct = mode switch
            {
                ExpenseReversalMode.UnpaidCancellation => AccountingCodes.AccountsPayable,
                ExpenseReversalMode.ActualSupplierRefund => AccountingCodes.ResolveCashOrBankAccount(expense.PaymentMethod),
                _ => AccountingCodes.AccountsReceivable // PaidWithoutRefund -> supplier credit receivable (no fictitious cash)
            };

            jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: BusinessTime.GetCurrentBusinessDateEat(),
                Description: $"Expense reversal ({mode}) #{expense.Id}: {dto.Reason.Trim()}",
                SourceType: AccountingSourceType.ExpenseVoid,
                SourceRecordId: expense.Id.ToString(),
                Lines:
                [
                    new(debitAcct, expense.Amount, 0m, $"Reversal ({mode}) for expense #{expense.Id}", expense.VehicleId),
                    new(expAcct, 0m, expense.Amount, $"Voided: {expense.Description}", expense.VehicleId)
                ],
                IdempotencyKey: $"EXPENSE_VOID:{expense.Id}"), dto.VoidedBy);
        }

        if (!jrnRes.IsSuccess)
        {
            if (tx != null) await tx.RollbackAsync();
            return Result.Failure($"Expense void journal posting failed: {jrnRes.ErrorMessage}");
        }

        var voidIdemKey = $"EXPENSE_VOID:{expense.Id}";
        if (!await _dbContext.FinancialReversalRecords.AnyAsync(r => r.IdempotencyKey == voidIdemKey))
        {
            _dbContext.FinancialReversalRecords.Add(new FinancialReversalRecord
            {
                ReversalReferenceNumber = $"REV-EXP-{expense.Id}-{DateTime.UtcNow:yyyyMMddHHmmss}",
                EntityType = ReversalEntityType.Expense,
                EntityId = expense.Id,
                ActionType = ReversalActionType.Reversal,
                OriginalAmount = expense.Amount,
                ReversedAmount = expense.Amount,
                RemainingEffectiveAmount = 0m,
                Currency = "KES",
                ReasonCategory = mode == ExpenseReversalMode.UnpaidCancellation
                    ? ReversalReasonCategory.CancelledOperation
                    : ReversalReasonCategory.EnteredInError,
                ReasonDescription = dto.Reason.Trim(),
                ReversalDate = DateTime.UtcNow,
                EffectiveAccountingDate = BusinessTime.GetCurrentBusinessDateEat(),
                InitiatedBy = dto.VoidedBy,
                Status = FinancialReversalStatus.Completed,
                IdempotencyKey = voidIdemKey,
                FinancialImpactSummary = $"Expense #{expense.Id} reversed ({mode}). Net expenditure becomes KES 0.00."
            });
            await _dbContext.SaveChangesAsync();
        }

        if (tx != null) await tx.CommitAsync();

        await _auditService.LogAsync(
            action: "ExpenseVoided",
            entity: "Expense",
            entityId: dto.ExpenseId.ToString(),
            oldValue: "Status = Active",
            newValue: "Status = Voided",
            description: $"Voided expense ID {dto.ExpenseId} (KES {expense.Amount:N2}). Reason: {dto.Reason}");

        return Result.Success();
    }

    public async Task<Result<ExpenseDto>> SettleCreditExpenseAsync(SettleCreditExpenseDto dto)
    {
        var expense = await _dbContext.Expenses
            .Include(e => e.Vehicle)
            .FirstOrDefaultAsync(e => e.Id == dto.ExpenseId);

        if (expense == null)
            return Result<ExpenseDto>.Failure($"Expense ID {dto.ExpenseId} not found.");
        if (expense.Status != ExpenseStatus.Active)
            return Result<ExpenseDto>.Failure("Cannot settle a voided expense.");
        if (!AccountingCodes.IsUnpaidOrCreditMethod(expense.PaymentMethod))
            return Result<ExpenseDto>.Failure($"Expense #{expense.Id} was already paid via {expense.PaymentMethod}, not on Credit.");
        if (string.IsNullOrWhiteSpace(dto.PaymentMethod) || AccountingCodes.IsUnpaidOrCreditMethod(dto.PaymentMethod))
            return Result<ExpenseDto>.Failure("Please select Cash, Bank, or M-Pesa to settle this unpaid bill.");

        var settleIdemKey = $"EXPENSE_SETTLE:{expense.Id}";
        if (await _dbContext.JournalEntries.AnyAsync(j => j.IdempotencyKey == settleIdemKey))
            return Result<ExpenseDto>.Failure($"Credit expense #{expense.Id} has already been settled.");

        var isRelational = _dbContext.Database.IsRelational();
        var manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = manageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

        string cashAcct = AccountingCodes.ResolveCashOrBankAccount(dto.PaymentMethod);
        var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
            AccountingDate: BusinessTime.ToBusinessDateEat(dto.PaymentDate),
            Description: $"Settle unpaid credit expense #{expense.Id}: {expense.Description}",
            SourceType: AccountingSourceType.Expense,
            SourceRecordId: expense.Id.ToString(),
            Lines:
            [
                new(AccountingCodes.AccountsPayable, expense.Amount, 0m, $"Clear payable for expense #{expense.Id}", expense.VehicleId),
                new(cashAcct, 0m, expense.Amount, $"Paid via {dto.PaymentMethod.Trim()}", expense.VehicleId)
            ],
            IdempotencyKey: settleIdemKey), dto.PaidBy);

        if (!jrnRes.IsSuccess)
        {
            if (tx != null) await tx.RollbackAsync();
            return Result<ExpenseDto>.Failure($"Settlement journal posting failed: {jrnRes.ErrorMessage}");
        }

        var refSuffix = string.IsNullOrWhiteSpace(dto.Reference) ? "" : $" ({dto.Reference.Trim()})";
        expense.PaymentMethod = dto.PaymentMethod.Trim();
        expense.Notes = string.IsNullOrWhiteSpace(expense.Notes)
            ? $"[Credit Settled via {dto.PaymentMethod.Trim()}{refSuffix} on {dto.PaymentDate:yyyy-MM-dd}]"
            : $"{expense.Notes} [Credit Settled via {dto.PaymentMethod.Trim()}{refSuffix} on {dto.PaymentDate:yyyy-MM-dd}]";
        expense.UpdatedAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync();
        if (tx != null) await tx.CommitAsync();

        await _auditService.LogAsync(
            action: "ExpenseCreditSettled",
            entity: "Expense",
            entityId: expense.Id.ToString(),
            oldValue: "AccountsPayable (2140) Unpaid",
            newValue: $"Settled via {dto.PaymentMethod.Trim()} (KES {expense.Amount:N2})",
            description: $"Settled unpaid credit expense #{expense.Id} via {dto.PaymentMethod.Trim()}{refSuffix}");

        return await GetExpenseByIdAsync(expense.Id);
    }

    public async Task<Result<SplitExpenseResultDto>> RecordSplitExpenseAsync(CreateSplitExpenseDto dto)
    {
        if (dto.TotalAmount <= 0m)
            return Result<SplitExpenseResultDto>.Failure("Total split expense amount must be greater than zero.");

        if (dto.Allocations == null || dto.Allocations.Count == 0)
            return Result<SplitExpenseResultDto>.Failure("Select at least one active vehicle to split this expense across.");

        var distinctVehicleIds = dto.Allocations.Select(a => a.VehicleId).Distinct().ToList();
        if (distinctVehicleIds.Count != dto.Allocations.Count)
            return Result<SplitExpenseResultDto>.Failure("Duplicate vehicles are not allowed in a split expense allocation.");

        var vehiclesMap = await _dbContext.Vehicles
            .AsNoTracking()
            .Where(v => distinctVehicleIds.Contains(v.Id))
            .ToDictionaryAsync(v => v.Id, v => v.RegistrationNumber);

        foreach (var vid in distinctVehicleIds)
        {
            if (!vehiclesMap.ContainsKey(vid))
                return Result<SplitExpenseResultDto>.Failure($"Vehicle ID {vid} not found.");
        }

        decimal totalRounded = Math.Round(dto.TotalAmount, 2, MidpointRounding.AwayFromZero);
        var resolvedLines = new List<(int VehicleId, decimal Amount)>();
        bool isCustom = string.Equals(dto.SplitMode, "Custom", StringComparison.OrdinalIgnoreCase);

        if (isCustom)
        {
            foreach (var line in dto.Allocations)
            {
                decimal amt = Math.Round(line.CustomAmount ?? 0m, 2, MidpointRounding.AwayFromZero);
                if (amt <= 0m)
                    return Result<SplitExpenseResultDto>.Failure($"Custom split amount for vehicle {vehiclesMap[line.VehicleId]} must be greater than zero.");
                resolvedLines.Add((line.VehicleId, amt));
            }
            decimal sumCustom = resolvedLines.Sum(x => x.Amount);
            if (Math.Abs(sumCustom - totalRounded) > 0.001m)
                return Result<SplitExpenseResultDto>.Failure($"Custom split amounts (KES {sumCustom:N2}) must equal the total receipt amount (KES {totalRounded:N2}).");
        }
        else
        {
            // Equal split with exact cent distribution so child lines sum to totalRounded to the cent
            int count = dto.Allocations.Count;
            long totalCents = (long)Math.Round(totalRounded * 100m, 0, MidpointRounding.AwayFromZero);
            long baseCents = totalCents / count;
            long remainderCents = totalCents % count;

            for (int i = 0; i < count; i++)
            {
                long cents = baseCents + (i < remainderCents ? 1 : 0);
                resolvedLines.Add((dto.Allocations[i].VehicleId, cents / 100m));
            }
        }

        string batchRef = $"SPLIT-{dto.ExpenseDate:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        string baseDesc = string.IsNullOrWhiteSpace(dto.Description) ? $"{dto.Category} (Shared Split)" : dto.Description.Trim();
        string baseRef = string.IsNullOrWhiteSpace(dto.Reference)
            ? batchRef
            : $"{dto.Reference.Trim()} [{batchRef}]";
        if (baseRef.Length > 100) baseRef = batchRef;

        var isRelational = _dbContext.Database.IsRelational();
        var manageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var transaction = manageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            var createdExpenses = new List<ExpenseDto>();
            for (int i = 0; i < resolvedLines.Count; i++)
            {
                var (vehId, lineAmt) = resolvedLines[i];
                string lineNotes = string.IsNullOrWhiteSpace(dto.Notes)
                    ? $"[Split {i + 1}/{resolvedLines.Count} • {batchRef}]"
                    : $"{dto.Notes.Trim()} [Split {i + 1}/{resolvedLines.Count} • {batchRef}]";

                var childRes = await RecordExpenseAsync(new CreateExpenseDto(
                    Scope: ExpenseScope.Vehicle,
                    VehicleId: vehId,
                    Category: dto.Category,
                    Amount: lineAmt,
                    ExpenseDate: dto.ExpenseDate,
                    Description: $"{baseDesc} (Split {i + 1}/{resolvedLines.Count})",
                    PaymentMethod: dto.PaymentMethod,
                    Supplier: dto.Supplier,
                    Reference: baseRef,
                    ReceiptPath: dto.ReceiptPath,
                    Notes: lineNotes
                ));

                if (!childRes.IsSuccess || childRes.Value == null)
                {
                    if (transaction != null) await transaction.RollbackAsync();
                    return Result<SplitExpenseResultDto>.Failure(childRes.ErrorMessage ?? "Failed to record split expense line.");
                }

                createdExpenses.Add(childRes.Value);
            }

            string breakdown = string.Join(", ", resolvedLines.Select(l => $"{vehiclesMap[l.VehicleId]}: KES {l.Amount:N2}"));
            await _auditService.LogAsync(
                action: "SplitExpenseAllocated",
                entity: "Expense",
                entityId: batchRef,
                oldValue: null,
                newValue: $"KES {totalRounded:N2} across {resolvedLines.Count} vehicles",
                description: $"Split {dto.Category} expense '{baseDesc}' (KES {totalRounded:N2}, {dto.SplitMode}) across {resolvedLines.Count} vehicles ({breakdown}) [Group: {batchRef}].");

            if (transaction != null) await transaction.CommitAsync();

            return Result<SplitExpenseResultDto>.Success(new SplitExpenseResultDto(
                AllocationGroupId: batchRef,
                TotalAmount: totalRounded,
                VehicleCount: createdExpenses.Count,
                Expenses: createdExpenses
            ));
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync();
            return Result<SplitExpenseResultDto>.Failure($"Failed to split expense across vehicles: {ex.Message}");
        }
    }

    private static string ResolveExpenseAccount(ExpenseCategory category) => category switch
    {
        ExpenseCategory.Fuel => AccountingCodes.FuelAndOperatingCosts,
        ExpenseCategory.Maintenance or ExpenseCategory.Repairs or ExpenseCategory.Tyres or ExpenseCategory.SpareParts => AccountingCodes.RepairsAndMaintenance,
        ExpenseCategory.Insurance or ExpenseCategory.Licence or ExpenseCategory.Inspection => AccountingCodes.InsuranceAndLicensing,
        ExpenseCategory.DriverAllowance or ExpenseCategory.CarWash or ExpenseCategory.Cleaning or ExpenseCategory.Parking => AccountingCodes.VehicleOperatingExpenses,
        ExpenseCategory.BankAndMobileMoneyFees => AccountingCodes.BankAndMpesaCharges,
        _ => AccountingCodes.AdministrativeExpenses
    };

    private static string? ExtractAllocationGroupId(string? reference, string? notes)
    {
        foreach (var src in new[] { reference, notes })
        {
            if (string.IsNullOrWhiteSpace(src)) continue;
            int idx = src.IndexOf("SPLIT-", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                int end = idx;
                while (end < src.Length && (char.IsLetterOrDigit(src[end]) || src[end] == '-')) end++;
                if (end > idx + 6) return src[idx..end].ToUpperInvariant();
            }
        }
        return null;
    }

    public async Task<Result<ExpenseDto>> GetExpenseByIdAsync(int id)
    {
        var e = await _dbContext.Expenses
            .Include(e => e.Vehicle)
            .FirstOrDefaultAsync(e => e.Id == id);

        if (e == null)
            return Result<ExpenseDto>.Failure("Expense not found.");

        var maint = await _dbContext.MaintenanceRecords.FirstOrDefaultAsync(m => m.ExpenseId == e.Id);
        bool isSettled = await _dbContext.JournalEntries.AnyAsync(j => j.IdempotencyKey == $"EXPENSE_SETTLE:{e.Id}");

        return Result<ExpenseDto>.Success(new ExpenseDto(
            Id: e.Id,
            Scope: e.ExpenseScope,
            VehicleId: e.VehicleId,
            VehicleRegistration: e.Vehicle?.RegistrationNumber,
            Category: e.Category,
            Amount: e.Amount,
            ExpenseDate: e.ExpenseDate,
            Description: e.Description,
            PaymentMethod: e.PaymentMethod,
            Supplier: e.Supplier,
            Reference: e.Reference,
            ReceiptPath: e.ReceiptPath,
            Notes: e.Notes,
            Status: e.Status,
            VoidReason: e.VoidReason,
            VoidedBy: e.VoidedBy,
            VoidedAt: e.VoidedAt,
            OdometerReading: e.OdometerReading,
            FuelLitres: e.FuelLitres,
            PricePerLitre: e.PricePerLitre,
            MaintenanceRecordId: maint?.Id,
            CreatedAt: e.CreatedAt,
            IsCreditSettled: isSettled,
            AllocationGroupId: ExtractAllocationGroupId(e.Reference, e.Notes)
        ));
    }

    public async Task<IReadOnlyList<ExpenseDto>> GetExpensesAsync(ExpenseFilterDto filter)
    {
        var query = _dbContext.Expenses
            .Include(e => e.Vehicle)
            .AsQueryable();

        if (!filter.IncludeVoided)
            query = query.Where(e => e.Status == ExpenseStatus.Active);

        if (filter.Scope.HasValue)
            query = query.Where(e => e.ExpenseScope == filter.Scope.Value);

        if (filter.VehicleId.HasValue)
            query = query.Where(e => e.VehicleId == filter.VehicleId.Value);

        if (filter.Category.HasValue)
            query = query.Where(e => e.Category == filter.Category.Value);

        if (filter.StartDate.HasValue)
            query = query.Where(e => e.ExpenseDate >= filter.StartDate.Value.Date);

        if (filter.EndDate.HasValue)
            query = query.Where(e => e.ExpenseDate <= filter.EndDate.Value.Date.AddDays(1).AddTicks(-1));

        if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
        {
            var term = filter.SearchTerm.Trim();
            query = query.Where(e => e.Description.Contains(term)
                                  || (e.Supplier != null && e.Supplier.Contains(term))
                                  || (e.Reference != null && e.Reference.Contains(term))
                                  || (e.Vehicle != null && e.Vehicle.RegistrationNumber.Contains(term)));
        }

        var expenses = await query
            .OrderByDescending(e => e.ExpenseDate)
            .ThenByDescending(e => e.Id)
            .ToListAsync();

        var maintenanceMap = await _dbContext.MaintenanceRecords
            .Where(m => m.ExpenseId != null)
            .ToDictionaryAsync(m => m.ExpenseId!.Value, m => m.Id);

        var settledKeys = await _dbContext.JournalEntries
            .Where(j => j.IdempotencyKey != null && j.IdempotencyKey.StartsWith("EXPENSE_SETTLE:"))
            .Select(j => j.IdempotencyKey!)
            .ToListAsync();
        var settledSet = settledKeys.ToHashSet();

        return [.. expenses.Select(e => new ExpenseDto(
            Id: e.Id,
            Scope: e.ExpenseScope,
            VehicleId: e.VehicleId,
            VehicleRegistration: e.Vehicle?.RegistrationNumber,
            Category: e.Category,
            Amount: e.Amount,
            ExpenseDate: e.ExpenseDate,
            Description: e.Description,
            PaymentMethod: e.PaymentMethod,
            Supplier: e.Supplier,
            Reference: e.Reference,
            ReceiptPath: e.ReceiptPath,
            Notes: e.Notes,
            Status: e.Status,
            VoidReason: e.VoidReason,
            VoidedBy: e.VoidedBy,
            VoidedAt: e.VoidedAt,
            OdometerReading: e.OdometerReading,
            FuelLitres: e.FuelLitres,
            PricePerLitre: e.PricePerLitre,
            MaintenanceRecordId: maintenanceMap.TryGetValue(e.Id, out int mId) ? mId : null,
            CreatedAt: e.CreatedAt,
            IsCreditSettled: settledSet.Contains($"EXPENSE_SETTLE:{e.Id}"),
            AllocationGroupId: ExtractAllocationGroupId(e.Reference, e.Notes)
        ))];
    }

    /// <summary>
    /// Financial aggregations. Invariant: strictly evaluates Active expenses only.
    /// </summary>
    public async Task<ExpenseSummaryDto> GetExpenseSummaryAsync(DateTime startDate, DateTime endDate, int? vehicleId = null)
    {
        var start = startDate.Date;
        var end = endDate.Date.AddDays(1).AddTicks(-1);

        var query = _dbContext.Expenses
            .Where(e => e.Status == ExpenseStatus.Active && e.ExpenseDate >= start && e.ExpenseDate <= end);

        if (vehicleId.HasValue)
        {
            query = query.Where(e => e.VehicleId == vehicleId.Value);
        }

        var expenses = await query.ToListAsync();

        decimal vehicleTotal = expenses.Where(e => e.ExpenseScope == ExpenseScope.Vehicle).Sum(e => e.Amount);
        decimal fleetGeneralTotal = expenses.Where(e => e.ExpenseScope == ExpenseScope.FleetGeneral).Sum(e => e.Amount);
        decimal total = vehicleTotal + fleetGeneralTotal;

        var breakdown = expenses
            .GroupBy(e => e.Category.ToString())
            .ToDictionary(g => g.Key, g => g.Sum(e => e.Amount));

        return new ExpenseSummaryDto(
            TotalExpenses: total,
            VehicleExpenses: vehicleTotal,
            FleetGeneralExpenses: fleetGeneralTotal,
            CategoryBreakdown: breakdown
        );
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
}
