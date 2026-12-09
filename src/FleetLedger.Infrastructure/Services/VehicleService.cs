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

public class VehicleService(FleetLedgerDbContext dbContext, IAuditService auditService) : IVehicleService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAuditService _auditService = auditService;

    public async Task<IReadOnlyList<VehicleListDto>> GetVehiclesAsync(string? searchTerm = null, VehicleStatus? status = null, int? routeId = null)
    {
        var query = _dbContext.Vehicles
            .Include(v => v.Route)
            .Include(v => v.Assignments)
                .ThenInclude(a => a.Driver)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var term = searchTerm.Trim();
            query = query.Where(v => v.RegistrationNumber.Contains(term)
                                  || v.Make.Contains(term)
                                  || v.Model.Contains(term)
                                  || (v.Sacco != null && v.Sacco.Contains(term))
                                  || v.Assignments.Any(a => a.Status == AssignmentStatus.Active && a.Driver != null && a.Driver.FullName.Contains(term)));
        }

        if (status.HasValue)
        {
            query = query.Where(v => v.Status == status.Value);
        }

        if (routeId.HasValue)
        {
            query = query.Where(v => v.RouteId == routeId.Value);
        }

        var vehicles = await query.OrderBy(v => v.RegistrationNumber).ToListAsync();
        var today = BusinessTime.GetCurrentBusinessDateEat();

        // Fetch today's payments for all retrieved vehicles in a single query
        var vehicleIds = vehicles.Select(v => v.Id).ToList();
        var todayPayments = await _dbContext.Payments
            .Where(p => vehicleIds.Contains(p.VehicleId)
                     && p.PaymentDate.Date == today
                     && p.Status == PaymentStatus.Confirmed)
            .GroupBy(p => p.VehicleId)
            .Select(g => new { VehicleId = g.Key, TotalPaid = g.Sum(p => p.Amount) })
            .ToDictionaryAsync(x => x.VehicleId, x => x.TotalPaid);

        // Fetch today's daily remittances for all retrieved vehicles in a single query
        var todayRemittances = await _dbContext.DailyRemittances
            .Include(r => r.Adjustments)
            .Include(r => r.DriverShifts)
            .Where(r => vehicleIds.Contains(r.VehicleId) && r.RemittanceDate == today)
            .ToListAsync();
        var todayRemittanceByVehicle = todayRemittances
            .GroupBy(r => r.VehicleId)
            .ToDictionary(g => g.Key, g => g.First());

        // Fetch document compliance statuses for retrieved vehicles in a single query
        var vehicleDocs = await _dbContext.VehicleDocuments
            .Where(d => vehicleIds.Contains(d.VehicleId))
            .Select(d => new { d.VehicleId, d.ExpiryDate })
            .ToListAsync();

        var docsByVehicle = vehicleDocs
            .GroupBy(d => d.VehicleId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var result = new List<VehicleListDto>();
        foreach (var v in vehicles)
        {
            var activeAssignments = v.Assignments
                .Where(a => a.Status == AssignmentStatus.Active && (!a.EndDate.HasValue || a.EndDate.Value.Date >= today))
                .OrderBy(a => a.IsCoDriver)
                .ThenBy(a => a.StartDate)
                .ToList();

            var activeDriverNames = activeAssignments.Count > 0
                ? string.Join(", ", activeAssignments.Select(a => a.Driver?.FullName).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct())
                : null;

            var primaryDriverId = activeAssignments.FirstOrDefault()?.DriverId;

            bool isNonRevenue = string.Equals(v.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase);
            decimal effectiveTarget = isNonRevenue ? 0m : Math.Max(0m, v.ExpectedDailyRemittance);

            if (todayRemittanceByVehicle.TryGetValue(v.Id, out var todayRem))
            {
                bool allShiftsGrounded = todayRem.DriverShifts.Count > 0 && todayRem.DriverShifts.All(s => s.ScheduleStatus == ScheduleStatus.Cancelled && !string.IsNullOrEmpty(s.OccurrenceReason));
                bool allShiftsGroundedOrOff = todayRem.DriverShifts.Count > 0 && todayRem.DriverShifts.All(s => s.IsDayOff || (s.ScheduleStatus == ScheduleStatus.Cancelled && !string.IsNullOrEmpty(s.OccurrenceReason)));
                effectiveTarget = (todayRem.Status == DailyRemittanceStatus.Exempted || allShiftsGroundedOrOff)
                    ? 0m
                    : todayRem.GetEffectiveTarget();

                if (allShiftsGrounded && v.Status == VehicleStatus.Active)
                {
                    string occReason = todayRem.DriverShifts.FirstOrDefault()?.OccurrenceReason ?? "";
                    v.Status = occReason.Contains("Impound", StringComparison.OrdinalIgnoreCase)
                        ? VehicleStatus.Suspended
                        : VehicleStatus.UnderMaintenance;
                    await _dbContext.SaveChangesAsync();
                }
            }

            decimal todayPaid = todayPayments.TryGetValue(v.Id, out var paid) ? paid : 0m;
            decimal outstanding = Math.Max(0m, effectiveTarget - todayPaid);
            decimal surplus = Math.Max(0m, todayPaid - effectiveTarget);

            VehicleDocumentComplianceSummaryDto compSummary;
            if (docsByVehicle.TryGetValue(v.Id, out var vDocs) && vDocs.Count > 0)
            {
                int total = vDocs.Count;
                int expired = vDocs.Count(d => d.ExpiryDate.Date < today);
                int critical = vDocs.Count(d => d.ExpiryDate.Date >= today && (d.ExpiryDate.Date - today).TotalDays <= 30);
                int valid = vDocs.Count(d => d.ExpiryDate.Date >= today && (d.ExpiryDate.Date - today).TotalDays > 30);
                string compStatus = expired > 0 ? "NonCompliant" : (critical > 0 ? "ExpiringSoon" : "Compliant");
                compSummary = new VehicleDocumentComplianceSummaryDto(total, expired, critical, valid, compStatus);
            }
            else
            {
                compSummary = new VehicleDocumentComplianceSummaryDto(0, 0, 0, 0, "Missing");
            }

            result.Add(new VehicleListDto(
                v.Id,
                v.RegistrationNumber,
                v.Make,
                v.Model,
                v.Year,
                activeDriverNames,
                primaryDriverId,
                v.Route?.RouteName,
                v.Sacco,
                v.VehicleType,
                v.Capacity,
                v.CurrentMileage,
                v.ExpectedDailyRemittance,
                effectiveTarget,
                todayPaid,
                outstanding,
                surplus,
                v.Status,
                compSummary
            ));
        }

        return result;
    }

    public async Task<VehicleDetailDto?> GetVehicleDetailAsync(int vehicleId)
    {
        var v = await _dbContext.Vehicles
            .Include(x => x.Route)
            .Include(x => x.Assignments)
                .ThenInclude(a => a.Driver)
            .FirstOrDefaultAsync(x => x.Id == vehicleId);

        if (v == null) return null;

        var today = BusinessTime.GetCurrentBusinessDateEat();
        var todayFinancials = await GetDailyFinancialSummaryAsync(vehicleId, today);

        var monthStart = new DateTime(today.Year, today.Month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);

        var monthIncome = await _dbContext.Payments
            .Where(p => p.VehicleId == vehicleId && p.PaymentDate.Date >= monthStart && p.PaymentDate.Date <= monthEnd && p.Status == PaymentStatus.Confirmed)
            .SumAsync(p => (decimal?)p.Amount) ?? 0m;

        var monthExpenses = await _dbContext.Expenses
            .Where(e => e.VehicleId == vehicleId && e.Status == ExpenseStatus.Active && e.ExpenseDate.Date >= monthStart && e.ExpenseDate.Date <= monthEnd)
            .SumAsync(e => (decimal?)e.Amount) ?? 0m;

        var activeAssignments = v.Assignments
            .Where(a => a.Status == AssignmentStatus.Active && (!a.EndDate.HasValue || a.EndDate.Value.Date >= today))
            .OrderBy(a => a.IsCoDriver)
            .ThenBy(a => a.StartDate)
            .ToList();

        var activeDriverNames = activeAssignments.Count > 0
            ? string.Join(", ", activeAssignments.Select(a => a.Driver?.FullName).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct())
            : null;

        var primaryDriverId = activeAssignments.FirstOrDefault()?.DriverId;

        return new VehicleDetailDto(
            v.Id,
            v.RegistrationNumber,
            v.Make,
            v.Model,
            v.Year,
            v.ChassisNumber,
            v.EngineNumber,
            v.RouteId,
            v.Route?.RouteName,
            v.Sacco,
            v.VehicleType,
            v.Capacity,
            v.CurrentMileage,
            v.ExpectedDailyRemittance,
            v.ExpectedWeeklyRemittance,
            v.Status,
            v.PurchaseDate,
            v.PurchasePrice,
            v.Notes,
            activeDriverNames,
            primaryDriverId,
            todayFinancials,
            monthIncome,
            monthExpenses,
            monthIncome - monthExpenses
        );
    }

    public async Task<DailyVehicleFinancialSummaryDto> GetDailyFinancialSummaryAsync(int vehicleId, DateTime date)
    {
        var targetDate = date.Date;
        var vehicle = await _dbContext.Vehicles.FindAsync(vehicleId) ?? throw new InvalidOperationException($"Vehicle with ID {vehicleId} not found.");
        var assignment = await _dbContext.DriverVehicleAssignments
            .Include(a => a.Driver)
            .Where(a => a.VehicleId == vehicleId
                     && a.StartDate.Date <= targetDate
                     && (!a.EndDate.HasValue || a.EndDate.Value.Date >= targetDate))
            .OrderByDescending(a => a.StartDate)
            .FirstOrDefaultAsync();

        bool isNonRevenue = string.Equals(vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase);
        decimal effectiveTarget = isNonRevenue ? 0m : Math.Max(0m, vehicle.ExpectedDailyRemittance);

        var dayRemittance = await _dbContext.DailyRemittances
            .Include(r => r.Adjustments)
            .Include(r => r.DriverShifts)
            .FirstOrDefaultAsync(r => r.VehicleId == vehicleId && r.RemittanceDate == targetDate);
        if (dayRemittance != null)
        {
            bool allShiftsGroundedOrOff = dayRemittance.DriverShifts.Count > 0 && dayRemittance.DriverShifts.All(s => s.IsDayOff || (s.ScheduleStatus == ScheduleStatus.Cancelled && !string.IsNullOrEmpty(s.OccurrenceReason)));
            effectiveTarget = (dayRemittance.Status == DailyRemittanceStatus.Exempted || allShiftsGroundedOrOff)
                ? 0m
                : dayRemittance.GetEffectiveTarget();
        }

        var payments = await _dbContext.Payments
            .Where(p => p.VehicleId == vehicleId
                     && p.PaymentDate.Date == targetDate
                     && p.Status == PaymentStatus.Confirmed)
            .ToListAsync();

        decimal recognizedTotal = payments.Sum(p => p.Amount);
        decimal outstanding = Math.Max(0m, effectiveTarget - recognizedTotal);
        decimal surplus = Math.Max(0m, recognizedTotal - effectiveTarget);

        return new DailyVehicleFinancialSummaryDto(
            Date: targetDate,
            VehicleId: vehicle.Id,
            RegistrationNumber: vehicle.RegistrationNumber,
            DriverId: assignment?.DriverId,
            DriverName: assignment?.Driver?.FullName,
            EffectiveTarget: effectiveTarget,
            RecognizedPayments: recognizedTotal,
            Outstanding: outstanding,
            Surplus: surplus,
            PaymentCount: payments.Count
        );
    }

    public async Task<Result<VehicleDetailDto>> CreateVehicleAsync(CreateVehicleDto dto)
    {
        var reg = dto.RegistrationNumber.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(reg))
            return Result<VehicleDetailDto>.Failure("Registration number is required.");

        var exists = await _dbContext.Vehicles.AnyAsync(v => v.RegistrationNumber == reg);
        if (exists)
            return Result<VehicleDetailDto>.Failure($"Vehicle registration '{reg}' is already registered.");

        var vehicle = new Vehicle
        {
            RegistrationNumber = reg,
            Make = dto.Make.Trim(),
            Model = dto.Model.Trim(),
            Year = dto.Year > 0 ? dto.Year : DateTime.UtcNow.Year,
            ChassisNumber = dto.ChassisNumber?.Trim(),
            EngineNumber = dto.EngineNumber?.Trim(),
            RouteId = dto.RouteId,
            Sacco = dto.Sacco?.Trim(),
            VehicleType = string.IsNullOrWhiteSpace(dto.VehicleType) ? "14-Seater" : dto.VehicleType.Trim(),
            Capacity = dto.Capacity > 0 ? dto.Capacity : 14,
            CurrentMileage = Math.Max(0, dto.CurrentMileage),
            ExpectedDailyRemittance = Math.Max(0m, dto.ExpectedDailyRemittance),
            ExpectedWeeklyRemittance = dto.ExpectedWeeklyRemittance > 0 ? dto.ExpectedWeeklyRemittance : dto.ExpectedDailyRemittance * 6,
            Status = VehicleStatus.Active,
            PurchaseDate = dto.PurchaseDate,
            PurchasePrice = dto.PurchasePrice,
            Notes = dto.Notes
        };

        _dbContext.Vehicles.Add(vehicle);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "CreateVehicle",
            entity: "Vehicle",
            entityId: vehicle.Id.ToString(),
            oldValue: null,
            newValue: $"{vehicle.RegistrationNumber} ({vehicle.Make} {vehicle.Model})",
            description: $"Registered new matatu {vehicle.RegistrationNumber}");

        if (dto.InitialDriverId.HasValue)
        {
            var driverExists = await _dbContext.Drivers.AnyAsync(d => d.Id == dto.InitialDriverId.Value);
            if (driverExists)
            {
                var assignment = new DriverVehicleAssignment
                {
                    DriverId = dto.InitialDriverId.Value,
                    VehicleId = vehicle.Id,
                    StartDate = DateTime.UtcNow,
                    DailyTarget = vehicle.ExpectedDailyRemittance,
                    Status = AssignmentStatus.Active,
                    Notes = "Initial assignment created during vehicle registration.",
                    CreatedBy = "System"
                };
                _dbContext.DriverVehicleAssignments.Add(assignment);
                await _dbContext.SaveChangesAsync();

                await _auditService.LogAsync(
                    action: "DriverAssignmentCreated",
                    entity: "DriverVehicleAssignment",
                    entityId: assignment.Id.ToString(),
                    oldValue: null,
                    newValue: $"Driver ID: {assignment.DriverId}, Daily Target: {assignment.DailyTarget}",
                    description: $"Assigned driver to {vehicle.RegistrationNumber} upon registration."
                );
            }
        }

        var detail = await GetVehicleDetailAsync(vehicle.Id);
        return Result<VehicleDetailDto>.Success(detail!);
    }

    public async Task<Result<VehicleDetailDto>> UpdateVehicleAsync(UpdateVehicleDto dto)
    {
        var vehicle = await _dbContext.Vehicles.FindAsync(dto.Id);
        if (vehicle == null)
            return Result<VehicleDetailDto>.Failure($"Vehicle with ID {dto.Id} not found.");

        vehicle.Make = dto.Make.Trim();
        vehicle.Model = dto.Model.Trim();
        vehicle.Year = dto.Year;
        vehicle.ChassisNumber = dto.ChassisNumber?.Trim();
        vehicle.EngineNumber = dto.EngineNumber?.Trim();
        vehicle.RouteId = dto.RouteId;
        vehicle.Sacco = dto.Sacco?.Trim();
        if (!string.IsNullOrWhiteSpace(dto.VehicleType))
        {
            vehicle.VehicleType = dto.VehicleType.Trim();
        }
        vehicle.Capacity = dto.Capacity;
        vehicle.CurrentMileage = dto.CurrentMileage;
        vehicle.ExpectedDailyRemittance = Math.Max(0m, dto.ExpectedDailyRemittance);
        vehicle.ExpectedWeeklyRemittance = Math.Max(0m, dto.ExpectedWeeklyRemittance);
        vehicle.PurchaseDate = dto.PurchaseDate;
        vehicle.PurchasePrice = dto.PurchasePrice;
        vehicle.Notes = dto.Notes;

        var activeVehicleAssignments = await _dbContext.DriverVehicleAssignments
            .Where(a => a.VehicleId == vehicle.Id && a.Status == AssignmentStatus.Active)
            .ToListAsync();
        foreach (var a in activeVehicleAssignments)
        {
            a.DailyTarget = vehicle.ExpectedDailyRemittance;
        }

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "UpdateVehicle",
            entity: "Vehicle",
            entityId: vehicle.Id.ToString(),
            oldValue: null,
            newValue: $"{vehicle.RegistrationNumber} updated",
            description: $"Updated details for vehicle {vehicle.RegistrationNumber}");

        var detail = await GetVehicleDetailAsync(vehicle.Id);
        return Result<VehicleDetailDto>.Success(detail!);
    }

    public async Task<Result> ChangeVehicleStatusAsync(VehicleStatusChangeDto dto)
    {
        var isRelational = _dbContext.Database.IsRelational();
        using var transaction = isRelational ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            var vehicle = await _dbContext.Vehicles.FindAsync(dto.VehicleId);
            if (vehicle == null)
                return Result.Failure($"Vehicle with ID {dto.VehicleId} not found.");

            // Invariant: Sold is terminal
            if (vehicle.Status == VehicleStatus.Sold && dto.NewStatus != VehicleStatus.Sold)
            {
                return Result.Failure($"Vehicle '{vehicle.RegistrationNumber}' has been marked as Sold. 'Sold' is a terminal state and cannot be reactivated.");
            }

            var oldStatus = vehicle.Status;
            vehicle.Status = dto.NewStatus;
            var effDate = dto.EffectiveDate != DateTime.MinValue ? dto.EffectiveDate.Date : DateTime.UtcNow.Date;

            // If transitioning to Decommissioned, Sold, or Inactive, gracefully end any active assignments on prior day
            if (dto.NewStatus == VehicleStatus.Decommissioned || dto.NewStatus == VehicleStatus.Sold || dto.NewStatus == VehicleStatus.Inactive)
            {
                var activeAssignments = await _dbContext.DriverVehicleAssignments
                    .Include(a => a.Driver)
                    .Where(a => a.VehicleId == dto.VehicleId
                             && a.Status == AssignmentStatus.Active
                             && (!a.EndDate.HasValue || a.EndDate.Value.Date >= effDate))
                    .ToListAsync();

                foreach (var a in activeAssignments)
                {
                    var priorDay = effDate.AddDays(-1);
                    a.EndDate = priorDay >= a.StartDate.Date ? priorDay : a.StartDate.Date;
                    a.Status = AssignmentStatus.Ended;
                    a.UpdatedAt = DateTime.UtcNow;
                    a.UpdatedBy = dto.ChangedBy ?? "Fleet Owner";
                    a.Notes = string.IsNullOrWhiteSpace(a.Notes)
                        ? $"Ended automatically due to vehicle status transition to {dto.NewStatus} (Effective: {effDate:yyyy-MM-dd})."
                        : $"{a.Notes}; Ended automatically due to vehicle status transition to {dto.NewStatus} (Effective: {effDate:yyyy-MM-dd}).";

                    await _auditService.LogAsync(
                        action: "DriverAssignmentDecommissionEnded",
                        entity: "DriverVehicleAssignment",
                        entityId: a.Id.ToString(),
                        oldValue: "Status: Active",
                        newValue: $"Status: Ended (End Date: {a.EndDate:yyyy-MM-dd})",
                        description: $"Ended driver assignment for {a.Driver.FullName} on {vehicle.RegistrationNumber} because vehicle transitioned to {dto.NewStatus}.");
                }
            }

            await _dbContext.SaveChangesAsync();

            var auditDesc = (oldStatus == VehicleStatus.Decommissioned && dto.NewStatus == VehicleStatus.Active)
                ? $"Recommissioned from Decommissioned to Active effective {effDate:yyyy-MM-dd}. Previous driver is NOT restored; owner must explicitly assign a driver. Reason: {dto.Reason ?? "Not specified"}"
                : $"Status changed from {oldStatus} to {dto.NewStatus} effective {effDate:yyyy-MM-dd}. Changed By: {dto.ChangedBy ?? "Fleet Owner"}. Reason: {dto.Reason ?? "Not specified"}";

            await _auditService.LogAsync(
                action: "ChangeVehicleStatus",
                entity: "Vehicle",
                entityId: vehicle.Id.ToString(),
                oldValue: oldStatus.ToString(),
                newValue: dto.NewStatus.ToString(),
                description: auditDesc);

            if (transaction != null) await transaction.CommitAsync();
            return Result.Success();
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync();
            return Result.Failure($"Failed to update vehicle status: {ex.Message}");
        }
    }

    public async Task<VehicleComprehensiveDetailDto?> GetVehicleComprehensiveDetailAsync(int vehicleId)
    {
        var overview = await GetVehicleDetailAsync(vehicleId);
        if (overview == null) return null;

        var today = BusinessTime.GetCurrentBusinessDateEat();

        // Assignments
        var assignments = await _dbContext.DriverVehicleAssignments
            .Include(a => a.Driver)
            .Include(a => a.Vehicle)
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

        var currentAssignments = assignments
            .Where(a => (a.Status == AssignmentStatus.Active || a.IsActive) && (!a.EndDate.HasValue || a.EndDate.Value.Date >= today))
            .OrderBy(a => a.IsCoDriver)
            .ThenByDescending(a => a.StartDate)
            .ToList();

        var historicalAssignments = assignments
            .Where(a => !currentAssignments.Contains(a))
            .ToList();

        // Remittances (only days reached up to today EAT — never show future unreached days as pending/shortfall)
        var remittances = await _dbContext.DailyRemittances
            .Include(r => r.Driver)
            .Include(r => r.Allocations)
                .ThenInclude(a => a.Payment)
                    .ThenInclude(p => p.BankTransaction)
            .Include(r => r.Allocations)
                .ThenInclude(a => a.Payment)
                    .ThenInclude(p => p.Driver)
            .Where(r => r.VehicleId == vehicleId && r.RemittanceDate <= today)
            .OrderByDescending(r => r.RemittanceDate)
            .Take(100)
            .Select(r => new VehicleRemittanceSummaryDto(
                r.Id,
                r.RemittanceDate,
                r.DriverId,
                r.Driver != null ? r.Driver.FullName : "Unassigned",
                r.ExpectedAmount,
                r.CachedAllocatedAmount,
                r.ExpectedAmount > r.CachedAllocatedAmount ? (r.ExpectedAmount - r.CachedAllocatedAmount) : 0m,
                r.Status.ToString(),
                r.Allocations.Count(a => a.Status == PaymentAllocationStatus.Active),
                r.Allocations
                    .Where(a => a.Status == PaymentAllocationStatus.Active && a.Payment != null)
                    .Select(a => new VehiclePaymentItemDto(
                        a.PaymentId,
                        a.AllocationDate,
                        a.Payment.BankTransaction != null
                            ? (a.Payment.BankTransaction.DepositorName ?? a.Payment.BankTransaction.OriginalDepositorName ?? (a.Payment.Driver != null ? a.Payment.Driver.FullName : "Deposit"))
                            : (a.Payment.Driver != null ? a.Payment.Driver.FullName : "Payment"),
                        a.AllocatedAmount,
                        a.Payment.BankTransaction != null ? a.Payment.BankTransaction.ExternalTransactionReference : ("PAY-" + a.PaymentId),
                        a.Payment.Driver != null ? a.Payment.Driver.FullName : "Unassigned",
                        a.Payment.MatchingMethod.ToString(),
                        a.Status.ToString()
                    ))
                    .ToList()
            ))
            .ToListAsync();

        // Expenses
        var expenses = await _dbContext.Expenses
            .Where(e => e.VehicleId == vehicleId && e.Status == ExpenseStatus.Active)
            .OrderByDescending(e => e.ExpenseDate)
            .ThenByDescending(e => e.Id)
            .Take(100)
            .Select(e => new VehicleExpenseSummaryDto(
                e.Id,
                e.ExpenseDate,
                e.Category.ToString(),
                e.Amount,
                e.Description,
                e.Supplier,
                e.Reference ?? e.ReceiptPath,
                e.FuelLitres,
                e.PricePerLitre,
                e.PaymentMethod
            ))
            .ToListAsync();

        // Maintenance
        var maintenance = await _dbContext.MaintenanceRecords
            .Where(m => m.VehicleId == vehicleId)
            .OrderByDescending(m => m.ServiceDate)
            .Take(50)
            .Select(m => new VehicleMaintenanceSummaryDto(
                m.Id,
                m.ServiceDate,
                m.MaintenanceType.ToString(),
                m.Mileage,
                m.Cost,
                m.Garage ?? "-",
                m.NextServiceDate,
                m.Notes,
                m.Status.ToString(),
                m.ShiftImpactMode.ToString(),
                m.AdjustedExpectedAmount
            ))
            .ToListAsync();

        // Documents
        var rawDocs = await _dbContext.VehicleDocuments
            .Where(d => d.VehicleId == vehicleId)
            .OrderByDescending(d => d.ExpiryDate)
            .ToListAsync();

        var documents = rawDocs.Select(d => new VehicleDocumentDto(
            d.Id,
            d.VehicleId,
            overview.RegistrationNumber,
            d.DocumentType.ToString(),
            d.DocumentNumber ?? string.Empty,
            d.IssueDate,
            d.ExpiryDate,
            (int)(d.ExpiryDate.Date - today).TotalDays,
            d.ExpiryDate.Date < today ? "Expired" : ((d.ExpiryDate.Date - today).TotalDays <= 30 ? "ExpiringSoon" : "Valid"),
            null,
            d.Notes,
            d.FilePath
        )).ToList();

        // Activity / Audit Logs
        var vehicleIdStr = vehicleId.ToString();
        var activities = await _dbContext.AuditLogs
            .Where(l => (l.Entity == "Vehicle" && l.EntityId == vehicleIdStr) ||
                        (l.Entity == "DriverVehicleAssignment" && l.Description != null && l.Description.Contains(overview.RegistrationNumber)))
            .OrderByDescending(l => l.Timestamp)
            .Take(50)
            .Select(l => new AuditLogDto(
                l.Id,
                l.Timestamp,
                l.Action,
                l.Entity,
                l.EntityId,
                l.PerformedBy,
                l.Description,
                l.PreviousValue,
                l.NewValue
            ))
            .ToListAsync();

        // Direct bank payments credited to this vehicle
        var payments = await _dbContext.Payments
            .Include(p => p.Driver)
            .Include(p => p.BankTransaction)
            .Where(p => p.VehicleId == vehicleId)
            .OrderByDescending(p => p.PaymentDate)
            .Take(100)
            .Select(p => new VehiclePaymentItemDto(
                p.Id,
                p.PaymentDate,
                p.BankTransaction != null ? (p.BankTransaction.DepositorName ?? p.BankTransaction.OriginalDepositorName ?? (p.Driver != null ? p.Driver.FullName : "Bank Deposit")) : (p.Driver != null ? p.Driver.FullName : "Bank Deposit"),
                p.Amount,
                p.BankTransaction != null ? p.BankTransaction.ExternalTransactionReference : ("PAY-" + p.Id),
                p.Driver != null ? p.Driver.FullName : "Unassigned",
                p.MatchingMethod.ToString(),
                p.Status.ToString()
            ))
            .ToListAsync();

        return new VehicleComprehensiveDetailDto(
            overview,
            currentAssignments,
            historicalAssignments,
            remittances,
            expenses,
            maintenance,
            documents,
            activities,
            payments
        );
    }

    public async Task<Result> SoftDeleteVehicleAsync(int vehicleId)
    {
        return await ChangeVehicleStatusAsync(new VehicleStatusChangeDto(
            vehicleId,
            VehicleStatus.Decommissioned,
            DateTime.UtcNow.Date,
            "Vehicle decommissioned by fleet owner."
        ));
    }

    public async Task<Result> DeleteVehicleAsync(int vehicleId)
    {
        var vehicle = await _dbContext.Vehicles.FindAsync(vehicleId);
        if (vehicle == null) return Result.Failure("Vehicle not found.");

        // Historical Data Preservation: Guard against hard deletion of vehicles with operational or financial history
        var hasHistory = await _dbContext.DriverVehicleAssignments.AnyAsync(a => a.VehicleId == vehicleId)
                      || await _dbContext.Payments.AnyAsync(p => p.VehicleId == vehicleId)
                      || await _dbContext.DailyRemittances.AnyAsync(r => r.VehicleId == vehicleId)
                      || await _dbContext.Expenses.AnyAsync(e => e.VehicleId == vehicleId)
                      || await _dbContext.MaintenanceRecords.AnyAsync(m => m.VehicleId == vehicleId);

        if (hasHistory)
        {
            return Result.Failure(
                $"Vehicle '{vehicle.RegistrationNumber}' cannot be hard-deleted because it contains historical operational or financial records. Please use 'Decommission Vehicle' to archive it safely.");
        }

        _dbContext.Vehicles.Remove(vehicle);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "VehicleHardDeleted",
            entity: "Vehicle",
            entityId: vehicleId.ToString(),
            oldValue: vehicle.RegistrationNumber,
            newValue: null,
            description: $"Vehicle '{vehicle.RegistrationNumber}' was permanently deleted as it had no operational history.");

        return Result.Success();
    }
}
