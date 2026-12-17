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

public class VehicleService(
    FleetLedgerDbContext dbContext,
    IAuditService auditService,
    IJournalService? journalService = null) : IVehicleService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IAuditService _auditService = auditService;
    private readonly IJournalService? _journalService = journalService;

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
                compSummary,
                v.SaleDate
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
            monthIncome - monthExpenses,
            v.SaleDate,
            v.SalePriceKes,
            v.BuyerName,
            v.DisposalReference,
            v.DisposedAtUtc,
            v.DisposedByUserId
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

        int? previousRouteId = vehicle.RouteId;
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
            .Include(a => a.Driver)
            .Where(a => a.VehicleId == vehicle.Id && a.Status == AssignmentStatus.Active)
            .ToListAsync();
        var todayEat = BusinessTime.GetCurrentBusinessDateEat();
        foreach (var a in activeVehicleAssignments)
        {
            a.DailyTarget = vehicle.ExpectedDailyRemittance;
            if (a.Driver != null)
            {
                a.Driver.PrimaryRouteId = vehicle.RouteId;
            }
            if (previousRouteId != vehicle.RouteId)
            {
                var openDriverRoutes = await _dbContext.DriverRouteAssignments
                    .Where(r => r.DriverId == a.DriverId && r.IsActive)
                    .ToListAsync();
                foreach (var oldRoute in openDriverRoutes)
                {
                    oldRoute.IsActive = false;
                    oldRoute.EndDate = todayEat;
                }
                if (vehicle.RouteId.HasValue)
                {
                    _dbContext.DriverRouteAssignments.Add(new DriverRouteAssignment
                    {
                        DriverId = a.DriverId,
                        RouteId = vehicle.RouteId.Value,
                        VehicleId = vehicle.Id,
                        StartDate = todayEat,
                        IsActive = true,
                        Notes = $"Synced automatically from vehicle {vehicle.RegistrationNumber}."
                    });
                }
            }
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
        var vehicle = await _dbContext.Vehicles
            .Include(v => v.Assignments)
                .ThenInclude(a => a.Driver)
            .FirstOrDefaultAsync(v => v.Id == dto.VehicleId);
        if (vehicle == null)
            return Result.Failure($"Vehicle with ID {dto.VehicleId} not found.");

        var effDate = dto.EffectiveDate != DateTime.MinValue
            ? dto.EffectiveDate.Date
            : BusinessTime.GetCurrentBusinessDateEat();
        var oldStatus = vehicle.Status;

        // Enforce closed accounting period lock on EffectiveDate
        bool isClosedPeriod = await _dbContext.AccountingPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed
                        && p.StartDate <= effDate
                        && p.EndDate >= effDate);
        if (isClosedPeriod)
        {
            return Result.Failure($"Cannot change vehicle status on {effDate:yyyy-MM-dd} because that date falls inside a closed accounting period.");
        }

        // Permanent exits (Sold / Decommissioned) MUST flow through the transactional disposal engine
        // so 2120 prepayments, future maintenance/targets, driver unassignment, and arrears preservation are never bypassed.
        if (dto.NewStatus is VehicleStatus.Sold or VehicleStatus.Decommissioned)
        {
            if (oldStatus == dto.NewStatus)
                return Result.Success();

            var disposeResult = await DisposeVehicleAsync(
                dto.VehicleId,
                new DisposeVehicleRequestDto(
                    SaleDate: DateOnly.FromDateTime(effDate),
                    Notes: dto.Reason,
                    TargetStatus: dto.NewStatus),
                dto.ChangedBy ?? "Owner",
                dto.ChangedBy ?? "Owner");
            return disposeResult.IsSuccess ? Result.Success() : Result.Failure(disposeResult.ErrorMessage ?? "Disposal failed.");
        }

        // Invariant: Sold is terminal unless explicitly overridden by Owner with audit justification
        if (oldStatus == VehicleStatus.Sold && dto.NewStatus != VehicleStatus.Sold)
        {
            if (!(dto.IsOwnerCaller && dto.AllowOwnerOverride && !string.IsNullOrWhiteSpace(dto.Reason)))
            {
                return Result.Failure($"Vehicle '{vehicle.RegistrationNumber}' has been marked as Sold. 'Sold' is a terminal state and cannot be reactivated without an explicit Owner override and justification.");
            }
        }

        // Temporary groundings require a reason
        bool isTemporaryGrounding = dto.NewStatus is VehicleStatus.UnderMaintenance or VehicleStatus.Impounded;
        if (isTemporaryGrounding && string.IsNullOrWhiteSpace(dto.Reason))
        {
            return Result.Failure($"A reason is required when setting vehicle status to {dto.NewStatus}.");
        }

        var isRelational = _dbContext.Database.IsRelational();
        using var transaction = isRelational ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            string actor = string.IsNullOrWhiteSpace(dto.ChangedBy) ? "Fleet Owner" : dto.ChangedBy.Trim();
            vehicle.Status = dto.NewStatus;
            vehicle.UpdatedAt = DateTime.UtcNow;

            // 1. Returning to Active from temporary grounding (UnderMaintenance / Impounded / Suspended)
            if (dto.NewStatus == VehicleStatus.Active && oldStatus is VehicleStatus.UnderMaintenance or VehicleStatus.Impounded or VehicleStatus.Suspended)
            {
                // Close any open grounding/downtime records on effDate
                var openDowntimes = await _dbContext.VehicleDowntimes
                    .Where(d => d.VehicleId == dto.VehicleId && (d.Status == "Active" || d.Status == "Scheduled"))
                    .ToListAsync();
                foreach (var dt in openDowntimes)
                {
                    dt.Status = "Resolved";
                    dt.EndDate = effDate >= dt.StartDate.Date ? effDate : dt.StartDate.Date;
                    dt.ResolutionNotes = string.IsNullOrWhiteSpace(dto.Reason)
                        ? $"Closed automatically on return to Active ({effDate:yyyy-MM-dd})."
                        : $"Returned to Active ({effDate:yyyy-MM-dd}): {dto.Reason.Trim()}";
                    dt.UpdatedAt = DateTime.UtcNow;
                }

                // Resume today's / effective-date daily remittance target if it was exempted by grounding with no allocations yet
                var exemptedRemits = await _dbContext.DailyRemittances
                    .Include(r => r.DriverShifts)
                    .Include(r => r.Allocations)
                    .Where(r => r.VehicleId == dto.VehicleId
                             && r.RemittanceDate >= effDate
                             && r.Status == DailyRemittanceStatus.Exempted
                             && r.CachedAllocatedAmount == 0m
                             && r.ActualRemittedAmount == 0m)
                    .ToListAsync();

                bool isNonRevenue = string.Equals(vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase);
                decimal baseTarget = isNonRevenue ? 0m : Math.Max(0m, vehicle.ExpectedDailyRemittance);
                foreach (var rem in exemptedRemits)
                {
                    rem.ExpectedAmount = baseTarget;
                    rem.Status = baseTarget > 0m ? DailyRemittanceStatus.Pending : DailyRemittanceStatus.FullyPaid;
                    rem.DayStatus = DailyRemittanceDayStatus.Open;
                    rem.UpdatedAt = DateTime.UtcNow;

                    var workingShifts = rem.DriverShifts.Where(s => s.ScheduleStatus == ScheduleStatus.VehicleOffRoad).ToList();
                    if (workingShifts.Count > 0)
                    {
                        decimal perShift = Math.Round(baseTarget / workingShifts.Count, 2, MidpointRounding.AwayFromZero);
                        for (int i = 0; i < workingShifts.Count; i++)
                        {
                            workingShifts[i].ScheduleStatus = ScheduleStatus.Scheduled;
                            workingShifts[i].OccurrenceReason = null;
                            workingShifts[i].IndicativeTarget = i == workingShifts.Count - 1
                                ? baseTarget - (perShift * (workingShifts.Count - 1))
                                : perShift;
                        }
                    }
                }
            }
            // 2. Temporary Grounding: UnderMaintenance or Impounded
            else if (isTemporaryGrounding)
            {
                string groundingType = dto.NewStatus == VehicleStatus.Impounded ? "Impound" : "Repair";
                string reasonText = dto.Reason!.Trim();

                // Keep driver assigned by default; unassign ONLY if explicitly requested
                if (dto.UnassignDriver)
                {
                    var activeAssignments = vehicle.Assignments
                        .Where(a => a.Status == AssignmentStatus.Active && (!a.EndDate.HasValue || a.EndDate.Value.Date >= effDate))
                        .ToList();
                    foreach (var a in activeAssignments)
                    {
                        a.EndDate = effDate;
                        a.Status = AssignmentStatus.Ended;
                        a.UpdatedAt = DateTime.UtcNow;
                        a.UpdatedBy = actor;
                        a.Notes = string.IsNullOrWhiteSpace(a.Notes)
                            ? $"Unassigned during prolonged {dto.NewStatus} grounding ({effDate:yyyy-MM-dd})."
                            : $"{a.Notes}; Unassigned during prolonged {dto.NewStatus} grounding ({effDate:yyyy-MM-dd}).";
                    }
                }

                // Auto-create or link an active Off-Road / Downtime entry in Maintenance & Downtime
                VehicleDowntime? linkedDowntime = null;
                if (dto.LinkedDowntimeId.HasValue)
                {
                    linkedDowntime = await _dbContext.VehicleDowntimes
                        .FirstOrDefaultAsync(d => d.Id == dto.LinkedDowntimeId.Value && d.VehicleId == dto.VehicleId);
                }
                linkedDowntime ??= await _dbContext.VehicleDowntimes
                    .FirstOrDefaultAsync(d => d.VehicleId == dto.VehicleId && d.Status == "Active" && d.StartDate.Date <= effDate);

                if (linkedDowntime == null)
                {
                    _dbContext.VehicleDowntimes.Add(new VehicleDowntime
                    {
                        VehicleId = dto.VehicleId,
                        StartDate = effDate,
                        DowntimeType = groundingType,
                        Reason = reasonText,
                        Status = "Active",
                        IsPartialDay = false
                    });
                }

                // Pause daily remittance target on effDate (ExpectedAmount = 0, Exempted) and mark shifts VehicleOffRoad
                var effRemit = await _dbContext.DailyRemittances
                    .Include(r => r.DriverShifts)
                    .FirstOrDefaultAsync(r => r.VehicleId == dto.VehicleId && r.RemittanceDate == effDate);

                if (effRemit != null)
                {
                    if (effRemit.CachedAllocatedAmount == 0m && effRemit.ActualRemittedAmount == 0m)
                    {
                        effRemit.ExpectedAmount = 0m;
                        effRemit.Status = DailyRemittanceStatus.Exempted;
                        effRemit.UpdatedAt = DateTime.UtcNow;
                    }
                    foreach (var sh in effRemit.DriverShifts)
                    {
                        sh.ScheduleStatus = ScheduleStatus.VehicleOffRoad;
                        sh.OccurrenceReason = $"{groundingType}: {reasonText}";
                        sh.IndicativeTarget = 0m;
                    }
                }
                else
                {
                    var activeDrivers = vehicle.Assignments
                        .Where(a => a.Status == AssignmentStatus.Active)
                        .OrderBy(a => a.IsCoDriver)
                        .ThenBy(a => a.StartDate)
                        .ToList();
                    var newRemit = new DailyRemittance
                    {
                        VehicleId = dto.VehicleId,
                        DriverId = activeDrivers.FirstOrDefault()?.DriverId,
                        RemittanceDate = effDate,
                        OriginalTarget = vehicle.ExpectedDailyRemittance,
                        ExpectedAmount = 0m,
                        Status = DailyRemittanceStatus.Exempted,
                        DayStatus = DailyRemittanceDayStatus.Open
                    };
                    foreach (var a in activeDrivers)
                    {
                        newRemit.DriverShifts.Add(new DailyRemittanceDriverShift
                        {
                            DriverId = a.DriverId,
                            ScheduleStatus = ScheduleStatus.VehicleOffRoad,
                            OccurrenceReason = $"{groundingType}: {reasonText}",
                            IndicativeTarget = 0m
                        });
                    }
                    _dbContext.DailyRemittances.Add(newRemit);
                }
                // Note: 2120 tomorrow prepayments are held in place (never consumed while grounded),
                // and prior unpaid arrears + 1130 driver loans remain untouched and collectible.
            }
            // 3. Legacy Inactive transition: gracefully end active assignments
            else if (dto.NewStatus == VehicleStatus.Inactive)
            {
                var activeAssignments = vehicle.Assignments
                    .Where(a => a.Status == AssignmentStatus.Active && (!a.EndDate.HasValue || a.EndDate.Value.Date >= effDate))
                    .ToList();
                foreach (var a in activeAssignments)
                {
                    var priorDay = effDate.AddDays(-1);
                    a.EndDate = priorDay >= a.StartDate.Date ? priorDay : a.StartDate.Date;
                    a.Status = AssignmentStatus.Ended;
                    a.UpdatedAt = DateTime.UtcNow;
                    a.UpdatedBy = actor;
                }
            }

            await _dbContext.SaveChangesAsync();

            var auditDesc = (oldStatus is VehicleStatus.Decommissioned or VehicleStatus.Sold && dto.NewStatus == VehicleStatus.Active)
                ? $"Reactivated from {oldStatus} to Active via Owner override effective {effDate:yyyy-MM-dd}. Previous driver is NOT restored; owner must explicitly assign a driver. Reason: {dto.Reason ?? "Not specified"}"
                : $"Status changed from {oldStatus} to {dto.NewStatus} effective {effDate:yyyy-MM-dd}. Changed By: {actor}. Reason: {dto.Reason ?? "Not specified"}";

            string metaJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                Category = "Fleet & Vehicles",
                vehicle.RegistrationNumber,
                BeforeStatus = oldStatus.ToString(),
                AfterStatus = dto.NewStatus.ToString(),
                EffectiveDate = effDate.ToString("yyyy-MM-dd"),
                Reason = dto.Reason,
                UnassignedDriver = dto.UnassignDriver,
                OwnerOverride = dto.AllowOwnerOverride,
                Actor = actor
            });

            await _auditService.LogAsync(
                action: "VehicleStatusChanged",
                entity: "Vehicle",
                entityId: vehicle.Id.ToString(),
                oldValue: oldStatus.ToString(),
                newValue: dto.NewStatus.ToString(),
                description: auditDesc,
                performedBy: actor,
                metadataJson: metaJson);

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

    public async Task<Result<VehicleDisposalImpactDto>> GetVehicleDisposalImpactAsync(int vehicleId, DateOnly? saleDate = null)
    {
        var vehicle = await _dbContext.Vehicles
            .AsNoTracking()
            .Include(v => v.Assignments)
                .ThenInclude(a => a.Driver)
            .FirstOrDefaultAsync(v => v.Id == vehicleId);

        if (vehicle == null)
            return Result<VehicleDisposalImpactDto>.Failure("Vehicle not found.");

        var todayEat = DateOnly.FromDateTime(BusinessTime.GetCurrentBusinessDateEat());
        var effectiveSaleDate = saleDate ?? todayEat;
        var saleDateTime = effectiveSaleDate.ToDateTime(TimeOnly.MinValue);

        var activeAssignments = vehicle.Assignments
            .Where(a => a.Status == AssignmentStatus.Active)
            .OrderBy(a => a.IsCoDriver)
            .ThenBy(a => a.StartDate)
            .ToList();
        var activeDriverIds = activeAssignments.Select(a => a.DriverId).Distinct().ToList();
        var primaryAssignment = activeAssignments.FirstOrDefault();

        // Open pre-sale remittance arrears on this vehicle (dated before saleDate)
        var openRemittances = await _dbContext.DailyRemittances
            .AsNoTracking()
            .Include(r => r.Allocations)
            .Include(r => r.Adjustments)
            .Where(r => r.VehicleId == vehicleId
                     && r.RemittanceDate < saleDateTime
                     && r.Status != DailyRemittanceStatus.Exempted
                     && r.Status != DailyRemittanceStatus.PendingHolidayDecision
                     && !r.IsHolidayDecisionPending
                     && r.Status != DailyRemittanceStatus.FullyPaid
                     && r.Status != DailyRemittanceStatus.Overpaid)
            .ToListAsync();

        var unpaidPreSale = openRemittances
            .Select(r => r.GetAuthoritativeBalance())
            .Where(b => b > 0m)
            .ToList();
        decimal openArrearsKes = unpaidPreSale.Sum();

        // Active 1130 driver loans for currently assigned driver(s)
        decimal activeDriverLoanKes = activeDriverIds.Count > 0
            ? await _dbContext.DriverLoans
                .AsNoTracking()
                .Where(l => activeDriverIds.Contains(l.DriverId) && l.Status == LoanStatus.Active && l.OutstandingPrincipal > 0m)
                .SumAsync(l => (decimal?)l.OutstandingPrincipal) ?? 0m
            : 0m;

        // Held 2120 tomorrow prepayments for this vehicle
        decimal heldPrepayments2120Kes = await _dbContext.VehiclePrepayments
            .AsNoTracking()
            .Where(p => p.VehicleId == vehicleId && p.LiabilityBalance > 0m)
            .SumAsync(p => (decimal?)p.LiabilityBalance) ?? 0m;

        // Future scheduled maintenance, downtime, and unworked daily targets on or after saleDate
        int futureMaintCount = await _dbContext.MaintenanceRecords
            .AsNoTracking()
            .CountAsync(m => m.VehicleId == vehicleId
                          && m.Status == MaintenanceStatus.Scheduled
                          && (m.ServiceDate >= saleDateTime || (m.ImpactStartDate != null && m.ImpactStartDate >= saleDateTime)));

        int futureDowntimeCount = await _dbContext.VehicleDowntimes
            .AsNoTracking()
            .CountAsync(d => d.VehicleId == vehicleId
                          && (d.Status == "Scheduled" || d.Status == "Active")
                          && d.StartDate >= saleDateTime);

        int futureTargetsCount = await _dbContext.DailyRemittances
            .AsNoTracking()
            .CountAsync(r => r.VehicleId == vehicleId
                          && r.RemittanceDate >= saleDateTime
                          && r.CachedAllocatedAmount == 0m
                          && r.ActualRemittedAmount == 0m
                          && r.Status != DailyRemittanceStatus.Exempted);

        var transferVehicles = await _dbContext.Vehicles
            .AsNoTracking()
            .Include(v => v.Assignments)
                .ThenInclude(a => a.Driver)
            .Where(v => v.Id != vehicleId && v.Status == VehicleStatus.Active)
            .OrderBy(v => v.RegistrationNumber)
            .ToListAsync();

        var transferDtos = transferVehicles.Select(v => new VehicleTransferTargetDto(
            v.Id,
            v.RegistrationNumber,
            v.Assignments.Where(a => a.Status == AssignmentStatus.Active).Select(a => a.Driver?.FullName).FirstOrDefault()
        )).ToList();

        return Result<VehicleDisposalImpactDto>.Success(new VehicleDisposalImpactDto(
            VehicleId: vehicle.Id,
            RegistrationNumber: vehicle.RegistrationNumber,
            CurrentStatus: vehicle.Status,
            ProposedSaleDateEat: effectiveSaleDate,
            ActiveDriverId: primaryAssignment?.DriverId,
            ActiveDriverName: primaryAssignment?.Driver?.FullName,
            OpenRemittanceArrearsKes: openArrearsKes,
            OpenArrearsCount: unpaidPreSale.Count,
            ActiveDriverLoan1130Kes: activeDriverLoanKes,
            HeldPrepayments2120Kes: heldPrepayments2120Kes,
            FutureScheduledMaintenanceCount: futureMaintCount,
            FutureScheduledDowntimeCount: futureDowntimeCount,
            FutureDailyTargetsCount: futureTargetsCount,
            EligibleTransferVehicles: transferDtos
        ));
    }

    public async Task<Result<DisposeVehicleResultDto>> DisposeVehicleAsync(
        int vehicleId,
        DisposeVehicleRequestDto dto,
        string actorUserId,
        string actorUserName)
    {
        var vehicle = await _dbContext.Vehicles
            .Include(v => v.Assignments)
            .FirstOrDefaultAsync(v => v.Id == vehicleId);

        if (vehicle == null)
            return Result<DisposeVehicleResultDto>.Failure("Vehicle not found.");

        var targetStatus = dto.TargetStatus is VehicleStatus.Decommissioned or VehicleStatus.Sold
            ? dto.TargetStatus
            : VehicleStatus.Sold;

        if (vehicle.Status == targetStatus)
            return Result<DisposeVehicleResultDto>.Failure($"Vehicle '{vehicle.RegistrationNumber}' is already marked as {targetStatus}.");

        if (dto.SalePriceKes.HasValue && dto.SalePriceKes.Value < 0m)
            return Result<DisposeVehicleResultDto>.Failure("Sale price cannot be negative.");

        var saleDateTime = dto.SaleDate.ToDateTime(TimeOnly.MinValue);

        // Enforce closed accounting period lock on SaleDate
        bool isClosedPeriod = await _dbContext.AccountingPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed
                        && p.StartDate <= saleDateTime
                        && p.EndDate >= saleDateTime);
        if (isClosedPeriod)
        {
            return Result<DisposeVehicleResultDto>.Failure(
                $"Cannot mark vehicle as sold on {dto.SaleDate:yyyy-MM-dd} because that date falls inside a closed accounting period.");
        }

        // Pre-flight check on active 2120 prepayments
        var activePrepayments = await _dbContext.VehiclePrepayments
            .Include(p => p.Movements)
            .Where(p => p.VehicleId == vehicleId && p.LiabilityBalance > 0m)
            .OrderBy(p => p.CreatedAt)
            .ToListAsync();

        decimal totalPrepayment2120 = activePrepayments.Sum(p => p.LiabilityBalance);
        Vehicle? transferTarget = null;
        if (totalPrepayment2120 > 0m)
        {
            if (dto.Prepayment2120Handling == Prepayment2120HandlingMode.None)
            {
                return Result<DisposeVehicleResultDto>.Failure(
                    $"Vehicle holds KES {totalPrepayment2120:N2} in active Tomorrow Prepayments (GL 2120). Choose how to handle them (ApplyToArrears, TransferToNewVehicle, or RefundToDriver).");
            }

            if (dto.Prepayment2120Handling == Prepayment2120HandlingMode.TransferToNewVehicle)
            {
                if (!dto.TargetVehicleId.HasValue || dto.TargetVehicleId.Value == vehicleId)
                    return Result<DisposeVehicleResultDto>.Failure("A valid active target vehicle is required when transferring GL 2120 prepayments.");

                transferTarget = await _dbContext.Vehicles.FirstOrDefaultAsync(v => v.Id == dto.TargetVehicleId.Value);
                if (transferTarget == null || transferTarget.Status != VehicleStatus.Active)
                    return Result<DisposeVehicleResultDto>.Failure("Target vehicle for prepayment transfer must exist and be Active.");
            }
        }

        string safeActorName = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        string safeActorId = string.IsNullOrWhiteSpace(actorUserId) ? safeActorName : actorUserId.Trim();

        await using var tx = _dbContext.Database.IsRelational()
            ? await _dbContext.Database.BeginTransactionAsync()
            : null;

        try
        {
            string previousStatus = vehicle.Status.ToString();

            // 1. Capture active drivers & active 1130 driver loans (preserved untouched!)
            var activeAssignments = vehicle.Assignments
                .Where(a => a.Status == AssignmentStatus.Active)
                .ToList();
            var activeDriverIds = activeAssignments.Select(a => a.DriverId).Distinct().ToList();

            decimal activeDriverLoan1130Preserved = activeDriverIds.Count > 0
                ? await _dbContext.DriverLoans
                    .AsNoTracking()
                    .Where(l => activeDriverIds.Contains(l.DriverId) && l.Status == LoanStatus.Active && l.OutstandingPrincipal > 0m)
                    .SumAsync(l => (decimal?)l.OutstandingPrincipal) ?? 0m
                : 0m;

            // 2. Retire Vehicle (never hard-delete)
            vehicle.Status = targetStatus;
            vehicle.SaleDate = dto.SaleDate;
            vehicle.DisposedAtUtc = DateTime.UtcNow;
            vehicle.SalePriceKes = targetStatus == VehicleStatus.Sold ? dto.SalePriceKes : null;
            vehicle.BuyerName = targetStatus == VehicleStatus.Sold && !string.IsNullOrWhiteSpace(dto.BuyerName) ? dto.BuyerName.Trim() : null;
            vehicle.DisposalReference = string.IsNullOrWhiteSpace(dto.DisposalReference) ? null : dto.DisposalReference.Trim();
            vehicle.DisposedByUserId = safeActorId;
            if (!string.IsNullOrWhiteSpace(dto.Notes))
            {
                string saleNote = $"[{targetStatus} {dto.SaleDate:yyyy-MM-dd}] {dto.Notes.Trim()}";
                vehicle.Notes = string.IsNullOrWhiteSpace(vehicle.Notes) ? saleNote : $"{vehicle.Notes}\n{saleNote}";
            }
            vehicle.UpdatedAt = DateTime.UtcNow;

            // 3. Unassign active drivers on prior day (so they are unassigned on SaleDate; driver loans 1130 remain untouched)
            var priorDay = saleDateTime.AddDays(-1);
            foreach (var assignment in activeAssignments)
            {
                assignment.Status = AssignmentStatus.Ended;
                assignment.EndDate = priorDay >= assignment.StartDate.Date ? priorDay : assignment.StartDate.Date;
                assignment.UpdatedAt = DateTime.UtcNow;
            }

            // 4. Clean up future unworked items on or after SaleDate
            var futureMaintenance = await _dbContext.MaintenanceRecords
                .Where(m => m.VehicleId == vehicleId
                         && m.Status == MaintenanceStatus.Scheduled
                         && (m.ServiceDate >= saleDateTime || (m.ImpactStartDate != null && m.ImpactStartDate >= saleDateTime)))
                .ToListAsync();
            foreach (var m in futureMaintenance)
            {
                m.Status = MaintenanceStatus.Cancelled;
                m.Notes = string.IsNullOrWhiteSpace(m.Notes)
                    ? $"Cancelled automatically on vehicle sale ({dto.SaleDate:yyyy-MM-dd})."
                    : $"{m.Notes} | Cancelled on vehicle sale ({dto.SaleDate:yyyy-MM-dd}).";
                m.UpdatedAt = DateTime.UtcNow;
            }

            var futureDowntimes = await _dbContext.VehicleDowntimes
                .Where(d => d.VehicleId == vehicleId
                         && (d.Status == "Scheduled" || d.Status == "Active")
                         && d.StartDate >= saleDateTime)
                .ToListAsync();
            foreach (var dt in futureDowntimes)
            {
                dt.Status = "Cancelled";
                dt.ResolutionNotes = $"Cancelled automatically on vehicle sale ({dto.SaleDate:yyyy-MM-dd}).";
                dt.UpdatedAt = DateTime.UtcNow;
            }

            var futureRemittances = await _dbContext.DailyRemittances
                .Include(r => r.Allocations)
                .Include(r => r.DriverShifts)
                .Where(r => r.VehicleId == vehicleId && r.RemittanceDate >= saleDateTime)
                .ToListAsync();

            int voidedFutureRemittancesCount = 0;
            foreach (var rem in futureRemittances)
            {
                bool hasCashOrAllocations = rem.CachedAllocatedAmount > 0m
                    || rem.ActualRemittedAmount > 0m
                    || rem.Allocations.Any(a => a.Status == PaymentAllocationStatus.Active);
                if (!hasCashOrAllocations)
                {
                    if (rem.Status != DailyRemittanceStatus.Exempted || rem.ExpectedAmount > 0m)
                    {
                        rem.ExpectedAmount = 0m;
                        rem.Status = DailyRemittanceStatus.Exempted;
                        rem.DayStatus = DailyRemittanceDayStatus.Closed;
                        rem.UpdatedAt = DateTime.UtcNow;
                        voidedFutureRemittancesCount++;
                    }
                    foreach (var sh in rem.DriverShifts)
                    {
                        sh.ScheduleStatus = ScheduleStatus.Cancelled;
                        sh.OccurrenceReason = $"Vehicle sold on {dto.SaleDate:yyyy-MM-dd}";
                        sh.IndicativeTarget = 0m;
                    }
                }
            }

            // 5. Handle 2120 Tomorrow Prepayments inside the same transaction
            decimal handledPrepaymentKes = 0m;
            string prepaymentActionLabel = totalPrepayment2120 > 0m
                ? dto.Prepayment2120Handling.ToString()
                : "None";

            if (totalPrepayment2120 > 0m)
            {
                // Release any applied balance on unworked future dates back to AvailableAmount first
                foreach (var prep in activePrepayments)
                {
                    if (prep.AppliedAmount > 0m)
                    {
                        decimal released = prep.AppliedAmount;
                        prep.AvailableAmount += released;
                        prep.AppliedAmount = 0m;
                        prep.RecalculateStatusAndLiability();
                        prep.Version++;
                        _dbContext.PrepaymentMovements.Add(new PrepaymentMovement
                        {
                            VehiclePrepaymentId = prep.Id,
                            MovementSequence = prep.Movements.Count + 1,
                            MovementType = PrepaymentMovementType.ReleasedFromAllocation,
                            Amount = released,
                            AvailableAfter = prep.AvailableAmount,
                            AppliedAfter = prep.AppliedAmount,
                            RecognizedAfter = prep.RecognizedAmount,
                            RefundedAfter = prep.RefundedAmount,
                            ReversedAfter = prep.ReversedAmount,
                            LiabilityAfter = prep.LiabilityBalance,
                            MovementDate = DateTime.UtcNow,
                            EffectiveOperatingDate = saleDateTime,
                            Explanation = $"Released future prepayment allocation upon sale of {vehicle.RegistrationNumber}.",
                            Actor = safeActorName
                        });
                    }
                }

                if (dto.Prepayment2120Handling == Prepayment2120HandlingMode.ApplyToArrears)
                {
                    // FIFO oldest open pre-sale arrears on this vehicle (and active driver's other arrears if any remain)
                    var openPreSaleRemittances = await _dbContext.DailyRemittances
                        .Include(r => r.Allocations)
                        .Include(r => r.Adjustments)
                        .Where(r => r.VehicleId == vehicleId
                                 && r.RemittanceDate < saleDateTime
                                 && r.Status != DailyRemittanceStatus.Exempted
                                 && r.Status != DailyRemittanceStatus.PendingHolidayDecision
                                 && !r.IsHolidayDecisionPending
                                 && r.Status != DailyRemittanceStatus.FullyPaid
                                 && r.Status != DailyRemittanceStatus.Overpaid)
                        .OrderBy(r => r.RemittanceDate)
                        .ThenBy(r => r.Id)
                        .ToListAsync();

                    foreach (var prep in activePrepayments)
                    {
                        int seq = prep.Movements.Count + 1;
                        foreach (var rem in openPreSaleRemittances)
                        {
                            if (prep.AvailableAmount <= 0m) break;
                            decimal bal = rem.GetAuthoritativeBalance();
                            if (bal <= 0m) continue;

                            decimal applyAmt = Math.Min(prep.AvailableAmount, bal);
                            prep.AvailableAmount -= applyAmt;
                            prep.RecognizedAmount += applyAmt;
                            prep.RecalculateStatusAndLiability();
                            prep.Version++;
                            handledPrepaymentKes += applyAmt;

                            if (prep.SourcePaymentId.HasValue)
                            {
                                _dbContext.PaymentAllocations.Add(new PaymentAllocation
                                {
                                    PaymentId = prep.SourcePaymentId.Value,
                                    DailyRemittanceId = rem.Id,
                                    VehiclePrepaymentId = prep.Id,
                                    AllocatedAmount = applyAmt,
                                    AllocationDate = DateTime.UtcNow,
                                    Status = PaymentAllocationStatus.Active,
                                    Notes = $"Applied from GL 2120 prepayment {prep.PrepaymentReference} on sale of {vehicle.RegistrationNumber}."
                                });
                            }

                            rem.CachedAllocatedAmount += applyAmt;
                            rem.ActualRemittedAmount += applyAmt;
                            rem.Status = rem.GetAuthoritativeBalance() <= 0m
                                ? DailyRemittanceStatus.FullyPaid
                                : DailyRemittanceStatus.Underpaid;
                            rem.UpdatedAt = DateTime.UtcNow;

                            _dbContext.PrepaymentMovements.Add(new PrepaymentMovement
                            {
                                VehiclePrepaymentId = prep.Id,
                                MovementSequence = ++seq,
                                MovementType = PrepaymentMovementType.RevenueRecognized,
                                Amount = applyAmt,
                                AvailableAfter = prep.AvailableAmount,
                                AppliedAfter = prep.AppliedAmount,
                                RecognizedAfter = prep.RecognizedAmount,
                                RefundedAfter = prep.RefundedAmount,
                                ReversedAfter = prep.ReversedAmount,
                                LiabilityAfter = prep.LiabilityBalance,
                                DebitAccountCode = AccountingCodes.VehiclePrepaymentLiability,
                                CreditAccountCode = AccountingCodes.OperatingRemittanceRevenue,
                                MovementDate = DateTime.UtcNow,
                                EffectiveOperatingDate = rem.RemittanceDate,
                                RelatedDailyRemittanceId = rem.Id,
                                Explanation = $"Applied GL 2120 prepayment to pre-sale arrears on {vehicle.RegistrationNumber} ({rem.RemittanceDate:yyyy-MM-dd}).",
                                Actor = safeActorName
                            });

                            if (_journalService != null)
                            {
                                var jRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                                    AccountingDate: saleDateTime,
                                    Description: $"Apply GL 2120 prepayment {prep.PrepaymentReference} to arrears on sale of {vehicle.RegistrationNumber}",
                                    SourceType: AccountingSourceType.PrepaymentMaturity,
                                    SourceRecordId: $"VEH-DISPOSE-PREPAY-{prep.Id}-{rem.Id}",
                                    Lines:
                                    [
                                        new JournalLineInputDto(AccountingCodes.VehiclePrepaymentLiability, applyAmt, 0m, "Clear prepayment liability on vehicle sale", vehicleId, rem.DriverId),
                                        new JournalLineInputDto(AccountingCodes.OperatingRemittanceRevenue, 0m, applyAmt, "Recognize remittance revenue on vehicle sale", vehicleId, rem.DriverId)
                                    ],
                                    IdempotencyKey: $"VEH-DISPOSE-PREPAY-{vehicleId}-{prep.Id}-{rem.Id}"), safeActorName);
                                if (!jRes.IsSuccess)
                                    throw new InvalidOperationException($"Failed to post prepayment application journal: {jRes.ErrorMessage}");
                            }
                        }
                    }
                }
                else if (dto.Prepayment2120Handling == Prepayment2120HandlingMode.TransferToNewVehicle && transferTarget != null)
                {
                    foreach (var prep in activePrepayments)
                    {
                        decimal transferAmt = prep.LiabilityBalance;
                        if (transferAmt <= 0m) continue;

                        prep.VehicleId = transferTarget.Id;
                        prep.Notes = string.IsNullOrWhiteSpace(prep.Notes)
                            ? $"Transferred from sold vehicle {vehicle.RegistrationNumber} to {transferTarget.RegistrationNumber} on {dto.SaleDate:yyyy-MM-dd}."
                            : $"{prep.Notes} | Transferred from {vehicle.RegistrationNumber} to {transferTarget.RegistrationNumber} on {dto.SaleDate:yyyy-MM-dd}.";
                        prep.Version++;
                        prep.UpdatedAt = DateTime.UtcNow;
                        handledPrepaymentKes += transferAmt;

                        _dbContext.PrepaymentMovements.Add(new PrepaymentMovement
                        {
                            VehiclePrepaymentId = prep.Id,
                            MovementSequence = prep.Movements.Count + 1,
                            MovementType = PrepaymentMovementType.BalanceCorrection,
                            Amount = transferAmt,
                            AvailableAfter = prep.AvailableAmount,
                            AppliedAfter = prep.AppliedAmount,
                            RecognizedAfter = prep.RecognizedAmount,
                            RefundedAfter = prep.RefundedAmount,
                            ReversedAfter = prep.ReversedAmount,
                            LiabilityAfter = prep.LiabilityBalance,
                            DebitAccountCode = AccountingCodes.VehiclePrepaymentLiability,
                            CreditAccountCode = AccountingCodes.VehiclePrepaymentLiability,
                            MovementDate = DateTime.UtcNow,
                            EffectiveOperatingDate = saleDateTime,
                            Explanation = $"Transferred GL 2120 prepayment from sold vehicle {vehicle.RegistrationNumber} to active vehicle {transferTarget.RegistrationNumber}.",
                            Actor = safeActorName
                        });
                    }
                    prepaymentActionLabel = $"TransferToNewVehicle ({transferTarget.RegistrationNumber})";
                }
                else if (dto.Prepayment2120Handling == Prepayment2120HandlingMode.RefundToDriver)
                {
                    string liquidAccountCode = AccountingCodes.ResolveCashOrBankAccount(dto.RefundMethod);
                    foreach (var prep in activePrepayments)
                    {
                        decimal refundAmt = prep.AvailableAmount;
                        if (refundAmt <= 0m) continue;

                        prep.AvailableAmount = 0m;
                        prep.RefundedAmount += refundAmt;
                        prep.RecalculateStatusAndLiability();
                        prep.Version++;
                        prep.UpdatedAt = DateTime.UtcNow;
                        handledPrepaymentKes += refundAmt;

                        _dbContext.PrepaymentMovements.Add(new PrepaymentMovement
                        {
                            VehiclePrepaymentId = prep.Id,
                            MovementSequence = prep.Movements.Count + 1,
                            MovementType = PrepaymentMovementType.RefundIssued,
                            Amount = refundAmt,
                            AvailableAfter = prep.AvailableAmount,
                            AppliedAfter = prep.AppliedAmount,
                            RecognizedAfter = prep.RecognizedAmount,
                            RefundedAfter = prep.RefundedAmount,
                            ReversedAfter = prep.ReversedAmount,
                            LiabilityAfter = prep.LiabilityBalance,
                            DebitAccountCode = AccountingCodes.VehiclePrepaymentLiability,
                            CreditAccountCode = liquidAccountCode,
                            MovementDate = DateTime.UtcNow,
                            EffectiveOperatingDate = saleDateTime,
                            Explanation = $"Refunded GL 2120 prepayment via {dto.RefundMethod} upon sale of {vehicle.RegistrationNumber}.",
                            Actor = safeActorName
                        });

                        if (_journalService != null)
                        {
                            var jRes = await _journalService.PostJournalAsync(new PostJournalRequestDto(
                                AccountingDate: saleDateTime,
                                Description: $"Refund GL 2120 prepayment {prep.PrepaymentReference} via {dto.RefundMethod} on sale of {vehicle.RegistrationNumber}",
                                SourceType: AccountingSourceType.PrepaymentRefund,
                                SourceRecordId: $"VEH-DISPOSE-REFUND-{prep.Id}",
                                Lines:
                                [
                                    new JournalLineInputDto(AccountingCodes.VehiclePrepaymentLiability, refundAmt, 0m, "Clear prepayment liability on vehicle sale refund", vehicleId, prep.DriverId),
                                    new JournalLineInputDto(liquidAccountCode, 0m, refundAmt, $"Prepayment refund outflow ({dto.RefundMethod})", vehicleId, prep.DriverId)
                                ],
                                IdempotencyKey: $"VEH-DISPOSE-REFUND-{vehicleId}-{prep.Id}"), safeActorName);
                            if (!jRes.IsSuccess)
                                throw new InvalidOperationException($"Failed to post prepayment refund journal: {jRes.ErrorMessage}");
                        }
                    }
                    prepaymentActionLabel = $"RefundToDriver ({dto.RefundMethod})";
                }
            }

            await _dbContext.SaveChangesAsync();

            // 6. Compute remaining open pre-sale arrears carried forward (after any ApplyToArrears)
            var remainingPreSaleRemittances = await _dbContext.DailyRemittances
                .AsNoTracking()
                .Include(r => r.Allocations)
                .Include(r => r.Adjustments)
                .Where(r => r.VehicleId == vehicleId
                         && r.RemittanceDate < saleDateTime
                         && r.Status != DailyRemittanceStatus.Exempted
                         && r.Status != DailyRemittanceStatus.PendingHolidayDecision
                         && !r.IsHolidayDecisionPending
                         && r.Status != DailyRemittanceStatus.FullyPaid
                         && r.Status != DailyRemittanceStatus.Overpaid)
                .ToListAsync();
            decimal openArrearsCarriedForwardKes = remainingPreSaleRemittances
                .Sum(r => Math.Max(0m, r.GetAuthoritativeBalance()));

            // 7. Categorized Audit Log entry under Fleet & Vehicles
            string auditMeta = System.Text.Json.JsonSerializer.Serialize(new
            {
                Category = "Fleet & Vehicles",
                vehicle.RegistrationNumber,
                SaleDate = dto.SaleDate.ToString("yyyy-MM-dd"),
                dto.SalePriceKes,
                vehicle.BuyerName,
                vehicle.DisposalReference,
                OpenArrearsCarriedForwardKes = openArrearsCarriedForwardKes,
                ActiveDriverLoan1130PreservedKes = activeDriverLoan1130Preserved,
                Prepayment2120HandledKes = handledPrepaymentKes,
                Prepayment2120Action = prepaymentActionLabel,
                CancelledMaintenanceCount = futureMaintenance.Count,
                CancelledDowntimeCount = futureDowntimes.Count,
                VoidedFutureRemittancesCount = voidedFutureRemittancesCount,
                ActorUserId = safeActorId,
                ActorUserName = safeActorName
            });

            await _auditService.LogAsync(
                action: "VehicleDisposed",
                entity: "Vehicle",
                entityId: vehicle.Id.ToString(),
                oldValue: previousStatus,
                newValue: $"Sold ({dto.SaleDate:yyyy-MM-dd})",
                description: $"Vehicle '{vehicle.RegistrationNumber}' marked as Sold on {dto.SaleDate:yyyy-MM-dd}" +
                             (dto.SalePriceKes.HasValue ? $" for KES {dto.SalePriceKes.Value:N2}" : "") +
                             (!string.IsNullOrWhiteSpace(vehicle.BuyerName) ? $" to {vehicle.BuyerName}" : "") +
                             $". Open arrears carried forward: KES {openArrearsCarriedForwardKes:N2}. GL 2120 action: {prepaymentActionLabel}.",
                performedBy: safeActorName,
                metadataJson: auditMeta);

            if (tx != null)
                await tx.CommitAsync();

            return Result<DisposeVehicleResultDto>.Success(new DisposeVehicleResultDto(
                VehicleId: vehicle.Id,
                RegistrationNumber: vehicle.RegistrationNumber,
                SaleDate: dto.SaleDate,
                SalePriceKes: vehicle.SalePriceKes,
                BuyerName: vehicle.BuyerName,
                UnassignedAssignmentsCount: activeAssignments.Count,
                OpenArrearsCarriedForwardKes: openArrearsCarriedForwardKes,
                ActiveDriverLoan1130PreservedKes: activeDriverLoan1130Preserved,
                Prepayment2120HandledKes: handledPrepaymentKes,
                Prepayment2120Action: prepaymentActionLabel,
                CancelledMaintenanceCount: futureMaintenance.Count,
                CancelledDowntimeCount: futureDowntimes.Count,
                VoidedFutureRemittancesCount: voidedFutureRemittancesCount
            ));
        }
        catch (Exception ex)
        {
            if (tx != null)
                await tx.RollbackAsync();
            return Result<DisposeVehicleResultDto>.Failure($"Vehicle disposal failed and was rolled back: {ex.Message}");
        }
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

    public async Task<Result<ReverseVehicleDisposalResultDto>> ReverseVehicleDisposalAsync(
        int vehicleId,
        ReverseVehicleDisposalRequestDto dto,
        string actorUserId,
        string actorUserName)
    {
        if (dto == null || string.IsNullOrWhiteSpace(dto.Reason))
            return Result<ReverseVehicleDisposalResultDto>.Failure("A plain-English reason is required to reverse a vehicle disposal.");

        var vehicle = await _dbContext.Vehicles
            .Include(v => v.Assignments)
            .FirstOrDefaultAsync(v => v.Id == vehicleId);

        if (vehicle == null)
            return Result<ReverseVehicleDisposalResultDto>.Failure($"Vehicle with ID {vehicleId} not found.");

        if (vehicle.Status != VehicleStatus.Sold && vehicle.Status != VehicleStatus.Decommissioned)
            return Result<ReverseVehicleDisposalResultDto>.Failure(
                $"Vehicle '{vehicle.RegistrationNumber}' is currently '{vehicle.Status}'. Only Sold or Decommissioned vehicles can have their disposal reversed.");

        var effDate = dto.EffectiveDate == default
            ? BusinessTime.GetCurrentBusinessDateEat()
            : dto.EffectiveDate.ToDateTime(TimeOnly.MinValue);

        bool isClosedPeriod = await _dbContext.AccountingPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed
                        && p.StartDate <= effDate
                        && p.EndDate >= effDate);
        if (isClosedPeriod)
        {
            return Result<ReverseVehicleDisposalResultDto>.Failure(
                $"Cannot reverse disposal on {effDate:yyyy-MM-dd} because that date falls inside a closed accounting period. Choose an effective date in an open period.");
        }

        var previousStatus = vehicle.Status;
        var priorSaleDate = vehicle.SaleDate;
        var priorSalePrice = vehicle.SalePriceKes;
        var priorBuyer = vehicle.BuyerName;
        var priorDisposedAtUtc = vehicle.DisposedAtUtc;
        var priorDisposedBy = vehicle.DisposedByUserId;
        var actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var reason = dto.Reason.Trim();
        var todayEat = BusinessTime.GetCurrentBusinessDateEat();
        var nowEat = DateTime.UtcNow.AddHours(3);

        var isRelational = _dbContext.Database.IsRelational();
        using var transaction = isRelational ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            var warnings = new List<string>();

            // 1. Restore vehicle to Active & clear active disposal fields (disposal event stays in audit history)
            vehicle.Status = VehicleStatus.Active;
            vehicle.SaleDate = null;
            vehicle.SalePriceKes = null;
            vehicle.BuyerName = null;
            vehicle.DisposalReference = null;
            vehicle.DisposedAtUtc = null;
            vehicle.DisposedByUserId = null;
            vehicle.UpdatedAt = DateTime.UtcNow;

            // 2. Keep driver unassigned by default so we never silently pull a driver off another vehicle
            bool hasActiveDriver = vehicle.Assignments.Any(a => a.Status == AssignmentStatus.Active);
            if (!hasActiveDriver)
            {
                warnings.Add("Driver assignment remains unassigned. Assign a driver from Vehicle Details or Drivers before shifts begin.");
            }

            // 3. Warn about 2120 prepayment handling performed during disposal
            var disposalWindowStart = priorSaleDate.HasValue
                ? priorSaleDate.Value.ToDateTime(TimeOnly.MinValue).AddDays(-1)
                : (priorDisposedAtUtc?.Date.AddDays(-1) ?? todayEat.AddDays(-30));

            var prepaymentAdjustments = await _dbContext.VehiclePrepayments
                .AsNoTracking()
                .Where(vp => vp.VehicleId == vehicleId
                          && vp.UpdatedAt >= disposalWindowStart
                          && (vp.RefundedAmount > 0m || vp.AppliedAmount > 0m || vp.ReversedAmount > 0m))
                .CountAsync();

            if (prepaymentAdjustments > 0)
            {
                warnings.Add($"{prepaymentAdjustments} prepayment (GL 2120) movement(s) occurred around disposal (applied to arrears, transferred, or refunded). Review the Prepayments ledger separately if any adjustment is needed.");
            }

            // 4. Warn about cancelled future maintenance items
            var cancelledMaint = await _dbContext.MaintenanceRecords
                .AsNoTracking()
                .Where(m => m.VehicleId == vehicleId && m.Status == MaintenanceStatus.Cancelled && m.ServiceDate >= disposalWindowStart)
                .CountAsync();

            if (cancelledMaint > 0)
            {
                warnings.Add($"{cancelledMaint} maintenance record(s) were cancelled during disposal and were not automatically re-scheduled. Re-schedule any still-needed workshop jobs manually.");
            }

            // 5. Resume daily remittance target generation from EffectiveDate onward (up to today EAT)
            int resumedTargets = 0;
            if (effDate <= todayEat && vehicle.ExpectedDailyRemittance > 0m)
            {
                var closedPeriods = await _dbContext.AccountingPeriods
                    .AsNoTracking()
                    .Where(p => p.Status == AccountingPeriodStatus.Closed)
                    .Select(p => new { p.StartDate, p.EndDate })
                    .ToListAsync();

                var existingDates = await _dbContext.DailyRemittances
                    .Where(r => r.VehicleId == vehicleId && r.RemittanceDate >= effDate && r.RemittanceDate <= todayEat)
                    .Select(r => r.RemittanceDate.Date)
                    .ToListAsync();
                var existingSet = new HashSet<DateTime>(existingDates);

                // Cap retroactive daily-row backfill to 31 days to avoid unintended bulk creation
                var startGen = (todayEat - effDate).TotalDays > 31 ? todayEat.AddDays(-31) : effDate;
                for (var d = startGen; d <= todayEat; d = d.AddDays(1))
                {
                    if (existingSet.Contains(d)) continue;
                    if (closedPeriods.Any(p => p.StartDate <= d && p.EndDate >= d)) continue;

                    _dbContext.DailyRemittances.Add(new DailyRemittance
                    {
                        VehicleId = vehicleId,
                        DriverId = null,
                        RemittanceDate = d,
                        OriginalTarget = vehicle.ExpectedDailyRemittance,
                        ExpectedAmount = vehicle.ExpectedDailyRemittance,
                        Status = DailyRemittanceStatus.Pending,
                        DayStatus = DailyRemittanceDayStatus.Open
                    });
                    resumedTargets++;
                }
            }

            await _dbContext.SaveChangesAsync();

            string beforeVal = $"Status={previousStatus}, SaleDate={priorSaleDate?.ToString("yyyy-MM-dd") ?? "None"}, SalePriceKES={priorSalePrice?.ToString("N2") ?? "0"}, Buyer={priorBuyer ?? "None"}, DisposedBy={priorDisposedBy ?? "Unknown"}";
            string afterVal = $"Status=Active, EffectiveDate={effDate:yyyy-MM-dd}, DriverUnassigned={!hasActiveDriver}, ResumedTargets={resumedTargets}";

            await _auditService.LogAsync(
                action: "VehicleDisposalReversed",
                entity: "Vehicle",
                entityId: vehicle.Id.ToString(),
                oldValue: beforeVal,
                newValue: afterVal,
                description: $"[Fleet & Vehicles] Disposal reversed for {vehicle.RegistrationNumber} by {actor} at {nowEat:yyyy-MM-dd HH:mm} EAT. Effective: {effDate:yyyy-MM-dd}. Reason: {reason}",
                performedBy: actor);

            if (transaction != null)
                await transaction.CommitAsync();

            return Result<ReverseVehicleDisposalResultDto>.Success(new ReverseVehicleDisposalResultDto(
                VehicleId: vehicle.Id,
                RegistrationNumber: vehicle.RegistrationNumber,
                PreviousStatus: previousStatus.ToString(),
                NewStatus: vehicle.Status.ToString(),
                EffectiveDate: DateOnly.FromDateTime(effDate),
                DriverUnassigned: !hasActiveDriver,
                ResumedRemittanceTargetsCount: resumedTargets,
                Warnings: warnings
            ));
        }
        catch (Exception ex)
        {
            if (transaction != null)
                await transaction.RollbackAsync();
            return Result<ReverseVehicleDisposalResultDto>.Failure($"Failed to reverse vehicle disposal: {ex.Message}");
        }
    }

    public async Task<Result<ReverseVehicleDowntimeResultDto>> ReverseVehicleDowntimeAsync(
        int downtimeId,
        ReverseVehicleDowntimeRequestDto dto,
        string actorUserName)
    {
        if (dto == null || string.IsNullOrWhiteSpace(dto.Reason))
            return Result<ReverseVehicleDowntimeResultDto>.Failure("A plain-English reason is required to reverse a grounding record.");

        var downtime = await _dbContext.VehicleDowntimes
            .Include(d => d.Vehicle)
            .FirstOrDefaultAsync(d => d.Id == downtimeId);

        if (downtime == null)
            return Result<ReverseVehicleDowntimeResultDto>.Failure($"Vehicle downtime record #{downtimeId} not found.");

        if (string.Equals(downtime.Status, "Reversed", StringComparison.OrdinalIgnoreCase))
            return Result<ReverseVehicleDowntimeResultDto>.Failure($"Vehicle downtime record #{downtimeId} has already been reversed.");

        var vehicle = downtime.Vehicle;
        var actor = string.IsNullOrWhiteSpace(actorUserName) ? "Owner" : actorUserName.Trim();
        var reason = dto.Reason.Trim();
        var todayEat = BusinessTime.GetCurrentBusinessDateEat();
        var nowUtc = DateTime.UtcNow;
        var nowEat = nowUtc.AddHours(3);

        var rangeStart = downtime.StartDate.Date;
        var rangeEnd = (downtime.EndDate?.Date ?? todayEat);
        if (rangeEnd < rangeStart) rangeEnd = rangeStart;

        var isRelational = _dbContext.Database.IsRelational();
        using var transaction = isRelational ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            string prevDowntimeStatus = downtime.Status;
            var prevVehicleStatus = vehicle.Status;
            var warnings = new List<string>();

            // 1. Mark erroneous downtime record as Reversed (never hard-delete)
            downtime.Status = "Reversed";
            downtime.ReversedAtUtc = nowUtc;
            downtime.ReversedBy = actor;
            downtime.ReversalReason = reason;
            downtime.UpdatedAt = nowUtc;

            // 2. Restore affected DailyRemittance & DailyRemittanceDriverShift rows unless closed/settled
            var closedPeriods = await _dbContext.AccountingPeriods
                .AsNoTracking()
                .Where(p => p.Status == AccountingPeriodStatus.Closed)
                .Select(p => new { p.StartDate, p.EndDate })
                .ToListAsync();

            var affectedRemittances = await _dbContext.DailyRemittances
                .Include(r => r.DriverShifts)
                .Where(r => r.VehicleId == downtime.VehicleId
                         && r.RemittanceDate >= rangeStart
                         && r.RemittanceDate <= rangeEnd)
                .ToListAsync();

            int restoredRemittances = 0;
            int restoredShifts = 0;
            int skippedClosedOrSettled = 0;

            foreach (var rem in affectedRemittances)
            {
                bool inClosedPeriod = closedPeriods.Any(p => p.StartDate <= rem.RemittanceDate && p.EndDate >= rem.RemittanceDate);
                bool alreadySettled = rem.CachedAllocatedAmount > 0m
                                   || rem.ActualRemittedAmount > 0m
                                   || rem.DayStatus == DailyRemittanceDayStatus.Closed;

                if (inClosedPeriod || alreadySettled)
                {
                    skippedClosedOrSettled++;
                    continue;
                }

                decimal baseTarget = rem.OriginalTarget > 0m ? rem.OriginalTarget : vehicle.ExpectedDailyRemittance;
                bool remModified = false;

                if (rem.Status == DailyRemittanceStatus.Exempted || rem.ExpectedAmount != baseTarget)
                {
                    rem.ExpectedAmount = baseTarget;
                    rem.Status = DailyRemittanceStatus.Pending;
                    rem.UpdatedAt = nowUtc;
                    restoredRemittances++;
                    remModified = true;
                }

                var offRoadShifts = rem.DriverShifts
                    .Where(s => s.ScheduleStatus == ScheduleStatus.VehicleOffRoad)
                    .ToList();

                if (offRoadShifts.Count > 0)
                {
                    decimal perShift = Math.Round(baseTarget / offRoadShifts.Count, 2, MidpointRounding.AwayFromZero);
                    for (int i = 0; i < offRoadShifts.Count; i++)
                    {
                        offRoadShifts[i].ScheduleStatus = ScheduleStatus.Scheduled;
                        offRoadShifts[i].OccurrenceReason = null;
                        offRoadShifts[i].IndicativeTarget = i == offRoadShifts.Count - 1
                            ? baseTarget - (perShift * (offRoadShifts.Count - 1))
                            : perShift;
                        restoredShifts++;
                    }
                    if (!remModified)
                    {
                        rem.UpdatedAt = nowUtc;
                    }
                }
            }

            if (skippedClosedOrSettled > 0)
            {
                warnings.Add($"{skippedClosedOrSettled} affected date(s) were skipped because they are already settled or inside a closed accounting period.");
            }

            // 3. Restore Vehicle.Status to Active if no other active grounding remains
            bool otherActiveGrounding = await _dbContext.VehicleDowntimes
                .AnyAsync(d => d.VehicleId == downtime.VehicleId
                            && d.Id != downtime.Id
                            && (d.Status == "Active" || d.Status == "Scheduled"));

            if (!otherActiveGrounding && vehicle.Status is VehicleStatus.UnderMaintenance or VehicleStatus.Impounded)
            {
                vehicle.Status = VehicleStatus.Active;
                vehicle.UpdatedAt = nowUtc;
            }
            else if (otherActiveGrounding)
            {
                warnings.Add($"Vehicle {vehicle.RegistrationNumber} remains '{vehicle.Status}' because another active grounding record still exists.");
            }

            await _dbContext.SaveChangesAsync();

            await _auditService.LogAsync(
                action: "GroundingReversed",
                entity: "VehicleDowntime",
                entityId: downtime.Id.ToString(),
                oldValue: $"DowntimeStatus={prevDowntimeStatus}, VehicleStatus={prevVehicleStatus}, Type={downtime.DowntimeType}, Range={rangeStart:yyyy-MM-dd}..{rangeEnd:yyyy-MM-dd}",
                newValue: $"DowntimeStatus=Reversed, VehicleStatus={vehicle.Status}, RestoredRemittances={restoredRemittances}, RestoredShifts={restoredShifts}, Skipped={skippedClosedOrSettled}",
                description: $"[Fleet & Vehicles] Erroneous grounding #{downtime.Id} ({downtime.DowntimeType}) reversed for {vehicle.RegistrationNumber} by {actor} at {nowEat:yyyy-MM-dd HH:mm} EAT. Reason: {reason}",
                performedBy: actor);

            if (transaction != null)
                await transaction.CommitAsync();

            return Result<ReverseVehicleDowntimeResultDto>.Success(new ReverseVehicleDowntimeResultDto(
                DowntimeId: downtime.Id,
                VehicleId: vehicle.Id,
                RegistrationNumber: vehicle.RegistrationNumber,
                DowntimeStatus: downtime.Status,
                VehicleStatus: vehicle.Status.ToString(),
                RestoredShiftsCount: restoredShifts,
                RestoredRemittancesCount: restoredRemittances,
                SkippedClosedOrSettledCount: skippedClosedOrSettled,
                Warnings: warnings
            ));
        }
        catch (Exception ex)
        {
            if (transaction != null)
                await transaction.RollbackAsync();
            return Result<ReverseVehicleDowntimeResultDto>.Failure($"Failed to reverse grounding record: {ex.Message}");
        }
    }
}
