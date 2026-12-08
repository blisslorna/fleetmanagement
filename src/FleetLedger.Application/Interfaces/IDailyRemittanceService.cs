using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;

namespace FleetLedger.Application.Interfaces;

public interface IDailyRemittanceService
{
    Task<IReadOnlyList<RemittanceItemDto>> GetOrCreateDailyRemittancesForDateAsync(DateTime date);
    Task<IReadOnlyList<RemittanceItemDto>> GetOrCreateDailyRemittancesForDateAsync(DateTime date, bool respectVehicleInceptionDate);
    Task<FleetDailySummaryDto> GetFleetDailySummaryAsync(DateTime date);
    Task<FleetDailySummaryDto> GetFleetDailySummaryAsync(DateTime date, bool respectVehicleInceptionDate);
    Task<Result<RemittanceDetailDto>> GetRemittanceDetailAsync(int remittanceId);
    Task<IReadOnlyList<RemittanceItemDto>> GetVehicleRemittanceHistoryAsync(int vehicleId, DateTime startDate, DateTime endDate);
    Task<Result<RemittanceItemDto>> AdjustDailyTargetAsync(UpdateRemittanceTargetDto dto);
    Task<Result<RemittanceDetailDto>> ConfigureDailyShiftsAsync(ConfigureDailyShiftsDto dto);
    Task<Result> SetRemittanceExemptStatusAsync(ExemptRemittanceDto dto);
    Task<Result> CloseOperatingDayAsync(DateTime date);
    Task<Result> ReopenOperatingDayAsync(DateTime date);
    Task<Result<int>> RebuildAllocationsCacheAsync();
    Task<VehicleFinancialPositionDto> GetVehicleFinancialPositionAsync(int vehicleId, DateTime startDate, DateTime endDate);
    Task<FleetFinancialPositionDto> GetFleetFinancialPositionAsync(DateTime startDate, DateTime endDate);
    Task<Result<PendingHolidayDecisionSummaryDto>> ApplyHolidayDecisionAsync(int holidayId, DateOnly date, HolidayDecisionRequestDto request, string userId);
    Task<Result<PendingHolidayShiftItemDto>> UpdateHolidayShiftOutcomeAsync(int shiftId, UpdateHolidayShiftOutcomeDto dto, string userId);
    Task<IReadOnlyList<PendingHolidayDecisionSummaryDto>> GetPendingHolidayDecisionsAsync(bool includeDecided = false, bool withinLeadWindowOnly = false);
    Task<PendingHolidayDecisionSummaryDto?> GetHolidayDecisionDetailAsync(int holidayId, DateOnly date);
    Task<Result<RemittanceItemDto>> RecordVoluntaryHolidayCollectionAsync(int remittanceId, decimal amount, string? notes, string recordedBy);
}
