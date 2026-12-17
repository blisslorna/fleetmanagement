using System;
using System.Collections.Generic;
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

public class DriverAssignmentService(FleetLedgerDbContext dbContext, IAuditService auditService) : IDriverAssignmentService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAuditService _auditService = auditService;

    public async Task<Result<DriverVehicleAssignmentDto>> CreateAssignmentAsync(CreateAssignmentDto dto)
    {
        if (dto.StartDate.Date == DateTime.MinValue)
            return Result<DriverVehicleAssignmentDto>.Failure("Start date is required.");

        if (dto.EndDate.HasValue && dto.EndDate.Value.Date < dto.StartDate.Date)
            return Result<DriverVehicleAssignmentDto>.Failure("End date cannot be prior to start date.");

        var isRelational = _dbContext.Database.IsRelational();
        using var transaction = isRelational ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            var driver = await _dbContext.Drivers.FindAsync(dto.DriverId);
            if (driver == null)
                return Result<DriverVehicleAssignmentDto>.Failure($"Driver with ID {dto.DriverId} does not exist.");

            if (driver.Status != DriverStatus.Active)
            {
                return Result<DriverVehicleAssignmentDto>.Failure(
                    $"Cannot assign driver '{driver.FullName}' because driver status is {driver.Status}. Only Active drivers can be assigned.");
            }

            var vehicle = await _dbContext.Vehicles.FindAsync(dto.VehicleId);
            if (vehicle == null)
                return Result<DriverVehicleAssignmentDto>.Failure($"Vehicle with ID {dto.VehicleId} does not exist.");

            if (vehicle.Status == VehicleStatus.Sold)
            {
                return Result<DriverVehicleAssignmentDto>.Failure(
                    $"Cannot assign driver to vehicle '{vehicle.RegistrationNumber}' because the vehicle is marked as Sold.");
            }

            if (vehicle.Status == VehicleStatus.Decommissioned)
            {
                return Result<DriverVehicleAssignmentDto>.Failure(
                    $"Cannot assign driver to vehicle '{vehicle.RegistrationNumber}' because the vehicle is Decommissioned. Please reactivate the vehicle first.");
            }

            if (vehicle.Status is VehicleStatus.Inactive or VehicleStatus.UnderMaintenance or VehicleStatus.Suspended)
            {
                return Result<DriverVehicleAssignmentDto>.Failure(
                    $"Cannot assign driver to vehicle '{vehicle.RegistrationNumber}' because the vehicle status is '{vehicle.Status}'. Reactivate the vehicle before assigning.");
            }

            var (enforcementMode, complianceWarnings) = await EvaluateComplianceAndServiceGuardrailsAsync(
                vehicle, driver, dto.StartDate, dto.EndDate, dto.ShiftType);

            if (string.Equals(enforcementMode, "Block", StringComparison.OrdinalIgnoreCase) && complianceWarnings.Count > 0)
            {
                return Result<DriverVehicleAssignmentDto>.Failure(
                    $"Assignment blocked by compliance policy: {string.Join(" | ", complianceWarnings)}");
            }

            // 1. Enforce Driver Invariant: Driver cannot be assigned to another vehicle simultaneously
            if (await HasDriverOverlapAsync(dto.DriverId, dto.StartDate, dto.EndDate))
            {
                return Result<DriverVehicleAssignmentDto>.Failure(
                    $"Driver '{driver.FullName}' already has an active or overlapping vehicle assignment during this date range.");
            }

            // 2. Check that this same driver isn't already assigned to this vehicle during this date range
            var existingForSameDriver = await _dbContext.DriverVehicleAssignments
                .Where(a => a.VehicleId == dto.VehicleId && a.DriverId == dto.DriverId && a.Status == AssignmentStatus.Active)
                .ToListAsync();
            if (existingForSameDriver.Any(a => a.OverlapsWith(dto.StartDate.Date, dto.EndDate?.Date)))
            {
                return Result<DriverVehicleAssignmentDto>.Failure(
                    $"Driver '{driver.FullName}' is already actively assigned to this vehicle during this date range.");
            }

            // 3. Handle primary full-time handover or check
            var activeAssignment = await _dbContext.DriverVehicleAssignments
                .Include(a => a.Driver)
                .FirstOrDefaultAsync(a => a.VehicleId == dto.VehicleId
                                       && a.Status == AssignmentStatus.Active
                                       && (!a.EndDate.HasValue || a.EndDate.Value.Date >= dto.StartDate.Date)
                                       && !a.IsCoDriver
                                       && a.ShiftType == ShiftType.FullDay);

            if (activeAssignment != null && (!dto.IsCoDriver && dto.ShiftType == ShiftType.FullDay))
            {
                if (dto.StartDate.Date <= activeAssignment.StartDate.Date)
                {
                    return Result<DriverVehicleAssignmentDto>.Failure(
                        $"New assignment start date ({dto.StartDate:yyyy-MM-dd}) must be after the existing assignment start date ({activeAssignment.StartDate:yyyy-MM-dd}). Please edit or end the existing assignment first.");
                }

                var previousEnd = dto.StartDate.Date.AddDays(-1);
                activeAssignment.EndDate = previousEnd;
                activeAssignment.Status = AssignmentStatus.Ended;
                activeAssignment.UpdatedAt = DateTime.UtcNow;
                activeAssignment.UpdatedBy = dto.CreatedBy ?? "Fleet Owner";
                activeAssignment.Notes = string.IsNullOrWhiteSpace(activeAssignment.Notes)
                    ? $"Ended automatically due to handover to {driver.FullName}."
                    : $"{activeAssignment.Notes}; Ended automatically due to handover to {driver.FullName}.";

                await _auditService.LogAsync(
                    action: "DriverAssignmentHandoverClosed",
                    entity: "DriverVehicleAssignment",
                    entityId: activeAssignment.Id.ToString(),
                    oldValue: $"Driver: {activeAssignment.Driver.FullName} (Active)",
                    newValue: $"Ended on {previousEnd:yyyy-MM-dd} (Status: Ended)",
                    description: $"Concluded assignment for {activeAssignment.Driver.FullName} on {vehicle.RegistrationNumber} due to incoming handover to {driver.FullName} on {dto.StartDate:yyyy-MM-dd}.");
            }

            bool isNonRevenue = string.Equals(vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase);
            var assignment = new DriverVehicleAssignment
            {
                DriverId = dto.DriverId,
                VehicleId = dto.VehicleId,
                StartDate = dto.StartDate.Date,
                EndDate = dto.EndDate?.Date,
                DailyTarget = isNonRevenue ? 0m : Math.Max(0m, vehicle.ExpectedDailyRemittance),
                Notes = dto.Notes,
                Status = AssignmentStatus.Active,
                CreatedBy = dto.CreatedBy ?? "Fleet Owner",
                IsCoDriver = dto.IsCoDriver,
                ShiftType = dto.ShiftType
            };

            _dbContext.DriverVehicleAssignments.Add(assignment);

            // Sync driver's active route from the assigned vehicle (routes are owned on the Vehicle side)
            driver.PrimaryRouteId = vehicle.RouteId;
            var priorRoutes = await _dbContext.DriverRouteAssignments
                .Where(r => r.DriverId == driver.Id && r.IsActive)
                .ToListAsync();
            foreach (var pr in priorRoutes)
            {
                pr.IsActive = false;
                pr.EndDate = dto.StartDate.Date;
            }
            if (vehicle.RouteId.HasValue)
            {
                _dbContext.DriverRouteAssignments.Add(new DriverRouteAssignment
                {
                    DriverId = driver.Id,
                    RouteId = vehicle.RouteId.Value,
                    VehicleId = vehicle.Id,
                    StartDate = dto.StartDate.Date,
                    IsActive = true,
                    Notes = $"Synced automatically from vehicle {vehicle.RegistrationNumber}."
                });
            }

            await _dbContext.SaveChangesAsync();

            await _auditService.LogAsync(
                action: "DriverAssigned",
                entity: "DriverVehicleAssignment",
                entityId: assignment.Id.ToString(),
                oldValue: null,
                newValue: $"Driver: {driver.FullName} ({driver.Id}) -> Vehicle: {vehicle.RegistrationNumber} ({vehicle.Id}), Shift: {assignment.ShiftType}",
                description: $"Assigned {driver.FullName} to {vehicle.RegistrationNumber} from {dto.StartDate:yyyy-MM-dd} (Target: {assignment.DailyTarget:N2}, Shift: {assignment.ShiftType})");

            if (complianceWarnings.Count > 0)
            {
                await _auditService.LogAsync(
                    action: "AssignmentComplianceWarning",
                    entity: "DriverVehicleAssignment",
                    entityId: assignment.Id.ToString(),
                    oldValue: null,
                    newValue: string.Join(" | ", complianceWarnings),
                    description: $"Compliance/service warnings raised during assignment of {driver.FullName} to {vehicle.RegistrationNumber} (Mode: {enforcementMode}).");
            }

            if (transaction != null)
            {
                await transaction.CommitAsync();
            }

            return Result<DriverVehicleAssignmentDto>.Success(new DriverVehicleAssignmentDto(
                assignment.Id,
                driver.Id,
                driver.FullName,
                vehicle.Id,
                vehicle.RegistrationNumber,
                assignment.StartDate,
                assignment.EndDate,
                assignment.DailyTarget,
                assignment.Status,
                assignment.IsActive,
                assignment.Notes,
                assignment.CreatedBy,
                assignment.CreatedAt,
                assignment.UpdatedAt,
                assignment.IsCoDriver,
                assignment.ShiftType
            )
            {
                Warnings = complianceWarnings.Count > 0 ? complianceWarnings : null
            });
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync();
            return Result<DriverVehicleAssignmentDto>.Failure($"Failed to create assignment: {ex.Message}");
        }
    }

    public async Task<Result<DriverVehicleAssignmentDto>> UpdateAssignmentAsync(UpdateAssignmentDto dto)
    {
        if (dto.StartDate.Date == DateTime.MinValue)
            return Result<DriverVehicleAssignmentDto>.Failure("Start date is required.");

        if (dto.EndDate.HasValue && dto.EndDate.Value.Date < dto.StartDate.Date)
            return Result<DriverVehicleAssignmentDto>.Failure("End date cannot be prior to start date.");

        var isRelational = _dbContext.Database.IsRelational();
        using var transaction = isRelational ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            var assignment = await _dbContext.DriverVehicleAssignments
                .Include(a => a.Driver)
                .Include(a => a.Vehicle)
                .FirstOrDefaultAsync(a => a.Id == dto.AssignmentId);

            if (assignment == null)
                return Result<DriverVehicleAssignmentDto>.Failure($"Assignment with ID {dto.AssignmentId} does not exist.");

            // Only check overlaps if status is Active
            if (dto.Status == AssignmentStatus.Active)
            {
                // Check driver overlap excluding this assignment
                if (await HasDriverOverlapAsync(assignment.DriverId, dto.StartDate, dto.EndDate, assignment.Id))
                {
                    return Result<DriverVehicleAssignmentDto>.Failure(
                        $"Driver '{assignment.Driver.FullName}' has another active assignment overlapping with these proposed dates.");
                }

                // Check that this same driver doesn't have another active assignment on this vehicle overlapping with proposed dates
                var otherAssignmentsSameDriver = await _dbContext.DriverVehicleAssignments
                    .Where(a => a.VehicleId == assignment.VehicleId && a.DriverId == assignment.DriverId && a.Id != assignment.Id && a.Status == AssignmentStatus.Active)
                    .ToListAsync();
                if (otherAssignmentsSameDriver.Any(a => a.OverlapsWith(dto.StartDate.Date, dto.EndDate?.Date)))
                {
                    return Result<DriverVehicleAssignmentDto>.Failure(
                        $"Driver '{assignment.Driver.FullName}' has another active assignment on this vehicle overlapping with these proposed dates.");
                }
            }

            // If ended without explicit end date, default to today
            DateTime? effectiveEndDate = dto.EndDate?.Date;
            if (dto.Status == AssignmentStatus.Ended && !effectiveEndDate.HasValue)
            {
                effectiveEndDate = DateTime.UtcNow.Date >= dto.StartDate.Date ? DateTime.UtcNow.Date : dto.StartDate.Date;
            }

            var oldDates = $"{assignment.StartDate:yyyy-MM-dd} to {(assignment.EndDate.HasValue ? assignment.EndDate.Value.ToString("yyyy-MM-dd") : "Present")}";
            var newDates = $"{dto.StartDate:yyyy-MM-dd} to {(effectiveEndDate.HasValue ? effectiveEndDate.Value.ToString("yyyy-MM-dd") : "Present")}";

            bool isNonRevenue = string.Equals(assignment.Vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase);
            assignment.StartDate = dto.StartDate.Date;
            assignment.EndDate = effectiveEndDate;
            assignment.DailyTarget = isNonRevenue ? 0m : Math.Max(0m, assignment.Vehicle.ExpectedDailyRemittance);
            assignment.Status = dto.Status;
            assignment.ShiftType = dto.ShiftType;
            assignment.Notes = dto.Notes;
            assignment.UpdatedBy = dto.UpdatedBy ?? "Fleet Owner";
            assignment.UpdatedAt = DateTime.UtcNow;

            await _dbContext.SaveChangesAsync();

            await _auditService.LogAsync(
                action: "DriverAssignmentUpdated",
                entity: "DriverVehicleAssignment",
                entityId: assignment.Id.ToString(),
                oldValue: $"Dates: {oldDates}, Target: {assignment.DailyTarget:N2}",
                newValue: $"Dates: {newDates}, Target: {dto.DailyTarget:N2}, Status: {dto.Status}, Shift: {dto.ShiftType}",
                description: $"Assignment #{assignment.Id} updated for {assignment.Driver.FullName} on {assignment.Vehicle.RegistrationNumber}.");

            if (transaction != null)
            {
                await transaction.CommitAsync();
            }

            return Result<DriverVehicleAssignmentDto>.Success(new DriverVehicleAssignmentDto(
                assignment.Id,
                assignment.DriverId,
                assignment.Driver.FullName,
                assignment.VehicleId,
                assignment.Vehicle.RegistrationNumber,
                assignment.StartDate,
                assignment.EndDate,
                assignment.DailyTarget,
                assignment.Status,
                assignment.IsActive,
                assignment.Notes,
                assignment.CreatedBy,
                assignment.CreatedAt,
                assignment.UpdatedAt,
                assignment.IsCoDriver,
                assignment.ShiftType
            ));
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync();
            return Result<DriverVehicleAssignmentDto>.Failure($"Failed to update assignment: {ex.Message}");
        }
    }

    public async Task<Result> CancelAssignmentAsync(int assignmentId, string reason, string? cancelledBy = null)
    {
        var isRelational = _dbContext.Database.IsRelational();
        using var transaction = isRelational ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            var assignment = await _dbContext.DriverVehicleAssignments
                .Include(a => a.Driver)
                .Include(a => a.Vehicle)
                .FirstOrDefaultAsync(a => a.Id == assignmentId);

            if (assignment == null)
                return Result.Failure("Assignment not found.");

            // Historical Data Preservation: Check if confirmed financial transactions exist
            var hasPayments = await _dbContext.Payments.AnyAsync(p =>
                p.VehicleId == assignment.VehicleId &&
                p.DriverId == assignment.DriverId &&
                p.PaymentDate.Date >= assignment.StartDate.Date &&
                (!assignment.EndDate.HasValue || p.PaymentDate.Date <= assignment.EndDate.Value.Date) &&
                p.Status == PaymentStatus.Confirmed);

            if (hasPayments)
            {
                return Result.Failure(
                    "Cannot cancel assignment because historical confirmed payments exist. Please set an End Date to close the assignment instead to preserve financial records.");
            }

            assignment.Status = AssignmentStatus.Cancelled;
            assignment.Notes = string.IsNullOrWhiteSpace(assignment.Notes)
                ? $"Cancelled: {reason}"
                : $"{assignment.Notes}; Cancelled: {reason}";
            assignment.UpdatedBy = cancelledBy ?? "Fleet Owner";
            assignment.UpdatedAt = DateTime.UtcNow;

            await _dbContext.SaveChangesAsync();

            await _auditService.LogAsync(
                action: "DriverAssignmentCancelled",
                entity: "DriverVehicleAssignment",
                entityId: assignment.Id.ToString(),
                oldValue: "Active/Ended",
                newValue: "Cancelled",
                description: $"Assignment #{assignment.Id} cancelled for {assignment.Driver.FullName} on {assignment.Vehicle.RegistrationNumber}. Reason: {reason}");

            if (transaction != null) await transaction.CommitAsync();
            return Result.Success();
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync();
            return Result.Failure($"Failed to cancel assignment: {ex.Message}");
        }
    }

    public async Task<Result> EndAssignmentAsync(int assignmentId, DateTime endDate, string? notes = null)
    {
        var assignment = await _dbContext.DriverVehicleAssignments
            .Include(a => a.Driver)
            .Include(a => a.Vehicle)
            .FirstOrDefaultAsync(a => a.Id == assignmentId);

        if (assignment == null)
            return Result.Failure("Assignment not found.");

        if (endDate.Date < assignment.StartDate.Date)
            return Result.Failure("End date cannot be earlier than assignment start date.");

        assignment.EndDate = endDate.Date;
        assignment.Status = AssignmentStatus.Ended;
        if (!string.IsNullOrWhiteSpace(notes))
            assignment.Notes = string.IsNullOrWhiteSpace(assignment.Notes) ? notes : $"{assignment.Notes}; {notes}";

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "DriverAssignmentEnded",
            entity: "DriverVehicleAssignment",
            entityId: assignment.Id.ToString(),
            oldValue: null,
            newValue: $"Ended on {endDate:yyyy-MM-dd}",
            description: $"Assignment for {assignment.Driver.FullName} on {assignment.Vehicle.RegistrationNumber} concluded.");

        return Result.Success();
    }

    /// <summary>
    /// STRICT HISTORICAL ASSIGNMENT RESOLUTION:
    /// Resolves the exact assignment active on date T: start_date <= T AND (end_date is null OR end_date >= T).
    /// NEVER defaults to current vehicle for past payments.
    /// </summary>
    public async Task<DriverVehicleAssignment?> GetAssignmentAtDateAsync(int driverId, DateTime date)
    {
        var targetDate = date.Date;
        return await _dbContext.DriverVehicleAssignments
            .Include(a => a.Vehicle)
            .Include(a => a.Driver)
            .Where(a => a.DriverId == driverId
                     && a.Status != AssignmentStatus.Cancelled
                     && a.StartDate <= targetDate
                     && (!a.EndDate.HasValue || a.EndDate.Value >= targetDate))
            .OrderByDescending(a => a.StartDate)
            .FirstOrDefaultAsync();
    }

    public async Task<Vehicle?> GetAssignedVehicleAtDateAsync(int driverId, DateTime date)
    {
        var assignment = await GetAssignmentAtDateAsync(driverId, date);
        return assignment?.Vehicle;
    }

    public async Task<bool> HasDriverOverlapAsync(int driverId, DateTime startDate, DateTime? endDate, int? excludeAssignmentId = null)
    {
        var s = startDate.Date;
        var e = endDate?.Date ?? DateTime.MaxValue.Date;

        var query = _dbContext.DriverVehicleAssignments
            .Where(a => a.DriverId == driverId && a.Status == AssignmentStatus.Active);

        if (excludeAssignmentId.HasValue)
            query = query.Where(a => a.Id != excludeAssignmentId.Value);

        var existingAssignments = await query.ToListAsync();
        return existingAssignments.Any(a => a.OverlapsWith(s, endDate));
    }

    public async Task<bool> HasVehicleActiveOverlapAsync(int vehicleId, DateTime startDate, DateTime? endDate, int? excludeAssignmentId = null)
    {
        var s = startDate.Date;
        var e = endDate?.Date ?? DateTime.MaxValue.Date;

        var query = _dbContext.DriverVehicleAssignments
            .Where(a => a.VehicleId == vehicleId && a.Status == AssignmentStatus.Active);

        if (excludeAssignmentId.HasValue)
            query = query.Where(a => a.Id != excludeAssignmentId.Value);

        var existingAssignments = await query.ToListAsync();
        return existingAssignments.Any(a => a.OverlapsWith(s, endDate));
    }

    public async Task<IReadOnlyList<DriverVehicleAssignmentDto>> GetAssignmentHistoryForDriverAsync(int driverId)
    {
        return await _dbContext.DriverVehicleAssignments
            .Include(a => a.Vehicle)
            .Include(a => a.Driver)
            .Where(a => a.DriverId == driverId)
            .OrderByDescending(a => a.StartDate)
            .Select(a => new DriverVehicleAssignmentDto(
                a.Id,
                a.DriverId,
                a.Driver.FullName,
                a.VehicleId,
                a.Vehicle.RegistrationNumber,
                a.StartDate,
                a.EndDate,
                a.DailyTarget,
                a.Status,
                a.IsActive,
                a.Notes,
                a.CreatedBy,
                a.CreatedAt,
                a.UpdatedAt,
                a.IsCoDriver,
                a.ShiftType
            ))
            .ToListAsync();
    }

    public async Task<IReadOnlyList<DriverVehicleAssignmentDto>> GetAssignmentHistoryForVehicleAsync(int vehicleId)
    {
        return await _dbContext.DriverVehicleAssignments
            .Include(a => a.Vehicle)
            .Include(a => a.Driver)
            .Where(a => a.VehicleId == vehicleId)
            .OrderByDescending(a => a.StartDate)
            .Select(a => new DriverVehicleAssignmentDto(
                a.Id,
                a.DriverId,
                a.Driver.FullName,
                a.VehicleId,
                a.Vehicle.RegistrationNumber,
                a.StartDate,
                a.EndDate,
                a.DailyTarget,
                a.Status,
                a.IsActive,
                a.Notes,
                a.CreatedBy,
                a.CreatedAt,
                a.UpdatedAt,
                a.IsCoDriver,
                a.ShiftType
            ))
            .ToListAsync();
    }

    public async Task<IReadOnlyList<DriverVehicleAssignmentDto>> GetAllAssignmentsAsync(int? vehicleId = null, int? driverId = null, bool? activeOnly = null)
    {
        var query = _dbContext.DriverVehicleAssignments
            .Include(a => a.Vehicle)
            .Include(a => a.Driver)
            .AsQueryable();

        if (vehicleId.HasValue)
            query = query.Where(a => a.VehicleId == vehicleId.Value);

        if (driverId.HasValue)
            query = query.Where(a => a.DriverId == driverId.Value);

        if (activeOnly == true)
            query = query.Where(a => a.Status == AssignmentStatus.Active && (!a.EndDate.HasValue || a.EndDate.Value >= DateTime.UtcNow.Date));

        return await query
            .OrderByDescending(a => a.StartDate)
            .Select(a => new DriverVehicleAssignmentDto(
                a.Id,
                a.DriverId,
                a.Driver.FullName,
                a.VehicleId,
                a.Vehicle.RegistrationNumber,
                a.StartDate,
                a.EndDate,
                a.DailyTarget,
                a.Status,
                a.IsActive,
                a.Notes,
                a.CreatedBy,
                a.CreatedAt,
                a.UpdatedAt,
                a.IsCoDriver,
                a.ShiftType
            ))
            .ToListAsync();
    }

    public async Task<AssignmentResolutionDto> ResolveAssignmentOnDateAsync(int driverId, DateTime date)
    {
        var assignment = await GetAssignmentAtDateAsync(driverId, date);
        if (assignment == null)
        {
            var driver = await _dbContext.Drivers.FindAsync(driverId);
            return new AssignmentResolutionDto(
                Found: false,
                AssignmentId: null,
                DriverId: driverId,
                DriverName: driver?.FullName,
                VehicleId: null,
                VehicleRegistration: null,
                DailyTarget: 0m,
                Explanation: $"No vehicle assignment active for driver ID {driverId} on date {date:yyyy-MM-dd}."
            );
        }

        bool isNonRevenue = string.Equals(assignment.Vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase);
        decimal vehicleTarget = isNonRevenue ? 0m : Math.Max(0m, assignment.Vehicle.ExpectedDailyRemittance);

        return new AssignmentResolutionDto(
            Found: true,
            AssignmentId: assignment.Id,
            DriverId: assignment.DriverId,
            DriverName: assignment.Driver.FullName,
            VehicleId: assignment.VehicleId,
            VehicleRegistration: assignment.Vehicle.RegistrationNumber,
            DailyTarget: vehicleTarget,
            Explanation: $"Driver '{assignment.Driver.FullName}' was assigned to '{assignment.Vehicle.RegistrationNumber}' on {date:yyyy-MM-dd} (Vehicle Target: {vehicleTarget:N2})."
        );
    }

    private async Task<(string Mode, List<string> Warnings)> EvaluateComplianceAndServiceGuardrailsAsync(
        Vehicle vehicle,
        Driver driver,
        DateTime startDate,
        DateTime? endDate,
        ShiftType shiftType)
    {
        var modeSetting = await _dbContext.SystemSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.SettingKey == "ComplianceEnforcementMode");
        string mode = string.IsNullOrWhiteSpace(modeSetting?.SettingValue) ? "WarnOnly" : modeSetting.SettingValue.Trim();

        var warnings = new List<string>();
        if (string.Equals(mode, "Off", StringComparison.OrdinalIgnoreCase))
            return (mode, warnings);

        var todayEat = BusinessTime.GetCurrentBusinessDateEat();

        var expiredVehDocs = await _dbContext.VehicleDocuments
            .AsNoTracking()
            .Where(d => d.VehicleId == vehicle.Id && d.ExpiryDate.Date < todayEat)
            .Select(d => new { d.DocumentType, d.ExpiryDate })
            .ToListAsync();
        foreach (var doc in expiredVehDocs)
            warnings.Add($"Vehicle {vehicle.RegistrationNumber} has expired {doc.DocumentType} (expired {doc.ExpiryDate:yyyy-MM-dd}).");

        var expiredDriverDocs = await _dbContext.DriverComplianceRecords
            .AsNoTracking()
            .Where(c => c.DriverId == driver.Id && c.ExpiryDate.HasValue && c.ExpiryDate.Value.Date < todayEat)
            .Select(c => new { c.DocumentType, c.ExpiryDate })
            .ToListAsync();
        foreach (var doc in expiredDriverDocs)
            warnings.Add($"Driver {driver.FullName} has expired {doc.DocumentType} (expired {doc.ExpiryDate:yyyy-MM-dd}).");

        var latestService = await _dbContext.MaintenanceRecords
            .AsNoTracking()
            .Where(m => m.VehicleId == vehicle.Id && m.NextServiceMileage.HasValue && m.Status != MaintenanceStatus.Cancelled)
            .OrderByDescending(m => m.ServiceDate)
            .FirstOrDefaultAsync();
        decimal currentKm = Math.Max(vehicle.CurrentMileage, vehicle.CurrentOdometerKm);
        if (latestService?.NextServiceMileage.HasValue == true && currentKm >= latestService.NextServiceMileage.Value)
            warnings.Add($"Vehicle {vehicle.RegistrationNumber} is overdue for service ({currentKm:N0} km >= {latestService.NextServiceMileage.Value:N0} km).");

        if (shiftType != ShiftType.FullDay)
        {
            var overlappingSameShift = await _dbContext.DriverVehicleAssignments
                .AsNoTracking()
                .Where(a => a.VehicleId == vehicle.Id
                         && a.DriverId != driver.Id
                         && a.Status == AssignmentStatus.Active
                         && a.ShiftType == shiftType
                         && a.StartDate <= (endDate ?? DateTime.MaxValue)
                         && (!a.EndDate.HasValue || a.EndDate.Value >= startDate.Date))
                .AnyAsync();
            if (overlappingSameShift)
                warnings.Add($"Vehicle {vehicle.RegistrationNumber} already has another driver assigned to the {shiftType} shift window.");
        }

        return (mode, warnings);
    }
}
