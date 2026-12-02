using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;

namespace FleetLedger.Application.Interfaces;

public interface IDriverAssignmentService
{
    Task<Result<DriverVehicleAssignmentDto>> CreateAssignmentAsync(CreateAssignmentDto dto);
    Task<Result> EndAssignmentAsync(int assignmentId, DateTime endDate, string? notes = null);
    Task<DriverVehicleAssignment?> GetAssignmentAtDateAsync(int driverId, DateTime date);
    Task<Vehicle?> GetAssignedVehicleAtDateAsync(int driverId, DateTime date);
    Task<bool> HasDriverOverlapAsync(int driverId, DateTime startDate, DateTime? endDate, int? excludeAssignmentId = null);
    Task<bool> HasVehicleActiveOverlapAsync(int vehicleId, DateTime startDate, DateTime? endDate, int? excludeAssignmentId = null);
    Task<IReadOnlyList<DriverVehicleAssignmentDto>> GetAllAssignmentsAsync(int? vehicleId = null, int? driverId = null, bool? activeOnly = null);
    Task<AssignmentResolutionDto> ResolveAssignmentOnDateAsync(int driverId, DateTime date);
    Task<IReadOnlyList<DriverVehicleAssignmentDto>> GetAssignmentHistoryForDriverAsync(int driverId);
    Task<IReadOnlyList<DriverVehicleAssignmentDto>> GetAssignmentHistoryForVehicleAsync(int vehicleId);
    Task<Result<DriverVehicleAssignmentDto>> UpdateAssignmentAsync(UpdateAssignmentDto dto);
    Task<Result> CancelAssignmentAsync(int assignmentId, string reason, string? cancelledBy = null);
}
