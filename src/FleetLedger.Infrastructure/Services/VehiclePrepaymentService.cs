using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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

public class VehiclePrepaymentService(
    FleetLedgerDbContext dbContext,
    IAuditService auditService,
    IJournalService? journalService = null) : IVehiclePrepaymentService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAuditService _auditService = auditService;
    private readonly IJournalService _journalService = journalService ?? new JournalService(dbContext, auditService);

    public async Task<Result<VehiclePrepaymentDto>> CreatePrepaymentFromPaymentAsync(
        CreatePrepaymentRequestDto request,
        string actor = "System")
    {
        if (request.Amount.HasValue && request.Amount.Value <= 0m)
            return Result<VehiclePrepaymentDto>.Failure("Prepayment amount must be strictly greater than zero.");

        var paymentMeta = await _dbContext.Payments
            .AsNoTracking()
            .Where(p => p.Id == request.PaymentId)
            .Select(p => new { p.Id, p.VehicleId })
            .FirstOrDefaultAsync();

        if (paymentMeta == null)
            return Result<VehiclePrepaymentDto>.Failure($"Payment ID {request.PaymentId} not found.");

        using var vehicleLock = await VehicleOperationLock.AcquireAsync(paymentMeta.VehicleId);
        {
            if (!string.IsNullOrWhiteSpace(request.IdempotencyKey))
            {
                var existingMovement = await _dbContext.PrepaymentMovements
                    .AsNoTracking()
                    .Include(m => m.VehiclePrepayment).ThenInclude(vp => vp.Vehicle)
                    .Include(m => m.VehiclePrepayment).ThenInclude(vp => vp.Driver)
                    .FirstOrDefaultAsync(m => m.IdempotencyKey == request.IdempotencyKey);

                if (existingMovement != null)
                {
                    return Result<VehiclePrepaymentDto>.Success(MapToDto(existingMovement.VehiclePrepayment));
                }
            }

            var isRelational = _dbContext.Database.IsRelational();
            var shouldManageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
            using var tx = shouldManageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

            try
            {
                var payment = await _dbContext.Payments
                    .Include(p => p.Allocations)
                    .Include(p => p.BankTransaction)
                    .Include(p => p.Vehicle)
                    .Include(p => p.Driver)
                    .FirstOrDefaultAsync(p => p.Id == request.PaymentId);

                if (payment == null)
                    return Result<VehiclePrepaymentDto>.Failure($"Payment ID {request.PaymentId} not found.");

                if (payment.Status == PaymentStatus.Reversed)
                    return Result<VehiclePrepaymentDto>.Failure("Cannot create a prepayment from a reversed payment.");

                decimal alreadyAllocated = payment.Allocations
                    .Where(a => a.Status == PaymentAllocationStatus.Active)
                    .Sum(a => a.AllocatedAmount);

                decimal alreadyInPrepayments = await _dbContext.VehiclePrepayments
                    .Where(vp => vp.SourcePaymentId == payment.Id)
                    .SumAsync(vp => vp.OriginalAmount - vp.ReversedAmount);

                decimal availableFromPayment = payment.Amount - alreadyAllocated - alreadyInPrepayments;
                if (availableFromPayment <= 0m)
                    return Result<VehiclePrepaymentDto>.Failure("Payment has no remaining unallocated funds available for prepayment.");

                decimal amountToRecord = request.Amount ?? availableFromPayment;
                if (amountToRecord <= 0m)
                    return Result<VehiclePrepaymentDto>.Failure("Prepayment amount must be strictly greater than zero.");

                if (amountToRecord > availableFromPayment)
                {
                    return Result<VehiclePrepaymentDto>.Failure(
                        $"Requested prepayment (KES {amountToRecord:N2}) exceeds remaining unallocated payment funds (KES {availableFromPayment:N2}).");
                }

                string paymentMethod = ResolvePaymentMethod(payment);
                var nowUtc = DateTime.UtcNow;
                string prepRef = $"PREP-{nowUtc:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

                var prepayment = new VehiclePrepayment
                {
                    PrepaymentReference = prepRef,
                    VehicleId = payment.VehicleId,
                    DriverId = payment.DriverId,
                    SourcePaymentId = payment.Id,
                    PaymentMethod = paymentMethod,
                    OriginalAmount = amountToRecord,
                    AvailableAmount = amountToRecord,
                    AppliedAmount = 0m,
                    RecognizedAmount = 0m,
                    RefundedAmount = 0m,
                    ReversedAmount = 0m,
                    LiabilityBalance = amountToRecord,
                    Currency = "KES",
                    LiabilityAccountCode = PrepaymentAccountingCodes.VehiclePrepaymentLiabilityAccount,
                    RevenueAccountCode = PrepaymentAccountingCodes.OperatingRemittanceRevenueAccount,
                    Notes = request.Notes ?? payment.Notes,
                    CreatedBy = actor,
                    CreatedAt = nowUtc,
                    Version = 1
                };
                prepayment.RecalculateStatusAndLiability();

                _dbContext.VehiclePrepayments.Add(prepayment);
                await _dbContext.SaveChangesAsync();

                var movement = new PrepaymentMovement
                {
                    VehiclePrepaymentId = prepayment.Id,
                    MovementSequence = 1,
                    MovementType = PrepaymentMovementType.PrepaymentReceived,
                    Amount = amountToRecord,
                    AvailableAfter = prepayment.AvailableAmount,
                    AppliedAfter = prepayment.AppliedAmount,
                    RecognizedAfter = prepayment.RecognizedAmount,
                    RefundedAfter = prepayment.RefundedAmount,
                    ReversedAfter = prepayment.ReversedAmount,
                    LiabilityAfter = prepayment.LiabilityBalance,
                    DebitAccountCode = null,
                    CreditAccountCode = PrepaymentAccountingCodes.VehiclePrepaymentLiabilityAccount,
                    MovementDate = nowUtc,
                    EffectiveOperatingDate = BusinessTime.ToBusinessDateEat(payment.PaymentDate),
                    RelatedPaymentId = payment.Id,
                    Reference = prepRef,
                    Explanation = string.IsNullOrWhiteSpace(request.Notes)
                        ? $"Prepayment liability recorded from {paymentMethod} Payment #{payment.Id}."
                        : request.Notes.Trim(),
                    Actor = actor,
                    IdempotencyKey = request.IdempotencyKey,
                    CreatedAt = nowUtc
                };
                _dbContext.PrepaymentMovements.Add(movement);
                await _dbContext.SaveChangesAsync();

                var payDateEat = BusinessTime.ToBusinessDateEat(payment.PaymentDate);
                var cashAcct = AccountingCodes.ResolveCashOrBankAccount(paymentMethod);
                var rcptRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                    AccountingDate: payDateEat,
                    Description: $"Vehicle payment receipt #{payment.Id}",
                    SourceType: AccountingSourceType.PaymentReceipt,
                    SourceRecordId: payment.Id.ToString(),
                    Lines:
                    [
                        new(cashAcct, payment.Amount, 0m, $"Payment receipt ({paymentMethod})", payment.VehicleId, payment.DriverId),
                        new(AccountingCodes.UnallocatedPaymentClearing, 0m, payment.Amount, $"Unallocated payment clearing #{payment.Id}", payment.VehicleId, payment.DriverId)
                    ],
                    IdempotencyKey: $"PAY_RCPT:{payment.Id}"), actor);
                if (!rcptRes.IsSuccess) throw new InvalidOperationException(rcptRes.ErrorMessage);

                var prepJrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                    AccountingDate: payDateEat,
                    Description: $"Vehicle prepayment liability {prepRef}",
                    SourceType: AccountingSourceType.PrepaymentCreated,
                    SourceRecordId: prepayment.Id.ToString(),
                    Lines:
                    [
                        new(AccountingCodes.UnallocatedPaymentClearing, amountToRecord, 0m, $"Transfer excess to prepayment {prepRef}", payment.VehicleId, payment.DriverId),
                        new(AccountingCodes.VehiclePrepaymentLiability, 0m, amountToRecord, $"Unearned prepayment liability {prepRef}", payment.VehicleId, payment.DriverId)
                    ],
                    IdempotencyKey: $"PREP_CREATE:{prepayment.Id}"), actor);
                if (!prepJrnRes.IsSuccess) throw new InvalidOperationException(prepJrnRes.ErrorMessage);

                if (tx != null)
                    await tx.CommitAsync();

                await _auditService.LogAsync(
                    action: "PrepaymentCreated",
                    entity: "VehiclePrepayment",
                    entityId: prepayment.Id.ToString(),
                    oldValue: null,
                    newValue: $"{prepRef}: KES {amountToRecord:N2} ({paymentMethod})",
                    description: $"Created vehicle prepayment {prepRef} for {payment.Vehicle?.RegistrationNumber ?? $"Vehicle #{payment.VehicleId}"} from Payment #{payment.Id}.");

                prepayment.Vehicle = payment.Vehicle!;
                prepayment.Driver = payment.Driver;
                return Result<VehiclePrepaymentDto>.Success(MapToDto(prepayment));
            }
            catch (Exception ex)
            {
                if (tx != null)
                    await tx.RollbackAsync();
                return Result<VehiclePrepaymentDto>.Failure($"Failed to create prepayment: {ex.Message}");
            }
        }
    }

    public async Task<Result<PaymentAllocationResultDto>> AllocatePrepaymentToRemittanceAsync(
        AllocatePrepaymentRequestDto request,
        string actor = "System",
        DateTime? currentBusinessDateEat = null)
    {
        if (request.Amount <= 0m)
            return Result<PaymentAllocationResultDto>.Failure("Allocation amount must be strictly greater than zero.");

        var prepMeta = await _dbContext.VehiclePrepayments
            .AsNoTracking()
            .Where(vp => vp.Id == request.VehiclePrepaymentId)
            .Select(vp => new { vp.Id, vp.VehicleId })
            .FirstOrDefaultAsync();

        if (prepMeta == null)
            return Result<PaymentAllocationResultDto>.Failure($"Prepayment ID {request.VehiclePrepaymentId} not found.");

        using var vehicleLock = await VehicleOperationLock.AcquireAsync(prepMeta.VehicleId);
        {
            var isRelational = _dbContext.Database.IsRelational();
            var shouldManageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
            using var tx = shouldManageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

            try
            {
                var prepayment = await _dbContext.VehiclePrepayments
                    .Include(vp => vp.Vehicle)
                    .FirstOrDefaultAsync(vp => vp.Id == request.VehiclePrepaymentId);

                if (prepayment == null)
                    return Result<PaymentAllocationResultDto>.Failure($"Prepayment ID {request.VehiclePrepaymentId} not found.");

                if (request.Amount > prepayment.AvailableAmount)
                {
                    return Result<PaymentAllocationResultDto>.Failure(
                        $"Cannot allocate KES {request.Amount:N2}. Remaining available prepayment balance is KES {prepayment.AvailableAmount:N2}.");
                }

                if (!prepayment.SourcePaymentId.HasValue)
                    return Result<PaymentAllocationResultDto>.Failure("Prepayment has no linked source payment.");

                var remittance = await _dbContext.DailyRemittances
                    .Include(dr => dr.Allocations)
                    .Include(dr => dr.Adjustments)
                    .Include(dr => dr.Vehicle)
                    .Include(dr => dr.DriverShifts)
                    .FirstOrDefaultAsync(dr => dr.Id == request.DailyRemittanceId);

                if (remittance == null)
                    return Result<PaymentAllocationResultDto>.Failure($"Daily remittance ID {request.DailyRemittanceId} not found.");

                if (remittance.VehicleId != prepayment.VehicleId)
                    return Result<PaymentAllocationResultDto>.Failure("Cannot allocate a vehicle prepayment to a different vehicle's remittance.");

                if (await IsDateInClosedPeriodAsync(remittance.RemittanceDate))
                    return Result<PaymentAllocationResultDto>.Failure($"Cannot allocate prepayment to a closed accounting period ({remittance.RemittanceDate:yyyy-MM}).");

                var blockReason = await GetPrepaymentNonOperatingBlockReasonAsync(remittance, currentBusinessDateEat ?? BusinessTime.GetCurrentBusinessDateEat());
                if (blockReason != null)
                    return Result<PaymentAllocationResultDto>.Failure(blockReason);

                var businessToday = (currentBusinessDateEat ?? BusinessTime.GetCurrentBusinessDateEat()).Date;
                bool isEligibleForImmediateRecognition = remittance.RemittanceDate.Date <= businessToday;
                var nowUtc = DateTime.UtcNow;

                var allocation = new PaymentAllocation
                {
                    PaymentId = prepayment.SourcePaymentId.Value,
                    DailyRemittanceId = remittance.Id,
                    VehiclePrepaymentId = prepayment.Id,
                    AllocatedAmount = request.Amount,
                    AllocationDate = nowUtc,
                    IsRevenueRecognized = isEligibleForImmediateRecognition,
                    RecognizedAtUtc = isEligibleForImmediateRecognition ? nowUtc : null,
                    Status = PaymentAllocationStatus.Active,
                    Notes = isEligibleForImmediateRecognition
                        ? $"Prepayment {prepayment.PrepaymentReference} allocated & recognized for {remittance.RemittanceDate:yyyy-MM-dd}"
                        : $"Prepayment {prepayment.PrepaymentReference} reserved for future operating date {remittance.RemittanceDate:yyyy-MM-dd}"
                };

                _dbContext.PaymentAllocations.Add(allocation);
                await _dbContext.SaveChangesAsync();

                int nextSeq = await GetNextMovementSequenceAsync(prepayment.Id);
                prepayment.AvailableAmount -= request.Amount;

                if (isEligibleForImmediateRecognition)
                {
                    prepayment.RecognizedAmount += request.Amount;
                }
                else
                {
                    prepayment.AppliedAmount += request.Amount;
                }

                prepayment.Version++;
                prepayment.UpdatedAt = nowUtc;
                prepayment.RecalculateStatusAndLiability();

                var movement = new PrepaymentMovement
                {
                    VehiclePrepaymentId = prepayment.Id,
                    MovementSequence = nextSeq,
                    MovementType = isEligibleForImmediateRecognition
                        ? PrepaymentMovementType.RevenueRecognized
                        : PrepaymentMovementType.AllocatedToFutureRemittance,
                    Amount = request.Amount,
                    AvailableAfter = prepayment.AvailableAmount,
                    AppliedAfter = prepayment.AppliedAmount,
                    RecognizedAfter = prepayment.RecognizedAmount,
                    RefundedAfter = prepayment.RefundedAmount,
                    ReversedAfter = prepayment.ReversedAmount,
                    LiabilityAfter = prepayment.LiabilityBalance,
                    DebitAccountCode = isEligibleForImmediateRecognition ? PrepaymentAccountingCodes.VehiclePrepaymentLiabilityAccount : null,
                    CreditAccountCode = isEligibleForImmediateRecognition ? PrepaymentAccountingCodes.OperatingRemittanceRevenueAccount : PrepaymentAccountingCodes.VehiclePrepaymentLiabilityAccount,
                    MovementDate = nowUtc,
                    EffectiveOperatingDate = remittance.RemittanceDate.Date,
                    RelatedPaymentId = prepayment.SourcePaymentId,
                    RelatedPaymentAllocationId = allocation.Id,
                    RelatedDailyRemittanceId = remittance.Id,
                    Reference = prepayment.PrepaymentReference,
                    Explanation = isEligibleForImmediateRecognition
                        ? $"Allocated and immediately recognized revenue for eligible date {remittance.RemittanceDate:yyyy-MM-dd} (EAT <= {businessToday:yyyy-MM-dd})."
                        : $"Allocated to future operating date {remittance.RemittanceDate:yyyy-MM-dd} (retained as 2120 liability).",
                    Actor = actor,
                    IdempotencyKey = isEligibleForImmediateRecognition
                        ? $"RECOG:{allocation.Id}"
                        : request.IdempotencyKey,
                    CreatedAt = nowUtc
                };

                _dbContext.PrepaymentMovements.Add(movement);

                var authoritativeTotal = await _dbContext.PaymentAllocations
                    .Where(a => a.DailyRemittanceId == remittance.Id && a.Status == PaymentAllocationStatus.Active)
                    .SumAsync(a => a.AllocatedAmount);

                remittance.CachedAllocatedAmount = authoritativeTotal;
                remittance.RecalculateStatus();

                await _dbContext.SaveChangesAsync();

                if (isEligibleForImmediateRecognition)
                {
                    var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                        AccountingDate: businessToday,
                        Description: $"Prepayment {prepayment.PrepaymentReference} revenue recognized for {remittance.RemittanceDate:yyyy-MM-dd}",
                        SourceType: AccountingSourceType.PrepaymentAllocation,
                        SourceRecordId: allocation.Id.ToString(),
                        Lines:
                        [
                            new(AccountingCodes.VehiclePrepaymentLiability, request.Amount, 0m, $"Release prepayment liability {prepayment.PrepaymentReference}", prepayment.VehicleId, prepayment.DriverId),
                            new(AccountingCodes.OperatingRemittanceRevenue, 0m, request.Amount, $"Operating remittance revenue {remittance.RemittanceDate:yyyy-MM-dd}", prepayment.VehicleId, prepayment.DriverId)
                        ],
                        IdempotencyKey: $"PREP_MATURE:{allocation.Id}"), actor);
                    if (!jrnRes.IsSuccess) throw new InvalidOperationException(jrnRes.ErrorMessage);
                }

                if (tx != null)
                    await tx.CommitAsync();

                return Result<PaymentAllocationResultDto>.Success(new PaymentAllocationResultDto(
                    AllocationId: allocation.Id,
                    PaymentId: allocation.PaymentId,
                    DailyRemittanceId: remittance.Id,
                    AllocatedAmount: request.Amount,
                    RemainingPaymentAmount: prepayment.AvailableAmount,
                    RemittanceExpectedAmount: remittance.GetEffectiveTarget(),
                    RemittanceAuthoritativeTotalReceived: authoritativeTotal,
                    RemittanceBalance: remittance.GetAuthoritativeBalance(),
                    RemittanceSurplus: remittance.GetAuthoritativeSurplus(),
                    RemittanceStatus: remittance.Status));
            }
            catch (Exception ex)
            {
                if (tx != null)
                    await tx.RollbackAsync();
                return Result<PaymentAllocationResultDto>.Failure($"Prepayment allocation failed: {ex.Message}");
            }
        }
    }

    public async Task<Result<MaturePrepaymentsResultDto>> AutoApplyAvailablePrepaymentsAsync(
        DateTime? asOfBusinessDateEat = null,
        int? vehicleId = null,
        string actor = "System")
    {
        var asOfDate = (asOfBusinessDateEat ?? BusinessTime.GetCurrentBusinessDateEat()).Date;

        var autoApplySetting = await _dbContext.SystemSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.SettingKey == "AutoApplyVehiclePrepayments");
        if (autoApplySetting != null && bool.TryParse(autoApplySetting.SettingValue, out bool autoApplyEnabled) && !autoApplyEnabled)
        {
            return Result<MaturePrepaymentsResultDto>.Success(new MaturePrepaymentsResultDto(
                asOfDate, 0, 0, 0, 0m, 0m));
        }

        var matRes = await MatureEligiblePrepaymentsAsync(asOfDate, vehicleId, actor);
        int evaluated = matRes.IsSuccess ? matRes.Value!.AllocationsEvaluated : 0;
        int matured = matRes.IsSuccess ? matRes.Value!.AllocationsMatured : 0;
        int released = matRes.IsSuccess ? matRes.Value!.AllocationsReleasedOnExemption : 0;
        decimal totalRecognized = matRes.IsSuccess ? matRes.Value!.TotalRevenueRecognized : 0m;
        decimal totalReleased = matRes.IsSuccess ? matRes.Value!.TotalReleasedToAvailable : 0m;

        var availablePrepayments = await _dbContext.VehiclePrepayments
            .AsNoTracking()
            .Where(vp => vp.AvailableAmount > 0m
                      && vp.SourcePaymentId != null
                      && (!vehicleId.HasValue || vp.VehicleId == vehicleId.Value))
            .OrderBy(vp => vp.CreatedAt)
            .ThenBy(vp => vp.Id)
            .Select(vp => new { vp.Id, vp.VehicleId, vp.AvailableAmount })
            .ToListAsync();

        if (availablePrepayments.Count == 0)
        {
            return Result<MaturePrepaymentsResultDto>.Success(new MaturePrepaymentsResultDto(
                asOfDate, evaluated, matured, released, totalRecognized, totalReleased));
        }

        foreach (var group in availablePrepayments.GroupBy(p => p.VehicleId))
        {
            int vId = group.Key;
            var remList = await _dbContext.DailyRemittances
                .AsNoTracking()
                .Include(dr => dr.Adjustments)
                .Include(dr => dr.Vehicle)
                .Include(dr => dr.DriverShifts)
                .Where(dr => dr.VehicleId == vId
                          && dr.RemittanceDate <= asOfDate
                          && dr.Status != DailyRemittanceStatus.Exempted
                          && dr.Status != DailyRemittanceStatus.PendingHolidayDecision
                          && !dr.IsHolidayDecisionPending)
                .OrderBy(dr => dr.RemittanceDate)
                .ThenBy(dr => dr.Id)
                .ToListAsync();

            var prepQueue = group.Select(p => (p.Id, Remaining: p.AvailableAmount)).ToList();
            int prepIdx = 0;

            foreach (var rem in remList)
            {
                if (prepIdx >= prepQueue.Count) break;
                if (await IsDateInClosedPeriodAsync(rem.RemittanceDate)) continue;
                if (await GetPrepaymentNonOperatingBlockReasonAsync(rem, asOfDate) != null) continue;

                decimal allocated = await _dbContext.PaymentAllocations
                    .AsNoTracking()
                    .Where(a => a.DailyRemittanceId == rem.Id && a.Status == PaymentAllocationStatus.Active)
                    .SumAsync(a => a.AllocatedAmount);

                decimal shortfall = Math.Max(0m, rem.GetEffectiveTarget() - allocated);
                while (shortfall > 0m && prepIdx < prepQueue.Count)
                {
                    var current = prepQueue[prepIdx];
                    if (current.Remaining <= 0m)
                    {
                        prepIdx++;
                        continue;
                    }

                    decimal applyAmt = Math.Min(shortfall, current.Remaining);
                    var allocRes = await AllocatePrepaymentToRemittanceAsync(
                        new AllocatePrepaymentRequestDto(current.Id, rem.Id, applyAmt),
                        actor,
                        asOfDate);

                    evaluated++;
                    if (allocRes.IsSuccess)
                    {
                        matured++;
                        totalRecognized += applyAmt;
                        shortfall -= applyAmt;
                        prepQueue[prepIdx] = (current.Id, current.Remaining - applyAmt);
                        if (prepQueue[prepIdx].Remaining <= 0m)
                            prepIdx++;
                    }
                    else
                    {
                        break;
                    }
                }
            }
        }

        return Result<MaturePrepaymentsResultDto>.Success(new MaturePrepaymentsResultDto(
            asOfDate, evaluated, matured, released, totalRecognized, totalReleased));
    }

    public async Task<Result<MaturePrepaymentsResultDto>> MatureEligiblePrepaymentsAsync(
        DateTime? asOfBusinessDateEat = null,
        int? vehicleId = null,
        string actor = "System")
    {
        var asOfDate = (asOfBusinessDateEat ?? BusinessTime.GetCurrentBusinessDateEat()).Date;

        var candidateIds = await _dbContext.PaymentAllocations
            .AsNoTracking()
            .Where(a => a.Status == PaymentAllocationStatus.Active
                     && a.VehiclePrepaymentId != null
                     && !a.IsRevenueRecognized
                     && a.DailyRemittance.RemittanceDate <= asOfDate
                     && (!vehicleId.HasValue || a.DailyRemittance.VehicleId == vehicleId.Value))
            .OrderBy(a => a.DailyRemittance.RemittanceDate)
            .ThenBy(a => a.Id)
            .Select(a => new { a.Id, a.DailyRemittance.VehicleId })
            .ToListAsync();

        int evaluated = 0;
        int matured = 0;
        int released = 0;
        decimal totalRecognized = 0m;
        decimal totalReleased = 0m;

        foreach (var item in candidateIds)
        {
            using var vehicleLock = await VehicleOperationLock.AcquireAsync(item.VehicleId);
            {
                var isRelational = _dbContext.Database.IsRelational();
                var shouldManageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
                using var tx = shouldManageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

                try
                {
                    var alloc = await _dbContext.PaymentAllocations
                        .Include(a => a.DailyRemittance)
                            .ThenInclude(r => r.Adjustments)
                        .Include(a => a.DailyRemittance)
                            .ThenInclude(r => r.Vehicle)
                        .Include(a => a.DailyRemittance)
                            .ThenInclude(r => r.DriverShifts)
                        .Include(a => a.VehiclePrepayment)
                        .FirstOrDefaultAsync(a => a.Id == item.Id);

                    if (alloc == null || alloc.Status != PaymentAllocationStatus.Active ||
                        alloc.IsRevenueRecognized || alloc.VehiclePrepayment == null)
                    {
                        if (tx != null) await tx.RollbackAsync();
                        continue;
                    }

                    if (alloc.DailyRemittance.RemittanceDate.Date > asOfDate)
                    {
                        if (tx != null) await tx.RollbackAsync();
                        continue;
                    }

                    evaluated++;
                    var prepayment = alloc.VehiclePrepayment;
                    var nowUtc = DateTime.UtcNow;
                    string recogKey = $"RECOG:{alloc.Id}";
                    if (await IsDateInClosedPeriodAsync(alloc.DailyRemittance.RemittanceDate))
                        continue;

                    bool isOffRoadOrExempt = await GetPrepaymentNonOperatingBlockReasonAsync(alloc.DailyRemittance, asOfDate) != null;

                    if (isOffRoadOrExempt)
                    {
                        string relKey = $"EXEMPT_REL:{alloc.Id}";
                        if (!await _dbContext.PrepaymentMovements.AnyAsync(m => m.IdempotencyKey == relKey))
                        {
                            decimal amt = alloc.AllocatedAmount;
                            alloc.Status = PaymentAllocationStatus.Reversed;
                            alloc.ReversedAt = nowUtc;
                            alloc.ReversedBy = actor;
                            alloc.ReversalReason = "Released on exempted operating date during maturation.";

                            prepayment.AppliedAmount -= amt;
                            prepayment.AvailableAmount += amt;
                            prepayment.Version++;
                            prepayment.UpdatedAt = nowUtc;
                            prepayment.RecalculateStatusAndLiability();

                            int seq = await GetNextMovementSequenceAsync(prepayment.Id);
                            _dbContext.PrepaymentMovements.Add(new PrepaymentMovement
                            {
                                VehiclePrepaymentId = prepayment.Id,
                                MovementSequence = seq,
                                MovementType = PrepaymentMovementType.ReleasedFromAllocation,
                                Amount = amt,
                                AvailableAfter = prepayment.AvailableAmount,
                                AppliedAfter = prepayment.AppliedAmount,
                                RecognizedAfter = prepayment.RecognizedAmount,
                                RefundedAfter = prepayment.RefundedAmount,
                                ReversedAfter = prepayment.ReversedAmount,
                                LiabilityAfter = prepayment.LiabilityBalance,
                                MovementDate = nowUtc,
                                EffectiveOperatingDate = alloc.DailyRemittance.RemittanceDate.Date,
                                RelatedPaymentId = alloc.PaymentId,
                                RelatedPaymentAllocationId = alloc.Id,
                                RelatedDailyRemittanceId = alloc.DailyRemittanceId,
                                Reference = prepayment.PrepaymentReference,
                                Explanation = $"Released prepayment allocation on exempted date {alloc.DailyRemittance.RemittanceDate:yyyy-MM-dd}.",
                                Actor = actor,
                                IdempotencyKey = relKey,
                                CreatedAt = nowUtc
                            });

                            alloc.DailyRemittance.CachedAllocatedAmount = await _dbContext.PaymentAllocations
                                .Where(a => a.DailyRemittanceId == alloc.DailyRemittanceId && a.Status == PaymentAllocationStatus.Active && a.Id != alloc.Id)
                                .SumAsync(a => a.AllocatedAmount);

                            await _dbContext.SaveChangesAsync();
                            released++;
                            totalReleased += amt;
                        }
                    }
                    else if (!await _dbContext.PrepaymentMovements.AnyAsync(m => m.IdempotencyKey == recogKey))
                    {
                        decimal amt = alloc.AllocatedAmount;
                        alloc.IsRevenueRecognized = true;
                        alloc.RecognizedAtUtc = nowUtc;

                        prepayment.AppliedAmount -= amt;
                        prepayment.RecognizedAmount += amt;
                        prepayment.Version++;
                        prepayment.UpdatedAt = nowUtc;
                        prepayment.RecalculateStatusAndLiability();

                        int seq = await GetNextMovementSequenceAsync(prepayment.Id);
                        _dbContext.PrepaymentMovements.Add(new PrepaymentMovement
                        {
                            VehiclePrepaymentId = prepayment.Id,
                            MovementSequence = seq,
                            MovementType = PrepaymentMovementType.RevenueRecognized,
                            Amount = amt,
                            AvailableAfter = prepayment.AvailableAmount,
                            AppliedAfter = prepayment.AppliedAmount,
                            RecognizedAfter = prepayment.RecognizedAmount,
                            RefundedAfter = prepayment.RefundedAmount,
                            ReversedAfter = prepayment.ReversedAmount,
                            LiabilityAfter = prepayment.LiabilityBalance,
                            DebitAccountCode = PrepaymentAccountingCodes.VehiclePrepaymentLiabilityAccount,
                            CreditAccountCode = PrepaymentAccountingCodes.OperatingRemittanceRevenueAccount,
                            MovementDate = nowUtc,
                            EffectiveOperatingDate = alloc.DailyRemittance.RemittanceDate.Date,
                            RelatedPaymentId = alloc.PaymentId,
                            RelatedPaymentAllocationId = alloc.Id,
                            RelatedDailyRemittanceId = alloc.DailyRemittanceId,
                            Reference = prepayment.PrepaymentReference,
                            Explanation = $"Matured prepayment allocation into 4010 revenue on operating date {alloc.DailyRemittance.RemittanceDate:yyyy-MM-dd} (EAT <= {asOfDate:yyyy-MM-dd}).",
                            Actor = actor,
                            IdempotencyKey = recogKey,
                            CreatedAt = nowUtc
                        });

                        await _dbContext.SaveChangesAsync();

                        var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                            AccountingDate: asOfDate,
                            Description: $"Prepayment {prepayment.PrepaymentReference} matured for {alloc.DailyRemittance.RemittanceDate:yyyy-MM-dd}",
                            SourceType: AccountingSourceType.PrepaymentMaturity,
                            SourceRecordId: alloc.Id.ToString(),
                            Lines:
                            [
                                new(AccountingCodes.VehiclePrepaymentLiability, amt, 0m, $"Mature prepayment liability {prepayment.PrepaymentReference}", prepayment.VehicleId, prepayment.DriverId),
                                new(AccountingCodes.OperatingRemittanceRevenue, 0m, amt, $"Earned operating revenue {alloc.DailyRemittance.RemittanceDate:yyyy-MM-dd}", prepayment.VehicleId, prepayment.DriverId)
                            ],
                            IdempotencyKey: $"PREP_MATURE:{alloc.Id}"), actor);
                        if (!jrnRes.IsSuccess) throw new InvalidOperationException(jrnRes.ErrorMessage);

                        matured++;
                        totalRecognized += amt;
                    }

                    if (tx != null)
                        await tx.CommitAsync();
                }
                catch
                {
                    if (tx != null) await tx.RollbackAsync();
                    throw;
                }
            }
        }

        return Result<MaturePrepaymentsResultDto>.Success(new MaturePrepaymentsResultDto(
            AsOfBusinessDateEat: asOfDate,
            AllocationsEvaluated: evaluated,
            AllocationsMatured: matured,
            AllocationsReleasedOnExemption: released,
            TotalRevenueRecognized: totalRecognized,
            TotalReleasedToAvailable: totalReleased));
    }

    public async Task<Result> HandleRemittanceExemptionAsync(
        int dailyRemittanceId,
        string reason,
        string actor = "Owner")
    {
        var remMeta = await _dbContext.DailyRemittances
            .AsNoTracking()
            .Where(r => r.Id == dailyRemittanceId)
            .Select(r => new { r.Id, r.VehicleId })
            .FirstOrDefaultAsync();

        if (remMeta == null)
            return Result.Failure($"Daily remittance ID {dailyRemittanceId} not found.");

        using var vehicleLock = await VehicleOperationLock.AcquireAsync(remMeta.VehicleId);
        {
            var isRelational = _dbContext.Database.IsRelational();
            var shouldManageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
            using var tx = shouldManageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

            try
            {
                var remittance = await _dbContext.DailyRemittances
                    .FirstOrDefaultAsync(r => r.Id == dailyRemittanceId);

                if (remittance == null)
                    return Result.Failure($"Daily remittance ID {dailyRemittanceId} not found.");

                if (await IsDateInClosedPeriodAsync(remittance.RemittanceDate))
                    return Result.Failure($"Cannot release prepayment allocations for {remittance.RemittanceDate:yyyy-MM-dd} because its accounting period is closed.");

                var activeAllocs = await _dbContext.PaymentAllocations
                    .Include(a => a.VehiclePrepayment)
                    .Where(a => a.DailyRemittanceId == dailyRemittanceId && a.Status == PaymentAllocationStatus.Active && a.VehiclePrepaymentId != null)
                    .OrderBy(a => a.Id)
                    .ToListAsync();

                var nowUtc = DateTime.UtcNow;

                foreach (var alloc in activeAllocs)
                {
                    var prepayment = alloc.VehiclePrepayment;
                    if (prepayment == null) continue;

                    decimal amt = alloc.AllocatedAmount;
                    bool wasRecognized = alloc.IsRevenueRecognized;
                    string idempKey = wasRecognized ? $"EXEMPT_REV:{alloc.Id}" : $"EXEMPT_REL:{alloc.Id}";

                    if (await _dbContext.PrepaymentMovements.AnyAsync(m => m.IdempotencyKey == idempKey))
                    {
                        continue;
                    }

                    alloc.Status = PaymentAllocationStatus.Reversed;
                    alloc.ReversedAt = nowUtc;
                    alloc.ReversedBy = actor;
                    alloc.ReversalReason = $"Exempted ({(wasRecognized ? "post-recognition" : "pre-recognition")}): {reason}";

                    if (wasRecognized)
                    {
                        prepayment.RecognizedAmount -= amt;
                        prepayment.AvailableAmount += amt;
                    }
                    else
                    {
                        prepayment.AppliedAmount -= amt;
                        prepayment.AvailableAmount += amt;
                    }

                    prepayment.Version++;
                    prepayment.UpdatedAt = nowUtc;
                    prepayment.RecalculateStatusAndLiability();

                    int seq = await GetNextMovementSequenceAsync(prepayment.Id);
                    _dbContext.PrepaymentMovements.Add(new PrepaymentMovement
                    {
                        VehiclePrepaymentId = prepayment.Id,
                        MovementSequence = seq,
                        MovementType = wasRecognized
                            ? PrepaymentMovementType.RevenueRecognitionReversed
                            : PrepaymentMovementType.ReleasedFromAllocation,
                        Amount = amt,
                        AvailableAfter = prepayment.AvailableAmount,
                        AppliedAfter = prepayment.AppliedAmount,
                        RecognizedAfter = prepayment.RecognizedAmount,
                        RefundedAfter = prepayment.RefundedAmount,
                        ReversedAfter = prepayment.ReversedAmount,
                        LiabilityAfter = prepayment.LiabilityBalance,
                        DebitAccountCode = wasRecognized ? PrepaymentAccountingCodes.OperatingRemittanceRevenueAccount : null,
                        CreditAccountCode = PrepaymentAccountingCodes.VehiclePrepaymentLiabilityAccount,
                        MovementDate = nowUtc,
                        EffectiveOperatingDate = remittance.RemittanceDate.Date,
                        RelatedPaymentId = alloc.PaymentId,
                        RelatedPaymentAllocationId = alloc.Id,
                        RelatedDailyRemittanceId = remittance.Id,
                        Reference = prepayment.PrepaymentReference,
                        Explanation = wasRecognized
                            ? $"Exemption after recognition on {remittance.RemittanceDate:yyyy-MM-dd}: {reason}"
                            : $"Exemption before recognition on {remittance.RemittanceDate:yyyy-MM-dd}: {reason}",
                        Actor = actor,
                        IdempotencyKey = idempKey,
                        CreatedAt = nowUtc
                    });

                    await _dbContext.SaveChangesAsync();

                    if (wasRecognized)
                    {
                        var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                            AccountingDate: BusinessTime.GetCurrentBusinessDateEat(),
                            Description: $"Late exemption revenue reversal on {prepayment.PrepaymentReference}",
                            SourceType: AccountingSourceType.PrepaymentExemption,
                            SourceRecordId: alloc.Id.ToString(),
                            Lines:
                            [
                                new(AccountingCodes.OperatingRemittanceRevenue, amt, 0m, $"Reverse operating revenue on exempt date {remittance.RemittanceDate:yyyy-MM-dd}", prepayment.VehicleId, prepayment.DriverId),
                                new(AccountingCodes.VehiclePrepaymentLiability, 0m, amt, $"Restore prepayment liability {prepayment.PrepaymentReference}", prepayment.VehicleId, prepayment.DriverId)
                            ],
                            IdempotencyKey: $"PREP_EXEMPT_REV:{alloc.Id}"), actor);
                        if (!jrnRes.IsSuccess) throw new InvalidOperationException(jrnRes.ErrorMessage);
                    }
                }

                remittance.CachedAllocatedAmount = await _dbContext.PaymentAllocations
                    .Where(a => a.DailyRemittanceId == dailyRemittanceId && a.Status == PaymentAllocationStatus.Active)
                    .SumAsync(a => a.AllocatedAmount);

                await _dbContext.SaveChangesAsync();

                if (tx != null)
                    await tx.CommitAsync();

                return Result.Success();
            }
            catch (Exception ex)
            {
                if (tx != null) await tx.RollbackAsync();
                return Result.Failure($"Failed to process prepayment exemption: {ex.Message}");
            }
        }
    }

    public async Task<Result<VehiclePrepaymentDto>> RefundPrepaymentAsync(
        RefundPrepaymentRequestDto request,
        string actor = "Owner")
    {
        if (request.Amount <= 0m)
            return Result<VehiclePrepaymentDto>.Failure("Refund amount must be strictly greater than zero.");

        if (string.IsNullOrWhiteSpace(request.Reason))
            return Result<VehiclePrepaymentDto>.Failure("Refund reason is required.");

        var prepMeta = await _dbContext.VehiclePrepayments
            .AsNoTracking()
            .Where(vp => vp.Id == request.VehiclePrepaymentId)
            .Select(vp => new { vp.Id, vp.VehicleId })
            .FirstOrDefaultAsync();

        if (prepMeta == null)
            return Result<VehiclePrepaymentDto>.Failure($"Prepayment ID {request.VehiclePrepaymentId} not found.");

        using var vehicleLock = await VehicleOperationLock.AcquireAsync(prepMeta.VehicleId);
        {
            var isRelational = _dbContext.Database.IsRelational();
            var shouldManageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
            using var tx = shouldManageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

            try
            {
                var prepayment = await _dbContext.VehiclePrepayments
                    .Include(vp => vp.Vehicle)
                    .Include(vp => vp.Driver)
                    .FirstOrDefaultAsync(vp => vp.Id == request.VehiclePrepaymentId);

                if (prepayment == null)
                    return Result<VehiclePrepaymentDto>.Failure($"Prepayment ID {request.VehiclePrepaymentId} not found.");

                if (request.Amount > prepayment.AvailableAmount)
                {
                    return Result<VehiclePrepaymentDto>.Failure(
                        $"Cannot refund KES {request.Amount:N2}. Available prepayment balance is KES {prepayment.AvailableAmount:N2}.");
                }

                var nowUtc = DateTime.UtcNow;
                int seq = await GetNextMovementSequenceAsync(prepayment.Id);

                prepayment.AvailableAmount -= request.Amount;
                prepayment.RefundedAmount += request.Amount;
                prepayment.Version++;
                prepayment.UpdatedAt = nowUtc;
                prepayment.RecalculateStatusAndLiability();

                _dbContext.PrepaymentMovements.Add(new PrepaymentMovement
                {
                    VehiclePrepaymentId = prepayment.Id,
                    MovementSequence = seq,
                    MovementType = PrepaymentMovementType.RefundIssued,
                    Amount = request.Amount,
                    AvailableAfter = prepayment.AvailableAmount,
                    AppliedAfter = prepayment.AppliedAmount,
                    RecognizedAfter = prepayment.RecognizedAmount,
                    RefundedAfter = prepayment.RefundedAmount,
                    ReversedAfter = prepayment.ReversedAmount,
                    LiabilityAfter = prepayment.LiabilityBalance,
                    DebitAccountCode = PrepaymentAccountingCodes.VehiclePrepaymentLiabilityAccount,
                    CreditAccountCode = null,
                    MovementDate = nowUtc,
                    RelatedPaymentId = prepayment.SourcePaymentId,
                    Reference = request.Reference ?? prepayment.PrepaymentReference,
                    Explanation = $"Prepayment refund issued: {request.Reason.Trim()}",
                    Actor = actor,
                    IdempotencyKey = request.IdempotencyKey,
                    CreatedAt = nowUtc
                });

                await _dbContext.SaveChangesAsync();

                var cashAcct = AccountingCodes.ResolveCashOrBankAccount(prepayment.PaymentMethod);
                var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                    AccountingDate: BusinessTime.GetCurrentBusinessDateEat(),
                    Description: $"Prepayment refund {prepayment.PrepaymentReference}: {request.Reason.Trim()}",
                    SourceType: AccountingSourceType.PrepaymentRefund,
                    SourceRecordId: $"{prepayment.Id}:{seq}",
                    Lines:
                    [
                        new(AccountingCodes.VehiclePrepaymentLiability, request.Amount, 0m, $"Refund prepayment liability {prepayment.PrepaymentReference}", prepayment.VehicleId, prepayment.DriverId),
                        new(cashAcct, 0m, request.Amount, $"Refund payout ({prepayment.PaymentMethod})", prepayment.VehicleId, prepayment.DriverId)
                    ],
                    IdempotencyKey: $"PREP_REFUND:{prepayment.Id}:{seq}"), actor);
                if (!jrnRes.IsSuccess) throw new InvalidOperationException(jrnRes.ErrorMessage);

                if (tx != null)
                    await tx.CommitAsync();

                await _auditService.LogAsync(
                    action: "PrepaymentRefunded",
                    entity: "VehiclePrepayment",
                    entityId: prepayment.Id.ToString(),
                    oldValue: null,
                    newValue: $"Refunded KES {request.Amount:N2} ({prepayment.PrepaymentReference})",
                    description: $"Refunded KES {request.Amount:N2} from prepayment {prepayment.PrepaymentReference}. Reason: {request.Reason.Trim()}",
                    performedBy: actor);

                return Result<VehiclePrepaymentDto>.Success(MapToDto(prepayment));
            }
            catch (Exception ex)
            {
                if (tx != null) await tx.RollbackAsync();
                return Result<VehiclePrepaymentDto>.Failure($"Prepayment refund failed: {ex.Message}");
            }
        }
    }

    public async Task<Result> ReversePrepaymentFromPaymentReversalAsync(
        int paymentId,
        decimal paymentReversalAmount,
        int reversalRecordId,
        string reason,
        string actor = "Owner")
    {
        if (paymentReversalAmount <= 0m)
            return Result.Success();

        var prepayments = await _dbContext.VehiclePrepayments
            .Where(vp => vp.SourcePaymentId == paymentId)
            .OrderBy(vp => vp.Id)
            .ToListAsync();

        if (prepayments.Count == 0)
            return Result.Success();

        decimal remainingToReverse = paymentReversalAmount;
        var nowUtc = DateTime.UtcNow;

        foreach (var prepayment in prepayments)
        {
            if (remainingToReverse <= 0m) break;

            decimal reversible = prepayment.AvailableAmount + prepayment.AppliedAmount + prepayment.RecognizedAmount;
            if (reversible <= 0m) continue;

            decimal take = Math.Min(remainingToReverse, reversible);
            decimal fromAvailable = Math.Min(take, prepayment.AvailableAmount);
            decimal left = take - fromAvailable;

            decimal fromApplied = Math.Min(left, prepayment.AppliedAmount);
            left -= fromApplied;

            decimal fromRecognized = Math.Min(left, prepayment.RecognizedAmount);

            // Release any future/active allocations funded by this prepayment when Applied/Recognized is reversed
            if (fromApplied > 0m || fromRecognized > 0m)
            {
                var linkedAllocs = await _dbContext.PaymentAllocations
                    .Include(a => a.DailyRemittance)
                    .Where(a => a.VehiclePrepaymentId == prepayment.Id && a.Status == PaymentAllocationStatus.Active)
                    .ToListAsync();

                foreach (var alloc in linkedAllocs)
                {
                    alloc.Status = PaymentAllocationStatus.Reversed;
                    alloc.ReversedAt = nowUtc;
                    alloc.ReversedBy = actor;
                    alloc.ReversalReason = $"Cascaded payment reversal #{reversalRecordId}: {reason}";
                    if (alloc.DailyRemittance != null)
                    {
                        alloc.DailyRemittance.CachedAllocatedAmount = await _dbContext.PaymentAllocations
                            .Where(a => a.DailyRemittanceId == alloc.DailyRemittanceId && a.Status == PaymentAllocationStatus.Active && a.Id != alloc.Id)
                            .SumAsync(a => a.AllocatedAmount);
                        alloc.DailyRemittance.RecalculateStatus();
                    }
                }
            }

            prepayment.AvailableAmount -= fromAvailable;
            prepayment.AppliedAmount -= fromApplied;
            prepayment.RecognizedAmount -= fromRecognized;
            prepayment.ReversedAmount += take;
            prepayment.Version++;
            prepayment.UpdatedAt = nowUtc;
            prepayment.RecalculateStatusAndLiability();

            int seq = await GetNextMovementSequenceAsync(prepayment.Id);
            _dbContext.PrepaymentMovements.Add(new PrepaymentMovement
            {
                VehiclePrepaymentId = prepayment.Id,
                MovementSequence = seq,
                MovementType = PrepaymentMovementType.Reversal,
                Amount = take,
                AvailableAfter = prepayment.AvailableAmount,
                AppliedAfter = prepayment.AppliedAmount,
                RecognizedAfter = prepayment.RecognizedAmount,
                RefundedAfter = prepayment.RefundedAmount,
                ReversedAfter = prepayment.ReversedAmount,
                LiabilityAfter = prepayment.LiabilityBalance,
                DebitAccountCode = fromRecognized > 0m
                    ? PrepaymentAccountingCodes.OperatingRemittanceRevenueAccount
                    : PrepaymentAccountingCodes.VehiclePrepaymentLiabilityAccount,
                CreditAccountCode = null,
                MovementDate = nowUtc,
                RelatedPaymentId = paymentId,
                RelatedReversalId = reversalRecordId,
                Reference = prepayment.PrepaymentReference,
                Explanation = $"Payment reversal #{reversalRecordId}: {reason}",
                Actor = actor,
                IdempotencyKey = $"PAYREV:{reversalRecordId}:{prepayment.Id}",
                CreatedAt = nowUtc
            });

            remainingToReverse -= take;

            if (await _dbContext.JournalEntries.AnyAsync(j => j.IdempotencyKey == $"PREP_CREATE:{prepayment.Id}"))
            {
                if (fromRecognized > 0m)
                {
                    var recRevRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                        AccountingDate: BusinessTime.GetCurrentBusinessDateEat(),
                        Description: $"Prepayment revenue reversal on payment reversal #{reversalRecordId}",
                        SourceType: AccountingSourceType.PrepaymentReversal,
                        SourceRecordId: $"{reversalRecordId}:{prepayment.Id}:REC",
                        Lines:
                        [
                            new(AccountingCodes.OperatingRemittanceRevenue, fromRecognized, 0m, $"Reverse recognized revenue ({prepayment.PrepaymentReference})", prepayment.VehicleId, prepayment.DriverId),
                            new(AccountingCodes.VehiclePrepaymentLiability, 0m, fromRecognized, $"Restore prepayment liability prior to payment reversal", prepayment.VehicleId, prepayment.DriverId)
                        ],
                        IdempotencyKey: $"PREP_REV_REC:{reversalRecordId}:{prepayment.Id}"), actor);
                    if (!recRevRes.IsSuccess) throw new InvalidOperationException(recRevRes.ErrorMessage);
                }

                var revRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                    AccountingDate: BusinessTime.GetCurrentBusinessDateEat(),
                    Description: $"Prepayment reversal on payment reversal #{reversalRecordId} ({prepayment.PrepaymentReference})",
                    SourceType: AccountingSourceType.PrepaymentReversal,
                    SourceRecordId: $"{reversalRecordId}:{prepayment.Id}",
                    Lines:
                    [
                        new(AccountingCodes.VehiclePrepaymentLiability, take, 0m, $"Reverse prepayment liability {prepayment.PrepaymentReference}", prepayment.VehicleId, prepayment.DriverId),
                        new(AccountingCodes.UnallocatedPaymentClearing, 0m, take, $"Return to payment clearing for payment #{paymentId} reversal", prepayment.VehicleId, prepayment.DriverId)
                    ],
                    IdempotencyKey: $"PREP_REV:{reversalRecordId}:{prepayment.Id}"), actor);
                if (!revRes.IsSuccess) throw new InvalidOperationException(revRes.ErrorMessage);
            }
        }

        await _dbContext.SaveChangesAsync();
        return Result.Success();
    }

    public async Task<Result> HandleAllocationReversalAsync(
        int paymentAllocationId,
        int reversalRecordId,
        string reason,
        string actor = "Owner")
    {
        var alloc = await _dbContext.PaymentAllocations
            .Include(a => a.DailyRemittance)
            .Include(a => a.VehiclePrepayment)
            .FirstOrDefaultAsync(a => a.Id == paymentAllocationId);

        if (alloc == null || alloc.VehiclePrepayment == null)
            return Result.Success();

        if (alloc.DailyRemittance != null && await IsDateInClosedPeriodAsync(alloc.DailyRemittance.RemittanceDate))
            return Result.Failure($"Cannot reverse prepayment allocation for {alloc.DailyRemittance.RemittanceDate:yyyy-MM-dd} because its accounting period is closed.");

        string idempKey = $"ALLOCREV:{reversalRecordId}:{alloc.Id}";
        if (await _dbContext.PrepaymentMovements.AnyAsync(m => m.IdempotencyKey == idempKey))
            return Result.Success();

        var prepayment = alloc.VehiclePrepayment;
        decimal amt = alloc.AllocatedAmount;
        bool wasRecognized = alloc.IsRevenueRecognized;
        var nowUtc = DateTime.UtcNow;

        if (wasRecognized)
        {
            prepayment.RecognizedAmount -= amt;
            prepayment.AvailableAmount += amt;
        }
        else
        {
            prepayment.AppliedAmount -= amt;
            prepayment.AvailableAmount += amt;
        }

        // Allocation correction NEVER increments RefundedAmount (money never left the business)
        prepayment.Version++;
        prepayment.UpdatedAt = nowUtc;
        prepayment.RecalculateStatusAndLiability();

        int seq = await GetNextMovementSequenceAsync(prepayment.Id);
        _dbContext.PrepaymentMovements.Add(new PrepaymentMovement
        {
            VehiclePrepaymentId = prepayment.Id,
            MovementSequence = seq,
            MovementType = wasRecognized
                ? PrepaymentMovementType.RevenueRecognitionReversed
                : PrepaymentMovementType.ReleasedFromAllocation,
            Amount = amt,
            AvailableAfter = prepayment.AvailableAmount,
            AppliedAfter = prepayment.AppliedAmount,
            RecognizedAfter = prepayment.RecognizedAmount,
            RefundedAfter = prepayment.RefundedAmount,
            ReversedAfter = prepayment.ReversedAmount,
            LiabilityAfter = prepayment.LiabilityBalance,
            DebitAccountCode = wasRecognized ? PrepaymentAccountingCodes.OperatingRemittanceRevenueAccount : null,
            CreditAccountCode = PrepaymentAccountingCodes.VehiclePrepaymentLiabilityAccount,
            MovementDate = nowUtc,
            EffectiveOperatingDate = alloc.DailyRemittance?.RemittanceDate.Date,
            RelatedPaymentId = alloc.PaymentId,
            RelatedPaymentAllocationId = alloc.Id,
            RelatedDailyRemittanceId = alloc.DailyRemittanceId,
            RelatedReversalId = reversalRecordId,
            Reference = prepayment.PrepaymentReference,
            Explanation = $"Allocation correction #{reversalRecordId} (no cash refund): {reason}",
            Actor = actor,
            IdempotencyKey = idempKey,
            CreatedAt = nowUtc
        });

        await _dbContext.SaveChangesAsync();

        if (wasRecognized)
        {
            var jrnRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: BusinessTime.GetCurrentBusinessDateEat(),
                Description: $"Prepayment allocation correction #{reversalRecordId} ({prepayment.PrepaymentReference})",
                SourceType: AccountingSourceType.AllocationReversal,
                SourceRecordId: alloc.Id.ToString(),
                Lines:
                [
                    new(AccountingCodes.OperatingRemittanceRevenue, amt, 0m, $"Reverse operating revenue on allocation #{alloc.Id}", prepayment.VehicleId, prepayment.DriverId),
                    new(AccountingCodes.VehiclePrepaymentLiability, 0m, amt, $"Restore prepayment liability {prepayment.PrepaymentReference}", prepayment.VehicleId, prepayment.DriverId)
                ],
                IdempotencyKey: $"PREP_ALLOC_REV:{alloc.Id}"), actor);
            if (!jrnRes.IsSuccess) throw new InvalidOperationException(jrnRes.ErrorMessage);
        }

        return Result.Success();
    }

    public async Task<PrepaymentLedgerResponseDto> GetPrepaymentLedgerAsync(
        int? vehicleId = null,
        DateTime? fromDate = null,
        DateTime? toDate = null,
        PrepaymentStatus? status = null)
    {
        var query = _dbContext.VehiclePrepayments
            .AsNoTracking()
            .Include(vp => vp.Vehicle)
            .Include(vp => vp.Driver)
            .AsQueryable();

        if (vehicleId.HasValue)
            query = query.Where(vp => vp.VehicleId == vehicleId.Value);

        if (fromDate.HasValue)
            query = query.Where(vp => vp.CreatedAt >= fromDate.Value.Date);

        if (toDate.HasValue)
            query = query.Where(vp => vp.CreatedAt < toDate.Value.Date.AddDays(1));

        if (status.HasValue)
            query = query.Where(vp => vp.Status == status.Value);

        var prepayments = await query
            .OrderByDescending(vp => vp.CreatedAt)
            .ThenByDescending(vp => vp.Id)
            .ToListAsync();

        var prepIds = prepayments.Select(p => p.Id).ToList();

        var movements = prepIds.Count == 0
            ? []
            : await _dbContext.PrepaymentMovements
                .AsNoTracking()
                .Include(m => m.VehiclePrepayment).ThenInclude(vp => vp.Vehicle)
                .Where(m => prepIds.Contains(m.VehiclePrepaymentId))
                .OrderByDescending(m => m.MovementDate)
                .ThenByDescending(m => m.Id)
                .ToListAsync();

        var summary = new PrepaymentSummaryDto(
            TotalOriginalAmount: prepayments.Sum(p => p.OriginalAmount),
            TotalAvailableBalance: prepayments.Sum(p => p.AvailableAmount),
            TotalAppliedToFutureBalance: prepayments.Sum(p => p.AppliedAmount),
            TotalRecognizedRevenue: prepayments.Sum(p => p.RecognizedAmount),
            TotalRefundedOrReversed: prepayments.Sum(p => p.RefundedAmount + p.ReversedAmount),
            TotalLiabilityBalance2120: prepayments.Sum(p => p.LiabilityBalance),
            ActivePrepaymentCount: prepayments.Count(p => p.LiabilityBalance > 0m));

        return new PrepaymentLedgerResponseDto(
            Summary: summary,
            Prepayments: prepayments.Select(MapToDto).ToList(),
            Movements: movements.Select(m => new PrepaymentMovementDto(
                Id: m.Id,
                VehiclePrepaymentId: m.VehiclePrepaymentId,
                PrepaymentReference: m.VehiclePrepayment.PrepaymentReference,
                VehicleId: m.VehiclePrepayment.VehicleId,
                VehicleRegistration: m.VehiclePrepayment.Vehicle?.RegistrationNumber ?? $"Vehicle #{m.VehiclePrepayment.VehicleId}",
                MovementSequence: m.MovementSequence,
                MovementType: m.MovementType,
                Amount: m.Amount,
                AvailableAfter: m.AvailableAfter,
                AppliedAfter: m.AppliedAfter,
                RecognizedAfter: m.RecognizedAfter,
                RefundedAfter: m.RefundedAfter,
                ReversedAfter: m.ReversedAfter,
                LiabilityAfter: m.LiabilityAfter,
                DebitAccountCode: m.DebitAccountCode,
                CreditAccountCode: m.CreditAccountCode,
                MovementDate: m.MovementDate,
                EffectiveOperatingDate: m.EffectiveOperatingDate,
                RelatedPaymentId: m.RelatedPaymentId,
                RelatedPaymentAllocationId: m.RelatedPaymentAllocationId,
                RelatedDailyRemittanceId: m.RelatedDailyRemittanceId,
                RelatedReversalId: m.RelatedReversalId,
                Reference: m.Reference,
                Explanation: m.Explanation,
                Actor: m.Actor)).ToList());
    }

    private async Task<bool> IsDateInClosedPeriodAsync(DateTime date)
    {
        var dt = date.Date;
        return await _dbContext.AccountingPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed && dt >= p.StartDate.Date && dt <= p.EndDate.Date);
    }

    private async Task<string?> GetPrepaymentNonOperatingBlockReasonAsync(DailyRemittance rem, DateTime asOfBusinessDateEat)
    {
        if (rem.Status == DailyRemittanceStatus.Exempted)
            return "Cannot allocate prepayment to an exempted remittance.";

        if (rem.Status == DailyRemittanceStatus.PendingHolidayDecision || rem.IsHolidayDecisionPending)
            return "Cannot consume prepayment (2120) while a public holiday target decision is pending.";

        if (rem.GetEffectiveTarget() <= 0m)
            return "Cannot consume prepayment (2120) when daily expected target is KES 0.";

        var remDate = rem.RemittanceDate.Date;
        if (rem.Vehicle != null && remDate >= asOfBusinessDateEat.Date && rem.Vehicle.Status != VehicleStatus.Active)
            return $"Cannot consume prepayment (2120) while vehicle {rem.Vehicle.RegistrationNumber} status is {rem.Vehicle.Status}.";

        bool hasActiveExemptDowntime = await _dbContext.VehicleDowntimes
            .AsNoTracking()
            .AnyAsync(d => d.VehicleId == rem.VehicleId
                        && d.Status == "Active"
                        && d.ExemptRemittance
                        && d.StartDate <= remDate
                        && (d.EndDate == null || d.EndDate >= remDate));
        if (hasActiveExemptDowntime)
            return "Cannot consume prepayment (2120) on an active off-road vehicle downtime date.";

        if (rem.DriverShifts != null && rem.DriverShifts.Count > 0 && rem.DriverShifts.All(s => s.ScheduleStatus == ScheduleStatus.VehicleOffRoad))
            return "Cannot consume prepayment (2120) when driver shifts are marked VehicleOffRoad.";

        return null;
    }

    private async Task<int> GetNextMovementSequenceAsync(int vehiclePrepaymentId)
    {
        int maxSeq = await _dbContext.PrepaymentMovements
            .Where(m => m.VehiclePrepaymentId == vehiclePrepaymentId)
            .MaxAsync(m => (int?)m.MovementSequence) ?? 0;
        return maxSeq + 1;
    }

    private static string ResolvePaymentMethod(Payment payment)
    {
        if (payment.BankTransaction == null)
            return "Cash";

        string bankName = payment.BankTransaction.BankName ?? string.Empty;
        if (bankName.Contains("M-Pesa", StringComparison.OrdinalIgnoreCase) ||
            bankName.Contains("Mpesa", StringComparison.OrdinalIgnoreCase))
        {
            return "Mpesa";
        }

        return "Bank";
    }

    private static VehiclePrepaymentDto MapToDto(VehiclePrepayment vp) => new(
        Id: vp.Id,
        PrepaymentReference: vp.PrepaymentReference,
        VehicleId: vp.VehicleId,
        VehicleRegistration: vp.Vehicle?.RegistrationNumber ?? $"Vehicle #{vp.VehicleId}",
        DriverId: vp.DriverId,
        DriverName: vp.Driver?.FullName,
        SourcePaymentId: vp.SourcePaymentId,
        PaymentMethod: vp.PaymentMethod,
        OriginalAmount: vp.OriginalAmount,
        AvailableAmount: vp.AvailableAmount,
        AppliedAmount: vp.AppliedAmount,
        RecognizedAmount: vp.RecognizedAmount,
        RefundedAmount: vp.RefundedAmount,
        ReversedAmount: vp.ReversedAmount,
        LiabilityBalance: vp.LiabilityBalance,
        Currency: vp.Currency,
        Status: vp.Status,
        LiabilityAccountCode: vp.LiabilityAccountCode,
        RevenueAccountCode: vp.RevenueAccountCode,
        Notes: vp.Notes,
        CreatedBy: vp.CreatedBy,
        CreatedAt: vp.CreatedAt);
}
