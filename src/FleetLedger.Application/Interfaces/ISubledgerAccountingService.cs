using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;

namespace FleetLedger.Application.Interfaces;

public interface ISubledgerAccountingService
{
    Task<Result<DriverSavingsDto>> RecordSavingsContributionAsync(DriverSavingsRequestDto request, string actor = "Owner");
    Task<Result<DriverSavingsDto>> RecordSavingsWithdrawalAsync(DriverSavingsRequestDto request, string actor = "Owner");
    Task<IReadOnlyList<DriverSavingsDto>> GetDriverSavingsAsync(int? driverId = null);

    Task<Result<DriverLoanDto>> DisburseDriverLoanAsync(DisburseDriverLoanRequestDto request, string actor = "Owner");
    Task<Result<DriverLoanDto>> RecordDriverLoanRepaymentAsync(DriverLoanRepaymentRequestDto request, string actor = "Owner");
    Task<IReadOnlyList<DriverLoanDto>> GetDriverLoansAsync(int? driverId = null);
    Task<IReadOnlyList<LiquidAccountBalanceDto>> GetLiquidAccountBalancesAsync(DateTime? asOfDate = null);

    Task<Result<BusinessLoanDto>> RecordBusinessLoanProceedsAsync(CreateBusinessLoanRequestDto request, string actor = "Owner");
    Task<Result<BusinessLoanDto>> RecordBusinessLoanRepaymentAsync(BusinessLoanRepaymentRequestDto request, string actor = "Owner");
    Task<IReadOnlyList<BusinessLoanDto>> GetBusinessLoansAsync();

    Task<Result<FixedAssetDto>> AcquireFixedAssetAsync(AcquireFixedAssetRequestDto request, string actor = "Owner");
    Task<Result<FixedAssetDto>> RecordDepreciationAsync(RecordDepreciationRequestDto request, string actor = "Owner");
    Task<Result<FixedAssetDto>> DisposeFixedAssetAsync(DisposeFixedAssetRequestDto request, string actor = "Owner");
    Task<IReadOnlyList<FixedAssetDto>> GetFixedAssetsAsync();

    Task<Result<OwnerEquityMovementDto>> RecordOwnerEquityMovementAsync(OwnerEquityMovementRequestDto request, string actor = "Owner");
    Task<Result<RunDepreciationResultDto>> RunMonthlyDepreciationAsync(string periodMonth, string actor = "Owner");
    Task<IReadOnlyList<VehicleRoiItemDto>> GetVehicleRoiScorecardAsync();
}
