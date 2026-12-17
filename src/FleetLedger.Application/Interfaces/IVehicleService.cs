using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.Interfaces;

public interface IVehicleService
{
    Task<IReadOnlyList<VehicleListDto>> GetVehiclesAsync(string? searchTerm = null, VehicleStatus? status = null, int? routeId = null);
    Task<VehicleDetailDto?> GetVehicleDetailAsync(int vehicleId);
    Task<VehicleComprehensiveDetailDto?> GetVehicleComprehensiveDetailAsync(int vehicleId);
    Task<DailyVehicleFinancialSummaryDto> GetDailyFinancialSummaryAsync(int vehicleId, DateTime date);
    Task<Result<VehicleDetailDto>> CreateVehicleAsync(CreateVehicleDto dto);
    Task<Result<VehicleDetailDto>> UpdateVehicleAsync(UpdateVehicleDto dto);
    Task<Result> ChangeVehicleStatusAsync(VehicleStatusChangeDto dto);
    Task<Result<VehicleDisposalImpactDto>> GetVehicleDisposalImpactAsync(int vehicleId, DateOnly? saleDate = null);
    Task<Result<DisposeVehicleResultDto>> DisposeVehicleAsync(int vehicleId, DisposeVehicleRequestDto dto, string actorUserId, string actorUserName);
    Task<Result<ReverseVehicleDisposalResultDto>> ReverseVehicleDisposalAsync(int vehicleId, ReverseVehicleDisposalRequestDto dto, string actorUserId, string actorUserName);
    Task<Result<ReverseVehicleDowntimeResultDto>> ReverseVehicleDowntimeAsync(int downtimeId, ReverseVehicleDowntimeRequestDto dto, string actorUserName);
    Task<Result> SoftDeleteVehicleAsync(int vehicleId);
    Task<Result> DeleteVehicleAsync(int vehicleId);
}
