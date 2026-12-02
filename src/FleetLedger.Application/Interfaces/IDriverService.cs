using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Enums;

namespace FleetLedger.Application.Interfaces;

public interface IDriverService
{
    Task<IReadOnlyList<DriverListDto>> GetDriversAsync(string? searchTerm = null, DriverStatus? status = null);
    Task<DriverDetailDto?> GetDriverDetailAsync(int driverId);
    Task<DriverComprehensiveDetailDto?> GetDriverComprehensiveDetailAsync(int driverId);
    Task<DriverStatementDto?> GetDriverStatementAsync(int driverId, DateTime fromDate, DateTime toDate);
    Task<Result<DriverDetailDto>> CreateDriverAsync(CreateDriverDto dto);
    Task<Result<DriverDetailDto>> UpdateDriverAsync(UpdateDriverDto dto);
    Task<Result<DriverAliasDto>> AddAliasAsync(int driverId, string recognizedName, bool isPrimary = false);
    Task<Result<DriverAliasDto>> UpdateAliasAsync(int aliasId, int driverId, string recognizedName, bool isPrimary = false);
    Task<Result> RemoveAliasAsync(int aliasId);
    Task<Result> SetPrimaryAliasAsync(int aliasId);
    Task<IReadOnlyList<DriverAliasDto>> GetAliasesForDriverAsync(int driverId);
    Task<Result> ChangeDriverStatusAsync(int driverId, DriverStatus newStatus);
    Task<Result> ChangeDriverStatusAsync(ChangeDriverStatusDto dto);
    Task<Result> DeleteDriverAsync(int driverId);

    Task<IReadOnlyList<DriverRouteAssignmentDto>> GetDriverRoutesAsync(int driverId);
    Task<Result<DriverRouteAssignmentDto>> AssignDriverRouteAsync(int driverId, AssignDriverRouteDto dto, string actor = "Owner");

    Task<IReadOnlyList<DriverIncidentDto>> GetDriverIncidentsAsync(int driverId);
    Task<Result<DriverIncidentDto>> CreateDriverIncidentAsync(int driverId, CreateDriverIncidentDto dto);
    Task<Result<DriverIncidentDto>> ResolveDriverIncidentAsync(int driverId, int incidentId, ResolveDriverIncidentDto dto);

    Task<DriverPerformanceDto?> GetDriverPerformanceAsync(int driverId, DateTime? fromDate = null, DateTime? toDate = null);
}
