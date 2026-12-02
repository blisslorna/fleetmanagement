using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;

namespace FleetLedger.Application.Interfaces;

public interface IPaymentAllocationService
{
    Task<Result<PaymentAllocationResultDto>> AllocatePaymentAsync(int paymentId, int dailyRemittanceId, decimal amount, string? notes = null);
    Task<Result<PaymentAllocationResultDto>> AutoAllocatePaymentAsync(int paymentId);
    Task<AutoAllocateBatchResultDto> AutoAllocateAllUnallocatedPaymentsAsync();
    Task<IReadOnlyList<UnallocatedPaymentItemDto>> GetUnallocatedPaymentsForVehicleAsync(int vehicleId);
    Task<Result> DeallocateAsync(int allocationId);
    Task<Result<PaymentAllocationResultDto>> ReallocatePaymentDateAsync(int allocationId, DateTime targetDate, string? notes = null);
    Task<Result> ReversePaymentAllocationsAsync(int paymentId, string reason, string reversedBy = "Owner");
    Task<Result<DailyRemittanceSummaryDto>> RecomputeRemittanceAuthoritativeAsync(int dailyRemittanceId);
    Task<decimal> GetRemainingPaymentAmountAsync(int paymentId);
    Task<IReadOnlyList<DailyRemittanceSummaryDto>> GetRemittancesForVehicleRangeAsync(int vehicleId, DateTime startDate, DateTime endDate);
    Task<Result<AllocationPreviewResultDto>> PreviewAllocationAsync(AllocationPreviewRequestDto request);
    Task<Result<PaymentAllocationResultDto>> AllocateSpecificDateAsync(SpecificDateAllocationRequestDto request);
    Task<Result<PaymentAllocationResultDto>> AllocateFifoAsync(FifoAllocationRequestDto request);

    Task<Result<ArrearsFirstAllocationResultDto>> AllocateArrearsFirstAsync(
        int paymentId,
        DateTime? targetDate = null,
        decimal? maxAmount = null,
        bool holdSurplusForConfirmation = true,
        string actor = "Owner");
}
