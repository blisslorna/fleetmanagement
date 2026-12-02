using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;

namespace FleetLedger.Application.Interfaces;

public interface IReportService
{
    Task<VehicleProfitLossDto> GetVehicleProfitLossAsync(int vehicleId, DateTime startDate, DateTime endDate);
    Task<FleetProfitLossSummaryDto> GetFleetProfitLossSummaryAsync(DateTime startDate, DateTime endDate);
    Task<IReadOnlyList<DriverComplianceScorecardDto>> GetDriverComplianceScorecardsAsync(DateTime startDate, DateTime endDate, int? driverId = null);
    Task<ExportResultDto> ExportReportAsync(ExportRequestDto request);
}
