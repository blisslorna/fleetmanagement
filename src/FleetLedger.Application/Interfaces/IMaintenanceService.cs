using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.Interfaces;

public interface IMaintenanceService
{
    Task<MaintenanceRecordDto> CreateMaintenanceAsync(CreateMaintenanceDto dto);
    Task<MaintenanceRecordDto> UpdateMaintenanceAsync(UpdateMaintenanceDto dto);
    Task<bool> TransitionStatusAsync(int maintenanceId, MaintenanceStatus newStatus, string? reason = null);
    Task<bool> CancelMaintenanceAsync(int maintenanceId, string reason);
    Task<MaintenanceRecordDto?> GetMaintenanceByIdAsync(int id);
    Task<IReadOnlyList<MaintenanceRecordDto>> GetMaintenanceRecordsAsync(MaintenanceFilterDto filter);
    Task<IReadOnlyList<MaintenanceAlertDto>> GetOverdueMaintenanceAlertsAsync();
}
