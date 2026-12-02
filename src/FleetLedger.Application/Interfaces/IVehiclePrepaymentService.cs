using System;
using System.Threading.Tasks;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.Interfaces;

public interface IVehiclePrepaymentService
{
    Task<Result<VehiclePrepaymentDto>> CreatePrepaymentFromPaymentAsync(
        CreatePrepaymentRequestDto request,
        string actor = "System");

    Task<Result<PaymentAllocationResultDto>> AllocatePrepaymentToRemittanceAsync(
        AllocatePrepaymentRequestDto request,
        string actor = "System",
        DateTime? currentBusinessDateEat = null);

    Task<Result<MaturePrepaymentsResultDto>> MatureEligiblePrepaymentsAsync(
        DateTime? asOfBusinessDateEat = null,
        int? vehicleId = null,
        string actor = "System");

    Task<Result<MaturePrepaymentsResultDto>> AutoApplyAvailablePrepaymentsAsync(
        DateTime? asOfBusinessDateEat = null,
        int? vehicleId = null,
        string actor = "System");

    Task<Result> HandleRemittanceExemptionAsync(
        int dailyRemittanceId,
        string reason,
        string actor = "Owner");

    Task<Result<VehiclePrepaymentDto>> RefundPrepaymentAsync(
        RefundPrepaymentRequestDto request,
        string actor = "Owner");

    Task<Result> ReversePrepaymentFromPaymentReversalAsync(
        int paymentId,
        decimal paymentReversalAmount,
        int reversalRecordId,
        string reason,
        string actor = "Owner");

    Task<Result> HandleAllocationReversalAsync(
        int paymentAllocationId,
        int reversalRecordId,
        string reason,
        string actor = "Owner");

    Task<PrepaymentLedgerResponseDto> GetPrepaymentLedgerAsync(
        int? vehicleId = null,
        DateTime? fromDate = null,
        DateTime? toDate = null,
        PrepaymentStatus? status = null);
}
