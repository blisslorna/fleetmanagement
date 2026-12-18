using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.BankIntegration;
using FleetLedger.Infrastructure.BankIntegration.Parsers;
using FleetLedger.Infrastructure.Data;

namespace FleetLedger.Infrastructure.Services;

public partial class BankReconciliationService(
    FleetLedgerDbContext dbContext,
    BankStatementParserFactory parserFactory,
    IPaymentResolutionService paymentResolutionService,
    IDriverService driverService,
    IPaymentAllocationService paymentAllocationService,
    INotificationService notificationService,
    ISubledgerAccountingService? subledgerService = null,
    IExpenseService? expenseService = null,
    IJournalService? journalService = null) : IBankReconciliationService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly BankStatementParserFactory _parserFactory = parserFactory;
    private readonly IPaymentResolutionService _paymentResolutionService = paymentResolutionService;
    private readonly IDriverService _driverService = driverService;
    private readonly IPaymentAllocationService _paymentAllocationService = paymentAllocationService;
    private readonly INotificationService _notificationService = notificationService;
    private readonly IJournalService _journalService = journalService
        ?? new JournalService(dbContext, new AuditService(dbContext));
    private readonly ISubledgerAccountingService _subledgerService = subledgerService
        ?? new SubledgerAccountingService(dbContext, journalService ?? new JournalService(dbContext, new AuditService(dbContext)), new AuditService(dbContext));
    private readonly IExpenseService _expenseService = expenseService
        ?? new ExpenseService(dbContext, new AuditService(dbContext), journalService ?? new JournalService(dbContext, new AuditService(dbContext)));

    [GeneratedRegex(@"[^\w\s]")]
    private static partial Regex NonWordCharRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultipleWhitespaceRegex();

    public async Task<BankImportBatchSummaryDto> ImportStatementAsync(
        Stream stream,
        string fileName,
        string bankProfileKey,
        string importedBy,
        CancellationToken cancellationToken = default)
    {
        var profile = PredefinedBankProfiles.GetByKey(bankProfileKey);
        var parser = _parserFactory.GetParserForProfile(bankProfileKey);

        var parseResult = await parser.ParseAsync(stream, fileName, profile, cancellationToken);
        var allRows = parseResult.ValidRows.Concat(parseResult.PartialRows).ToList();

        return await ProcessImportedRowsAsync(
            allRows: allRows,
            bankName: profile.BankName,
            fileName: fileName,
            sourceType: PaymentSourceType.BankStatement,
            importedBy: importedBy,
            cancellationToken: cancellationToken);
    }

    public async Task<IncomingPaymentResultDto> ProcessIncomingBankPaymentAsync(
        IncomingBankPaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.DepositorName))
        {
            throw new ArgumentException("Depositor name is required for bank payment processing.", nameof(request));
        }

        if (request.Amount <= 0)
        {
            throw new ArgumentException("Payment amount must be greater than zero.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.Reference))
        {
            throw new ArgumentException("External transaction reference is required for idempotent bank payment processing.", nameof(request));
        }

        var refCode = request.Reference.Trim();
        var bankName = !string.IsNullOrWhiteSpace(request.BankName) ? request.BankName.Trim() : "Equity Bank";
        var sourceChannel = !string.IsNullOrWhiteSpace(request.SourceChannel)
            ? request.SourceChannel.Trim()
            : bankName;

        // Idempotency check: see if transaction with this (SourceChannel, ExternalTransactionReference) already exists
        var existingTx = await _dbContext.BankTransactions
            .Include(t => t.Payment)
                .ThenInclude(p => p!.Driver)
            .Include(t => t.Payment)
                .ThenInclude(p => p!.Vehicle)
            .FirstOrDefaultAsync(t =>
                (t.SourceChannel == sourceChannel && t.ExternalTransactionReference == refCode) ||
                t.ExternalTransactionReference == refCode, cancellationToken);

        if (existingTx != null)
        {
            var existingDriverName = existingTx.Payment?.Driver?.FullName ?? existingTx.DepositorName;
            var existingReg = existingTx.Payment?.Vehicle?.RegistrationNumber;
            return new IncomingPaymentResultDto(
                AutoMatched: existingTx.Status == BankTransactionStatus.AutoReconciled || existingTx.Status == BankTransactionStatus.Confirmed,
                BankTransactionId: existingTx.Id,
                PaymentId: existingTx.PaymentId,
                DepositorName: existingTx.DepositorName,
                Amount: existingTx.Amount,
                DriverName: existingDriverName,
                VehicleRegistration: existingReg,
                Status: existingTx.Status.ToString(),
                Message: "Transaction reference already processed."
            );
        }

        var normalizedDepositor = NormalizeDepositor(request.DepositorName);
        var (txDate, txTime) = ResolveEatTransactionTimestamp(request.Date, request.TransTime);
        var fingerprint = ComputeFingerprint(bankName, txDate, txTime, request.Amount, normalizedDepositor, request.AccountNumber);

        // Ensure we have a default Bank API Stream batch
        var apiBatch = await _dbContext.BankImportBatches
            .FirstOrDefaultAsync(b => b.BatchReference == "BATCH-LIVE-BANK-API", cancellationToken);
        if (apiBatch == null)
        {
            apiBatch = new BankImportBatch
            {
                BatchReference = "BATCH-LIVE-BANK-API",
                BankName = "Direct Bank API Feed",
                FileName = "Direct_API_Stream",
                ImportedBy = "BankAPI",
                TotalRecords = 0,
                CreatedAt = DateTime.UtcNow
            };
            _dbContext.BankImportBatches.Add(apiBatch);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        var bankTx = new BankTransaction
        {
            BatchId = apiBatch.Id,
            ExternalTransactionReference = refCode,
            SourceChannel = sourceChannel,
            TransactionFingerprint = fingerprint,
            TransactionDate = txDate,
            TransactionTime = txTime,
            Amount = request.Amount,
            TransactionFee = Math.Max(0m, request.TransactionFee),
            ExternalAccountBalance = request.ExternalAccountBalance,
            Currency = "KES",
            Direction = request.IsDebit ? TransactionDirection.Debit : TransactionDirection.Credit,
            TransactionType = request.IsDebit ? BankTransactionType.Withdrawal : BankTransactionType.Deposit,
            SourceType = PaymentSourceType.BankStatement,
            DepositorName = request.DepositorName.Trim(),
            OriginalDepositorName = request.DepositorName.Trim(),
            NormalizedDepositorName = normalizedDepositor,
            RawNarration = request.RawNarration ?? $"Bank Transfer from {request.DepositorName}",
            RawMessage = request.RawNarration,
            BankName = bankName,
            AccountNumber = request.AccountNumber ?? request.BillRefNumber
        };

        // 1. Direction Guard: Never feed outgoing debits into remittance allocation
        if (request.IsDebit)
        {
            bankTx.Status = BankTransactionStatus.PendingReview;
            bankTx.ReviewReason = ReconciliationReviewReason.None;
            bankTx.ReviewReasonExplanation = "Outgoing debit/transfer detected — route to Driver Loan Disbursement (1130), Driver Savings Withdrawal (2130), Owner Withdrawal, or Expense.";
            _dbContext.BankTransactions.Add(bankTx);
            await _dbContext.SaveChangesAsync(cancellationToken);

            return new IncomingPaymentResultDto(
                AutoMatched: false,
                BankTransactionId: bankTx.Id,
                PaymentId: null,
                DepositorName: request.DepositorName,
                Amount: request.Amount,
                DriverName: null,
                VehicleRegistration: null,
                Status: "PendingReview",
                Message: bankTx.ReviewReasonExplanation
            );
        }

        // Resolve driver and active vehicle
        var resolution = await _paymentResolutionService.ResolvePaymentAsync(new PaymentResolutionRequestDto(
            BankTransactionId: null,
            TransactionDate: txDate,
            Amount: request.Amount,
            DepositorName: request.DepositorName.Trim(),
            RawTransactionReference: $"{refCode} {request.BillRefNumber} {request.RawNarration}".Trim()
        ));

        bankTx.AutomatedResolutionStatus = resolution.Status;

        // Tier 1: Structured M-Pesa/Bank Reference Tagging ({REG}-LOAN, DLN-{REG}, {REG}-SAV, SAV-{REG}, {REG}-REM, or {REG})
        string tagSource = $"{refCode} {request.BillRefNumber} {request.AccountNumber} {request.RawNarration}".ToUpperInvariant();
        string compactTag = tagSource.Replace(" ", string.Empty);
        string? billCompact = request.BillRefNumber?.Replace(" ", string.Empty).ToUpperInvariant();

        var vehicles = await _dbContext.Vehicles.AsNoTracking().ToListAsync(cancellationToken);
        Vehicle? taggedVehicle = null;
        BankDepositPurpose? explicitPurpose = null;

        foreach (var v in vehicles)
        {
            string normReg = v.RegistrationNumber.Replace(" ", string.Empty).ToUpperInvariant();
            if (string.IsNullOrEmpty(normReg)) continue;

            if (compactTag.Contains($"{normReg}-LOAN") || compactTag.Contains($"DLN-{normReg}"))
            {
                taggedVehicle = v;
                explicitPurpose = BankDepositPurpose.DriverLoanRepayment;
                break;
            }
            if (compactTag.Contains($"{normReg}-SAV") || compactTag.Contains($"SAV-{normReg}"))
            {
                taggedVehicle = v;
                explicitPurpose = BankDepositPurpose.DriverSavings;
                break;
            }
            if (compactTag.Contains($"{normReg}-REM") || billCompact == normReg)
            {
                taggedVehicle = v;
                explicitPurpose = BankDepositPurpose.VehicleRemittance;
                break;
            }
        }

        // Check PhoneNumber + exact target/arrears + zero loan guard if no explicit tag
        int? phoneMatchedDriverId = null;
        int? phoneMatchedVehicleId = null;
        string? phoneMatchedDriverName = null;
        string? phoneMatchedVehReg = null;
        bool exactTargetZeroLoanAutoRoute = false;

        if (!explicitPurpose.HasValue && !string.IsNullOrWhiteSpace(request.PhoneNumber))
        {
            string digits = new([.. request.PhoneNumber.Where(char.IsDigit)]);
            string tail = digits.Length >= 9 ? digits[^9..] : digits;
            if (tail.Length >= 9)
            {
                var phoneMatches = await _dbContext.Drivers
                    .AsNoTracking()
                    .Where(d => d.Status == DriverStatus.Active && d.PhoneNumber != null && d.PhoneNumber.EndsWith(tail))
                    .Take(2)
                    .ToListAsync(cancellationToken);

                if (phoneMatches.Count > 1)
                {
                    bankTx.Status = BankTransactionStatus.NeedsReview;
                    bankTx.AutomatedResolutionStatus = PaymentResolutionStatus.Ambiguous;
                    bankTx.ReviewReason = ReconciliationReviewReason.MultipleDriverCandidates;
                    bankTx.ReviewReasonExplanation = $"Phone suffix '{tail}' matches multiple active drivers ({string.Join(", ", phoneMatches.Select(d => d.FullName))}). Manual review required.";
                    try
                    {
                        _dbContext.BankTransactions.Add(bankTx);
                        await _dbContext.SaveChangesAsync(cancellationToken);
                    }
                    catch (DbUpdateException)
                    {
                        _dbContext.Entry(bankTx).State = EntityState.Detached;
                        var dup = await TryBuildDuplicateResultAsync(sourceChannel, refCode, cancellationToken);
                        if (dup != null) return dup;
                        throw;
                    }

                    await _notificationService.CreateReviewNotificationAsync(bankTx, bankTx.ReviewReasonExplanation);
                    return new IncomingPaymentResultDto(
                        AutoMatched: false,
                        BankTransactionId: bankTx.Id,
                        PaymentId: null,
                        DepositorName: request.DepositorName,
                        Amount: request.Amount,
                        DriverName: null,
                        VehicleRegistration: null,
                        Status: "NeedsAttention",
                        Message: bankTx.ReviewReasonExplanation);
                }

                var drvByPhone = phoneMatches.FirstOrDefault();
                if (drvByPhone != null)
                {
                    phoneMatchedDriverId = drvByPhone.Id;
                    phoneMatchedDriverName = drvByPhone.FullName;
                    var assign = await _dbContext.DriverVehicleAssignments
                        .Include(a => a.Vehicle)
                        .AsNoTracking()
                        .FirstOrDefaultAsync(a => a.DriverId == drvByPhone.Id && a.Status == AssignmentStatus.Active, cancellationToken);
                    if (assign != null)
                    {
                        phoneMatchedVehicleId = assign.VehicleId;
                        phoneMatchedVehReg = assign.Vehicle.RegistrationNumber;
                        decimal loanBal = await _dbContext.DriverLoans
                            .Where(l => l.DriverId == drvByPhone.Id && l.Status == LoanStatus.Active)
                            .SumAsync(l => l.OutstandingPrincipal, cancellationToken);

                        if (loanBal == 0m)
                        {
                            decimal todayTarget = assign.Vehicle.ExpectedDailyRemittance;
                            decimal openArrears = await _dbContext.DailyRemittances
                                .Where(r => r.VehicleId == assign.VehicleId
                                         && r.RemittanceDate <= txDate
                                         && (r.Status == DailyRemittanceStatus.Pending || r.Status == DailyRemittanceStatus.Underpaid))
                                .SumAsync(r => r.ExpectedAmount - r.CachedAllocatedAmount, cancellationToken);

                            if ((todayTarget > 0m && request.Amount == todayTarget) || (openArrears > 0m && request.Amount == openArrears))
                            {
                                explicitPurpose = BankDepositPurpose.VehicleRemittance;
                                exactTargetZeroLoanAutoRoute = true;
                            }
                        }
                    }
                }
            }
        }

        if (explicitPurpose.HasValue)
        {
            int? targetVehId = taggedVehicle?.Id ?? phoneMatchedVehicleId ?? resolution.VehicleId;
            int? targetDrvId = phoneMatchedDriverId ?? resolution.DriverId;
            if (!targetDrvId.HasValue && targetVehId.HasValue)
            {
                targetDrvId = await _dbContext.DriverVehicleAssignments
                    .Where(a => a.VehicleId == targetVehId.Value && a.Status == AssignmentStatus.Active)
                    .Select(a => (int?)a.DriverId)
                    .FirstOrDefaultAsync(cancellationToken);
            }

            bool canAutoRoute = true;
            int? autoLoanId = null;
            if (explicitPurpose == BankDepositPurpose.DriverLoanRepayment && targetDrvId.HasValue)
            {
                autoLoanId = await _dbContext.DriverLoans
                    .Where(l => l.DriverId == targetDrvId.Value && l.Status == LoanStatus.Active && l.OutstandingPrincipal > 0m)
                    .OrderBy(l => l.DisbursementDate)
                    .Select(l => (int?)l.Id)
                    .FirstOrDefaultAsync(cancellationToken);
                if (!autoLoanId.HasValue) canAutoRoute = false;
            }
            else if (explicitPurpose == BankDepositPurpose.VehicleRemittance && (!targetDrvId.HasValue || !targetVehId.HasValue))
            {
                canAutoRoute = false;
            }
            else if (explicitPurpose == BankDepositPurpose.DriverSavings && !targetDrvId.HasValue)
            {
                canAutoRoute = false;
            }

            if (canAutoRoute)
            {
                await using var tx = _dbContext.Database.IsRelational() && _dbContext.Database.CurrentTransaction == null
                    ? await _dbContext.Database.BeginTransactionAsync(cancellationToken)
                    : null;
                try
                {
                    bankTx.Status = BankTransactionStatus.MatchedPendingConfirmation;
                    _dbContext.BankTransactions.Add(bankTx);
                    await _dbContext.SaveChangesAsync(cancellationToken);

                    var routeRes = await RouteDepositAsync(new RouteBankDepositDto(
                        BankTransactionId: bankTx.Id,
                        Purpose: explicitPurpose.Value,
                        DriverId: targetDrvId,
                        VehicleId: targetVehId,
                        DriverLoanId: autoLoanId,
                        Reason: exactTargetZeroLoanAutoRoute
                            ? "Tier-1 Auto-Route: Phone + exact target match (0 active driver loan)"
                            : $"Tier-1 Auto-Route: Explicit tag ({explicitPurpose.Value})",
                        OverriddenBy: "AutoRouter"), cancellationToken);

                    if (tx != null) await tx.CommitAsync(cancellationToken);

                    return new IncomingPaymentResultDto(
                        AutoMatched: true,
                        BankTransactionId: bankTx.Id,
                        PaymentId: routeRes.PaymentId,
                        DepositorName: request.DepositorName,
                        Amount: request.Amount,
                        DriverName: phoneMatchedDriverName ?? resolution.DriverName,
                        VehicleRegistration: taggedVehicle?.RegistrationNumber ?? phoneMatchedVehReg ?? resolution.VehicleRegistrationNumber,
                        Status: "AutoReconciled",
                        Message: routeRes.Summary
                    );
                }
                catch (DbUpdateException)
                {
                    if (tx != null) await tx.RollbackAsync(cancellationToken);
                    _dbContext.Entry(bankTx).State = EntityState.Detached;
                    var dup = await TryBuildDuplicateResultAsync(sourceChannel, refCode, cancellationToken);
                    if (dup != null) return dup;
                    throw;
                }
                catch
                {
                    if (tx != null) await tx.RollbackAsync(cancellationToken);
                    throw;
                }
            }
        }

        if (resolution.Status == PaymentResolutionStatus.Matched && resolution.DriverId.HasValue && resolution.VehicleId.HasValue)
        {
            var requireManualSetting = await _dbContext.SystemSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.SettingKey == "RequireManualDepositRouting", cancellationToken);
            bool requireManualRouting = requireManualSetting == null ||
                !bool.TryParse(requireManualSetting.SettingValue, out bool parsedManual) ||
                parsedManual;

            var autoConfirmSetting = await _dbContext.SystemSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.SettingKey == "AutoConfirmConfidenceThreshold", cancellationToken);
            int effectiveAutoConfirmThreshold = autoConfirmSetting != null && int.TryParse(autoConfirmSetting.SettingValue, out int act)
                ? act
                : 95;
            bool isExactAliasMatch = resolution.DriverAliasId.HasValue;
            int computedConfidence = isExactAliasMatch
                ? 100
                : ComputeMatchConfidencePercent(request.DepositorName, resolution.MatchedAlias ?? resolution.DriverName);
            bool meetsConfidenceThreshold = computedConfidence >= effectiveAutoConfirmThreshold;

            decimal activeLoanBal = await _dbContext.DriverLoans
                .Where(l => l.DriverId == resolution.DriverId.Value && l.Status == LoanStatus.Active)
                .SumAsync(l => l.OutstandingPrincipal, cancellationToken);

            // Auto-reconcile immediately only when manual routing is disabled, confidence meets threshold, and no active driver loan requires split review
            if (!requireManualRouting && meetsConfidenceThreshold && activeLoanBal == 0m)
            {
                await using var tx = _dbContext.Database.IsRelational() && _dbContext.Database.CurrentTransaction == null
                    ? await _dbContext.Database.BeginTransactionAsync(cancellationToken)
                    : null;
                try
                {
                    bankTx.Status = BankTransactionStatus.MatchedPendingConfirmation;
                    bankTx.FinalResolutionStatus = PaymentResolutionStatus.Matched;
                    _dbContext.BankTransactions.Add(bankTx);
                    await _dbContext.SaveChangesAsync(cancellationToken);

                    var routeRes = await RouteDepositAsync(new RouteBankDepositDto(
                        BankTransactionId: bankTx.Id,
                        Purpose: BankDepositPurpose.VehicleRemittance,
                        DriverId: resolution.DriverId.Value,
                        VehicleId: resolution.VehicleId.Value,
                        DriverLoanId: null,
                        Reason: $"Auto-Matched via depositor alias '{resolution.MatchedAlias ?? request.DepositorName}'",
                        OverriddenBy: "AutoRouter"), cancellationToken);

                    if (tx != null) await tx.CommitAsync(cancellationToken);

                    return new IncomingPaymentResultDto(
                        AutoMatched: true,
                        BankTransactionId: bankTx.Id,
                        PaymentId: routeRes.PaymentId,
                        DepositorName: request.DepositorName,
                        Amount: request.Amount,
                        DriverName: resolution.DriverName,
                        VehicleRegistration: resolution.VehicleRegistrationNumber,
                        Status: "AutoReconciled",
                        Message: routeRes.Summary
                    );
                }
                catch (DbUpdateException)
                {
                    if (tx != null) await tx.RollbackAsync(cancellationToken);
                    _dbContext.Entry(bankTx).State = EntityState.Detached;
                    var dup = await TryBuildDuplicateResultAsync(sourceChannel, refCode, cancellationToken);
                    if (dup != null) return dup;
                    throw;
                }
                catch
                {
                    if (tx != null) await tx.RollbackAsync(cancellationToken);
                    throw;
                }
            }

            string loanGuardMsg = activeLoanBal > 0m
                ? $"Matched Driver '{resolution.DriverName}' ({resolution.VehicleRegistrationNumber}) via alias '{resolution.MatchedAlias ?? request.DepositorName}', who also has an active driver loan (KES {activeLoanBal:N2}). Please review or split allocation."
                : $"Matched Driver '{resolution.DriverName}' ({resolution.VehicleRegistrationNumber}) via alias '{resolution.MatchedAlias ?? request.DepositorName}'. Confirm deposit purpose to credit ledger.";

            bankTx.Status = BankTransactionStatus.MatchedPendingConfirmation;
            bankTx.FinalResolutionStatus = PaymentResolutionStatus.Matched;
            bankTx.ReviewReason = ReconciliationReviewReason.None;
            bankTx.ReviewReasonExplanation = loanGuardMsg;
            try
            {
                _dbContext.BankTransactions.Add(bankTx);
                await _dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                _dbContext.Entry(bankTx).State = EntityState.Detached;
                var dup = await TryBuildDuplicateResultAsync(sourceChannel, refCode, cancellationToken);
                if (dup != null) return dup;
                throw;
            }

            _dbContext.PaymentMatchReviews.Add(new PaymentMatchReview
            {
                BankTransactionId = bankTx.Id,
                CandidateDriverId = resolution.DriverId.Value,
                AssignedDriverId = resolution.DriverId.Value,
                AssignedVehicleId = resolution.VehicleId.Value,
                ConfidenceScore = 100m,
                ReviewType = ReviewType.AutoMatched,
                ReviewedBy = "System",
                ReasonOrNotes = loanGuardMsg
            });
            await _dbContext.SaveChangesAsync(cancellationToken);

            return new IncomingPaymentResultDto(
                AutoMatched: false,
                BankTransactionId: bankTx.Id,
                PaymentId: null,
                DepositorName: request.DepositorName,
                Amount: request.Amount,
                DriverName: resolution.DriverName,
                VehicleRegistration: resolution.VehicleRegistrationNumber,
                Status: "MatchedPendingConfirmation",
                Message: loanGuardMsg
            );
        }
        else if (resolution.Status == PaymentResolutionStatus.DriverMatchedVehicleUnresolved ||
                 resolution.Status == PaymentResolutionStatus.Ambiguous)
        {
            bankTx.Status = BankTransactionStatus.NeedsReview;
            bankTx.ReviewReason = resolution.Status == PaymentResolutionStatus.Ambiguous
                ? ReconciliationReviewReason.MultipleDriverCandidates
                : ReconciliationReviewReason.DriverFoundVehicleUnresolved;
            bankTx.ReviewReasonExplanation = resolution.ResolutionExplanation;
            try
            {
                _dbContext.BankTransactions.Add(bankTx);
                await _dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                _dbContext.Entry(bankTx).State = EntityState.Detached;
                var dup = await TryBuildDuplicateResultAsync(sourceChannel, refCode, cancellationToken);
                if (dup != null) return dup;
                throw;
            }

            await _notificationService.CreateReviewNotificationAsync(bankTx, bankTx.ReviewReasonExplanation);

            return new IncomingPaymentResultDto(
                AutoMatched: false,
                BankTransactionId: bankTx.Id,
                PaymentId: null,
                DepositorName: request.DepositorName,
                Amount: request.Amount,
                DriverName: resolution.DriverName,
                VehicleRegistration: null,
                Status: "NeedsAttention",
                Message: resolution.ResolutionExplanation
            );
        }
        else
        {
            // UNMATCHED: Requires owner attention
            bankTx.Status = BankTransactionStatus.NeedsReview;
            bankTx.ReviewReason = ReconciliationReviewReason.UnknownDriver;
            bankTx.ReviewReasonExplanation = $"Depositor '{request.DepositorName}' does not match any registered driver. Action required by owner.";
            try
            {
                _dbContext.BankTransactions.Add(bankTx);
                await _dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                _dbContext.Entry(bankTx).State = EntityState.Detached;
                var dup = await TryBuildDuplicateResultAsync(sourceChannel, refCode, cancellationToken);
                if (dup != null) return dup;
                throw;
            }

            await _notificationService.CreateReviewNotificationAsync(bankTx, bankTx.ReviewReasonExplanation);

            return new IncomingPaymentResultDto(
                AutoMatched: false,
                BankTransactionId: bankTx.Id,
                PaymentId: null,
                DepositorName: request.DepositorName,
                Amount: request.Amount,
                DriverName: null,
                VehicleRegistration: null,
                Status: "NeedsAttention",
                Message: $"Payment of KES {request.Amount:N2} received from '{request.DepositorName}', but depositor does not match any known driver. Placed in 'Needs Attention' for owner assignment."
            );
        }
    }

    private async Task<IncomingPaymentResultDto?> TryBuildDuplicateResultAsync(
        string sourceChannel,
        string refCode,
        CancellationToken cancellationToken)
    {
        var existingTx = await _dbContext.BankTransactions
            .AsNoTracking()
            .Include(t => t.Payment)
                .ThenInclude(p => p!.Driver)
            .Include(t => t.Payment)
                .ThenInclude(p => p!.Vehicle)
            .FirstOrDefaultAsync(t =>
                (t.SourceChannel == sourceChannel && t.ExternalTransactionReference == refCode) ||
                t.ExternalTransactionReference == refCode, cancellationToken);

        if (existingTx == null) return null;

        return new IncomingPaymentResultDto(
            AutoMatched: existingTx.Status == BankTransactionStatus.AutoReconciled || existingTx.Status == BankTransactionStatus.Confirmed,
            BankTransactionId: existingTx.Id,
            PaymentId: existingTx.PaymentId,
            DepositorName: existingTx.DepositorName,
            Amount: existingTx.Amount,
            DriverName: existingTx.Payment?.Driver?.FullName ?? existingTx.DepositorName,
            VehicleRegistration: existingTx.Payment?.Vehicle?.RegistrationNumber,
            Status: existingTx.Status.ToString(),
            Message: "Transaction reference already processed.");
    }



    private async Task<BankImportBatchSummaryDto> ProcessImportedRowsAsync(
        List<RawParsedRowDto> allRows,
        string bankName,
        string fileName,
        PaymentSourceType sourceType,
        string importedBy,
        CancellationToken cancellationToken)
    {
        // 1. Create Import Batch Record
        var batchRef = $"BATCH-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString()[..6].ToUpperInvariant()}";
        var batch = new BankImportBatch
        {
            BatchReference = batchRef,
            BankName = bankName,
            FileName = fileName,
            ImportedBy = importedBy,
            SourceType = ImportSourceType.Csv,
            TotalRecords = allRows.Count,
            Status = ImportBatchStatus.Processing
        };

        _dbContext.BankImportBatches.Add(batch);
        await _dbContext.SaveChangesAsync(cancellationToken);

        int newImported = 0;
        int duplicatesSkipped = 0;
        int debitChargesSkipped = 0;
        int matchedPendingCount = 0;
        int needsReviewCount = 0;
        int unmatchedCount = 0;
        int autoReconciledCount = 0;

        // Collect NeedsReview transactions to notify after save (need their IDs)
        var needsReviewTransactions = new List<(BankTransaction tx, string reason)>();

        // Cache existing references and fingerprints to optimize batch processing
        var existingRefs = (await _dbContext.BankTransactions
            .Where(t => t.BankName == bankName && !string.IsNullOrEmpty(t.ExternalTransactionReference))
            .Select(t => t.ExternalTransactionReference)
            .ToListAsync(cancellationToken))
            .ToHashSet();

        var existingFingerprints = (await _dbContext.BankTransactions
            .Select(t => t.TransactionFingerprint)
            .ToListAsync(cancellationToken))
            .ToHashSet();

        var requireManualSetting = await _dbContext.SystemSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.SettingKey == "RequireManualDepositRouting", cancellationToken);
        bool requireManualRouting = requireManualSetting != null && bool.TryParse(requireManualSetting.SettingValue, out bool rm) && rm;

        var autoConfirmSetting = await _dbContext.SystemSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.SettingKey == "AutoConfirmConfidenceThreshold", cancellationToken);
        int? autoConfirmThreshold = autoConfirmSetting != null && int.TryParse(autoConfirmSetting.SettingValue, out int act) ? act : null;

        var newTransactions = new List<BankTransaction>();

        foreach (var row in allRows)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var normalizedDepositor = NormalizeDepositor(row.DepositorName);
            var fingerprint = ComputeFingerprint(
                bankName,
                row.Date,
                row.Time,
                row.Amount,
                normalizedDepositor,
                row.AccountNumber);

            // Classification 0: Parse / Validation Error
            if (row.Confidence == ParseConfidence.Invalid || row.Amount <= 0m || string.IsNullOrWhiteSpace(row.DepositorName))
            {
                var errorReason = row.Amount <= 0m
                    ? "Invalid amount: Transaction amount must be greater than zero."
                    : string.IsNullOrWhiteSpace(row.DepositorName)
                        ? "Missing depositor: Statement row missing depositor name."
                        : row.ParseWarning ?? "Invalid parse: Transaction could not be parsed reliably.";

                var errorReviewReason = row.Amount <= 0m
                    ? ReconciliationReviewReason.InvalidAmount
                    : string.IsNullOrWhiteSpace(row.DepositorName)
                        ? ReconciliationReviewReason.MissingDepositorName
                        : ReconciliationReviewReason.ParseError;

                var errTx = new BankTransaction
                {
                    BatchId = batch.Id,
                    ExternalTransactionReference = string.IsNullOrWhiteSpace(row.ExternalReference) ? $"INV-{Guid.NewGuid().ToString()[..8].ToUpperInvariant()}" : row.ExternalReference,
                    TransactionFingerprint = fingerprint,
                    TransactionDate = row.Date == DateTime.MinValue ? DateTime.Today : row.Date,
                    TransactionTime = row.Time,
                    Amount = row.Amount,
                    Currency = "KES",
                    Direction = row.Direction,
                    TransactionType = row.TransactionType,
                    SourceType = sourceType,
                    DepositorName = string.IsNullOrWhiteSpace(row.DepositorName) ? "Unknown Depositor" : row.DepositorName,
                    OriginalDepositorName = row.DepositorName,
                    NormalizedDepositorName = normalizedDepositor,
                    RawNarration = row.RawNarration,
                    RawMessage = row.RawNarration,
                    BankName = bankName,
                    AccountNumber = row.AccountNumber,
                    Status = BankTransactionStatus.NeedsReview,
                    ReviewReason = errorReviewReason,
                    ReviewReasonExplanation = errorReason
                };

                newTransactions.Add(errTx);
                existingFingerprints.Add(fingerprint);
                if (!string.IsNullOrWhiteSpace(errTx.ExternalTransactionReference)) existingRefs.Add(errTx.ExternalTransactionReference);
                newImported++;
                needsReviewCount++;
                needsReviewTransactions.Add((errTx, errorReason));
                continue;
            }

            // Level 1: Exact Reference Deduplication
            if (!string.IsNullOrWhiteSpace(row.ExternalReference) &&
                !row.ExternalReference.StartsWith("REF-R", StringComparison.OrdinalIgnoreCase) &&
                !row.ExternalReference.StartsWith("SMS-", StringComparison.OrdinalIgnoreCase) &&
                existingRefs.Contains(row.ExternalReference))
            {
                duplicatesSkipped++;
                continue;
            }

            // Level 2: Fingerprint Deduplication Candidate Check
            bool fingerprintExists = existingFingerprints.Contains(fingerprint);

            var bankTx = new BankTransaction
            {
                BatchId = batch.Id,
                ExternalTransactionReference = row.ExternalReference,
                TransactionFingerprint = fingerprint,
                TransactionDate = row.Date,
                TransactionTime = row.Time,
                Amount = row.Amount,
                Currency = "KES",
                Direction = row.Direction,
                TransactionType = row.TransactionType,
                SourceType = sourceType,
                DepositorName = row.DepositorName,
                OriginalDepositorName = row.DepositorName,
                NormalizedDepositorName = normalizedDepositor,
                RawNarration = row.RawNarration,
                RawMessage = row.RawNarration,
                BankName = bankName,
                AccountNumber = row.AccountNumber
            };

            // Classification 1: Debit / Bank Charge
            if (row.Direction == TransactionDirection.Debit)
            {
                bankTx.Status = BankTransactionStatus.Ignored;
                bankTx.TransactionType = BankTransactionType.BankCharge;
                bankTx.ReviewReason = ReconciliationReviewReason.None;
                bankTx.ManualCorrectionReason = "Bank charge / withdrawal fee automatically excluded from remittance matching.";
                debitChargesSkipped++;
                newTransactions.Add(bankTx);
                existingFingerprints.Add(fingerprint);
                continue;
            }

            // Classification 2: Possible Duplicate Check
            if (fingerprintExists)
            {
                bankTx.Status = BankTransactionStatus.NeedsReview;
                bankTx.ReviewReason = ReconciliationReviewReason.PossibleDuplicate;
                bankTx.ReviewReasonExplanation = $"Possible duplicate: Identical date ({row.Date:dd/MM/yyyy}), amount (KES {row.Amount:N2}), and depositor detected.";
                needsReviewCount++;
                newImported++;
                newTransactions.Add(bankTx);
                existingFingerprints.Add(fingerprint);
                if (!string.IsNullOrWhiteSpace(row.ExternalReference)) existingRefs.Add(row.ExternalReference);
                needsReviewTransactions.Add((bankTx, bankTx.ReviewReasonExplanation));
                continue;
            }

            // Classification 3: Partial SMS Parse Warning
            if (row.Confidence == ParseConfidence.PartiallyParsed)
            {
                bankTx.Status = BankTransactionStatus.NeedsReview;
                bankTx.ReviewReason = ReconciliationReviewReason.PartialSmsParse;
                bankTx.ReviewReasonExplanation = row.ParseWarning ?? "Statement row required review.";
                needsReviewCount++;
                newImported++;
                newTransactions.Add(bankTx);
                existingFingerprints.Add(fingerprint);
                if (!string.IsNullOrWhiteSpace(row.ExternalReference)) existingRefs.Add(row.ExternalReference);
                needsReviewTransactions.Add((bankTx, bankTx.ReviewReasonExplanation));
                continue;
            }

            // Classification 4: Auto-Reconciliation Pipeline
            var resolutionReq = new PaymentResolutionRequestDto(
                BankTransactionId: null,
                TransactionDate: row.Date,
                Amount: row.Amount,
                DepositorName: row.DepositorName,
                RawTransactionReference: $"{row.ExternalReference} {row.RawNarration}".Trim()
            );

            var resolution = await _paymentResolutionService.ResolvePaymentAsync(resolutionReq);
            bankTx.AutomatedResolutionStatus = resolution.Status;

            switch (resolution.Status)
            {
                case PaymentResolutionStatus.Matched:
                    // Determine matching method & check RequireManualDepositRouting / AutoConfirmConfidenceThreshold settings
                    bool isExactAlias = resolution.DriverAliasId.HasValue;
                    int effectiveThreshold = autoConfirmThreshold ?? 95;
                    int computedConfidence = isExactAlias
                        ? 100
                        : ComputeMatchConfidencePercent(row.DepositorName, resolution.MatchedAlias ?? resolution.DriverName);
                    bool blockedByManualSetting = requireManualRouting;
                    bool blockedByFuzzyThreshold = computedConfidence < effectiveThreshold;

                    if (blockedByManualSetting || blockedByFuzzyThreshold)
                    {
                        bankTx.FinalResolutionStatus = PaymentResolutionStatus.Matched;
                        bankTx.Status = BankTransactionStatus.MatchedPendingConfirmation;
                        bankTx.ReviewReason = ReconciliationReviewReason.None;
                        bankTx.ReviewReasonExplanation = blockedByManualSetting
                            ? $"Matched {resolution.DriverName} ({resolution.VehicleRegistrationNumber}). Manual purpose routing is enabled — confirm before applying."
                            : $"Fuzzy match ({computedConfidence}%) for {resolution.DriverName} ({resolution.VehicleRegistrationNumber}) is below auto-confirm confidence threshold ({effectiveThreshold}%). Confirm before applying.";
                        matchedPendingCount++;
                        newImported++;
                        newTransactions.Add(bankTx);
                        existingFingerprints.Add(fingerprint);
                        if (!string.IsNullOrWhiteSpace(row.ExternalReference))
                            existingRefs.Add(row.ExternalReference);
                        break;
                    }

                    // ── AUTO-RECONCILE ──────────────────────────────────────────────────
                    // All conditions are satisfied: driver unique, vehicle unique, historical
                    // assignment confirmed. Create Payment and allocate immediately.
                    bankTx.FinalResolutionStatus = PaymentResolutionStatus.Matched;

                    bankTx.Status = BankTransactionStatus.AutoReconciled;
                    bankTx.ReviewReason = ReconciliationReviewReason.None;
                    bankTx.ReviewReasonExplanation = null;

                    newTransactions.Add(bankTx);
                    existingFingerprints.Add(fingerprint);
                    if (!string.IsNullOrWhiteSpace(row.ExternalReference))
                        existingRefs.Add(row.ExternalReference);
                    newImported++;

                    // Save transaction to get its Id before creating Payment
                    await _dbContext.SaveChangesAsync(cancellationToken);

                    // Idempotency: skip if already has a payment
                    if (!bankTx.PaymentId.HasValue)
                    {
                        var existingPayment = await _dbContext.Payments
                            .FirstOrDefaultAsync(p => p.BankTransactionId == bankTx.Id, cancellationToken);

                        if (existingPayment != null)
                        {
                            bankTx.PaymentId = existingPayment.Id;
                            autoReconciledCount++;
                        }
                        else
                        {
                            try
                            {
                                var payment = new Payment
                                {
                                    BankTransactionId = bankTx.Id,
                                    DriverId = resolution.DriverId!.Value,
                                    VehicleId = resolution.VehicleId!.Value,
                                    Amount = bankTx.Amount,
                                    PaymentDate = bankTx.TransactionDate,
                                    MatchingMethod = isExactAlias
                                        ? PaymentMatchingMethod.ExactAlias
                                        : PaymentMatchingMethod.FuzzyAlias,
                                    MatchingConfidence = MatchConfidence.High,
                                    Status = PaymentStatus.Confirmed,
                                    Notes = $"Auto-reconciled from {bankTx.BankName} ref '{bankTx.ExternalTransactionReference}' — {(isExactAlias ? "Exact alias" : "Fuzzy alias")} match"
                                };
                                _dbContext.Payments.Add(payment);
                                await _dbContext.SaveChangesAsync(cancellationToken);

                                bankTx.PaymentId = payment.Id;

                                // Audit
                                _dbContext.AuditLogs.Add(new AuditLog
                                {
                                    Action = "AutoReconcileBankTransaction",
                                    Entity = "BankTransaction",
                                    EntityId = bankTx.Id.ToString(),
                                    PerformedBy = "System",
                                    PreviousValue = $"Status: {BankTransactionStatus.Imported}",
                                    NewValue = $"{{\"PaymentId\":{payment.Id},\"DriverId\":{resolution.DriverId},\"VehicleId\":{resolution.VehicleId},\"Amount\":{bankTx.Amount},\"MatchMethod\":\"{payment.MatchingMethod}\"}}",
                                    Description = $"Bank transaction KSh {bankTx.Amount:N2} automatically reconciled. Driver: {resolution.DriverName} ({resolution.DriverId}), Vehicle: {resolution.VehicleRegistrationNumber} ({resolution.VehicleId}), Matching method: {payment.MatchingMethod} + HistoricalAssignment, Transaction date: {bankTx.TransactionDate:dd/MM/yyyy}"
                                });
                                await _dbContext.SaveChangesAsync(cancellationToken);

                                // Auto-allocate to daily remittance
                                var allocResult = await _paymentAllocationService.AutoAllocatePaymentAsync(payment.Id);
                                if (!allocResult.IsSuccess)
                                {
                                    // Payment is safe; flag for owner review on allocation failure
                                    bankTx.ReviewReason = allocResult.ErrorMessage?.Contains("DailyRemittance") == true
                                        ? ReconciliationReviewReason.RemittanceUnavailable
                                        : ReconciliationReviewReason.AllocationFailed;
                                    bankTx.ReviewReasonExplanation = $"Payment created (ID {payment.Id}) but allocation failed: {allocResult.ErrorMessage}"
                                        + " Transaction is financially safe; review to re-allocate.";
                                    bankTx.Status = BankTransactionStatus.NeedsReview;
                                    await _dbContext.SaveChangesAsync(cancellationToken);
                                    needsReviewTransactions.Add((bankTx, bankTx.ReviewReasonExplanation!));
                                    needsReviewCount++;
                                }
                                else
                                {
                                    bankTx.Status = BankTransactionStatus.AutoReconciled;
                                    bankTx.ReviewReason = ReconciliationReviewReason.None;
                                    bankTx.ReviewReasonExplanation = null;
                                    await _dbContext.SaveChangesAsync(cancellationToken);
                                    autoReconciledCount++;
                                }
                            }
                            catch (Exception ex)
                            {
                                // Roll back to NeedsReview so owner can confirm manually
                                bankTx.Status = BankTransactionStatus.NeedsReview;
                                bankTx.ReviewReason = ReconciliationReviewReason.ManualCorrectionRequired;
                                bankTx.ReviewReasonExplanation = $"Auto-reconciliation failed unexpectedly: {ex.Message}";
                                await _dbContext.SaveChangesAsync(cancellationToken);
                                needsReviewTransactions.Add((bankTx, bankTx.ReviewReasonExplanation!));
                                needsReviewCount++;
                            }
                        }
                    }
                    else
                    {
                        autoReconciledCount++;
                    }
                    break;

                case PaymentResolutionStatus.Ambiguous:
                    bankTx.Status = BankTransactionStatus.NeedsReview;
                    bankTx.ReviewReason = ReconciliationReviewReason.MultipleDriverCandidates;
                    bankTx.ReviewReasonExplanation = resolution.ResolutionExplanation ?? $"Multiple registered drivers matched depositor name '{row.DepositorName}'. Please select the correct driver manually.";
                    needsReviewCount++;
                    newTransactions.Add(bankTx);
                    existingFingerprints.Add(fingerprint);
                    if (!string.IsNullOrWhiteSpace(row.ExternalReference)) existingRefs.Add(row.ExternalReference);
                    newImported++;
                    needsReviewTransactions.Add((bankTx, bankTx.ReviewReasonExplanation!));
                    break;

                case PaymentResolutionStatus.DriverMatchedVehicleUnresolved:
                    bankTx.Status = BankTransactionStatus.NeedsReview;
                    bankTx.ReviewReason = resolution.ResolutionExplanation != null && resolution.ResolutionExplanation.Contains("mismatch")
                        ? ReconciliationReviewReason.AssignmentMismatch
                        : ReconciliationReviewReason.DriverFoundVehicleUnresolved;
                    bankTx.ReviewReasonExplanation = resolution.ResolutionExplanation ?? $"Driver identified ({resolution.DriverName}), but no active vehicle assignment existed on {row.Date:dd/MM/yyyy}. Please assign the correct vehicle.";
                    needsReviewCount++;
                    newTransactions.Add(bankTx);
                    existingFingerprints.Add(fingerprint);
                    if (!string.IsNullOrWhiteSpace(row.ExternalReference)) existingRefs.Add(row.ExternalReference);
                    newImported++;
                    needsReviewTransactions.Add((bankTx, bankTx.ReviewReasonExplanation!));
                    break;

                case PaymentResolutionStatus.Unmatched:
                default:
                    bankTx.Status = BankTransactionStatus.NeedsReview;
                    bankTx.ReviewReason = ReconciliationReviewReason.UnknownDriver;
                    bankTx.ReviewReasonExplanation = resolution.ResolutionExplanation ?? $"No registered driver or alias matched depositor name '{row.DepositorName}'.";
                    unmatchedCount++;
                    needsReviewCount++;
                    newTransactions.Add(bankTx);
                    existingFingerprints.Add(fingerprint);
                    if (!string.IsNullOrWhiteSpace(row.ExternalReference)) existingRefs.Add(row.ExternalReference);
                    newImported++;
                    needsReviewTransactions.Add((bankTx, bankTx.ReviewReasonExplanation!));
                    break;
            }
            continue; // Skip the default newTransactions.Add below (already added above per-case)
        }

        // Save any remaining (non-auto-reconciled) new transactions
        var unsaved = newTransactions.Where(t => t.Id == 0).ToList();
        if (unsaved.Count > 0)
        {
            _dbContext.BankTransactions.AddRange(unsaved);
        }

        batch.Status = ImportBatchStatus.Completed;
        batch.SuccessfulCount = newImported;
        batch.DuplicateCount = duplicatesSkipped;
        await _dbContext.SaveChangesAsync(cancellationToken);

        // Fire review notifications for transactions needing owner attention
        foreach (var (tx, reason) in needsReviewTransactions)
        {
            if (tx.Id > 0)
                await _notificationService.CreateReviewNotificationAsync(tx, reason);
        }

        return new BankImportBatchSummaryDto(
            BatchId: batch.Id,
            BatchReference: batch.BatchReference,
            BankName: bankName,
            FileName: fileName,
            ImportDate: batch.CreatedAt,
            TotalRows: allRows.Count,
            NewImported: newImported,
            DuplicatesSkipped: duplicatesSkipped,
            DebitChargesSkipped: debitChargesSkipped,
            MatchedPendingCount: matchedPendingCount,
            NeedsReviewCount: needsReviewCount,
            UnmatchedCount: unmatchedCount,
            AutoReconciledCount: autoReconciledCount
        );
    }

    public async Task<IReadOnlyList<ReconciliationQueueItemDto>> GetQueueItemsAsync(
        BankTransactionStatus? status = null,
        string? searchTerm = null,
        DateTime? startDate = null,
        DateTime? endDate = null,
        CancellationToken cancellationToken = default)
    {
        var query = _dbContext.BankTransactions
            .AsNoTracking()
            .AsQueryable();

        if (status.HasValue)
        {
            query = query.Where(t => t.Status == status.Value);
        }

        if (startDate.HasValue)
        {
            query = query.Where(t => t.TransactionDate >= startDate.Value);
        }

        if (endDate.HasValue)
        {
            query = query.Where(t => t.TransactionDate <= endDate.Value);
        }

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var term = searchTerm.Trim();
            query = query.Where(t =>
                t.DepositorName.Contains(term) ||
                t.ExternalTransactionReference.Contains(term) ||
                (t.RawNarration != null && t.RawNarration.Contains(term)) ||
                t.BankName.Contains(term));
        }

        var items = await query
            .OrderByDescending(t => t.TransactionDate)
            .ThenByDescending(t => t.TransactionTime)
            .Take(250)
            .ToListAsync(cancellationToken);

        var result = new List<ReconciliationQueueItemDto>();

        foreach (var item in items)
        {
            int? driverId = null;
            string? driverName = null;
            int? vehicleId = null;
            string? vehicleReg = null;
            IReadOnlyList<ResolutionCandidateDriverDto> candidates = [];

            string? matchingMethod = null;
            string? allocationStatus = null;

            // If we have an existing payment, retrieve the linked driver/vehicle
            if (item.PaymentId.HasValue)
            {
                var payment = await _dbContext.Payments
                    .AsNoTracking()
                    .Include(p => p.Driver)
                    .Include(p => p.Vehicle)
                    .Include(p => p.Allocations)
                    .FirstOrDefaultAsync(p => p.Id == item.PaymentId.Value, cancellationToken);

                if (payment != null)
                {
                    driverId = payment.DriverId;
                    driverName = payment.Driver?.FullName;
                    vehicleId = payment.VehicleId;
                    vehicleReg = payment.Vehicle?.RegistrationNumber;
                    matchingMethod = payment.MatchingMethod.ToString();
                    allocationStatus = payment.Allocations.Any(a => a.Status == PaymentAllocationStatus.Active)
                        ? "Allocated"
                        : "Pending Allocation";
                }
            }
            else
            {
                // Resolve candidates / matched driver using PaymentResolutionService
                string depName = !string.IsNullOrWhiteSpace(item.DepositorName) ? item.DepositorName : (item.OriginalDepositorName ?? string.Empty);
                var resolution = await _paymentResolutionService.ResolvePaymentAsync(new PaymentResolutionRequestDto(
                    item.Id,
                    item.TransactionDate,
                    item.Amount,
                    depName,
                    $"{item.ExternalTransactionReference} {item.RawNarration}".Trim()
                ));

                driverId = resolution.DriverId;
                driverName = resolution.DriverName;
                vehicleId = resolution.VehicleId;
                vehicleReg = resolution.VehicleRegistrationNumber;
                candidates = resolution.AmbiguousCandidates ?? [];
                matchingMethod = resolution.DriverAliasId.HasValue
                    ? "ExactAlias"
                    : (!string.IsNullOrWhiteSpace(resolution.MatchedAlias) ? "Alias" : resolution.Status.ToString());
                allocationStatus = "Unallocated";
            }

            string sourceBucket = item.SourceType is PaymentSourceType.DirectCash or PaymentSourceType.CounterDeposit
                || string.Equals(item.SourceChannel, "Cash", StringComparison.OrdinalIgnoreCase)
                ? "Manual"
                : (item.SourceType == PaymentSourceType.BankStatement && item.BatchId.HasValue ? "Statement Import" : "Webhook / Live");

            result.Add(new ReconciliationQueueItemDto(
                Id: item.Id,
                ExternalTransactionReference: item.ExternalTransactionReference,
                TransactionFingerprint: item.TransactionFingerprint,
                TransactionDate: item.TransactionDate,
                TransactionTime: item.TransactionTime,
                Amount: item.Amount,
                Direction: item.Direction,
                TransactionType: item.TransactionType,
                SourceType: item.SourceType,
                BankName: item.BankName,
                OriginalDepositorName: item.OriginalDepositorName,
                NormalizedDepositorName: item.NormalizedDepositorName,
                RawNarration: item.RawNarration,
                Status: item.Status,
                AutomatedResolutionStatus: item.AutomatedResolutionStatus,
                FinalResolutionStatus: item.FinalResolutionStatus,
                ReviewReason: item.ReviewReason,
                ReviewReasonExplanation: item.ReviewReasonExplanation,
                MatchedDriverId: driverId,
                MatchedDriverName: driverName,
                MatchedVehicleId: vehicleId,
                MatchedVehicleRegistration: vehicleReg,
                Candidates: candidates,
                PaymentId: item.PaymentId,
                IsReversal: item.IsReversal,
                RelatedTransactionId: item.RelatedTransactionId,
                ReversalReason: item.ReversalReason,
                ManualCorrectionReason: item.ManualCorrectionReason,
                OverriddenBy: item.OverriddenBy,
                OverriddenAt: item.OverriddenAt,
                MatchingMethod: matchingMethod,
                AllocationStatus: allocationStatus,
                SourceBucket: sourceBucket
            ));
        }

        // Bridge imported BankStatementLines into the unified queue (deduplicated against live BankTransactions)
        var stmtQuery = _dbContext.BankStatementLines
            .AsNoTracking()
            .Include(l => l.Import)
            .Include(l => l.MatchedDriver)
            .Include(l => l.MatchedVehicle)
            .AsQueryable();

        if (startDate.HasValue)
        {
            var sd = DateOnly.FromDateTime(startDate.Value);
            stmtQuery = stmtQuery.Where(l => l.TransactionDate >= sd);
        }
        if (endDate.HasValue)
        {
            var ed = DateOnly.FromDateTime(endDate.Value);
            stmtQuery = stmtQuery.Where(l => l.TransactionDate <= ed);
        }
        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var term = searchTerm.Trim();
            stmtQuery = stmtQuery.Where(l =>
                l.Description.Contains(term) ||
                (l.Reference != null && l.Reference.Contains(term)) ||
                (l.CounterpartyName != null && l.CounterpartyName.Contains(term)));
        }

        var stmtLines = await stmtQuery
            .OrderByDescending(l => l.TransactionDate)
            .ThenByDescending(l => l.Id)
            .Take(250)
            .ToListAsync(cancellationToken);

        var livePaymentIds = new HashSet<int>(items.Where(i => i.PaymentId.HasValue).Select(i => i.PaymentId!.Value));

        foreach (var sl in stmtLines)
        {
            // Deduplicate against already-loaded live BankTransactions by PaymentId or normalized Ref + Amount + ±2 days EAT
            if (sl.LinkedPaymentId.HasValue && livePaymentIds.Contains(sl.LinkedPaymentId.Value))
                continue;

            var normSlRef = sl.NormalizedReference ?? BankStatementReconciliationService.NormalizeBankReference(sl.Reference);
            var normSlDesc = BankStatementReconciliationService.NormalizeBankReference(sl.Description) ?? string.Empty;
            bool dupWithLive = items.Any(bt =>
            {
                if (Math.Abs(bt.Amount - sl.AmountKes) > 0.01m) return false;
                var btDate = DateOnly.FromDateTime(bt.TransactionDate);
                if (Math.Abs(btDate.DayNumber - sl.TransactionDate.DayNumber) > 2) return false;
                var normBtRef = BankStatementReconciliationService.NormalizeBankReference(bt.ExternalTransactionReference);
                if (string.IsNullOrWhiteSpace(normBtRef) || normBtRef.Length < 4) return false;
                return (!string.IsNullOrWhiteSpace(normSlRef) && string.Equals(normSlRef, normBtRef, StringComparison.OrdinalIgnoreCase))
                    || normSlDesc.Contains(normBtRef, StringComparison.OrdinalIgnoreCase);
            });
            if (dupWithLive) continue;

            var mappedStatus = sl.MatchStatus switch
            {
                StatementLineMatchStatus.AutoMatched => BankTransactionStatus.AutoReconciled,
                StatementLineMatchStatus.ManuallyAllocated or StatementLineMatchStatus.Adjusted => BankTransactionStatus.ManuallyReconciled,
                StatementLineMatchStatus.Ignored or StatementLineMatchStatus.CarryForward => BankTransactionStatus.Ignored,
                StatementLineMatchStatus.Reversed => BankTransactionStatus.Reversed,
                _ => BankTransactionStatus.NeedsReview
            };

            if (status.HasValue && mappedStatus != status.Value)
                continue;

            result.Add(new ReconciliationQueueItemDto(
                Id: -sl.Id,
                ExternalTransactionReference: sl.Reference ?? $"STMT-{sl.Id}",
                TransactionFingerprint: sl.FingerprintHash,
                TransactionDate: sl.TransactionDate.ToDateTime(TimeOnly.MinValue),
                TransactionTime: TimeSpan.Zero,
                Amount: sl.AmountKes,
                Direction: sl.Direction == StatementLineDirection.Debit ? TransactionDirection.Debit : TransactionDirection.Credit,
                TransactionType: sl.Direction == StatementLineDirection.Debit ? BankTransactionType.BankCharge : BankTransactionType.Deposit,
                SourceType: PaymentSourceType.BankStatement,
                BankName: sl.Import?.BankAccountName ?? "Statement Import",
                OriginalDepositorName: sl.CounterpartyName ?? sl.Description,
                NormalizedDepositorName: sl.CounterpartyName ?? sl.Description,
                RawNarration: sl.Description,
                Status: mappedStatus,
                AutomatedResolutionStatus: null,
                FinalResolutionStatus: null,
                ReviewReason: ReconciliationReviewReason.ManualCorrectionRequired,
                ReviewReasonExplanation: sl.MatchWarning ?? sl.AppliedSummary ?? "Staged from bank statement",
                MatchedDriverId: sl.MatchedDriverId,
                MatchedDriverName: sl.MatchedDriver?.FullName,
                MatchedVehicleId: sl.MatchedVehicleId,
                MatchedVehicleRegistration: sl.MatchedVehicle?.RegistrationNumber,
                Candidates: [],
                PaymentId: sl.LinkedPaymentId,
                IsReversal: sl.MatchStatus == StatementLineMatchStatus.Reversed,
                RelatedTransactionId: null,
                ReversalReason: null,
                ManualCorrectionReason: sl.ExclusionReason,
                OverriddenBy: null,
                OverriddenAt: null,
                MatchingMethod: sl.MatchStatus.ToString(),
                AllocationStatus: sl.AppliedSummary ?? sl.MatchStatus.ToString(),
                SourceBucket: "Statement Import",
                StatementId: sl.ImportId,
                StatementLineId: sl.Id
            ));
        }

        return [.. result.OrderByDescending(r => r.TransactionDate).ThenByDescending(r => Math.Abs(r.Id))];
    }

    public async Task<ReconciliationSummaryDto> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        var counts = await _dbContext.BankTransactions
            .AsNoTracking()
            .GroupBy(t => t.Status)
            .Select(g => new { Status = g.Key, Count = g.Count(), TotalAmount = g.Sum(x => x.Amount) })
            .ToListAsync(cancellationToken);


        int totalImported = counts.Sum(c => c.Count);
        int matchedPending = counts.FirstOrDefault(c => c.Status == BankTransactionStatus.MatchedPendingConfirmation)?.Count ?? 0;
        int needsReview = counts.FirstOrDefault(c => c.Status == BankTransactionStatus.NeedsReview)?.Count ?? 0;
        int unmatched = counts.FirstOrDefault(c => c.Status == BankTransactionStatus.Unmatched)?.Count ?? 0;
        int ignored = counts.FirstOrDefault(c => c.Status == BankTransactionStatus.Ignored)?.Count ?? 0;
        int autoReconciled = counts.FirstOrDefault(c => c.Status == BankTransactionStatus.AutoReconciled)?.Count ?? 0;

        int possibleDuplicates = await _dbContext.BankTransactions
            .AsNoTracking()
            .CountAsync(t => t.ReviewReason == ReconciliationReviewReason.PossibleDuplicate, cancellationToken);

        int allocationFailed = await _dbContext.BankTransactions
            .AsNoTracking()
            .CountAsync(t => t.ReviewReason == ReconciliationReviewReason.AllocationFailed || t.ReviewReason == ReconciliationReviewReason.RemittanceUnavailable, cancellationToken);

        int parseFailed = await _dbContext.BankTransactions
            .AsNoTracking()
            .CountAsync(t => t.ReviewReason == ReconciliationReviewReason.PartialSmsParse || t.ReviewReason == ReconciliationReviewReason.InvalidAmount || t.ReviewReason == ReconciliationReviewReason.MissingDepositorName || t.ReviewReason == ReconciliationReviewReason.ParseError, cancellationToken);

        int failed = allocationFailed + parseFailed;

        int allocated = await _dbContext.BankTransactions
            .AsNoTracking()
            .CountAsync(t => t.PaymentId.HasValue && t.Payment!.Allocations.Any(a => a.Status == PaymentAllocationStatus.Active), cancellationToken);

        decimal totalPendingAmt = counts
            .Where(c => c.Status == BankTransactionStatus.MatchedPendingConfirmation ||
                        c.Status == BankTransactionStatus.NeedsReview ||
                        c.Status == BankTransactionStatus.Unmatched)
            .Sum(c => c.TotalAmount);

        var today = DateTime.Today;
        int confirmedToday = await _dbContext.Payments
            .AsNoTracking()
            .CountAsync(p => p.PaymentDate.Date == today && p.Status == PaymentStatus.Confirmed, cancellationToken);

        var latestMpesaExt = await _dbContext.BankTransactions
            .AsNoTracking()
            .Where(t => t.ExternalAccountBalance.HasValue && (t.SourceType == PaymentSourceType.MpesaC2B || t.BankName.Contains("M-Pesa")))
            .OrderByDescending(t => t.TransactionDate)
            .ThenByDescending(t => t.Id)
            .Select(t => t.ExternalAccountBalance)
            .FirstOrDefaultAsync(cancellationToken);

        var latestBankExt = await _dbContext.BankTransactions
            .AsNoTracking()
            .Where(t => t.ExternalAccountBalance.HasValue && t.SourceType != PaymentSourceType.MpesaC2B && !t.BankName.Contains("M-Pesa") && t.SourceType != PaymentSourceType.DirectCash)
            .OrderByDescending(t => t.TransactionDate)
            .ThenByDescending(t => t.Id)
            .Select(t => t.ExternalAccountBalance)
            .FirstOrDefaultAsync(cancellationToken);

        decimal glMpesa = await _dbContext.JournalEntryLines
            .AsNoTracking()
            .Where(l => l.Account.Code == AccountingCodes.MpesaClearing
                     && (l.JournalEntry.Status == JournalEntryStatus.Posted || l.JournalEntry.Status == JournalEntryStatus.Reversed))
            .SumAsync(l => l.DebitAmount - l.CreditAmount, cancellationToken);

        decimal glBank = await _dbContext.JournalEntryLines
            .AsNoTracking()
            .Where(l => l.Account.Code == AccountingCodes.BankAccount
                     && (l.JournalEntry.Status == JournalEntryStatus.Posted || l.JournalEntry.Status == JournalEntryStatus.Reversed))
            .SumAsync(l => l.DebitAmount - l.CreditAmount, cancellationToken);

        return new ReconciliationSummaryDto(
            MatchedPendingCount: matchedPending,
            NeedsReviewCount: needsReview,
            UnmatchedCount: unmatched,
            IgnoredCount: ignored,
            ConfirmedTodayCount: confirmedToday,
            TotalPendingAmount: totalPendingAmt,
            AutoReconciledCount: autoReconciled,
            AllocationFailedCount: allocationFailed,
            TotalImportedCount: totalImported,
            PossibleDuplicatesCount: possibleDuplicates,
            FailedCount: failed,
            AllocatedCount: allocated,
            LatestExternalMpesaBalance: latestMpesaExt,
            GlMpesaBalance: glMpesa,
            MpesaBalanceVariance: latestMpesaExt.HasValue ? latestMpesaExt.Value - glMpesa : 0m,
            LatestExternalBankBalance: latestBankExt,
            GlBankBalance: glBank,
            BankBalanceVariance: latestBankExt.HasValue ? latestBankExt.Value - glBank : 0m
        );
    }

    public Task<Payment> ConfirmTransactionAsync(int bankTransactionId, CancellationToken cancellationToken = default)
        => ConfirmTransactionInternalAsync(bankTransactionId, autoAllocate: true, cancellationToken);

    private async Task<Payment> ConfirmTransactionInternalAsync(int bankTransactionId, bool autoAllocate, CancellationToken cancellationToken = default)
    {
        var bankTx = await _dbContext.BankTransactions
            .FirstOrDefaultAsync(t => t.Id == bankTransactionId, cancellationToken)
            ?? throw new KeyNotFoundException($"Bank transaction #{bankTransactionId} not found.");

        // Idempotency: If already confirmed with an authoritative Payment, return the existing payment
        if ((bankTx.Status == BankTransactionStatus.Confirmed ||
             bankTx.Status == BankTransactionStatus.AutoReconciled ||
             bankTx.Status == BankTransactionStatus.ManuallyReconciled) && bankTx.PaymentId.HasValue)
        {
            var existingPayment = await _dbContext.Payments
                .Include(p => p.Driver)
                .Include(p => p.Vehicle)
                .FirstOrDefaultAsync(p => p.Id == bankTx.PaymentId.Value, cancellationToken);

            if (existingPayment != null)
            {
                return existingPayment;
            }
        }

        // Resolve or confirm driver and vehicle
        int driverId;
        int vehicleId;

        // If manual override was already applied
        var review = await _dbContext.PaymentMatchReviews
            .Where(r => r.BankTransactionId == bankTransactionId && r.AssignedDriverId.HasValue && r.AssignedVehicleId.HasValue)
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (review != null && review.AssignedDriverId.HasValue && review.AssignedVehicleId.HasValue)
        {
            driverId = review.AssignedDriverId.Value;
            vehicleId = review.AssignedVehicleId.Value;
        }
        else
        {
            var resolution = await _paymentResolutionService.ResolvePaymentAsync(new PaymentResolutionRequestDto(
                bankTx.Id,
                bankTx.TransactionDate,
                bankTx.Amount,
                bankTx.DepositorName,
                bankTx.ExternalTransactionReference
            ));

            if (resolution.Status != PaymentResolutionStatus.Matched ||
                !resolution.DriverId.HasValue ||
                !resolution.VehicleId.HasValue)
            {
                throw new InvalidOperationException(
                    $"Cannot confirm transaction #{bankTransactionId}: Driver or vehicle is not resolved (Status: {resolution.Status}).");
            }

            driverId = resolution.DriverId.Value;
            vehicleId = resolution.VehicleId.Value;
        }

        // Check DB-level uniqueness guard for Payment.BankTransactionId
        var existingForTx = await _dbContext.Payments
            .FirstOrDefaultAsync(p => p.BankTransactionId == bankTx.Id, cancellationToken);

        if (existingForTx != null)
        {
            bankTx.PaymentId = existingForTx.Id;
            bankTx.Status = bankTx.FinalResolutionStatus == PaymentResolutionStatus.ManuallyAssigned
                ? BankTransactionStatus.ManuallyReconciled
                : BankTransactionStatus.AutoReconciled;
            await _dbContext.SaveChangesAsync(cancellationToken);
            return existingForTx;
        }

        // Create authoritative Payment
        var payment = new Payment
        {
            BankTransactionId = bankTx.Id,
            DriverId = driverId,
            VehicleId = vehicleId,
            Amount = bankTx.Amount,
            PaymentDate = bankTx.TransactionDate,
            MatchingMethod = bankTx.FinalResolutionStatus == PaymentResolutionStatus.ManuallyAssigned
                ? PaymentMatchingMethod.ManualAssignment
                : PaymentMatchingMethod.ExactName,
            MatchingConfidence = MatchConfidence.High,
            Status = PaymentStatus.Confirmed,
            Notes = $"Confirmed from {bankTx.BankName} reference '{bankTx.ExternalTransactionReference}'"
        };

        _dbContext.Payments.Add(payment);
        await _dbContext.SaveChangesAsync(cancellationToken);

        // Link back to BankTransaction and finalize status
        bankTx.PaymentId = payment.Id;
        bankTx.Status = bankTx.FinalResolutionStatus == PaymentResolutionStatus.ManuallyAssigned
            ? BankTransactionStatus.ManuallyReconciled
            : BankTransactionStatus.AutoReconciled;
        bankTx.FinalResolutionStatus ??= PaymentResolutionStatus.Matched;

        // Write AuditLog
        _dbContext.AuditLogs.Add(new AuditLog
        {
            Action = "ConfirmBankTransaction",
            Entity = "bank_transactions",
            EntityId = bankTx.Id.ToString(),
            PerformedBy = "Owner",
            NewValue = $"{{\"PaymentId\":{payment.Id},\"DriverId\":{driverId},\"VehicleId\":{vehicleId},\"Amount\":{bankTx.Amount}}}"
        });

        await _dbContext.SaveChangesAsync(cancellationToken);

        // Phase 4: Auto-allocate payment to the vehicle's daily remittance ledger
        if (autoAllocate)
        {
            try
            {
                await _paymentAllocationService.AutoAllocatePaymentAsync(payment.Id);
            }
            catch
            {
                // Do not abort confirmation if auto-allocation encounters non-critical issue
            }
        }

        return payment;
    }

    public async Task<int> BatchConfirmMatchedAsync(IEnumerable<int> bankTransactionIds, CancellationToken cancellationToken = default)
    {
        int confirmedCount = 0;
        foreach (var id in bankTransactionIds)
        {
            try
            {
                await ConfirmTransactionAsync(id, cancellationToken);
                confirmedCount++;
            }
            catch
            {
                // Continue batch, skipping unresolvable items
            }
        }

        return confirmedCount;
    }

    public Task ApplyManualCorrectionAsync(ManualCorrectionDto dto, CancellationToken cancellationToken = default)
        => ApplyManualCorrectionInternalAsync(dto, autoConfirm: true, cancellationToken);

    private async Task ApplyManualCorrectionInternalAsync(ManualCorrectionDto dto, bool autoConfirm, CancellationToken cancellationToken = default)
    {
        var bankTx = await _dbContext.BankTransactions
            .FirstOrDefaultAsync(t => t.Id == dto.BankTransactionId, cancellationToken)
            ?? throw new KeyNotFoundException($"Bank transaction #{dto.BankTransactionId} not found.");

        await EnsureNotInClosedPeriodAsync(bankTx.TransactionDate, "apply manual correction to bank transaction", cancellationToken);
        if (dto.CorrectedDate.HasValue)
        {
            await EnsureNotInClosedPeriodAsync(dto.CorrectedDate.Value, "move bank transaction date", cancellationToken);
        }

        var driver = await _dbContext.Drivers.FindAsync([dto.DriverId], cancellationToken)
            ?? throw new InvalidOperationException($"Driver #{dto.DriverId} does not exist.");

        var vehicle = await _dbContext.Vehicles.FindAsync([dto.VehicleId], cancellationToken)
            ?? throw new InvalidOperationException($"Vehicle #{dto.VehicleId} does not exist.");

        // Apply audit & resolution updates
        bankTx.FinalResolutionStatus = PaymentResolutionStatus.ManuallyAssigned;
        bankTx.ManualCorrectionReason = dto.Reason;
        bankTx.OverriddenBy = dto.OverriddenBy;
        bankTx.OverriddenAt = DateTime.UtcNow;
        bankTx.Status = BankTransactionStatus.MatchedPendingConfirmation;
        bankTx.ReviewReason = ReconciliationReviewReason.None;
        bankTx.ReviewReasonExplanation = null;

        if (dto.CorrectedDate.HasValue)
        {
            bankTx.TransactionDate = dto.CorrectedDate.Value;
        }

        if (dto.CorrectedAmount.HasValue && dto.CorrectedAmount.Value > 0m)
        {
            bankTx.Amount = dto.CorrectedAmount.Value;
        }

        // Record Match Review
        _dbContext.PaymentMatchReviews.Add(new PaymentMatchReview
        {
            BankTransactionId = bankTx.Id,
            AssignedDriverId = dto.DriverId,
            AssignedVehicleId = dto.VehicleId,
            ReviewType = ReviewType.ConfirmedMatch,
            ReviewedBy = dto.OverriddenBy,
            ReasonOrNotes = dto.Reason
        });

        // Strictly Opt-In Alias Learning
        if (dto.SaveAsRecognizedAlias && !string.IsNullOrWhiteSpace(bankTx.DepositorName))
        {
            await _driverService.AddAliasAsync(dto.DriverId, bankTx.DepositorName);
        }

        // Write AuditLog
        _dbContext.AuditLogs.Add(new AuditLog
        {
            Action = "ManualTransactionCorrection",
            Entity = "bank_transactions",
            EntityId = bankTx.Id.ToString(),
            PerformedBy = dto.OverriddenBy,
            NewValue = $"{{\"DriverId\":{dto.DriverId},\"VehicleId\":{dto.VehicleId},\"Reason\":\"{dto.Reason}\",\"LearnedAlias\":{dto.SaveAsRecognizedAlias}}}"
        });

        await _dbContext.SaveChangesAsync(cancellationToken);

        // Immediately confirm and allocate the manually resolved transaction when called standalone
        if (autoConfirm)
        {
            await ConfirmTransactionAsync(bankTx.Id, cancellationToken);
        }
    }

    public async Task IgnoreTransactionAsync(int bankTransactionId, string reason, CancellationToken cancellationToken = default)
    {
        var bankTx = await _dbContext.BankTransactions
            .FirstOrDefaultAsync(t => t.Id == bankTransactionId, cancellationToken)
            ?? throw new KeyNotFoundException($"Bank transaction #{bankTransactionId} not found.");

        await EnsureNotInClosedPeriodAsync(bankTx.TransactionDate, "ignore bank transaction", cancellationToken);

        bankTx.Status = BankTransactionStatus.Ignored;
        bankTx.ManualCorrectionReason = reason;

        _dbContext.AuditLogs.Add(new AuditLog
        {
            Action = "IgnoreBankTransaction",
            Entity = "bank_transactions",
            EntityId = bankTx.Id.ToString(),
            PerformedBy = "Owner",
            NewValue = $"{{\"Status\":\"Ignored\",\"Reason\":\"{reason}\"}}"
        });

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task RestoreIgnoredTransactionAsync(int bankTransactionId, CancellationToken cancellationToken = default)
    {
        var bankTx = await _dbContext.BankTransactions
            .FirstOrDefaultAsync(t => t.Id == bankTransactionId, cancellationToken)
            ?? throw new KeyNotFoundException($"Bank transaction #{bankTransactionId} not found.");

        await EnsureNotInClosedPeriodAsync(bankTx.TransactionDate, "restore ignored bank transaction", cancellationToken);

        // Re-evaluate resolution
        var resolution = await _paymentResolutionService.ResolvePaymentAsync(new PaymentResolutionRequestDto(
            bankTx.Id,
            bankTx.TransactionDate,
            bankTx.Amount,
            bankTx.DepositorName,
            bankTx.ExternalTransactionReference
        ));

        bankTx.AutomatedResolutionStatus = resolution.Status;
        bankTx.ManualCorrectionReason = null;

        if (resolution.Status == PaymentResolutionStatus.Matched)
        {
            bankTx.Status = BankTransactionStatus.MatchedPendingConfirmation;
            bankTx.ReviewReason = ReconciliationReviewReason.None;
        }
        else if (resolution.Status == PaymentResolutionStatus.Ambiguous ||
                 resolution.Status == PaymentResolutionStatus.DriverMatchedVehicleUnresolved)
        {
            bankTx.Status = BankTransactionStatus.NeedsReview;
            bankTx.ReviewReason = resolution.Status == PaymentResolutionStatus.Ambiguous
                ? ReconciliationReviewReason.MultipleDriverCandidates
                : ReconciliationReviewReason.DriverFoundVehicleUnresolved;
        }
        else
        {
            bankTx.Status = BankTransactionStatus.Unmatched;
            bankTx.ReviewReason = ReconciliationReviewReason.None;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<Payment> RecordManualDepositAsync(ManualDepositDto dto, CancellationToken cancellationToken = default)
    {
        var driver = await _dbContext.Drivers.FindAsync([dto.DriverId], cancellationToken)
            ?? throw new InvalidOperationException($"Driver #{dto.DriverId} does not exist.");

        _ = await _dbContext.Vehicles.FindAsync([dto.VehicleId], cancellationToken)
            ?? throw new InvalidOperationException($"Vehicle #{dto.VehicleId} does not exist.");

        var refNo = !string.IsNullOrWhiteSpace(dto.Reference)
            ? dto.Reference.Trim()
            : $"MAN-{DateTime.UtcNow:yyyyMMddHHmmss}";

        var normalizedDepositor = NormalizeDepositor(driver.FullName);
        var fingerprint = ComputeFingerprint(
            "MANUAL",
            dto.Date,
            dto.Date.TimeOfDay,
            dto.Amount,
            normalizedDepositor,
            null);

        var bankTx = new BankTransaction
        {
            BankName = "Direct / Counter Deposit",
            ExternalTransactionReference = refNo,
            TransactionFingerprint = fingerprint,
            Amount = dto.Amount,
            TransactionDate = dto.Date,
            TransactionTime = dto.Date.TimeOfDay,
            DepositorName = driver.FullName,
            OriginalDepositorName = driver.FullName,
            NormalizedDepositorName = normalizedDepositor,
            Direction = TransactionDirection.Credit,
            TransactionType = BankTransactionType.Deposit,
            SourceType = dto.SourceType,
            Status = BankTransactionStatus.MatchedPendingConfirmation,
            AutomatedResolutionStatus = PaymentResolutionStatus.ManuallyAssigned,
            FinalResolutionStatus = PaymentResolutionStatus.ManuallyAssigned,
            ReviewReason = ReconciliationReviewReason.None,
            ManualCorrectionReason = dto.Notes,
            OverriddenBy = dto.RecordedBy,
            OverriddenAt = DateTime.UtcNow
        };

        _dbContext.BankTransactions.Add(bankTx);
        await _dbContext.SaveChangesAsync(cancellationToken);

        // Record review link
        _dbContext.PaymentMatchReviews.Add(new PaymentMatchReview
        {
            BankTransactionId = bankTx.Id,
            AssignedDriverId = dto.DriverId,
            AssignedVehicleId = dto.VehicleId,
            ReviewType = ReviewType.ConfirmedMatch,
            ReviewedBy = dto.RecordedBy,
            ReasonOrNotes = dto.Notes
        });
        await _dbContext.SaveChangesAsync(cancellationToken);

        // Immediately confirm to create authoritative Payment
        return await ConfirmTransactionAsync(bankTx.Id, cancellationToken);
    }

    public async Task RecordReversalAsync(int originalTxId, decimal amount, string reason, CancellationToken cancellationToken = default)
    {
        var originalTx = await _dbContext.BankTransactions
            .FirstOrDefaultAsync(t => t.Id == originalTxId, cancellationToken)
            ?? throw new KeyNotFoundException($"Original transaction #{originalTxId} not found.");

        await EnsureNotInClosedPeriodAsync(originalTx.TransactionDate, "reverse bank transaction", cancellationToken);

        var reversalRef = $"REV-{originalTx.ExternalTransactionReference}";
        var fingerprint = ComputeFingerprint(
            originalTx.BankName,
            DateTime.Today,
            DateTime.Now.TimeOfDay,
            amount,
            "REVERSAL",
            originalTx.AccountNumber);

        var reversalTx = new BankTransaction
        {
            BankName = originalTx.BankName,
            ExternalTransactionReference = reversalRef,
            TransactionFingerprint = fingerprint,
            Amount = amount,
            TransactionDate = DateTime.Today,
            TransactionTime = DateTime.Now.TimeOfDay,
            DepositorName = $"REVERSAL - {originalTx.DepositorName}",
            OriginalDepositorName = originalTx.DepositorName,
            Direction = TransactionDirection.Debit,
            TransactionType = BankTransactionType.Reversal,
            SourceType = originalTx.SourceType,
            Status = BankTransactionStatus.Reversed,
            IsReversal = true,
            RelatedTransactionId = originalTx.Id,
            ReversalReason = reason
        };

        _dbContext.BankTransactions.Add(reversalTx);

        // Mark original transaction as reversed
        originalTx.Status = BankTransactionStatus.Reversed;
        originalTx.ReversalReason = reason;

        // If an authoritative Payment was created, transition its status to Reversed and reverse its allocations
        if (originalTx.PaymentId.HasValue)
        {
            var payment = await _dbContext.Payments.FindAsync([originalTx.PaymentId.Value], cancellationToken);
            if (payment != null)
            {
                payment.Status = PaymentStatus.Reversed;
                payment.Notes = $"Reversed: {reason}";
                try
                {
                    await _paymentAllocationService.ReversePaymentAllocationsAsync(payment.Id, reason, "Owner");
                }
                catch
                {
                    // Allocation reversal logged internally
                }
            }
        }

        _dbContext.AuditLogs.Add(new AuditLog
        {
            Action = "RecordReversal",
            Entity = "bank_transactions",
            EntityId = originalTx.Id.ToString(),
            PerformedBy = "Owner",
            NewValue = $"{{\"Amount\":{amount},\"Reason\":\"{reason}\"}}"
        });

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public string ComputeFingerprint(
        string bankName,
        DateTime date,
        TimeSpan time,
        decimal amount,
        string normalizedDepositor,
        string? accountNumber)
    {
        var normalizedBank = (bankName ?? string.Empty).Trim().ToUpperInvariant();
        var dateStr = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var timeStr = $"{time.Hours:D2}:{time.Minutes:D2}";
        var amtStr = amount.ToString("F2", CultureInfo.InvariantCulture);
        var depStr = (normalizedDepositor ?? string.Empty).Trim().ToUpperInvariant();
        var accStr = string.IsNullOrWhiteSpace(accountNumber) ? "NONE" : accountNumber.Trim().ToUpperInvariant();

        var payload = $"{normalizedBank}|{dateStr}|{timeStr}|{amtStr}|{depStr}|{accStr}";
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    public static string NormalizeDepositor(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var stripped = NonWordCharRegex().Replace(name, " ");
        var collapsed = MultipleWhitespaceRegex().Replace(stripped, " ").Trim();
        return collapsed.ToUpperInvariant();
    }

    public async Task<int> RecordManualReceiptAsync(ManualCashMpesaReceiptDto dto, CancellationToken cancellationToken = default)
    {
        if (dto.Amount <= 0m)
            throw new InvalidOperationException("Amount must be greater than zero.");

        var payer = string.IsNullOrWhiteSpace(dto.PayerName) ? "Direct Receipt" : dto.PayerName.Trim();
        var isCash = string.Equals(dto.PaymentMethod, "Cash", StringComparison.OrdinalIgnoreCase);
        var bankName = isCash ? "Direct Cash" : "M-Pesa Direct";
        var sourceType = isCash ? PaymentSourceType.DirectCash : PaymentSourceType.MpesaC2B;
        var refNo = !string.IsNullOrWhiteSpace(dto.Reference)
            ? dto.Reference.Trim()
            : $"{(isCash ? "CASH" : "MPESA")}-{DateTime.UtcNow:yyyyMMddHHmmssfff}";
        var txTime = DateTime.UtcNow.TimeOfDay;
        var normalized = NormalizeDepositor(payer);
        var fingerprint = ComputeFingerprint(bankName, dto.Date.Date, txTime, dto.Amount, normalized, refNo);

        var bankTx = new BankTransaction
        {
            SourceType = sourceType,
            BankName = bankName,
            TransactionDate = dto.Date.Date,
            TransactionTime = txTime,
            Amount = dto.Amount,
            DepositorName = payer,
            OriginalDepositorName = payer,
            NormalizedDepositorName = normalized,
            ExternalTransactionReference = refNo,
            TransactionFingerprint = fingerprint,
            Status = BankTransactionStatus.PendingReview,
            ReviewReasonExplanation = "Direct Cash/M-Pesa receipt recorded — select purpose to route.",
            RawNarration = dto.Notes?.Trim()
        };

        _dbContext.BankTransactions.Add(bankTx);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return bankTx.Id;
    }

    public async Task<RouteBankDepositResultDto> RouteDepositAsync(RouteBankDepositDto dto, CancellationToken cancellationToken = default)
    {
        var bankTx = await _dbContext.BankTransactions
            .FirstOrDefaultAsync(t => t.Id == dto.BankTransactionId, cancellationToken)
            ?? throw new KeyNotFoundException($"Bank transaction #{dto.BankTransactionId} not found.");

        if (bankTx.Status == BankTransactionStatus.Confirmed ||
            bankTx.Status == BankTransactionStatus.AutoReconciled ||
            bankTx.Status == BankTransactionStatus.ManuallyReconciled)
        {
            throw new InvalidOperationException("This bank deposit has already been confirmed and routed.");
        }

        string paymentMethod = bankTx.SourceType == PaymentSourceType.DirectCash ||
                               (bankTx.BankName?.Contains("Cash", StringComparison.OrdinalIgnoreCase) ?? false)
            ? "Cash"
            : (bankTx.SourceType.ToString().Contains("Mpesa", StringComparison.OrdinalIgnoreCase) ||
               (bankTx.BankName?.Contains("M-Pesa", StringComparison.OrdinalIgnoreCase) ?? false)
                ? "M-Pesa"
                : "Bank");

        var manageTx = _dbContext.Database.IsRelational() && _dbContext.Database.CurrentTransaction == null;
        using var tx = manageTx ? await _dbContext.Database.BeginTransactionAsync(cancellationToken) : null;

        try
        {
            if (dto.SplitAllocations != null && dto.SplitAllocations.Count > 0)
            {
                if (dto.SplitAllocations.Any(s => s.Amount <= 0m))
                    throw new InvalidOperationException("All split allocation amounts must be greater than zero.");
                decimal splitTotal = dto.SplitAllocations.Sum(s => s.Amount);
                if (Math.Abs(splitTotal - bankTx.Amount) > 0.01m)
                    throw new InvalidOperationException($"Split total (KES {splitTotal:N2}) must equal transaction amount (KES {bankTx.Amount:N2}).");

                int? createdPaymentId = null;
                var summaries = new List<string>();
                foreach (var split in dto.SplitAllocations)
                {
                    int? drvId = split.DriverId ?? dto.DriverId;
                    int? vehId = split.VehicleId ?? dto.VehicleId;

                    if (split.Purpose == BankDepositPurpose.VehicleRemittance)
                    {
                        if (!drvId.HasValue || !vehId.HasValue)
                            throw new InvalidOperationException("Driver and Vehicle are required for the Vehicle Remittance split.");

                        var splitPayment = new Payment
                        {
                            BankTransactionId = bankTx.Id,
                            DriverId = drvId.Value,
                            VehicleId = vehId.Value,
                            Amount = split.Amount,
                            PaymentDate = bankTx.TransactionDate,
                            MatchingMethod = PaymentMatchingMethod.ManualAssignment,
                            MatchingConfidence = MatchConfidence.High,
                            Status = PaymentStatus.Confirmed,
                            Notes = $"Split allocation from {bankTx.ExternalTransactionReference}"
                        };
                        _dbContext.Payments.Add(splitPayment);
                        await _dbContext.SaveChangesAsync(cancellationToken);
                        createdPaymentId = splitPayment.Id;
                        bankTx.PaymentId = splitPayment.Id;

                        var allocRes = await _paymentAllocationService.AllocateArrearsFirstAsync(
                            splitPayment.Id,
                            bankTx.TransactionDate.Date,
                            maxAmount: split.Amount,
                            holdSurplusForConfirmation: false,
                            actor: dto.OverriddenBy);
                        if (!allocRes.IsSuccess)
                            throw new InvalidOperationException(allocRes.ErrorMessage ?? "Split remittance allocation failed.");
                        summaries.Add($"Remittance KES {split.Amount:N2}");
                    }
                    else if (split.Purpose == BankDepositPurpose.DriverLoanRepayment)
                    {
                        int? loanId = split.DriverLoanId ?? dto.DriverLoanId;
                        if (!loanId.HasValue)
                            throw new InvalidOperationException("No pending active driver loan is selected for the Loan Repayment split.");
                        decimal pPaid = split.PrincipalPaid ?? split.Amount;
                        decimal iPaid = split.InterestPaid ?? 0m;
                        var lRes = await _subledgerService.RecordDriverLoanRepaymentAsync(new DriverLoanRepaymentRequestDto(
                            DriverLoanId: loanId.Value,
                            PrincipalPaid: pPaid,
                            InterestPaid: iPaid,
                            PaymentDate: bankTx.TransactionDate.Date,
                            PaymentMethod: paymentMethod,
                            Reference: $"{bankTx.ExternalTransactionReference}-L",
                            ExpectedDriverId: drvId), dto.OverriddenBy);
                        if (!lRes.IsSuccess)
                            throw new InvalidOperationException(lRes.ErrorMessage ?? "Split loan repayment failed.");
                        summaries.Add($"Loan Repay KES {split.Amount:N2}");
                    }
                    else if (split.Purpose == BankDepositPurpose.DriverSavings)
                    {
                        if (!drvId.HasValue)
                            throw new InvalidOperationException("Driver is required for the Driver Savings split.");
                        var sRes = await _subledgerService.RecordSavingsContributionAsync(new DriverSavingsRequestDto(
                            DriverId: drvId.Value,
                            Amount: split.Amount,
                            TransactionDate: bankTx.TransactionDate.Date,
                            PaymentMethod: paymentMethod,
                            Reference: $"{bankTx.ExternalTransactionReference}-S",
                            Notes: string.IsNullOrWhiteSpace(dto.Reason) ? "Split allocation to savings" : dto.Reason.Trim()), dto.OverriddenBy);
                        if (!sRes.IsSuccess)
                            throw new InvalidOperationException(sRes.ErrorMessage ?? "Split savings deposit failed.");
                        summaries.Add($"Savings KES {split.Amount:N2}");
                    }
                    else
                    {
                        throw new InvalidOperationException($"Purpose {split.Purpose} is not supported in split allocation.");
                    }
                }

                MarkBankTxRouted(bankTx, $"Split Allocation ({string.Join(", ", summaries)}): {dto.Reason}", dto.OverriddenBy);
                await _dbContext.SaveChangesAsync(cancellationToken);
                await PostTransactionFeeIfAnyAsync(bankTx, paymentMethod, dto.OverriddenBy);

                if (tx != null) await tx.CommitAsync(cancellationToken);

                return new RouteBankDepositResultDto(
                    bankTx.Id,
                    dto.Purpose,
                    $"Split KES {bankTx.Amount:N2}: {string.Join(" + ", summaries)}.",
                    PaymentId: createdPaymentId);
            }

            if (dto.Purpose == BankDepositPurpose.VehicleRemittance)
            {
                if (!dto.DriverId.HasValue || !dto.VehicleId.HasValue)
                    throw new InvalidOperationException("Driver and Vehicle are required when routing a deposit to Vehicle Daily Targets.");

                await ApplyManualCorrectionInternalAsync(new ManualCorrectionDto(
                    BankTransactionId: bankTx.Id,
                    DriverId: dto.DriverId.Value,
                    VehicleId: dto.VehicleId.Value,
                    Reason: string.IsNullOrWhiteSpace(dto.Reason) ? "Routed to Vehicle Daily Targets" : dto.Reason.Trim(),
                    OverriddenBy: dto.OverriddenBy,
                    SaveAsRecognizedAlias: dto.SaveAsRecognizedAlias), autoConfirm: false, cancellationToken);

                var payment = await ConfirmTransactionInternalAsync(bankTx.Id, autoAllocate: false, cancellationToken);
                var allocRes = await _paymentAllocationService.AllocateArrearsFirstAsync(
                    payment.Id,
                    targetDate: bankTx.TransactionDate.Date,
                    holdSurplusForConfirmation: true,
                    actor: dto.OverriddenBy);

                if (!allocRes.IsSuccess)
                    throw new InvalidOperationException(allocRes.ErrorMessage ?? "Arrears-first allocation failed.");

                var allocVal = allocRes.Value!;
                decimal remainingSurplus = allocVal.HasSurplus ? allocVal.SurplusAmount : 0m;
                var autoDeductNotes = new List<string>();

                // Optional per-driver Auto-Deduction Rule on Surplus (1130 Loan / 2130 Savings)
                if (remainingSurplus > 0m && dto.DriverId.HasValue)
                {
                    var drv = await _dbContext.Drivers.AsNoTracking().FirstOrDefaultAsync(d => d.Id == dto.DriverId.Value, cancellationToken);
                    if (drv != null)
                    {
                        if (drv.AutoDeductLoanAmount.HasValue && drv.AutoDeductLoanAmount.Value > 0m && remainingSurplus > 0m)
                        {
                            var activeLoan = await _dbContext.DriverLoans
                                .Where(l => l.DriverId == drv.Id && l.Status == LoanStatus.Active && l.OutstandingPrincipal > 0m)
                                .OrderBy(l => l.DisbursementDate)
                                .FirstOrDefaultAsync(cancellationToken);

                            if (activeLoan != null)
                            {
                                decimal deductLoan = Math.Min(remainingSurplus, Math.Min(drv.AutoDeductLoanAmount.Value, activeLoan.OutstandingPrincipal));
                                if (deductLoan > 0m)
                                {
                                    var rep = new DriverLoanRepayment
                                    {
                                        DriverLoanId = activeLoan.Id,
                                        PaymentDate = bankTx.TransactionDate.Date,
                                        PrincipalPaid = deductLoan,
                                        InterestPaid = 0m,
                                        PaymentMethod = "Clearing",
                                        Reference = $"{bankTx.ExternalTransactionReference}-AUTOLOAN"
                                    };
                                    _dbContext.DriverLoanRepayments.Add(rep);
                                    activeLoan.OutstandingPrincipal -= deductLoan;
                                    if (activeLoan.OutstandingPrincipal <= 0m)
                                    {
                                        activeLoan.OutstandingPrincipal = 0m;
                                        activeLoan.Status = LoanStatus.PaidOff;
                                    }
                                    await _dbContext.SaveChangesAsync(cancellationToken);

                                    var jRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                                        AccountingDate: BusinessTime.ToBusinessDateEat(bankTx.TransactionDate),
                                        Description: $"Auto-deduct surplus to Driver Loan [{activeLoan.LoanReference}]",
                                        SourceType: AccountingSourceType.DriverLoan,
                                        SourceRecordId: rep.Id.ToString(),
                                        Lines:
                                        [
                                            new(AccountingCodes.UnallocatedPaymentClearing, deductLoan, 0m, $"Transfer surplus from Payment #{payment.Id}", payment.VehicleId, drv.Id),
                                            new(AccountingCodes.DriverLoansReceivable, 0m, deductLoan, $"Auto loan deduction ({activeLoan.LoanReference})", payment.VehicleId, drv.Id)
                                        ],
                                        IdempotencyKey: $"AUTO_DEDUCT_LOAN:{payment.Id}:{rep.Id}"), dto.OverriddenBy);
                                    if (!jRes.IsSuccess) throw new InvalidOperationException(jRes.ErrorMessage);
                                    rep.JournalEntryId = jRes.Value!.Id;
                                    remainingSurplus -= deductLoan;
                                    autoDeductNotes.Add($"Auto-deducted KES {deductLoan:N2} to Driver Loan");
                                }
                            }
                        }

                        if (drv.AutoDeductSavingsAmount.HasValue && drv.AutoDeductSavingsAmount.Value > 0m && remainingSurplus > 0m)
                        {
                            decimal deductSav = Math.Min(remainingSurplus, drv.AutoDeductSavingsAmount.Value);
                            if (deductSav > 0m)
                            {
                                var savTx = new DriverSavingsTransaction
                                {
                                    DriverId = drv.Id,
                                    TransactionDate = bankTx.TransactionDate.Date,
                                    MovementType = DriverSavingsMovementType.Contribution,
                                    Amount = deductSav,
                                    PaymentMethod = "Clearing",
                                    Reference = $"{bankTx.ExternalTransactionReference}-AUTOSAV",
                                    Notes = $"Auto-deduct surplus from Payment #{payment.Id}"
                                };
                                _dbContext.DriverSavingsTransactions.Add(savTx);
                                await _dbContext.SaveChangesAsync(cancellationToken);

                                var jRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                                    AccountingDate: BusinessTime.ToBusinessDateEat(bankTx.TransactionDate),
                                    Description: $"Auto-deduct surplus to Driver Savings ({drv.FullName})",
                                    SourceType: AccountingSourceType.DriverSavings,
                                    SourceRecordId: savTx.Id.ToString(),
                                    Lines:
                                    [
                                        new(AccountingCodes.UnallocatedPaymentClearing, deductSav, 0m, $"Transfer surplus from Payment #{payment.Id}", payment.VehicleId, drv.Id),
                                        new(AccountingCodes.DriverSavingsLiability, 0m, deductSav, $"Auto savings deduction ({drv.FullName})", payment.VehicleId, drv.Id)
                                    ],
                                    IdempotencyKey: $"AUTO_DEDUCT_SAV:{payment.Id}:{savTx.Id}"), dto.OverriddenBy);
                                if (!jRes.IsSuccess) throw new InvalidOperationException(jRes.ErrorMessage);
                                savTx.JournalEntryId = jRes.Value!.Id;
                                remainingSurplus -= deductSav;
                                autoDeductNotes.Add($"Auto-deducted KES {deductSav:N2} to Driver Savings");
                            }
                        }
                    }
                }

                await PostTransactionFeeIfAnyAsync(bankTx, paymentMethod, dto.OverriddenBy);

                if (tx != null) await tx.CommitAsync(cancellationToken);

                bool finalHasSurplus = remainingSurplus > 0m;
                string arrearText = allocVal.SettledItems.Count > 0
                    ? $" Settled {allocVal.SettledItems.Count} day(s) totaling KES {allocVal.TotalAllocated:N2}."
                    : string.Empty;
                string deductText = autoDeductNotes.Count > 0 ? " " + string.Join("; ", autoDeductNotes) + "." : string.Empty;
                string surplusText = finalHasSurplus
                    ? $" Surplus KES {remainingSurplus:N2} held in Clearing (2110)."
                    : string.Empty;

                return new RouteBankDepositResultDto(
                    bankTx.Id,
                    dto.Purpose,
                    $"Deposit KES {bankTx.Amount:N2} routed to Vehicle Remittance (Payment #{payment.Id}).{arrearText}{deductText}{surplusText}",
                    PaymentId: payment.Id,
                    SettledArrears: allocVal.SettledItems,
                    HasSurplus: finalHasSurplus,
                    SurplusAmount: remainingSurplus,
                    NextOperatingDate: finalHasSurplus ? allocVal.NextOperatingDate : null);
            }

            if (dto.Purpose == BankDepositPurpose.DriverSavings)
            {
                if (!dto.DriverId.HasValue)
                    throw new InvalidOperationException("A Driver must be selected for Driver Personal Savings.");

                var savRes = await _subledgerService.RecordSavingsContributionAsync(new DriverSavingsRequestDto(
                    DriverId: dto.DriverId.Value,
                    Amount: bankTx.Amount,
                    TransactionDate: bankTx.TransactionDate.Date,
                    PaymentMethod: paymentMethod,
                    Reference: bankTx.ExternalTransactionReference,
                    Notes: string.IsNullOrWhiteSpace(dto.Reason) ? $"Bank deposit {bankTx.ExternalTransactionReference}" : dto.Reason.Trim()),
                    dto.OverriddenBy);

                if (!savRes.IsSuccess)
                    throw new InvalidOperationException(savRes.ErrorMessage ?? "Failed to record driver savings contribution.");

                MarkBankTxRouted(bankTx, $"Routed to Driver Personal Savings: {dto.Reason}", dto.OverriddenBy);
                await _dbContext.SaveChangesAsync(cancellationToken);
                await PostTransactionFeeIfAnyAsync(bankTx, paymentMethod, dto.OverriddenBy);

                if (tx != null) await tx.CommitAsync(cancellationToken);

                return new RouteBankDepositResultDto(
                    bankTx.Id,
                    dto.Purpose,
                    $"Deposit KES {bankTx.Amount:N2} credited to {savRes.Value!.DriverName}'s Personal Savings (Account 2130).",
                    JournalEntryId: savRes.Value!.JournalEntryId);
            }

            if (dto.Purpose == BankDepositPurpose.DriverLoanRepayment)
            {
                if (!dto.DriverLoanId.HasValue)
                    throw new InvalidOperationException("No pending active driver loan is selected for this Driver Loan Repayment.");

                decimal principalPaid = dto.PrincipalPaid ?? bankTx.Amount;
                decimal interestPaid = dto.InterestPaid ?? 0m;
                if (principalPaid < 0m || interestPaid < 0m)
                    throw new InvalidOperationException("Principal and interest paid cannot be negative.");
                if (principalPaid + interestPaid != bankTx.Amount)
                    throw new InvalidOperationException($"Principal (KES {principalPaid:N2}) + Interest (KES {interestPaid:N2}) must equal deposit amount (KES {bankTx.Amount:N2}).");

                var loanRes = await _subledgerService.RecordDriverLoanRepaymentAsync(new DriverLoanRepaymentRequestDto(
                    DriverLoanId: dto.DriverLoanId.Value,
                    PrincipalPaid: principalPaid,
                    InterestPaid: interestPaid,
                    PaymentDate: bankTx.TransactionDate.Date,
                    PaymentMethod: paymentMethod,
                    Reference: bankTx.ExternalTransactionReference,
                    ExpectedDriverId: dto.DriverId),
                    dto.OverriddenBy);

                if (!loanRes.IsSuccess)
                    throw new InvalidOperationException(loanRes.ErrorMessage ?? "Failed to record driver loan repayment.");

                MarkBankTxRouted(bankTx, $"Routed to Driver Loan Repayment #{dto.DriverLoanId.Value}: {dto.Reason}", dto.OverriddenBy);
                await _dbContext.SaveChangesAsync(cancellationToken);
                await PostTransactionFeeIfAnyAsync(bankTx, paymentMethod, dto.OverriddenBy);

                if (tx != null) await tx.CommitAsync(cancellationToken);

                return new RouteBankDepositResultDto(
                    bankTx.Id,
                    dto.Purpose,
                    $"Deposit KES {bankTx.Amount:N2} applied to {loanRes.Value!.DriverName}'s Loan #{loanRes.Value!.LoanReference} (Remaining: KES {loanRes.Value!.OutstandingPrincipal:N2}).",
                    JournalEntryId: loanRes.Value!.JournalEntryId);
            }

            if (dto.Purpose == BankDepositPurpose.OwnerCapital)
            {
                var eqRes = await _subledgerService.RecordOwnerEquityMovementAsync(new OwnerEquityMovementRequestDto(
                    MovementType: OwnerEquityMovementType.Contribution,
                    Amount: bankTx.Amount,
                    TransactionDate: bankTx.TransactionDate.Date,
                    PaymentMethod: paymentMethod,
                    Description: string.IsNullOrWhiteSpace(dto.Reason)
                        ? $"Owner capital deposit {bankTx.ExternalTransactionReference}"
                        : dto.Reason.Trim()),
                    dto.OverriddenBy);

                if (!eqRes.IsSuccess)
                    throw new InvalidOperationException(eqRes.ErrorMessage ?? "Failed to record owner capital injection.");

                MarkBankTxRouted(bankTx, $"Routed to Owner Capital Injection: {dto.Reason}", dto.OverriddenBy);
                await _dbContext.SaveChangesAsync(cancellationToken);
                await PostTransactionFeeIfAnyAsync(bankTx, paymentMethod, dto.OverriddenBy);

                if (tx != null) await tx.CommitAsync(cancellationToken);

                return new RouteBankDepositResultDto(
                    bankTx.Id,
                    dto.Purpose,
                    $"Deposit KES {bankTx.Amount:N2} recorded as Owner Capital Injection (Account 3020).",
                    JournalEntryId: eqRes.Value!.JournalEntryId);
            }

            if (dto.Purpose == BankDepositPurpose.BankChargeOrFee)
            {
                string cashAcct = AccountingCodes.ResolveCashOrBankAccount(paymentMethod);
                var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                    AccountingDate: BusinessTime.ToBusinessDateEat(bankTx.TransactionDate),
                    Description: string.IsNullOrWhiteSpace(dto.Reason)
                        ? $"Bank charge / fee ({bankTx.ExternalTransactionReference})"
                        : dto.Reason.Trim(),
                    SourceType: AccountingSourceType.Manual,
                    SourceRecordId: $"BANK_FEE:{bankTx.Id}",
                    Lines:
                    [
                        new(AccountingCodes.AdministrativeExpenses, bankTx.Amount, 0m, $"Bank charge ({bankTx.BankName})"),
                        new(cashAcct, 0m, bankTx.Amount, $"Deducted from {paymentMethod}")
                    ],
                    IdempotencyKey: $"BANK_OUT_FEE:{bankTx.Id}"), dto.OverriddenBy);

                if (!jrnRes.IsSuccess)
                    throw new InvalidOperationException(jrnRes.ErrorMessage ?? "Failed to record bank charge.");

                MarkBankTxRouted(bankTx, $"Routed to Bank Charge / Fee: {dto.Reason}", dto.OverriddenBy);
                await _dbContext.SaveChangesAsync(cancellationToken);
                await PostTransactionFeeIfAnyAsync(bankTx, paymentMethod, dto.OverriddenBy);

                if (tx != null) await tx.CommitAsync(cancellationToken);

                return new RouteBankDepositResultDto(
                    bankTx.Id,
                    dto.Purpose,
                    $"Outgoing KES {bankTx.Amount:N2} recorded as Bank Charge / Fee.",
                    JournalEntryId: jrnRes.Value!.Id);
            }

            if (dto.Purpose == BankDepositPurpose.OwnerWithdrawal)
            {
                var eqRes = await _subledgerService.RecordOwnerEquityMovementAsync(new OwnerEquityMovementRequestDto(
                    MovementType: OwnerEquityMovementType.Withdrawal,
                    Amount: bankTx.Amount,
                    TransactionDate: bankTx.TransactionDate.Date,
                    PaymentMethod: paymentMethod,
                    Description: string.IsNullOrWhiteSpace(dto.Reason)
                        ? $"Owner withdrawal {bankTx.ExternalTransactionReference}"
                        : dto.Reason.Trim()),
                    dto.OverriddenBy);

                if (!eqRes.IsSuccess)
                    throw new InvalidOperationException(eqRes.ErrorMessage ?? "Failed to record owner withdrawal.");

                MarkBankTxRouted(bankTx, $"Routed to Owner Withdrawal: {dto.Reason}", dto.OverriddenBy);
                await _dbContext.SaveChangesAsync(cancellationToken);
                await PostTransactionFeeIfAnyAsync(bankTx, paymentMethod, dto.OverriddenBy);

                if (tx != null) await tx.CommitAsync(cancellationToken);

                return new RouteBankDepositResultDto(
                    bankTx.Id,
                    dto.Purpose,
                    $"Outgoing KES {bankTx.Amount:N2} recorded as Owner Withdrawal (Account 3030).",
                    JournalEntryId: eqRes.Value!.JournalEntryId);
            }

            if (dto.Purpose == BankDepositPurpose.BusinessLoanRepayment)
            {
                if (!dto.BusinessLoanId.HasValue)
                    throw new InvalidOperationException("No pending active business or vehicle loan is selected for this repayment.");

                decimal principalPaid = dto.PrincipalPaid ?? bankTx.Amount;
                decimal interestPaid = dto.InterestPaid ?? 0m;
                if (principalPaid < 0m || interestPaid < 0m)
                    throw new InvalidOperationException("Principal and interest paid cannot be negative.");
                if (principalPaid + interestPaid != bankTx.Amount)
                    throw new InvalidOperationException($"Principal (KES {principalPaid:N2}) + Interest (KES {interestPaid:N2}) must equal transaction amount (KES {bankTx.Amount:N2}).");

                var loanRes = await _subledgerService.RecordBusinessLoanRepaymentAsync(new BusinessLoanRepaymentRequestDto(
                    BusinessLoanId: dto.BusinessLoanId.Value,
                    PrincipalPaid: principalPaid,
                    InterestPaid: interestPaid,
                    PaymentDate: bankTx.TransactionDate.Date,
                    PaymentMethod: paymentMethod,
                    Reference: bankTx.ExternalTransactionReference,
                    ExpectedVehicleId: dto.VehicleId),
                    dto.OverriddenBy);

                if (!loanRes.IsSuccess)
                    throw new InvalidOperationException(loanRes.ErrorMessage ?? "Failed to record business loan repayment.");

                MarkBankTxRouted(bankTx, $"Routed to Business Loan Repayment #{dto.BusinessLoanId.Value}: {dto.Reason}", dto.OverriddenBy);
                await _dbContext.SaveChangesAsync(cancellationToken);
                await PostTransactionFeeIfAnyAsync(bankTx, paymentMethod, dto.OverriddenBy);

                if (tx != null) await tx.CommitAsync(cancellationToken);

                return new RouteBankDepositResultDto(
                    bankTx.Id,
                    dto.Purpose,
                    $"Outgoing KES {bankTx.Amount:N2} applied to {loanRes.Value!.LenderName} Loan #{loanRes.Value!.LoanReference}.",
                    JournalEntryId: loanRes.Value!.JournalEntryId);
            }

            if (dto.Purpose == BankDepositPurpose.SettleUnpaidExpense)
            {
                if (!dto.ExpenseId.HasValue)
                    throw new InvalidOperationException("An unpaid Credit Expense must be selected to settle.");

                var settleRes = await _expenseService.SettleCreditExpenseAsync(new SettleCreditExpenseDto(
                    ExpenseId: dto.ExpenseId.Value,
                    PaymentMethod: paymentMethod,
                    PaymentDate: bankTx.TransactionDate.Date,
                    Reference: bankTx.ExternalTransactionReference,
                    PaidBy: dto.OverriddenBy));

                if (!settleRes.IsSuccess)
                    throw new InvalidOperationException(settleRes.ErrorMessage ?? "Failed to settle unpaid expense.");

                MarkBankTxRouted(bankTx, $"Routed to Settle Unpaid Expense #{dto.ExpenseId.Value}: {dto.Reason}", dto.OverriddenBy);
                await _dbContext.SaveChangesAsync(cancellationToken);
                await PostTransactionFeeIfAnyAsync(bankTx, paymentMethod, dto.OverriddenBy);

                if (tx != null) await tx.CommitAsync(cancellationToken);

                return new RouteBankDepositResultDto(
                    bankTx.Id,
                    dto.Purpose,
                    $"Outgoing KES {bankTx.Amount:N2} settled unpaid Expense #{dto.ExpenseId.Value} (Accounts Payable 2140).");
            }

            if (dto.Purpose == BankDepositPurpose.DriverLoanDisbursement)
            {
                if (!dto.DriverId.HasValue)
                    throw new InvalidOperationException("A Driver must be selected for Driver Loan Disbursement.");

                var disbRes = await _subledgerService.DisburseDriverLoanAsync(new DisburseDriverLoanRequestDto(
                    DriverId: dto.DriverId.Value,
                    PrincipalAmount: bankTx.Amount,
                    InterestRatePercent: 0m,
                    DisbursementDate: bankTx.TransactionDate.Date,
                    PaymentMethod: paymentMethod,
                    Notes: string.IsNullOrWhiteSpace(dto.Reason) ? $"Bank transfer {bankTx.ExternalTransactionReference}" : dto.Reason.Trim()),
                    dto.OverriddenBy);

                if (!disbRes.IsSuccess)
                    throw new InvalidOperationException(disbRes.ErrorMessage ?? "Failed to disburse driver loan.");

                MarkBankTxRouted(bankTx, $"Routed to Driver Loan Disbursement: {dto.Reason}", dto.OverriddenBy);
                await _dbContext.SaveChangesAsync(cancellationToken);
                await PostTransactionFeeIfAnyAsync(bankTx, paymentMethod, dto.OverriddenBy);

                if (tx != null) await tx.CommitAsync(cancellationToken);

                return new RouteBankDepositResultDto(
                    bankTx.Id,
                    dto.Purpose,
                    $"Outgoing KES {bankTx.Amount:N2} recorded as Driver Loan Disbursement (Account 1130).",
                    JournalEntryId: disbRes.Value!.JournalEntryId);
            }

            if (dto.Purpose == BankDepositPurpose.DriverSavingsWithdrawal)
            {
                if (!dto.DriverId.HasValue)
                    throw new InvalidOperationException("A Driver must be selected for Driver Savings Withdrawal.");

                var wRes = await _subledgerService.RecordSavingsWithdrawalAsync(new DriverSavingsRequestDto(
                    DriverId: dto.DriverId.Value,
                    Amount: bankTx.Amount,
                    TransactionDate: bankTx.TransactionDate.Date,
                    PaymentMethod: paymentMethod,
                    Reference: bankTx.ExternalTransactionReference,
                    Notes: string.IsNullOrWhiteSpace(dto.Reason) ? $"Savings withdrawal {bankTx.ExternalTransactionReference}" : dto.Reason.Trim()),
                    dto.OverriddenBy);

                if (!wRes.IsSuccess)
                    throw new InvalidOperationException(wRes.ErrorMessage ?? "Failed to record driver savings withdrawal.");

                MarkBankTxRouted(bankTx, $"Routed to Driver Savings Withdrawal: {dto.Reason}", dto.OverriddenBy);
                await _dbContext.SaveChangesAsync(cancellationToken);
                await PostTransactionFeeIfAnyAsync(bankTx, paymentMethod, dto.OverriddenBy);

                if (tx != null) await tx.CommitAsync(cancellationToken);

                return new RouteBankDepositResultDto(
                    bankTx.Id,
                    dto.Purpose,
                    $"Outgoing KES {bankTx.Amount:N2} recorded as Driver Savings Withdrawal (Account 2130).",
                    JournalEntryId: wRes.Value!.JournalEntryId);
            }

            throw new InvalidOperationException($"Unsupported deposit purpose: {dto.Purpose}");
        }
        catch
        {
            if (tx != null) await tx.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private async Task PostTransactionFeeIfAnyAsync(BankTransaction bankTx, string paymentMethod, string actor)
    {
        if (bankTx.TransactionFee <= 0m || bankTx.TransactionFee >= bankTx.Amount)
            return;

        string cashAcct = AccountingCodes.ResolveCashOrBankAccount(paymentMethod);
        var feeRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
            AccountingDate: BusinessTime.ToBusinessDateEat(bankTx.TransactionDate),
            Description: $"Transaction fee extracted for {bankTx.ExternalTransactionReference}",
            SourceType: AccountingSourceType.Manual,
            SourceRecordId: $"TX_FEE:{bankTx.Id}",
            Lines:
            [
                new(AccountingCodes.BankAndMpesaCharges, bankTx.TransactionFee, 0m, $"{paymentMethod} transaction fee ({bankTx.ExternalTransactionReference})"),
                new(cashAcct, 0m, bankTx.TransactionFee, $"Net fee deduction from {paymentMethod} ({bankTx.ExternalTransactionReference})")
            ],
            IdempotencyKey: $"TX_FEE:{bankTx.Id}"), actor);

        if (!feeRes.IsSuccess)
            throw new InvalidOperationException(feeRes.ErrorMessage ?? "Failed to post transaction fee journal.");
    }

    private static void MarkBankTxRouted(BankTransaction bankTx, string reason, string actor)
    {
        bankTx.Status = BankTransactionStatus.ManuallyReconciled;
        bankTx.FinalResolutionStatus = PaymentResolutionStatus.ManuallyAssigned;
        bankTx.ManualCorrectionReason = reason.Trim();
        bankTx.OverriddenBy = actor;
        bankTx.OverriddenAt = DateTime.UtcNow;
        bankTx.ReviewReason = ReconciliationReviewReason.None;
        bankTx.ReviewReasonExplanation = null;
    }

    private static (DateTime BusinessDate, TimeSpan TimeOfDay) ResolveEatTransactionTimestamp(DateTime? requestDate, string? transTime)
    {
        if (!string.IsNullOrWhiteSpace(transTime))
        {
            var trimmed = transTime.Trim();
            if (DateTime.TryParseExact(trimmed, "yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var darajaDt))
                return (darajaDt.Date, darajaDt.TimeOfDay);

            if (DateTimeOffset.TryParse(trimmed, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var dto))
            {
                var eatOffset = TimeSpan.FromHours(3);
                var eat = dto.ToOffset(eatOffset);
                return (eat.Date, eat.TimeOfDay);
            }
        }

        if (requestDate.HasValue)
        {
            if (requestDate.Value.Kind == DateTimeKind.Utc)
            {
                var eat = requestDate.Value.AddHours(3);
                return (eat.Date, eat.TimeOfDay);
            }
            return (requestDate.Value.Date, requestDate.Value.TimeOfDay);
        }

        var nowEat = DateTime.UtcNow.AddHours(3);
        return (nowEat.Date, nowEat.TimeOfDay);
    }

    public async Task<WebhookReversalResultDto> ProcessWebhookReversalAsync(
        WebhookReversalRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.ExternalTransactionId))
            return new WebhookReversalResultDto(false, "Failed", null, null, "ExternalTransactionId is required.");

        var refCode = request.ExternalTransactionId.Trim();
        var channel = string.IsNullOrWhiteSpace(request.SourceChannel) ? "Bank" : request.SourceChannel.Trim();

        var bankTx = await _dbContext.BankTransactions
            .Include(t => t.Payment)
                .ThenInclude(p => p!.Allocations)
            .FirstOrDefaultAsync(t =>
                (t.SourceChannel == channel && t.ExternalTransactionReference == refCode) ||
                t.ExternalTransactionReference == refCode, cancellationToken);

        if (bankTx == null)
            return new WebhookReversalResultDto(false, "NotFound", null, null, $"Transaction '{refCode}' not found.");

        if (bankTx.Status == BankTransactionStatus.Reversed || bankTx.IsReversal)
            return new WebhookReversalResultDto(true, "DuplicateIgnored", bankTx.Id, null, "Transaction already reversed.");

        var txDate = bankTx.TransactionDate.Date;
        bool inClosedPeriod = await _dbContext.AccountingPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed && txDate >= p.StartDate.Date && txDate <= p.EndDate.Date, cancellationToken);

        bool hasAllocations = bankTx.Payment != null && (bankTx.Payment.Allocations.Count > 0 ||
            bankTx.Status == BankTransactionStatus.AutoReconciled ||
            bankTx.Status == BankTransactionStatus.ManuallyReconciled ||
            bankTx.Status == BankTransactionStatus.Confirmed);

        string reasonText = string.IsNullOrWhiteSpace(request.Reason) ? "Gateway reversal callback" : request.Reason.Trim();

        if (hasAllocations || inClosedPeriod)
        {
            bankTx.ReviewReason = ReconciliationReviewReason.ReversalDetected;
            bankTx.ReviewReasonExplanation = $"REVERSAL REQUIRED ({channel}): {reasonText}" + (inClosedPeriod ? " [Closed Accounting Period]" : " [Already Allocated]");
            _dbContext.Notifications.Add(new Notification
            {
                Title = $"⚠️ Reversal Required — {bankTx.ExternalTransactionReference}",
                Message = $"Gateway reversal received for {channel} {bankTx.ExternalTransactionReference} (KES {bankTx.Amount:N2}), but funds are {(inClosedPeriod ? "in a closed accounting period" : "already allocated")}. Manual reversal review required.",
                NotificationType = NotificationType.System,
                Severity = NotificationSeverity.Danger,
                RelatedEntity = "BankTransaction",
                RelatedEntityId = bankTx.Id,
                IsRead = false
            });
            await _dbContext.SaveChangesAsync(cancellationToken);
            return new WebhookReversalResultDto(true, "ReversalRequired", bankTx.Id, null, bankTx.ReviewReasonExplanation);
        }

        // Unallocated in 2110 and period is open -> auto-reverse safely
        int? reversalJournalId = null;
        var clearingJournal = await _dbContext.JournalEntries
            .Include(j => j.Lines)
                .ThenInclude(l => l.Account)
            .FirstOrDefaultAsync(j => j.Status != JournalEntryStatus.Reversed && j.SourceRecordId == bankTx.Id.ToString() &&
                j.SourceType == AccountingSourceType.PaymentReceipt, cancellationToken);

        if (clearingJournal != null)
        {
            var revLines = clearingJournal.Lines
                .Select(l => new JournalLineInputDto(l.Account.Code, l.CreditAmount, l.DebitAmount, $"Webhook Reversal: {l.Description}"))
                .ToList();
            var revRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: BusinessTime.ToBusinessDateEat(DateTime.UtcNow),
                Description: $"Auto-reversal of unallocated {channel} deposit {bankTx.ExternalTransactionReference}",
                SourceType: AccountingSourceType.PaymentReversal,
                SourceRecordId: bankTx.Id.ToString(),
                Lines: revLines,
                IdempotencyKey: $"WEBHOOK_REV:{bankTx.Id}"), "WebhookGateway");

            if (revRes.IsSuccess && revRes.Value != null)
            {
                clearingJournal.Status = JournalEntryStatus.Reversed;
                reversalJournalId = revRes.Value.Id;
            }
        }

        bankTx.Status = BankTransactionStatus.Reversed;
        bankTx.IsReversal = true;
        bankTx.ReversalReason = reasonText;
        bankTx.ReviewReason = ReconciliationReviewReason.None;
        bankTx.ReviewReasonExplanation = null;
        await _dbContext.SaveChangesAsync(cancellationToken);

        return new WebhookReversalResultDto(true, "Reversed", bankTx.Id, reversalJournalId, $"Transaction {bankTx.ExternalTransactionReference} reversed.");
    }

    private async Task EnsureNotInClosedPeriodAsync(DateTime date, string operation, CancellationToken cancellationToken = default)
    {
        var day = date.Date;
        bool inClosed = await _dbContext.AccountingPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed
                        && day >= p.StartDate.Date
                        && day <= p.EndDate.Date, cancellationToken);
        if (inClosed)
        {
            throw new InvalidOperationException($"Cannot {operation} dated {day:yyyy-MM-dd} because its accounting period is closed.");
        }
    }

    internal static int ComputeMatchConfidencePercent(string? depositorName, string? matchedName)
    {
        var a = DriverService.NormalizeAlias(depositorName ?? string.Empty);
        var b = DriverService.NormalizeAlias(matchedName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return 0;
        if (string.Equals(a, b, StringComparison.Ordinal)) return 100;

        var tokensA = a.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var tokensB = b.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int overlap = tokensA.Intersect(tokensB, StringComparer.Ordinal).Count();
        int union = tokensA.Union(tokensB, StringComparer.Ordinal).Count();
        double jaccard = union > 0 ? (double)overlap / union : 0.0;

        // Penalize single-token partial matches heavily so they never auto-confirm
        if (overlap < 2 && (tokensA.Length > 1 || tokensB.Length > 1))
            return (int)Math.Round(jaccard * 60.0);

        // Non-exact / reordered fuzzy matches cap at 90% so AutoConfirmConfidenceThreshold >= 95 routes to manual review
        return Math.Min(90, (int)Math.Round(jaccard * 100.0));
    }

    // =========================================================================
    // Option A: Direct CSV / Excel Statement Import into BankTransactions
    // Stages deposits as Unmatched (never auto-settles remittances or loans).
    // =========================================================================

    private sealed record EvaluatedStatementUploadRow(
        int RowNumber,
        DateTime? TransactionDate,
        TimeSpan TransactionTime,
        string DepositorName,
        string RawNarration,
        string Reference,
        decimal Amount,
        decimal? RunningBalance,
        string Direction,
        string Status,
        string StatusReason,
        string Fingerprint
    );

    public async Task<StatementUploadPreviewDto> PreviewStatementUploadAsync(
        Stream stream,
        string fileName,
        string sourceChannel,
        string bankName,
        CancellationToken cancellationToken = default)
    {
        var channel = string.IsNullOrWhiteSpace(sourceChannel) ? "Bank" : sourceChannel.Trim();
        var bank = string.IsNullOrWhiteSpace(bankName) ? channel : bankName.Trim();
        var evaluated = await ParseAndEvaluateStatementUploadAsync(stream, fileName, channel, bank, cancellationToken);

        return new StatementUploadPreviewDto(
            FileName: fileName,
            SourceChannel: channel,
            BankName: bank,
            TotalRows: evaluated.Count,
            ReadyCount: evaluated.Count(r => r.Status == "Ready"),
            DuplicateCount: evaluated.Count(r => r.Status == "Duplicate"),
            SkippedDebitCount: evaluated.Count(r => r.Status == "SkippedDebit"),
            ClosedPeriodCount: evaluated.Count(r => r.Status == "ClosedPeriod"),
            InvalidCount: evaluated.Count(r => r.Status == "Invalid"),
            ReadyTotalAmount: evaluated.Where(r => r.Status == "Ready").Sum(r => r.Amount),
            Rows: [.. evaluated.Select(r => new StatementUploadRowPreviewDto(
                r.RowNumber,
                r.TransactionDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                r.DepositorName,
                r.Reference,
                r.Amount,
                r.Direction,
                r.Status,
                r.StatusReason))]
        );
    }

    public async Task<StatementUploadCommitResultDto> CommitStatementUploadAsync(
        Stream stream,
        string fileName,
        string sourceChannel,
        string bankName,
        string importedBy,
        CancellationToken cancellationToken = default)
    {
        var channel = string.IsNullOrWhiteSpace(sourceChannel) ? "Bank" : sourceChannel.Trim();
        var bank = string.IsNullOrWhiteSpace(bankName) ? channel : bankName.Trim();
        var actor = string.IsNullOrWhiteSpace(importedBy) ? "Owner" : importedBy.Trim();
        var safeFileName = string.IsNullOrWhiteSpace(fileName) ? "statement.csv" : fileName.Trim();

        var evaluated = await ParseAndEvaluateStatementUploadAsync(stream, safeFileName, channel, bank, cancellationToken);
        var readyRows = evaluated.Where(r => r.Status == "Ready" && r.TransactionDate.HasValue).ToList();

        var batch = new BankImportBatch
        {
            BatchReference = $"STMT-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
            SourceType = ImportSourceType.Csv,
            BankName = bank,
            ImportDate = DateTime.UtcNow,
            FileName = safeFileName,
            TotalRecords = evaluated.Count,
            SuccessfulCount = readyRows.Count,
            DuplicateCount = evaluated.Count(r => r.Status == "Duplicate"),
            FailedCount = evaluated.Count(r => r.Status is "Invalid" or "ClosedPeriod"),
            ImportedBy = actor,
            Status = ImportBatchStatus.Completed,
            ErrorSummary = evaluated.Any(r => r.Status == "ClosedPeriod")
                ? $"{evaluated.Count(r => r.Status == "ClosedPeriod")} row(s) skipped due to closed accounting period."
                : null
        };

        _dbContext.BankImportBatches.Add(batch);
        await _dbContext.SaveChangesAsync(cancellationToken);

        foreach (var row in readyRows)
        {
            var normalizedDepositor = DriverService.NormalizeAlias(row.DepositorName);
            var tx = new BankTransaction
            {
                BatchId = batch.Id,
                ExternalTransactionReference = row.Reference,
                SourceChannel = channel,
                TransactionFingerprint = row.Fingerprint,
                TransactionDate = row.TransactionDate!.Value.Date,
                TransactionTime = row.TransactionTime,
                Amount = Math.Round(row.Amount, 2, MidpointRounding.AwayFromZero),
                ExternalAccountBalance = row.RunningBalance.HasValue
                    ? Math.Round(row.RunningBalance.Value, 2, MidpointRounding.AwayFromZero)
                    : null,
                Currency = "KES",
                Direction = TransactionDirection.Credit,
                TransactionType = BankTransactionType.Deposit,
                SourceType = PaymentSourceType.BankStatement,
                DepositorName = row.DepositorName,
                OriginalDepositorName = row.DepositorName,
                NormalizedDepositorName = normalizedDepositor,
                RawNarration = row.RawNarration,
                BankName = bank,
                Status = BankTransactionStatus.Unmatched,
                ReviewReason = ReconciliationReviewReason.ManualCorrectionRequired,
                ReviewReasonExplanation = "Imported from bank statement — awaiting manual match & allocation",
                PaymentId = null
            };
            _dbContext.BankTransactions.Add(tx);
        }

        _dbContext.AuditLogs.Add(new AuditLog
        {
            Entity = "BankImportBatch",
            EntityId = batch.Id.ToString(CultureInfo.InvariantCulture),
            Action = "BankStatementImported",
            PerformedBy = actor,
            Timestamp = DateTime.UtcNow,
            Description = $"Imported {readyRows.Count} deposit(s) from {safeFileName} ({batch.DuplicateCount} duplicate(s) skipped).",
            MetadataJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                batch.BatchReference,
                FileName = safeFileName,
                SourceChannel = channel,
                BankName = bank,
                TotalRows = evaluated.Count,
                ImportedCount = readyRows.Count,
                DuplicateCount = batch.DuplicateCount,
                SkippedDebitCount = evaluated.Count(r => r.Status == "SkippedDebit"),
                ClosedPeriodCount = evaluated.Count(r => r.Status == "ClosedPeriod"),
                ImportedTotalAmount = readyRows.Sum(r => r.Amount),
                EatTimestamp = DateTime.UtcNow.AddHours(3).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            })
        });

        await _dbContext.SaveChangesAsync(cancellationToken);

        var minDate = readyRows.Count > 0 ? readyRows.Min(r => r.TransactionDate!.Value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
        var maxDate = readyRows.Count > 0 ? readyRows.Max(r => r.TransactionDate!.Value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;

        return new StatementUploadCommitResultDto(
            BatchId: batch.Id,
            BatchReference: batch.BatchReference,
            FileName: safeFileName,
            TotalRows: evaluated.Count,
            ImportedCount: readyRows.Count,
            DuplicateCount: batch.DuplicateCount,
            SkippedDebitCount: evaluated.Count(r => r.Status == "SkippedDebit"),
            ClosedPeriodCount: evaluated.Count(r => r.Status == "ClosedPeriod"),
            InvalidCount: evaluated.Count(r => r.Status == "Invalid"),
            ImportedTotalAmount: readyRows.Sum(r => r.Amount),
            DateRangeStart: minDate,
            DateRangeEnd: maxDate
        );
    }

    private async Task<List<EvaluatedStatementUploadRow>> ParseAndEvaluateStatementUploadAsync(
        Stream stream,
        string fileName,
        string sourceChannel,
        string bankName,
        CancellationToken cancellationToken)
    {
        var rawTable = ReadStatementTabularRows(stream, fileName);
        if (rawTable.Count < 2)
        {
            throw new InvalidOperationException("The uploaded statement file contains no data rows.");
        }

        // Auto-detect header row within the first 15 rows
        int headerRowIdx = -1;
        int colDate = -1, colDesc = -1, colRef = -1, colCredit = -1, colDebit = -1, colAmount = -1, colBalance = -1;

        int maxHeaderScan = Math.Min(15, rawTable.Count);
        for (int i = 0; i < maxHeaderScan; i++)
        {
            var row = rawTable[i];
            int d = -1, desc = -1, rf = -1, cr = -1, dr = -1, amt = -1, bal = -1;
            for (int c = 0; c < row.Count; c++)
            {
                var h = (row[c] ?? string.Empty).Trim().ToLowerInvariant();
                if (string.IsNullOrEmpty(h)) continue;

                if (d < 0 && (h == "date" || h.Contains("transaction date") || h.Contains("trans date") || h.Contains("completion time") || h.Contains("posting date") || h.Contains("value date")))
                    d = c;
                else if (desc < 0 && (h.Contains("depositor") || h.Contains("description") || h.Contains("details") || h.Contains("narration") || h.Contains("particulars") || h.Contains("other party") || h.Contains("payer") || h.Contains("sender")))
                    desc = c;
                else if (rf < 0 && (h == "ref" || h.Contains("reference") || h.Contains("receipt") || h.Contains("trans id") || h.Contains("transaction id") || h.Contains("mpesa")))
                    rf = c;
                else if (cr < 0 && (h.Contains("credit") || h.Contains("paid in") || h.Contains("deposit") || h.Contains("money in") || h.Contains("amount in")))
                    cr = c;
                else if (dr < 0 && (h.Contains("debit") || h.Contains("withdrawn") || h.Contains("withdrawal") || h.Contains("money out") || h.Contains("amount out")))
                    dr = c;
                else if (amt < 0 && (h == "amount" || h == "amount (kes)" || h == "amount(kes)"))
                    amt = c;
                else if (bal < 0 && (h.Contains("balance")))
                    bal = c;
            }

            if (d >= 0 && (cr >= 0 || amt >= 0 || dr >= 0))
            {
                headerRowIdx = i;
                colDate = d;
                colDesc = desc;
                colRef = rf;
                colCredit = cr;
                colDebit = dr;
                colAmount = amt;
                colBalance = bal;
                break;
            }
        }

        if (headerRowIdx < 0)
        {
            throw new InvalidOperationException("Could not detect statement columns. Ensure the file has Date and Credit/Amount columns (or download the blank CSV template).");
        }

        // Load closed accounting periods and existing references/fingerprints once
        var closedPeriods = await _dbContext.AccountingPeriods
            .AsNoTracking()
            .Where(p => p.Status == AccountingPeriodStatus.Closed)
            .Select(p => new { Start = p.StartDate.Date, End = p.EndDate.Date })
            .ToListAsync(cancellationToken);

        var existingRefs = new HashSet<string>(
            await _dbContext.BankTransactions
                .AsNoTracking()
                .Where(t => t.SourceChannel == sourceChannel && t.ExternalTransactionReference != "")
                .Select(t => t.ExternalTransactionReference)
                .ToListAsync(cancellationToken),
            StringComparer.OrdinalIgnoreCase);

        var existingFingerprints = new HashSet<string>(
            await _dbContext.BankTransactions
                .AsNoTracking()
                .Where(t => t.TransactionFingerprint != "")
                .Select(t => t.TransactionFingerprint)
                .ToListAsync(cancellationToken),
            StringComparer.OrdinalIgnoreCase);

        var seenRefsInFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenFingerprintsInFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var occurrenceCounter = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var results = new List<EvaluatedStatementUploadRow>();

        for (int i = headerRowIdx + 1; i < rawTable.Count; i++)
        {
            var row = rawTable[i];
            if (row.All(string.IsNullOrWhiteSpace)) continue;

            string GetCell(int idx) => idx >= 0 && idx < row.Count ? (row[idx] ?? string.Empty).Trim() : string.Empty;

            var dateRaw = GetCell(colDate);
            var descRaw = GetCell(colDesc);
            var refRaw = GetCell(colRef);
            var creditRaw = GetCell(colCredit);
            var debitRaw = GetCell(colDebit);
            var amountRaw = GetCell(colAmount);
            var balRaw = GetCell(colBalance);

            if (!TryParseStatementDate(dateRaw, out var parsedDate, out var parsedTime))
            {
                results.Add(new EvaluatedStatementUploadRow(
                    i + 1, null, TimeSpan.Zero, descRaw, descRaw, refRaw, 0m, null, "Unknown",
                    "Invalid", $"Unrecognized date '{dateRaw}'", string.Empty));
                continue;
            }

            decimal credit = ParseStatementDecimal(creditRaw);
            decimal debit = ParseStatementDecimal(debitRaw);
            decimal? runningBal = string.IsNullOrWhiteSpace(balRaw) ? null : ParseStatementDecimal(balRaw);

            if (credit <= 0m && debit <= 0m && colAmount >= 0 && !string.IsNullOrWhiteSpace(amountRaw))
            {
                var signedAmt = ParseStatementDecimal(amountRaw);
                if (signedAmt > 0m) credit = signedAmt;
                else if (signedAmt < 0m) debit = Math.Abs(signedAmt);
            }

            if (debit > 0m && credit <= 0m)
            {
                results.Add(new EvaluatedStatementUploadRow(
                    i + 1, parsedDate, parsedTime, string.IsNullOrWhiteSpace(descRaw) ? "Bank Outflow" : descRaw,
                    descRaw, refRaw, debit, runningBal, "Debit",
                    "SkippedDebit", "Debit / withdrawal — record outflows in Operating Expenses", string.Empty));
                continue;
            }

            if (credit <= 0m)
            {
                results.Add(new EvaluatedStatementUploadRow(
                    i + 1, parsedDate, parsedTime, descRaw, descRaw, refRaw, 0m, runningBal, "Unknown",
                    "Invalid", "Zero or missing credit amount", string.Empty));
                continue;
            }

            var depositor = string.IsNullOrWhiteSpace(descRaw) ? "Unknown Depositor" : descRaw;
            var normalizedDepositor = DriverService.NormalizeAlias(depositor);
            var occKey = $"{sourceChannel}|{parsedDate:yyyy-MM-dd}|{credit:F2}|{normalizedDepositor}|{refRaw}";
            occurrenceCounter[occKey] = occurrenceCounter.TryGetValue(occKey, out var cnt) ? cnt + 1 : 1;
            int seq = occurrenceCounter[occKey];

            string effectiveRef = !string.IsNullOrWhiteSpace(refRaw)
                ? refRaw
                : $"STMT-{ComputeShortSha256($"{occKey}|{seq}")}";

            string fingerprint = ComputeShortSha256($"{bankName}|{sourceChannel}|{parsedDate:yyyy-MM-dd}|{credit:F2}|{effectiveRef}|{normalizedDepositor}");

            bool inClosed = closedPeriods.Any(p => parsedDate.Date >= p.Start && parsedDate.Date <= p.End);
            if (inClosed)
            {
                results.Add(new EvaluatedStatementUploadRow(
                    i + 1, parsedDate, parsedTime, depositor, descRaw, effectiveRef, credit, runningBal, "Credit",
                    "ClosedPeriod", $"Date {parsedDate:yyyy-MM-dd} falls in a closed accounting period", fingerprint));
                continue;
            }

            bool isDup = existingRefs.Contains(effectiveRef)
                || existingFingerprints.Contains(fingerprint)
                || seenRefsInFile.Contains(effectiveRef)
                || seenFingerprintsInFile.Contains(fingerprint);

            if (isDup)
            {
                results.Add(new EvaluatedStatementUploadRow(
                    i + 1, parsedDate, parsedTime, depositor, descRaw, effectiveRef, credit, runningBal, "Credit",
                    "Duplicate", "Already imported (matching reference or fingerprint)", fingerprint));
                continue;
            }

            seenRefsInFile.Add(effectiveRef);
            seenFingerprintsInFile.Add(fingerprint);

            results.Add(new EvaluatedStatementUploadRow(
                i + 1, parsedDate, parsedTime, depositor, descRaw, effectiveRef, credit, runningBal, "Credit",
                "Ready", "Will stage as Unmatched deposit", fingerprint));
        }

        return results;
    }

    private static List<List<string>> ReadStatementTabularRows(Stream stream, string fileName)
    {
        var ext = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
        if (ext is ".xlsx" or ".xlsm")
        {
            using var wb = new XLWorkbook(stream);
            var ws = wb.Worksheets.FirstOrDefault()
                ?? throw new InvalidOperationException("The Excel workbook contains no worksheets.");
            var used = ws.RangeUsed();
            if (used == null) return [];

            var rows = new List<List<string>>();
            int firstCol = used.FirstColumn().ColumnNumber();
            int lastCol = used.LastColumn().ColumnNumber();
            foreach (var r in used.Rows())
            {
                var line = new List<string>(lastCol - firstCol + 1);
                for (int c = firstCol; c <= lastCol; c++)
                {
                    var cell = r.Cell(c - firstCol + 1);
                    if (cell.DataType == XLDataType.DateTime)
                        line.Add(cell.GetDateTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                    else
                        line.Add(cell.GetFormattedString().Trim());
                }
                rows.Add(line);
            }
            return rows;
        }

        // Default: RFC-4180 CSV
        var csvRows = new List<List<string>>();
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) != null)
        {
            csvRows.Add(ParseCsvLine(rawLine));
        }
        return csvRows;
    }

    private static List<string> ParseCsvLine(string line)
    {
        var cells = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        sb.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    sb.Append(ch);
                }
            }
            else if (ch == '"')
            {
                inQuotes = true;
            }
            else if (ch == ',')
            {
                cells.Add(sb.ToString().Trim());
                sb.Clear();
            }
            else
            {
                sb.Append(ch);
            }
        }
        cells.Add(sb.ToString().Trim());
        return cells;
    }

    private static bool TryParseStatementDate(string raw, out DateTime date, out TimeSpan time)
    {
        date = default;
        time = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string[] formats =
        [
            "yyyy-MM-dd",
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-dd HH:mm",
            "dd/MM/yyyy",
            "dd/MM/yyyy HH:mm:ss",
            "dd/MM/yyyy HH:mm",
            "d/M/yyyy",
            "dd-MM-yyyy",
            "dd-MM-yyyy HH:mm:ss",
            "dd MMM yyyy",
            "d MMM yyyy",
            "MM/dd/yyyy",
            "yyyy/MM/dd"
        ];

        if (DateTime.TryParseExact(raw.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
            || DateTime.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
        {
            date = dt.Date;
            time = dt.TimeOfDay;
            return true;
        }

        return false;
    }

    private static decimal ParseStatementDecimal(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0m;
        var s = raw.Trim()
            .Replace("KES", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("KSH", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace(",", string.Empty)
            .Replace(" ", string.Empty);

        bool neg = false;
        if (s.StartsWith('(') && s.EndsWith(')'))
        {
            neg = true;
            s = s[1..^1];
        }

        if (decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var val))
            return neg ? -Math.Abs(val) : val;

        return 0m;
    }

    private static string ComputeShortSha256(string input)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash)[..16];
    }
}
