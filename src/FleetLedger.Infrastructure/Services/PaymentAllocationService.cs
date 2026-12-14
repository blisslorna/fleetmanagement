using System;
using System.Collections.Generic;
using System.Data;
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

public class PaymentAllocationService(
    FleetLedgerDbContext dbContext,
    IAuditService auditService,
    IVehiclePrepaymentService? prepaymentService = null,
    IJournalService? journalService = null) : IPaymentAllocationService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAuditService _auditService = auditService;
    private readonly IJournalService _journalService = journalService ?? new JournalService(dbContext, auditService);
    private readonly IVehiclePrepaymentService _prepaymentService = prepaymentService ?? new VehiclePrepaymentService(dbContext, auditService, journalService);

    /// <summary>
    /// Transaction-safe manual payment allocation executing in an ACID transaction.
    /// Invariants:
    /// 1. Remaining payment funds >= requested allocation.
    /// 2. Payment.VehicleId == DailyRemittance.VehicleId (Strict same-vehicle constraint).
    /// 3. Remittance cannot be Exempted.
    /// 4. Authoritative total is calculated from active payment_allocations, updating the cache transactionally.
    /// </summary>
    public async Task<Result<PaymentAllocationResultDto>> AllocatePaymentAsync(
        int paymentId,
        int dailyRemittanceId,
        decimal amount,
        string? notes = null)
    {
        if (amount <= 0m)
            return Result<PaymentAllocationResultDto>.Failure("Allocation amount must be greater than zero.");

        var paymentMeta = await _dbContext.Payments
            .AsNoTracking()
            .Where(p => p.Id == paymentId)
            .Select(p => new { p.Id, p.VehicleId })
            .FirstOrDefaultAsync();

        if (paymentMeta == null)
            return Result<PaymentAllocationResultDto>.Failure($"Payment with ID {paymentId} not found.");

        using var vehicleLock = await VehicleOperationLock.AcquireAsync(paymentMeta.VehicleId);

        var isRelational = _dbContext.Database.IsRelational();
        var shouldManageTransaction = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var transaction = shouldManageTransaction ? await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted) : null;

        try
        {
            await AcquireVehicleRowLockIfMySqlAsync(paymentMeta.VehicleId);

            // 1. Fetch payment with existing allocations
            var payment = await _dbContext.Payments
                .Include(p => p.Allocations)
                .Include(p => p.Driver)
                .Include(p => p.Vehicle)
                .FirstOrDefaultAsync(p => p.Id == paymentId);

            if (payment == null)
                return Result<PaymentAllocationResultDto>.Failure($"Payment with ID {paymentId} not found.");

            if (payment.Status == PaymentStatus.Reversed)
                return Result<PaymentAllocationResultDto>.Failure("Cannot allocate a reversed payment.");

            // 2. Authoritative calculation of remaining unallocated payment funds (active allocations + prepayments)
            decimal currentAllocatedSum = payment.Allocations
                .Where(a => a.Status == PaymentAllocationStatus.Active)
                .Sum(a => a.AllocatedAmount);
            decimal alreadyInPrepayments = await GetPrepaymentAllocatedAmountAsync(payment.Id);
            decimal remainingFunds = payment.Amount - currentAllocatedSum - alreadyInPrepayments;

            if (amount > remainingFunds)
            {
                return Result<PaymentAllocationResultDto>.Failure(
                    $"Cannot allocate KES {amount:N2}. Remaining unallocated payment is only KES {remainingFunds:N2}.");
            }

            // 3. Fetch daily remittance
            var remittance = await _dbContext.DailyRemittances
                .Include(dr => dr.Allocations)
                .Include(dr => dr.Adjustments)
                .Include(dr => dr.Vehicle)
                .FirstOrDefaultAsync(dr => dr.Id == dailyRemittanceId);

            if (remittance == null)
                return Result<PaymentAllocationResultDto>.Failure($"Daily remittance with ID {dailyRemittanceId} not found.");

            if (await IsDateInClosedPeriodAsync(remittance.RemittanceDate))
                return Result<PaymentAllocationResultDto>.Failure($"Cannot allocate payment to a closed accounting period ({remittance.RemittanceDate:yyyy-MM}).");

            // 4. Hard Vehicle Isolation Constraint
            if (payment.VehicleId != remittance.VehicleId)
            {
                return Result<PaymentAllocationResultDto>.Failure(
                    $"Cannot allocate payment to a different vehicle. Payment belongs to {payment.Vehicle?.RegistrationNumber ?? $"ID {payment.VehicleId}"}, but remittance is for {remittance.Vehicle?.RegistrationNumber ?? $"ID {remittance.VehicleId}"}.");
            }

            // 5. Exemption / Pending holiday check
            if (remittance.Status == DailyRemittanceStatus.Exempted)
            {
                return Result<PaymentAllocationResultDto>.Failure("Cannot allocate payment to an exempted remittance.");
            }
            if (remittance.Status == DailyRemittanceStatus.PendingHolidayDecision || remittance.IsHolidayDecisionPending)
            {
                return Result<PaymentAllocationResultDto>.Failure("Holiday target decision is pending for this date.");
            }

            // 6. Create payment_allocations record
            var businessTodayEat = BusinessTime.GetCurrentBusinessDateEat();
            bool isEligibleForRevenue = remittance.RemittanceDate.Date <= businessTodayEat;
            var allocation = new PaymentAllocation
            {
                PaymentId = paymentId,
                DailyRemittanceId = dailyRemittanceId,
                AllocatedAmount = amount,
                Status = PaymentAllocationStatus.Active,
                AllocationDate = DateTime.UtcNow,
                IsRevenueRecognized = isEligibleForRevenue,
                RecognizedAtUtc = isEligibleForRevenue ? DateTime.UtcNow : null,
                Notes = notes
            };

            _dbContext.PaymentAllocations.Add(allocation);
            await _dbContext.SaveChangesAsync();

            await PostPaymentReceiptAndAllocationGlAsync(payment, allocation);

            // 7 & 8. Authoritatively recompute remittance total from active database payment_allocations
            var authoritativeAllocatedTotal = await _dbContext.PaymentAllocations
                .Where(a => a.DailyRemittanceId == dailyRemittanceId && a.Status == PaymentAllocationStatus.Active)
                .SumAsync(a => a.AllocatedAmount);

            // Update read-cache transactionally
            remittance.CachedAllocatedAmount = authoritativeAllocatedTotal;
            remittance.RecalculateStatus();
            await _dbContext.SaveChangesAsync();

            if (transaction != null)
                await transaction.CommitAsync();

            decimal newRemainingPayment = remainingFunds - amount;
            decimal balance = remittance.GetAuthoritativeBalance();
            decimal surplus = remittance.GetAuthoritativeSurplus();

            await _auditService.LogAsync(
                action: "PaymentAllocated",
                entity: "PaymentAllocation",
                entityId: allocation.Id.ToString(),
                oldValue: null,
                newValue: $"Allocated KES {amount:N2} to {remittance.Vehicle.RegistrationNumber} for {remittance.RemittanceDate:yyyy-MM-dd}",
                description: $"Payment ID {paymentId} allocated to Remittance ID {dailyRemittanceId}. Remittance Status: {remittance.Status}");

            return Result<PaymentAllocationResultDto>.Success(new PaymentAllocationResultDto(
                AllocationId: allocation.Id,
                PaymentId: paymentId,
                DailyRemittanceId: dailyRemittanceId,
                AllocatedAmount: amount,
                RemainingPaymentAmount: newRemainingPayment,
                RemittanceExpectedAmount: remittance.GetEffectiveTarget(),
                RemittanceAuthoritativeTotalReceived: authoritativeAllocatedTotal,
                RemittanceBalance: balance,
                RemittanceSurplus: surplus,
                RemittanceStatus: remittance.Status
            ));
        }
        catch (Exception ex)
        {
            if (transaction != null)
                await transaction.RollbackAsync();

            return Result<PaymentAllocationResultDto>.Failure($"Transaction failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Automatic, idempotent, arrears-first FIFO allocation engine:
    /// 1. Settles oldest eligible outstanding remittance obligations first (strictly chronological).
    /// 2. Settles current eligible remittance obligation.
    /// 3. Routes any remaining excess funds into the Phase 1C Vehicle Prepayment Ledger (Account 2120).
    /// </summary>
    public async Task<Result<PaymentAllocationResultDto>> AutoAllocatePaymentAsync(int paymentId)
    {
        var paymentMeta = await _dbContext.Payments
            .AsNoTracking()
            .Where(p => p.Id == paymentId)
            .Select(p => new { p.Id, p.VehicleId })
            .FirstOrDefaultAsync();

        if (paymentMeta == null)
            return Result<PaymentAllocationResultDto>.Failure($"Payment ID {paymentId} not found.");

        using var vehicleLock = await VehicleOperationLock.AcquireAsync(paymentMeta.VehicleId);

        var isRelational = _dbContext.Database.IsRelational();
        var shouldManageTransaction = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var transaction = shouldManageTransaction ? await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted) : null;

        try
        {
            await AcquireVehicleRowLockIfMySqlAsync(paymentMeta.VehicleId);

            var payment = await _dbContext.Payments
                .Include(p => p.Allocations)
                .Include(p => p.Vehicle)
                .Include(p => p.Driver)
                .FirstOrDefaultAsync(p => p.Id == paymentId);

            if (payment == null)
                return Result<PaymentAllocationResultDto>.Failure($"Payment ID {paymentId} not found.");

            if (payment.Status == PaymentStatus.Reversed)
                return Result<PaymentAllocationResultDto>.Failure("Cannot allocate a reversed payment.");

            decimal currentActiveAllocated = payment.Allocations
                .Where(a => a.Status == PaymentAllocationStatus.Active)
                .Sum(a => a.AllocatedAmount);
            decimal alreadyInPrepayments = await GetPrepaymentAllocatedAmountAsync(payment.Id);
            decimal remainingFunds = payment.Amount - currentActiveAllocated - alreadyInPrepayments;

            // Idempotent: If already fully allocated or held in prepayments, return immediately
            if (remainingFunds <= 0m)
            {
                if (transaction != null)
                    await transaction.CommitAsync();

                return Result<PaymentAllocationResultDto>.Success(new PaymentAllocationResultDto(
                    AllocationId: 0,
                    PaymentId: paymentId,
                    DailyRemittanceId: 0,
                    AllocatedAmount: 0m,
                    RemainingPaymentAmount: 0m,
                    RemittanceExpectedAmount: 0m,
                    RemittanceAuthoritativeTotalReceived: 0m,
                    RemittanceBalance: 0m,
                    RemittanceSurplus: 0m,
                    RemittanceStatus: DailyRemittanceStatus.FullyPaid
                ));
            }

            var payDate = BusinessTime.ToBusinessDateEat(payment.PaymentDate);
            var businessTodayEat = BusinessTime.GetCurrentBusinessDateEat();

            var eligibleRemittances = await _dbContext.DailyRemittances
                .Include(dr => dr.Allocations)
                .Include(dr => dr.Adjustments)
                .Include(dr => dr.Vehicle)
                .Where(dr => dr.VehicleId == payment.VehicleId
                          && dr.RemittanceDate <= payDate
                          && dr.Status != DailyRemittanceStatus.Exempted
                          && dr.Status != DailyRemittanceStatus.PendingHolidayDecision
                          && !dr.IsHolidayDecisionPending)
                .OrderBy(dr => dr.RemittanceDate)
                .ThenBy(dr => dr.Id)
                .ToListAsync();

            var todayRemittance = eligibleRemittances.FirstOrDefault(dr => dr.RemittanceDate.Date == payDate)
                ?? await _dbContext.DailyRemittances
                    .Include(dr => dr.Allocations)
                    .Include(dr => dr.Adjustments)
                    .Include(dr => dr.Vehicle)
                    .FirstOrDefaultAsync(dr => dr.VehicleId == payment.VehicleId && dr.RemittanceDate == payDate);

            bool hasAnyOutstandingEligible = eligibleRemittances.Any(r => r.GetAuthoritativeBalance() > 0m);
            if (todayRemittance == null && !hasAnyOutstandingEligible)
            {
                return Result<PaymentAllocationResultDto>.Failure(
                    $"DailyRemittance for vehicle {payment.VehicleId} on {payDate:dd/MM/yyyy} is unavailable. Daily remittance must be generated before allocating payment.");
            }

            var (lastAllocationId, lastAllocatedRemittance, totalAllocatedInThisRun, leftoverFunds) =
                await AllocateObligationsChronologicallyAsync(
                    payment,
                    eligibleRemittances,
                    remainingFunds,
                    payDate,
                    businessTodayEat,
                    notesOverride: null);

            remainingFunds = leftoverFunds;

            // Excess remaining after all eligible obligations (arrears + current day) -> Phase 1C Prepayment Ledger (Account 2120)
            if (remainingFunds > 0m)
            {
                var prepResult = await _prepaymentService.CreatePrepaymentFromPaymentAsync(
                    new CreatePrepaymentRequestDto(
                        PaymentId: payment.Id,
                        Amount: remainingFunds,
                        Notes: $"Excess payment from {payDate:yyyy-MM-dd} held as vehicle prepayment liability (Account 2120)",
                        IdempotencyKey: $"AUTO_PREP:{payment.Id}"),
                    actor: "System");

                if (!prepResult.IsSuccess)
                {
                    if (transaction != null)
                        await transaction.RollbackAsync();
                    return Result<PaymentAllocationResultDto>.Failure($"Failed to record excess payment as prepayment: {prepResult.ErrorMessage}");
                }

                remainingFunds = 0m;
            }

            if (transaction != null)
                await transaction.CommitAsync();

            await _auditService.LogAsync(
                action: "PaymentAutoAllocated",
                entity: "Payment",
                entityId: paymentId.ToString(),
                oldValue: null,
                newValue: $"Auto-allocated KES {totalAllocatedInThisRun:N2}",
                description: $"Arrears-first FIFO auto-allocated payment ID {paymentId} to {payment.Vehicle?.RegistrationNumber ?? ("Vehicle " + payment.VehicleId)}. Remaining unallocated: KES {remainingFunds:N2}");

            var referenceRem = todayRemittance ?? lastAllocatedRemittance;

            return Result<PaymentAllocationResultDto>.Success(new PaymentAllocationResultDto(
                AllocationId: lastAllocationId,
                PaymentId: paymentId,
                DailyRemittanceId: referenceRem?.Id ?? 0,
                AllocatedAmount: totalAllocatedInThisRun,
                RemainingPaymentAmount: remainingFunds,
                RemittanceExpectedAmount: referenceRem?.GetEffectiveTarget() ?? 0m,
                RemittanceAuthoritativeTotalReceived: referenceRem?.GetAuthoritativeAllocatedAmount() ?? 0m,
                RemittanceBalance: referenceRem?.GetAuthoritativeBalance() ?? 0m,
                RemittanceSurplus: referenceRem?.GetAuthoritativeSurplus() ?? 0m,
                RemittanceStatus: referenceRem?.Status ?? DailyRemittanceStatus.FullyPaid
            ));
        }
        catch (Exception ex)
        {
            if (transaction != null)
                await transaction.RollbackAsync();

            return Result<PaymentAllocationResultDto>.Failure($"Auto-allocation failed: {ex.Message}");
        }
    }

    public async Task<AutoAllocateBatchResultDto> AutoAllocateAllUnallocatedPaymentsAsync()
    {
        var payments = await _dbContext.Payments
            .Include(p => p.Allocations)
            .Where(p => p.Status == PaymentStatus.Confirmed)
            .OrderBy(p => p.PaymentDate)
            .ToListAsync();

        int paymentsProcessed = 0;
        int allocationsCreated = 0;
        decimal totalAllocated = 0m;
        var affectedVehicles = new HashSet<int>();

        foreach (var payment in payments)
        {
            decimal activeAlloc = payment.Allocations
                .Where(a => a.Status == PaymentAllocationStatus.Active)
                .Sum(a => a.AllocatedAmount);
            decimal inPrepayments = await GetPrepaymentAllocatedAmountAsync(payment.Id);

            if (payment.Amount > activeAlloc + inPrepayments)
            {
                paymentsProcessed++;
                var res = await AutoAllocatePaymentAsync(payment.Id);
                if (res.IsSuccess && res.Value != null)
                {
                    allocationsCreated++;
                    totalAllocated += res.Value.AllocatedAmount;
                    affectedVehicles.Add(payment.VehicleId);
                }
            }
        }

        return new AutoAllocateBatchResultDto(
            TotalPaymentsProcessed: paymentsProcessed,
            TotalAllocationsCreated: allocationsCreated,
            TotalAmountAllocated: totalAllocated,
            AffectedVehiclesCount: affectedVehicles.Count
        );
    }

    public async Task<IReadOnlyList<UnallocatedPaymentItemDto>> GetUnallocatedPaymentsForVehicleAsync(int vehicleId)
    {
        var payments = await _dbContext.Payments
            .Include(p => p.Allocations)
            .Include(p => p.Vehicle)
            .Include(p => p.Driver)
            .Where(p => p.VehicleId == vehicleId && p.Status == PaymentStatus.Confirmed)
            .OrderByDescending(p => p.PaymentDate)
            .ToListAsync();

        var result = new List<UnallocatedPaymentItemDto>();
        foreach (var p in payments)
        {
            decimal activeAlloc = p.Allocations
                .Where(a => a.Status == PaymentAllocationStatus.Active)
                .Sum(a => a.AllocatedAmount);
            decimal inPrepayments = await GetPrepaymentAllocatedAmountAsync(p.Id);

            decimal remaining = p.Amount - activeAlloc - inPrepayments;
            if (remaining > 0m)
            {
                result.Add(new UnallocatedPaymentItemDto(
                    PaymentId: p.Id,
                    BankTransactionId: p.BankTransactionId,
                    VehicleId: p.VehicleId,
                    VehicleRegistration: p.Vehicle.RegistrationNumber,
                    DriverId: p.DriverId,
                    DriverName: p.Driver.FullName,
                    TotalAmount: p.Amount,
                    AllocatedAmount: activeAlloc + inPrepayments,
                    RemainingAmount: remaining,
                    PaymentDate: p.PaymentDate,
                    Notes: p.Notes
                ));
            }
        }

        return result;
    }

    /// <summary>
    /// Non-destructive deallocation: marks allocation as Reversed and authoritatively recomputes remittance totals.
    /// </summary>
    public async Task<Result> DeallocateAsync(int allocationId)
    {
        var isRelational = _dbContext.Database.IsRelational();
        var shouldManageTransaction = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var transaction = shouldManageTransaction ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            var allocation = await _dbContext.PaymentAllocations.FindAsync(allocationId);
            if (allocation == null)
                return Result.Failure("Allocation record not found.");

            if (allocation.Status == PaymentAllocationStatus.Reversed)
                return Result.Success(); // already reversed

            int remittanceId = allocation.DailyRemittanceId;
            decimal amount = allocation.AllocatedAmount;

            var remDateCheck = await _dbContext.DailyRemittances
                .AsNoTracking()
                .Where(r => r.Id == remittanceId)
                .Select(r => (DateTime?)r.RemittanceDate)
                .FirstOrDefaultAsync();
            if (remDateCheck.HasValue && await IsDateInClosedPeriodAsync(remDateCheck.Value))
                return Result.Failure($"Cannot deallocate payment inside a closed accounting period ({remDateCheck.Value:yyyy-MM}).");

            allocation.Status = PaymentAllocationStatus.Reversed;
            allocation.ReversedAt = DateTime.UtcNow;
            allocation.ReversedBy = "Owner";
            allocation.ReversalReason = "Manual deallocation";

            await _dbContext.SaveChangesAsync();

            // Authoritatively recompute remittance from remaining active allocations
            var remittance = await _dbContext.DailyRemittances
                .Include(dr => dr.Allocations)
                .Include(dr => dr.Adjustments)
                .FirstOrDefaultAsync(dr => dr.Id == remittanceId);

            if (remittance != null)
            {
                var authoritativeTotal = await _dbContext.PaymentAllocations
                    .Where(a => a.DailyRemittanceId == remittanceId && a.Status == PaymentAllocationStatus.Active)
                    .SumAsync(a => a.AllocatedAmount);

                remittance.CachedAllocatedAmount = authoritativeTotal;
                remittance.RecalculateStatus();
                await _dbContext.SaveChangesAsync();
            }

            if (transaction != null)
                await transaction.CommitAsync();

            await _auditService.LogAsync(
                action: "PaymentDeallocated",
                entity: "PaymentAllocation",
                entityId: allocationId.ToString(),
                oldValue: $"KES {amount:N2}",
                newValue: "Status = Reversed",
                description: $"Reversed payment allocation of KES {amount:N2} from remittance ID {remittanceId}.");

            return Result.Success();
        }
        catch (Exception ex)
        {
            if (transaction != null)
                await transaction.RollbackAsync();

            return Result.Failure($"Deallocation failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Reallocates an active payment allocation from one remittance date to another date for the SAME vehicle.
    /// Example: Moving today's payment to yesterday's shift.
    /// </summary>
    public async Task<Result<PaymentAllocationResultDto>> ReallocatePaymentDateAsync(
        int allocationId,
        DateTime targetDate,
        string? notes = null)
    {
        var isRelational = _dbContext.Database.IsRelational();
        var shouldManageTransaction = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var transaction = shouldManageTransaction ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            var allocation = await _dbContext.PaymentAllocations
                .Include(a => a.Payment)
                    .ThenInclude(p => p.Vehicle)
                .Include(a => a.DailyRemittance)
                .FirstOrDefaultAsync(a => a.Id == allocationId);

            if (allocation == null)
                return Result<PaymentAllocationResultDto>.Failure($"Allocation ID {allocationId} not found.");

            if (allocation.Status != PaymentAllocationStatus.Active)
                return Result<PaymentAllocationResultDto>.Failure("Only active allocations can be reassigned.");

            var tDate = targetDate.Date;
            var oldRemittance = allocation.DailyRemittance;
            if (oldRemittance.RemittanceDate.Date == tDate)
                return Result<PaymentAllocationResultDto>.Failure("Target date is identical to the currently assigned date.");

            if (await IsDateInClosedPeriodAsync(oldRemittance.RemittanceDate) || await IsDateInClosedPeriodAsync(tDate))
                return Result<PaymentAllocationResultDto>.Failure("Cannot reallocate payment across or within a closed accounting period.");

            var vehicleId = allocation.Payment.VehicleId;
            var paymentId = allocation.PaymentId;
            var amount = allocation.AllocatedAmount;

            // 1. Find or create target date remittance for the SAME vehicle
            var targetRemittance = await _dbContext.DailyRemittances
                .Include(dr => dr.Allocations)
                .Include(dr => dr.Adjustments)
                .Include(dr => dr.Vehicle)
                .FirstOrDefaultAsync(dr => dr.VehicleId == vehicleId && dr.RemittanceDate == tDate);

            if (targetRemittance == null)
            {
                var vehicle = allocation.Payment.Vehicle ?? await _dbContext.Vehicles.Include(v => v.Route).FirstOrDefaultAsync(v => v.Id == vehicleId);
                var assignment = await _dbContext.DriverVehicleAssignments
                    .Where(a => a.VehicleId == vehicleId
                             && a.StartDate <= tDate
                             && (a.EndDate == null || a.EndDate >= tDate))
                    .OrderByDescending(a => a.StartDate)
                    .FirstOrDefaultAsync();

                bool isNonRevenue = vehicle != null && string.Equals(vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase);
                decimal baseTarget = (vehicle == null || isNonRevenue) ? 0m : Math.Max(0m, vehicle.ExpectedDailyRemittance);

                bool isExempt = vehicle != null && (
                    vehicle.Status == VehicleStatus.Inactive ||
                    vehicle.Status == VehicleStatus.UnderMaintenance ||
                    vehicle.Status == VehicleStatus.Suspended ||
                    vehicle.Status == VehicleStatus.Decommissioned ||
                    vehicle.Status == VehicleStatus.Sold);
                var dayStatus = tDate >= DateTime.UtcNow.Date ? DailyRemittanceDayStatus.Open : DailyRemittanceDayStatus.Closed;
                var initialStatus = (isExempt || isNonRevenue)
                    ? DailyRemittanceStatus.Exempted
                    : (baseTarget == 0m ? DailyRemittanceStatus.FullyPaid : (dayStatus == DailyRemittanceDayStatus.Open ? DailyRemittanceStatus.Pending : DailyRemittanceStatus.Underpaid));

                targetRemittance = new DailyRemittance
                {
                    VehicleId = vehicleId,
                    DriverId = allocation.Payment.DriverId > 0 ? allocation.Payment.DriverId : assignment?.DriverId,
                    RemittanceDate = tDate,
                    OriginalTarget = isExempt ? 0m : baseTarget,
                    ExpectedAmount = isExempt ? 0m : baseTarget,
                    DayStatus = dayStatus,
                    Status = initialStatus,
                    CachedAllocatedAmount = 0m
                };

                _dbContext.DailyRemittances.Add(targetRemittance);
                await _dbContext.SaveChangesAsync();
            }

            if (targetRemittance.Status == DailyRemittanceStatus.Exempted)
                return Result<PaymentAllocationResultDto>.Failure($"Target date {tDate:dd/MM/yyyy} is exempted and cannot accept payments.");
            if (targetRemittance.Status == DailyRemittanceStatus.PendingHolidayDecision || targetRemittance.IsHolidayDecisionPending)
                return Result<PaymentAllocationResultDto>.Failure($"Target date {tDate:dd/MM/yyyy} is pending owner holiday target decision.");

            // 2. Reverse existing allocation
            allocation.Status = PaymentAllocationStatus.Reversed;
            allocation.ReversedAt = DateTime.UtcNow;
            allocation.ReversedBy = "Owner";
            allocation.ReversalReason = notes ?? $"Reallocated to {tDate:yyyy-MM-dd}";
            await _dbContext.SaveChangesAsync();

            // Recompute old remittance
            var oldAuthTotal = await _dbContext.PaymentAllocations
                .Where(a => a.DailyRemittanceId == oldRemittance.Id && a.Status == PaymentAllocationStatus.Active)
                .SumAsync(a => a.AllocatedAmount);
            oldRemittance.CachedAllocatedAmount = oldAuthTotal;
            oldRemittance.RecalculateStatus();
            await _dbContext.SaveChangesAsync();

            // 3. Create new allocation pointing to target remittance
            var newAlloc = new PaymentAllocation
            {
                PaymentId = paymentId,
                DailyRemittanceId = targetRemittance.Id,
                AllocatedAmount = amount,
                Status = PaymentAllocationStatus.Active,
                AllocationDate = DateTime.UtcNow,
                Notes = notes ?? $"Reassigned from {oldRemittance.RemittanceDate:yyyy-MM-dd} to {tDate:yyyy-MM-dd}"
            };
            _dbContext.PaymentAllocations.Add(newAlloc);
            await _dbContext.SaveChangesAsync();

            // Recompute target remittance
            var targetAuthTotal = await _dbContext.PaymentAllocations
                .Where(a => a.DailyRemittanceId == targetRemittance.Id && a.Status == PaymentAllocationStatus.Active)
                .SumAsync(a => a.AllocatedAmount);
            targetRemittance.CachedAllocatedAmount = targetAuthTotal;
            targetRemittance.RecalculateStatus();
            await _dbContext.SaveChangesAsync();

            if (transaction != null)
                await transaction.CommitAsync();

            await _auditService.LogAsync(
                action: "PaymentReallocated",
                entity: "PaymentAllocation",
                entityId: newAlloc.Id.ToString(),
                oldValue: $"Remittance {oldRemittance.Id} ({oldRemittance.RemittanceDate:yyyy-MM-dd})",
                newValue: $"Remittance {targetRemittance.Id} ({tDate:yyyy-MM-dd})",
                description: $"Reallocated KES {amount:N2} on {allocation.Payment.Vehicle?.RegistrationNumber} from {oldRemittance.RemittanceDate:yyyy-MM-dd} to {tDate:yyyy-MM-dd}. Reason: {notes ?? "Driver shift adjustment"}");

            return Result<PaymentAllocationResultDto>.Success(new PaymentAllocationResultDto(
                AllocationId: newAlloc.Id,
                PaymentId: paymentId,
                DailyRemittanceId: targetRemittance.Id,
                AllocatedAmount: amount,
                RemainingPaymentAmount: 0m,
                RemittanceExpectedAmount: targetRemittance.GetEffectiveTarget(),
                RemittanceAuthoritativeTotalReceived: targetAuthTotal,
                RemittanceBalance: targetRemittance.GetAuthoritativeBalance(),
                RemittanceSurplus: targetRemittance.GetAuthoritativeSurplus(),
                RemittanceStatus: targetRemittance.Status
            ));
        }
        catch (Exception ex)
        {
            if (transaction != null)
                await transaction.RollbackAsync();

            return Result<PaymentAllocationResultDto>.Failure($"Reallocation failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Cascading payment reversal: marks all child allocations as Reversed and refreshes all touched remittances.
    /// </summary>
    public async Task<Result> ReversePaymentAllocationsAsync(int paymentId, string reason, string reversedBy = "Owner")
    {
        var isRelational = _dbContext.Database.IsRelational();
        var shouldManageTransaction = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var transaction = shouldManageTransaction ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            var activeAllocations = await _dbContext.PaymentAllocations
                .Where(a => a.PaymentId == paymentId && a.Status == PaymentAllocationStatus.Active)
                .ToListAsync();

            if (activeAllocations.Count == 0)
                return Result.Success();

            var touchedRemittanceIds = activeAllocations.Select(a => a.DailyRemittanceId).Distinct().ToList();

            foreach (var alloc in activeAllocations)
            {
                alloc.Status = PaymentAllocationStatus.Reversed;
                alloc.ReversedAt = DateTime.UtcNow;
                alloc.ReversedBy = reversedBy;
                alloc.ReversalReason = reason;
            }
            await _dbContext.SaveChangesAsync();

            foreach (var remId in touchedRemittanceIds)
            {
                var remittance = await _dbContext.DailyRemittances
                    .Include(dr => dr.Allocations)
                    .Include(dr => dr.Adjustments)
                    .FirstOrDefaultAsync(dr => dr.Id == remId);

                if (remittance != null)
                {
                    var authoritativeTotal = await _dbContext.PaymentAllocations
                        .Where(a => a.DailyRemittanceId == remId && a.Status == PaymentAllocationStatus.Active)
                        .SumAsync(a => a.AllocatedAmount);

                    remittance.CachedAllocatedAmount = authoritativeTotal;
                    remittance.RecalculateStatus();
                    await _dbContext.SaveChangesAsync();
                }
            }

            if (transaction != null)
                await transaction.CommitAsync();

            await _auditService.LogAsync(
                action: "PaymentAllocationsReversed",
                entity: "Payment",
                entityId: paymentId.ToString(),
                oldValue: null,
                newValue: $"Reversed {activeAllocations.Count} allocations",
                description: $"Reversed all allocations for payment ID {paymentId}. Reason: {reason}");

            return Result.Success();
        }
        catch (Exception ex)
        {
            if (transaction != null)
                await transaction.RollbackAsync();

            return Result.Failure($"Payment allocations reversal failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Authoritative dynamic recalculation: reads active payment_allocations from database and updates cached values.
    /// </summary>
    public async Task<Result<DailyRemittanceSummaryDto>> RecomputeRemittanceAuthoritativeAsync(int dailyRemittanceId)
    {
        var remittance = await _dbContext.DailyRemittances
            .Include(dr => dr.Vehicle)
            .Include(dr => dr.Driver)
            .Include(dr => dr.Adjustments)
            .FirstOrDefaultAsync(dr => dr.Id == dailyRemittanceId);

        if (remittance == null)
            return Result<DailyRemittanceSummaryDto>.Failure("Remittance not found.");

        var authoritativeTotal = await _dbContext.PaymentAllocations
            .Where(a => a.DailyRemittanceId == dailyRemittanceId && a.Status == PaymentAllocationStatus.Active)
            .SumAsync(a => a.AllocatedAmount);

        remittance.CachedAllocatedAmount = authoritativeTotal;
        remittance.RecalculateStatus();
        await _dbContext.SaveChangesAsync();

        return Result<DailyRemittanceSummaryDto>.Success(new DailyRemittanceSummaryDto(
            remittance.Id,
            remittance.VehicleId,
            remittance.Vehicle.RegistrationNumber,
            remittance.DriverId,
            remittance.Driver?.FullName,
            remittance.RemittanceDate,
            remittance.GetEffectiveTarget(),
            authoritativeTotal,
            remittance.GetAuthoritativeBalance(),
            remittance.GetAuthoritativeSurplus(),
            remittance.Status
        ));
    }

    public async Task<decimal> GetRemainingPaymentAmountAsync(int paymentId)
    {
        var payment = await _dbContext.Payments.FindAsync(paymentId);
        if (payment == null || payment.Status == PaymentStatus.Reversed) return 0m;

        var allocated = await _dbContext.PaymentAllocations
            .Where(a => a.PaymentId == paymentId && a.Status == PaymentAllocationStatus.Active)
            .SumAsync(a => a.AllocatedAmount);
        var inPrepayments = await GetPrepaymentAllocatedAmountAsync(paymentId);

        return Math.Max(0m, payment.Amount - allocated - inPrepayments);
    }

    public async Task<IReadOnlyList<DailyRemittanceSummaryDto>> GetRemittancesForVehicleRangeAsync(
        int vehicleId,
        DateTime startDate,
        DateTime endDate)
    {
        var start = startDate.Date;
        var end = endDate.Date;

        var list = await _dbContext.DailyRemittances
            .Include(dr => dr.Vehicle)
            .Include(dr => dr.Driver)
            .Include(dr => dr.Adjustments)
            .Include(dr => dr.Allocations)
            .Where(dr => dr.VehicleId == vehicleId && dr.RemittanceDate >= start && dr.RemittanceDate <= end)
            .OrderBy(dr => dr.RemittanceDate)
            .ToListAsync();

        return [.. list.Select(r => new DailyRemittanceSummaryDto(
            r.Id,
            r.VehicleId,
            r.Vehicle.RegistrationNumber,
            r.DriverId,
            r.Driver?.FullName,
            r.RemittanceDate,
            r.GetEffectiveTarget(),
            r.GetAuthoritativeAllocatedAmount(),
            r.GetAuthoritativeBalance(),
            r.GetAuthoritativeSurplus(),
            r.Status
        ))];
    }

    public async Task<Result<AllocationPreviewResultDto>> PreviewAllocationAsync(AllocationPreviewRequestDto request)
    {
        var payment = await _dbContext.Payments
            .Include(p => p.Allocations)
            .Include(p => p.Vehicle)
            .FirstOrDefaultAsync(p => p.Id == request.PaymentId);

        if (payment == null) return Result<AllocationPreviewResultDto>.Failure($"Payment ID {request.PaymentId} not found.");
        if (payment.Status == PaymentStatus.Reversed) return Result<AllocationPreviewResultDto>.Failure("Cannot allocate a reversed payment.");
        if (payment.VehicleId != request.VehicleId)
        {
            return Result<AllocationPreviewResultDto>.Failure(
                $"Payment belongs to vehicle ID {payment.VehicleId} ({payment.Vehicle?.RegistrationNumber}), but vehicle ID {request.VehicleId} was requested. Strict vehicle isolation applies.");
        }

        decimal allocatedSum = payment.Allocations
            .Where(a => a.Status == PaymentAllocationStatus.Active)
            .Sum(a => a.AllocatedAmount);
        decimal inPrepayments = await GetPrepaymentAllocatedAmountAsync(payment.Id);
        decimal remainingFunds = Math.Max(0m, payment.Amount - allocatedSum - inPrepayments);

        decimal amountToAllocate = request.Amount.HasValue && request.Amount.Value > 0m
            ? Math.Min(request.Amount.Value, remainingFunds)
            : remainingFunds;

        if (amountToAllocate <= 0m)
        {
            return Result<AllocationPreviewResultDto>.Failure("No remaining funds available to allocate from this payment.");
        }

        var vehicle = payment.Vehicle ?? await _dbContext.Vehicles.FindAsync(request.VehicleId);
        var vehicleReg = vehicle?.RegistrationNumber ?? $"Vehicle {request.VehicleId}";

        // Check all outstanding remittances for this vehicle
        var unpaidRemittances = await _dbContext.DailyRemittances
            .Include(r => r.Allocations)
            .Include(r => r.Adjustments)
            .Where(r => r.VehicleId == request.VehicleId
                     && r.Status != DailyRemittanceStatus.Exempted
                     && r.Status != DailyRemittanceStatus.PendingHolidayDecision
                     && !r.IsHolidayDecisionPending
                     && r.Status != DailyRemittanceStatus.FullyPaid
                     && r.Status != DailyRemittanceStatus.Overpaid)
            .OrderBy(r => r.RemittanceDate)
            .ToListAsync();

        var settledDates = new List<DateTime>();
        decimal outstandingBefore = 0m;
        decimal expectedAfter = 0m;
        decimal surplusCreated = 0m;
        bool hasOlderOutstanding = false;
        string? warningMessage = null;

        var method = request.AllocationMethod?.Trim().ToUpperInvariant() ?? "FIFO";

        if (method == "SPECIFICDATE" || method == "CURRENTDAY")
        {
            var targetDate = method == "CURRENTDAY"
                ? DateTime.UtcNow.Date
                : (request.RemittanceDate?.Date ?? DateTime.UtcNow.Date);

            settledDates.Add(targetDate);

            // Check if older unpaid remittances exist before this target date
            var olderUnpaid = unpaidRemittances.Where(r => r.RemittanceDate.Date < targetDate).ToList();
            if (olderUnpaid.Count > 0)
            {
                hasOlderOutstanding = true;
                decimal olderSum = olderUnpaid.Sum(r => r.GetAuthoritativeBalance());
                warningMessage = $"Note: Older outstanding remittance(s) exist before {targetDate:dd/MM/yyyy} totaling KES {olderSum:N2}. Chronological FIFO allocation is typically recommended unless specifically overridden.";
            }

            var targetRemittance = await _dbContext.DailyRemittances
                .Include(r => r.Allocations)
                .Include(r => r.Adjustments)
                .FirstOrDefaultAsync(r => r.VehicleId == request.VehicleId && r.RemittanceDate.Date == targetDate);

            if (targetRemittance != null)
            {
                outstandingBefore = targetRemittance.GetAuthoritativeBalance();
                if (amountToAllocate >= outstandingBefore)
                {
                    surplusCreated = amountToAllocate - outstandingBefore;
                    expectedAfter = 0m;
                }
                else
                {
                    expectedAfter = outstandingBefore - amountToAllocate;
                    surplusCreated = 0m;
                }
            }
            else
            {
                // Remittance does not exist yet; estimate base target
                decimal estTarget = vehicle?.ExpectedDailyRemittance > 0m ? vehicle.ExpectedDailyRemittance : 0m;
                outstandingBefore = estTarget;
                if (amountToAllocate >= estTarget)
                {
                    surplusCreated = amountToAllocate - estTarget;
                    expectedAfter = 0m;
                }
                else
                {
                    expectedAfter = estTarget - amountToAllocate;
                    surplusCreated = 0m;
                }
            }
        }
        else // FIFO
        {
            decimal pool = amountToAllocate;
            outstandingBefore = unpaidRemittances.Sum(r => r.GetAuthoritativeBalance());

            foreach (var r in unpaidRemittances)
            {
                if (pool <= 0m) break;
                decimal def = r.GetAuthoritativeBalance();
                if (def <= 0m) continue;

                settledDates.Add(r.RemittanceDate.Date);
                decimal apply = Math.Min(pool, def);
                pool -= apply;
            }

            if (pool > 0m)
            {
                surplusCreated = pool;
            }

            expectedAfter = Math.Max(0m, outstandingBefore - (amountToAllocate - surplusCreated));
        }

        decimal allOtherArrears = unpaidRemittances
            .Where(r => !settledDates.Contains(r.RemittanceDate.Date))
            .Sum(r => r.GetAuthoritativeBalance());

        return Result<AllocationPreviewResultDto>.Success(new AllocationPreviewResultDto(
            OriginalTransactionAmount: payment.Amount,
            PreviouslyAllocatedAmount: allocatedSum,
            AmountBeingAllocated: amountToAllocate,
            RemainingUnallocatedAmount: remainingFunds - amountToAllocate,
            VehicleId: request.VehicleId,
            VehicleRegistration: vehicleReg,
            RemittanceDatesSettled: settledDates,
            OutstandingBalanceBefore: outstandingBefore,
            ExpectedOutstandingBalanceAfter: expectedAfter,
            SurplusCreated: surplusCreated,
            HistoricalArrearsRemaining: allOtherArrears,
            HasOlderOutstandingRemittance: hasOlderOutstanding,
            WarningMessage: warningMessage
        ));
    }

    public async Task<Result<PaymentAllocationResultDto>> AllocateSpecificDateAsync(SpecificDateAllocationRequestDto request)
    {
        if (request.Amount <= 0m)
            return Result<PaymentAllocationResultDto>.Failure("Allocation amount must be greater than zero.");

        var payment = await _dbContext.Payments
            .Include(p => p.Allocations)
            .Include(p => p.Vehicle)
            .FirstOrDefaultAsync(p => p.Id == request.PaymentId);

        if (payment == null) return Result<PaymentAllocationResultDto>.Failure($"Payment ID {request.PaymentId} not found.");
        if (payment.Status == PaymentStatus.Reversed) return Result<PaymentAllocationResultDto>.Failure("Cannot allocate a reversed payment.");
        if (payment.VehicleId != request.VehicleId)
        {
            return Result<PaymentAllocationResultDto>.Failure(
                $"Strict vehicle isolation constraint: payment vehicle ({payment.Vehicle?.RegistrationNumber}) does not match target vehicle ID {request.VehicleId}.");
        }

        var tDate = request.RemittanceDate.Date;

        // Older arrears safeguard
        if (!request.OverrideOlderArrearsWarning)
        {
            var olderUnpaid = await _dbContext.DailyRemittances
                .Where(r => r.VehicleId == request.VehicleId
                         && r.RemittanceDate < tDate
                         && r.Status != DailyRemittanceStatus.Exempted
                         && r.Status != DailyRemittanceStatus.PendingHolidayDecision
                         && !r.IsHolidayDecisionPending
                         && r.Status != DailyRemittanceStatus.FullyPaid
                         && r.Status != DailyRemittanceStatus.Overpaid)
                .AnyAsync();

            if (olderUnpaid)
            {
                return Result<PaymentAllocationResultDto>.Failure(
                    $"Warning: Older unpaid remittance(s) exist for {payment.Vehicle?.RegistrationNumber} before {tDate:dd/MM/yyyy}. Please confirm FIFO chronological allocation or confirm explicit override.");
            }
        }

        // Ensure remittance exists for vehicle and date
        var targetRemittance = await EnsureRemittanceForVehicleDateAsync(request.VehicleId, tDate);
        if (targetRemittance.Status == DailyRemittanceStatus.Exempted)
        {
            return Result<PaymentAllocationResultDto>.Failure($"Remittance on {tDate:dd/MM/yyyy} is exempted and cannot accept payments.");
        }
        if (targetRemittance.Status == DailyRemittanceStatus.PendingHolidayDecision || targetRemittance.IsHolidayDecisionPending)
        {
            return Result<PaymentAllocationResultDto>.Failure($"Remittance on {tDate:dd/MM/yyyy} is pending owner holiday target decision.");
        }

        return await AllocatePaymentAsync(request.PaymentId, targetRemittance.Id, request.Amount, request.Notes ?? $"Specific date allocation to {tDate:yyyy-MM-dd}");
    }

    public async Task<Result<PaymentAllocationResultDto>> AllocateFifoAsync(FifoAllocationRequestDto request)
    {
        using var vehicleLock = await VehicleOperationLock.AcquireAsync(request.VehicleId);

        var isRelational = _dbContext.Database.IsRelational();
        var shouldManageTransaction = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var transaction = shouldManageTransaction ? await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted) : null;

        try
        {
            await AcquireVehicleRowLockIfMySqlAsync(request.VehicleId);

            var payment = await _dbContext.Payments
                .Include(p => p.Allocations)
                .Include(p => p.Vehicle)
                .FirstOrDefaultAsync(p => p.Id == request.PaymentId);

            if (payment == null) return Result<PaymentAllocationResultDto>.Failure($"Payment ID {request.PaymentId} not found.");
            if (payment.Status == PaymentStatus.Reversed) return Result<PaymentAllocationResultDto>.Failure("Cannot allocate a reversed payment.");
            if (payment.VehicleId != request.VehicleId)
            {
                return Result<PaymentAllocationResultDto>.Failure("Strict vehicle isolation applies. Payment vehicle does not match requested vehicle.");
            }

            decimal currentActive = payment.Allocations
                .Where(a => a.Status == PaymentAllocationStatus.Active)
                .Sum(a => a.AllocatedAmount);
            decimal alreadyInPrepayments = await GetPrepaymentAllocatedAmountAsync(payment.Id);
            decimal available = Math.Max(0m, payment.Amount - currentActive - alreadyInPrepayments);

            decimal amountToSpend = request.Amount.HasValue && request.Amount.Value > 0m
                ? Math.Min(request.Amount.Value, available)
                : available;

            if (amountToSpend <= 0m)
            {
                return Result<PaymentAllocationResultDto>.Failure("No remaining allocatable funds on this payment.");
            }

            var payDate = BusinessTime.ToBusinessDateEat(payment.PaymentDate);
            var businessTodayEat = BusinessTime.GetCurrentBusinessDateEat();
            var maxEligibleDate = payDate > businessTodayEat ? payDate : businessTodayEat;

            var eligibleRemittances = await _dbContext.DailyRemittances
                .Include(dr => dr.Allocations)
                .Include(dr => dr.Adjustments)
                .Include(dr => dr.Vehicle)
                .Where(dr => dr.VehicleId == request.VehicleId
                          && dr.RemittanceDate <= maxEligibleDate
                          && dr.Status != DailyRemittanceStatus.Exempted
                          && dr.Status != DailyRemittanceStatus.PendingHolidayDecision
                          && !dr.IsHolidayDecisionPending)
                .OrderBy(dr => dr.RemittanceDate)
                .ThenBy(dr => dr.Id)
                .ToListAsync();

            var (lastAllocationId, lastRemittance, totalAllocated, remainingFunds) =
                await AllocateObligationsChronologicallyAsync(
                    payment,
                    eligibleRemittances,
                    amountToSpend,
                    payDate,
                    businessTodayEat,
                    request.Notes);

            decimal totalSettledOrPrepaid = totalAllocated;

            // If funds still remain after all eligible obligations, route to Phase 1C Vehicle Prepayment Ledger (Account 2120)
            if (remainingFunds > 0m)
            {
                string prepIdempotencyKey = request.Amount.HasValue
                    ? $"FIFO_PREP:{payment.Id}:{Guid.NewGuid():N}"
                    : $"AUTO_PREP:{payment.Id}";

                var prepResult = await _prepaymentService.CreatePrepaymentFromPaymentAsync(
                    new CreatePrepaymentRequestDto(
                        PaymentId: payment.Id,
                        Amount: remainingFunds,
                        Notes: request.Notes ?? $"FIFO excess from {payDate:yyyy-MM-dd} held as vehicle prepayment liability (Account 2120)",
                        IdempotencyKey: prepIdempotencyKey),
                    actor: "Owner");

                if (!prepResult.IsSuccess)
                {
                    if (transaction != null)
                        await transaction.RollbackAsync();
                    return Result<PaymentAllocationResultDto>.Failure($"FIFO prepayment creation failed: {prepResult.ErrorMessage}");
                }

                totalSettledOrPrepaid += remainingFunds;
                remainingFunds = 0m;
            }

            if (transaction != null)
                await transaction.CommitAsync();

            await _auditService.LogAsync(
                action: "PaymentFifoAllocated",
                entity: "Payment",
                entityId: payment.Id.ToString(),
                oldValue: null,
                newValue: $"Allocated KES {totalAllocated:N2} via FIFO",
                description: $"FIFO allocated KES {totalAllocated:N2} for {payment.Vehicle?.RegistrationNumber}. Remaining funds: KES {available - totalSettledOrPrepaid:N2}");

            var fallbackRem = lastRemittance ?? await EnsureRemittanceForVehicleDateAsync(request.VehicleId, payDate);

            return Result<PaymentAllocationResultDto>.Success(new PaymentAllocationResultDto(
                AllocationId: lastAllocationId,
                PaymentId: payment.Id,
                DailyRemittanceId: fallbackRem.Id,
                AllocatedAmount: totalAllocated,
                RemainingPaymentAmount: available - totalSettledOrPrepaid,
                RemittanceExpectedAmount: fallbackRem.GetEffectiveTarget(),
                RemittanceAuthoritativeTotalReceived: fallbackRem.GetAuthoritativeAllocatedAmount(),
                RemittanceBalance: fallbackRem.GetAuthoritativeBalance(),
                RemittanceSurplus: fallbackRem.GetAuthoritativeSurplus(),
                RemittanceStatus: fallbackRem.Status
            ));
        }
        catch (Exception ex)
        {
            if (transaction != null)
                await transaction.RollbackAsync();

            return Result<PaymentAllocationResultDto>.Failure($"FIFO allocation failed: {ex.Message}");
        }
    }

    public async Task<Result<ArrearsFirstAllocationResultDto>> AllocateArrearsFirstAsync(
        int paymentId,
        DateTime? targetDate = null,
        decimal? maxAmount = null,
        bool holdSurplusForConfirmation = true,
        string actor = "Owner")
    {
        var paymentMeta = await _dbContext.Payments
            .AsNoTracking()
            .Where(p => p.Id == paymentId)
            .Select(p => new { p.Id, p.VehicleId })
            .FirstOrDefaultAsync();

        if (paymentMeta == null)
            return Result<ArrearsFirstAllocationResultDto>.Failure($"Payment ID {paymentId} not found.");

        using var vehicleLock = await VehicleOperationLock.AcquireAsync(paymentMeta.VehicleId);

        var isRelational = _dbContext.Database.IsRelational();
        var shouldManageTransaction = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var transaction = shouldManageTransaction ? await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted) : null;

        try
        {
            await AcquireVehicleRowLockIfMySqlAsync(paymentMeta.VehicleId);

            var payment = await _dbContext.Payments
                .Include(p => p.Allocations)
                .Include(p => p.Vehicle)
                .Include(p => p.BankTransaction)
                .FirstOrDefaultAsync(p => p.Id == paymentId);

            if (payment == null)
                return Result<ArrearsFirstAllocationResultDto>.Failure($"Payment ID {paymentId} not found.");
            if (payment.Status == PaymentStatus.Reversed)
                return Result<ArrearsFirstAllocationResultDto>.Failure("Cannot allocate a reversed payment.");

            decimal currentActive = payment.Allocations.Where(a => a.Status == PaymentAllocationStatus.Active).Sum(a => a.AllocatedAmount);
            decimal alreadyInPrepayments = await GetPrepaymentAllocatedAmountAsync(payment.Id);
            decimal available = Math.Max(0m, payment.Amount - currentActive - alreadyInPrepayments);

            decimal amountToSpend = maxAmount.HasValue && maxAmount.Value > 0m
                ? Math.Min(maxAmount.Value, available)
                : available;

            var payDate = BusinessTime.ToBusinessDateEat(payment.PaymentDate);
            var businessTodayEat = BusinessTime.GetCurrentBusinessDateEat();
            var tDate = (targetDate ?? payDate).Date;

            if (amountToSpend <= 0m)
            {
                if (transaction != null) await transaction.CommitAsync();
                return Result<ArrearsFirstAllocationResultDto>.Success(new ArrearsFirstAllocationResultDto(
                    payment.Id, 0m, [], false, 0m, null));
            }

            // 1. Query open arrears before targetDate (Pending or Underpaid, oldest first)
            var openArrears = await _dbContext.DailyRemittances
                .Include(dr => dr.Allocations)
                .Include(dr => dr.Adjustments)
                .Include(dr => dr.Vehicle)
                .Where(dr => dr.VehicleId == payment.VehicleId
                          && dr.RemittanceDate < tDate
                          && (dr.Status == DailyRemittanceStatus.Pending || dr.Status == DailyRemittanceStatus.Underpaid))
                .OrderBy(dr => dr.RemittanceDate)
                .ThenBy(dr => dr.Id)
                .ToListAsync();

            var targetRemittance = await _dbContext.DailyRemittances
                .Include(dr => dr.Allocations)
                .Include(dr => dr.Adjustments)
                .Include(dr => dr.Vehicle)
                .FirstOrDefaultAsync(dr => dr.VehicleId == payment.VehicleId && dr.RemittanceDate == tDate);

            var obligations = new List<DailyRemittance>(openArrears);
            if (targetRemittance != null
                && targetRemittance.Status != DailyRemittanceStatus.Exempted
                && targetRemittance.Status != DailyRemittanceStatus.PendingHolidayDecision
                && !targetRemittance.IsHolidayDecisionPending
                && targetRemittance.GetEffectiveTarget() > 0m)
            {
                obligations.Add(targetRemittance);
            }

            var settledItems = new List<SettledArrearItemDto>();
            decimal remainingFunds = amountToSpend;
            decimal totalAllocated = 0m;

            foreach (var rem in obligations)
            {
                if (remainingFunds <= 0m) break;
                var (_, _, stepAlloc, leftover) = await AllocateObligationsChronologicallyAsync(
                    payment,
                    [rem],
                    remainingFunds,
                    payDate,
                    businessTodayEat,
                    rem.RemittanceDate.Date < tDate
                        ? $"Arrears-first settlement from {payDate:yyyy-MM-dd}"
                        : $"Allocated to {tDate:yyyy-MM-dd}");
                if (stepAlloc > 0m)
                {
                    settledItems.Add(new SettledArrearItemDto(
                        rem.Id,
                        rem.RemittanceDate.Date,
                        stepAlloc,
                        rem.RemittanceDate.Date == tDate));
                    totalAllocated += stepAlloc;
                }
                remainingFunds = leftover;
            }

            // Ensure payment receipt (Dr Cash/Bank/M-Pesa -> Cr 2110) is posted even if 0 was allocated (e.g. targetDate was a Public Holiday and no arrears)
            if (totalAllocated == 0m && remainingFunds > 0m)
            {
                var acctDate = BusinessTime.ToBusinessDateEat(payment.PaymentDate);
                var cashAcct = AccountingCodes.ResolveCashOrBankAccount(payment.BankTransaction?.BankName ?? "Cash");
                var rcptRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                    AccountingDate: acctDate,
                    Description: $"Vehicle payment receipt #{payment.Id}",
                    SourceType: AccountingSourceType.PaymentReceipt,
                    SourceRecordId: payment.Id.ToString(),
                    Lines:
                    [
                        new(cashAcct, payment.Amount, 0m, $"Payment receipt ({payment.BankTransaction?.BankName ?? "Cash"})", payment.VehicleId, payment.DriverId),
                        new(AccountingCodes.UnallocatedPaymentClearing, 0m, payment.Amount, $"Unallocated payment clearing #{payment.Id}", payment.VehicleId, payment.DriverId)
                    ],
                    IdempotencyKey: $"PAY_RCPT:{payment.Id}"), actor);
                if (!rcptRes.IsSuccess)
                    throw new InvalidOperationException(rcptRes.ErrorMessage ?? "Failed to post payment receipt journal.");
            }

            DateTime? nextOpDate = null;
            bool hasSurplus = remainingFunds > 0m;
            if (hasSurplus && !holdSurplusForConfirmation)
            {
                var prepResult = await _prepaymentService.CreatePrepaymentFromPaymentAsync(
                    new CreatePrepaymentRequestDto(
                        PaymentId: payment.Id,
                        Amount: remainingFunds,
                        Notes: $"Excess payment from {payDate:yyyy-MM-dd} held as vehicle prepayment liability (Account 2120)",
                        IdempotencyKey: $"AUTO_PREP:{payment.Id}"),
                    actor: actor);

                if (!prepResult.IsSuccess)
                    throw new InvalidOperationException(prepResult.ErrorMessage);
                remainingFunds = 0m;
                hasSurplus = false;
            }
            else if (hasSurplus)
            {
                var holidays = await _dbContext.PublicHolidays.AsNoTracking().ToListAsync();
                var candidate = tDate.AddDays(1);
                for (int i = 0; i < 14; i++)
                {
                    var dOnly = DateOnly.FromDateTime(candidate);
                    bool isHol = holidays.Any(h => h.Date == dOnly || (h.IsRecurringAnnual && h.Date.Month == dOnly.Month && h.Date.Day == dOnly.Day));
                    if (!isHol) break;
                    candidate = candidate.AddDays(1);
                }
                nextOpDate = candidate;
            }

            if (transaction != null)
                await transaction.CommitAsync();

            return Result<ArrearsFirstAllocationResultDto>.Success(new ArrearsFirstAllocationResultDto(
                PaymentId: payment.Id,
                TotalAllocated: totalAllocated,
                SettledItems: settledItems,
                HasSurplus: hasSurplus,
                SurplusAmount: remainingFunds,
                NextOperatingDate: nextOpDate));
        }
        catch (Exception ex)
        {
            if (transaction != null)
                await transaction.RollbackAsync();
            return Result<ArrearsFirstAllocationResultDto>.Failure($"Arrears-first allocation failed: {ex.Message}");
        }
    }

    private async Task<(int LastAllocationId, DailyRemittance? LastRemittance, decimal TotalAllocated, decimal RemainingFunds)> AllocateObligationsChronologicallyAsync(
        Payment payment,
        List<DailyRemittance> orderedObligations,
        decimal remainingFunds,
        DateTime payDate,
        DateTime businessTodayEat,
        string? notesOverride)
    {
        int lastAllocationId = 0;
        DailyRemittance? lastRemittance = null;
        decimal totalAllocated = 0m;

        foreach (var rem in orderedObligations)
        {
            if (remainingFunds <= 0m) break;
            if (rem.Status == DailyRemittanceStatus.Exempted || rem.Status == DailyRemittanceStatus.PendingHolidayDecision || rem.IsHolidayDecisionPending) continue;

            decimal deficit = rem.GetAuthoritativeBalance();
            if (deficit <= 0m) continue;

            decimal allocAmt = Math.Min(remainingFunds, deficit);
            bool isEligibleForRevenue = rem.RemittanceDate.Date <= businessTodayEat;
            var nowUtc = DateTime.UtcNow;

            var alloc = new PaymentAllocation
            {
                PaymentId = payment.Id,
                DailyRemittanceId = rem.Id,
                AllocatedAmount = allocAmt,
                Status = PaymentAllocationStatus.Active,
                AllocationDate = nowUtc,
                IsRevenueRecognized = isEligibleForRevenue,
                RecognizedAtUtc = isEligibleForRevenue ? nowUtc : null,
                Notes = notesOverride ?? (rem.RemittanceDate.Date < payDate
                    ? $"FIFO arrears settlement from payment {payDate:yyyy-MM-dd}"
                    : $"Auto-allocated on {payDate:yyyy-MM-dd}")
            };

            _dbContext.PaymentAllocations.Add(alloc);
            await _dbContext.SaveChangesAsync();

            await PostPaymentReceiptAndAllocationGlAsync(payment, alloc);

            lastAllocationId = alloc.Id;
            lastRemittance = rem;
            remainingFunds -= allocAmt;
            totalAllocated += allocAmt;

            var authTotal = await _dbContext.PaymentAllocations
                .Where(a => a.DailyRemittanceId == rem.Id && a.Status == PaymentAllocationStatus.Active)
                .SumAsync(a => a.AllocatedAmount);
            rem.CachedAllocatedAmount = authTotal;
            rem.RecalculateStatus();
            await _dbContext.SaveChangesAsync();
        }

        return (lastAllocationId, lastRemittance, totalAllocated, remainingFunds);
    }

    private async Task AcquireVehicleRowLockIfMySqlAsync(int vehicleId)
    {
        if (_dbContext.Database.IsRelational()
            && (_dbContext.Database.ProviderName?.Contains("MySql", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            await _dbContext.Vehicles
                .FromSqlInterpolated($"SELECT * FROM vehicles WHERE Id = {vehicleId} FOR UPDATE")
                .AsNoTracking()
                .Select(v => v.Id)
                .FirstOrDefaultAsync();
        }
    }

    private Task<decimal> GetPrepaymentAllocatedAmountAsync(int paymentId)
    {
        return _dbContext.VehiclePrepayments
            .Where(vp => vp.SourcePaymentId == paymentId)
            .SumAsync(vp => vp.OriginalAmount - vp.ReversedAmount);
    }

    private async Task PostPaymentReceiptAndAllocationGlAsync(Payment payment, PaymentAllocation allocation)
    {
        if (payment.BankTransactionId.HasValue && payment.BankTransaction == null)
        {
            await _dbContext.Entry(payment).Reference(p => p.BankTransaction).LoadAsync();
        }

        var acctDate = BusinessTime.ToBusinessDateEat(payment.PaymentDate);
        var cashAcct = AccountingCodes.ResolveCashOrBankAccount(payment.BankTransaction?.BankName ?? "Cash");

        var rcptRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
            AccountingDate: acctDate,
            Description: $"Vehicle payment receipt #{payment.Id}",
            SourceType: AccountingSourceType.PaymentReceipt,
            SourceRecordId: payment.Id.ToString(),
            Lines:
            [
                new(cashAcct, payment.Amount, 0m, $"Payment receipt ({payment.BankTransaction?.BankName ?? "Cash"})", payment.VehicleId, payment.DriverId),
                new(AccountingCodes.UnallocatedPaymentClearing, 0m, payment.Amount, $"Unallocated payment clearing #{payment.Id}", payment.VehicleId, payment.DriverId)
            ],
            IdempotencyKey: $"PAY_RCPT:{payment.Id}"), "System");

        if (!rcptRes.IsSuccess)
            throw new InvalidOperationException(rcptRes.ErrorMessage);

        if (allocation.IsRevenueRecognized)
        {
            var allocRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                AccountingDate: acctDate,
                Description: $"Remittance revenue recognized (Allocation #{allocation.Id})",
                SourceType: AccountingSourceType.PaymentAllocation,
                SourceRecordId: allocation.Id.ToString(),
                Lines:
                [
                    new(AccountingCodes.UnallocatedPaymentClearing, allocation.AllocatedAmount, 0m, $"Clear payment #{payment.Id}", payment.VehicleId, payment.DriverId),
                    new(AccountingCodes.OperatingRemittanceRevenue, 0m, allocation.AllocatedAmount, $"Operating remittance revenue", payment.VehicleId, payment.DriverId)
                ],
                IdempotencyKey: $"ALLOC_REV:{allocation.Id}"), "System");

            if (!allocRes.IsSuccess)
                throw new InvalidOperationException(allocRes.ErrorMessage);
        }
    }

    private async Task<bool> IsDateInClosedPeriodAsync(DateTime date)
    {
        var dt = date.Date;
        return await _dbContext.AccountingPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed && dt >= p.StartDate.Date && dt <= p.EndDate.Date);
    }

    private async Task<DailyRemittance> EnsureRemittanceForVehicleDateAsync(int vehicleId, DateTime date)
    {
        var targetDate = date.Date;
        var existing = await _dbContext.DailyRemittances
            .Include(dr => dr.Allocations)
            .Include(dr => dr.Adjustments)
            .Include(dr => dr.Vehicle)
            .FirstOrDefaultAsync(dr => dr.VehicleId == vehicleId && dr.RemittanceDate == targetDate);

        if (existing != null) return existing;

        var vehicle = await _dbContext.Vehicles.Include(v => v.Route).FirstOrDefaultAsync(v => v.Id == vehicleId);
        var activeAssignments = await _dbContext.DriverVehicleAssignments
            .Include(a => a.Driver)
            .Where(a => a.VehicleId == vehicleId
                     && a.StartDate <= targetDate
                     && (a.EndDate == null || a.EndDate >= targetDate)
                     && a.Status == AssignmentStatus.Active)
            .OrderBy(a => a.IsCoDriver)
            .ThenBy(a => a.StartDate)
            .ToListAsync();
        var primaryAssignment = activeAssignments.FirstOrDefault();

        bool isNonRevenue = vehicle != null && string.Equals(vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase);
        decimal baseTarget = (vehicle == null || isNonRevenue) ? 0m : Math.Max(0m, vehicle.ExpectedDailyRemittance);

        bool isExempt = vehicle != null && (
            vehicle.Status == VehicleStatus.Inactive ||
            vehicle.Status == VehicleStatus.UnderMaintenance ||
            vehicle.Status == VehicleStatus.Suspended ||
            vehicle.Status == VehicleStatus.Decommissioned ||
            vehicle.Status == VehicleStatus.Sold);
        var dayStatus = targetDate >= BusinessTime.GetCurrentBusinessDateEat() ? DailyRemittanceDayStatus.Open : DailyRemittanceDayStatus.Closed;
        var initialStatus = (isExempt || isNonRevenue)
            ? DailyRemittanceStatus.Exempted
            : (baseTarget == 0m ? DailyRemittanceStatus.FullyPaid : (dayStatus == DailyRemittanceDayStatus.Open ? DailyRemittanceStatus.Pending : DailyRemittanceStatus.Underpaid));

        var newRemittance = new DailyRemittance
        {
            VehicleId = vehicleId,
            DriverId = primaryAssignment?.DriverId,
            RemittanceDate = targetDate,
            OriginalTarget = isExempt ? 0m : baseTarget,
            ExpectedAmount = isExempt ? 0m : baseTarget,
            DayStatus = dayStatus,
            Status = initialStatus,
            CachedAllocatedAmount = 0m
        };

        foreach (var a in activeAssignments)
        {
            bool isRoutineDayOff = a.Driver?.RoutineDayOff.HasValue == true && a.Driver.RoutineDayOff.Value == targetDate.DayOfWeek;
            newRemittance.DriverShifts.Add(new DailyRemittanceDriverShift
            {
                DriverId = a.DriverId,
                ShiftType = isRoutineDayOff ? ShiftType.DayOff : a.ShiftType,
                ScheduleStatus = isRoutineDayOff ? ScheduleStatus.DayOff : ScheduleStatus.Scheduled,
                IsDayOff = isRoutineDayOff,
                DayOffType = isRoutineDayOff ? "Routine" : null,
                IsReplacementDriver = a.IsCoDriver,
                IndicativeTarget = 0m
            });
        }

        DailyRemittanceService.DistributeTargetAcrossWorkingShifts(
            newRemittance.DriverShifts,
            isExempt ? 0m : baseTarget);

        _dbContext.DailyRemittances.Add(newRemittance);
        await _dbContext.SaveChangesAsync();

        return newRemittance;
    }
}
