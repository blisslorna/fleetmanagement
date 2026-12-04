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

public class DailyRemittanceService(
    FleetLedgerDbContext dbContext,
    IDriverAssignmentService assignmentService,
    IAuditService auditService) : IDailyRemittanceService
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IDriverAssignmentService _assignmentService = assignmentService;
    private readonly IAuditService _auditService = auditService;

    /// <summary>
    /// Generates or fetches daily remittances for all vehicles for the specified date.
    /// Sole Authoritative Target Architecture:
    /// 1. Vehicle.ExpectedDailyRemittance is the sole standard daily target.
    /// 2. DailyRemittanceAdjustment is the only authorized date-specific target adjustment.
    /// 3. Route.StandardDailyTarget and DriverAssignment.DailyTarget do not participate in target calculation.
    /// 4. A zero Vehicle.ExpectedDailyRemittance is a valid 0m target on an active revenue vehicle (not Exempted).
    /// </summary>
    public Task<IReadOnlyList<RemittanceItemDto>> GetOrCreateDailyRemittancesForDateAsync(DateTime date)
        => GetOrCreateDailyRemittancesForDateAsync(date, respectVehicleInceptionDate: false);

    public async Task<IReadOnlyList<RemittanceItemDto>> GetOrCreateDailyRemittancesForDateAsync(DateTime date, bool respectVehicleInceptionDate)
    {
        var targetDate = date.Date;
        var targetDateOnly = DateOnly.FromDateTime(targetDate);

        var matchedHoliday = await _dbContext.PublicHolidays
            .AsNoTracking()
            .Where(h => h.Date == targetDateOnly ||
                        (h.IsRecurringAnnual && h.Date.Month == targetDateOnly.Month && h.Date.Day == targetDateOnly.Day))
            .OrderByDescending(h => h.Date == targetDateOnly)
            .FirstOrDefaultAsync();
        bool isPublicHoliday = matchedHoliday != null;
        string? holidayName = matchedHoliday?.Name;

        var allVehicles = await _dbContext.Vehicles
            .Include(v => v.Route)
            .OrderBy(v => v.RegistrationNumber)
            .ToListAsync();

        var existingRemittances = await _dbContext.DailyRemittances
            .Include(dr => dr.Vehicle)
                .ThenInclude(v => v.Route)
            .Include(dr => dr.Driver)
            .Include(dr => dr.Allocations)
            .Include(dr => dr.Adjustments)
            .Include(dr => dr.DriverShifts)
                .ThenInclude(ds => ds.Driver)
            .Where(dr => dr.RemittanceDate == targetDate)
            .ToListAsync();

        var existingMap = existingRemittances.ToDictionary(dr => dr.VehicleId);
        bool hasNew = false;

        foreach (var vehicle in allVehicles)
        {
            var nextDay = targetDate.AddDays(1);
            var activeAssignments = await _dbContext.DriverVehicleAssignments
                .Include(a => a.Driver)
                .Where(a => a.VehicleId == vehicle.Id
                         && a.StartDate < nextDay
                         && (a.EndDate == null || a.EndDate >= targetDate)
                         && a.Status == AssignmentStatus.Active)
                .OrderBy(a => a.StartDate)
                .ToListAsync();

            bool isNonRevenue = string.Equals(vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase);
            decimal baseTarget = isNonRevenue ? 0m : Math.Max(0m, vehicle.ExpectedDailyRemittance);

            bool isExempt = vehicle.Status == VehicleStatus.Inactive
                         || vehicle.Status == VehicleStatus.UnderMaintenance
                         || vehicle.Status == VehicleStatus.Suspended
                         || vehicle.Status == VehicleStatus.Decommissioned
                         || vehicle.Status == VehicleStatus.Sold;
            string? vehicleOffRoadReason = isExempt ? $"Vehicle {vehicle.RegistrationNumber} Off-Road ({vehicle.Status})" : null;

            bool allDriversRoutineDayOff = activeAssignments.Count > 0 && activeAssignments.All(a => a.Driver?.RoutineDayOff.HasValue == true && a.Driver.RoutineDayOff.Value == targetDate.DayOfWeek);
            if (allDriversRoutineDayOff || isPublicHoliday)
            {
                isExempt = true;
            }

            var dayStatus = targetDate >= DateTime.UtcNow.Date ? DailyRemittanceDayStatus.Open : DailyRemittanceDayStatus.Closed;
            var initialStatus = (isExempt || isNonRevenue)
                ? DailyRemittanceStatus.Exempted
                : (baseTarget == 0m ? DailyRemittanceStatus.FullyPaid : (dayStatus == DailyRemittanceDayStatus.Open ? DailyRemittanceStatus.Pending : DailyRemittanceStatus.Underpaid));

            string? remittanceNotes = isPublicHoliday
                ? $"Exempted: Public Holiday ({holidayName})"
                : (vehicleOffRoadReason != null
                    ? $"Exempted: {vehicleOffRoadReason}"
                    : (allDriversRoutineDayOff ? $"Exempted: Driver routine rest day ({targetDate.DayOfWeek})" : (isNonRevenue ? "Personal / Non-Revenue vehicle (No remittance expected)" : null)));

            if (!existingMap.TryGetValue(vehicle.Id, out var remittance))
            {
                if (respectVehicleInceptionDate && vehicle.CreatedAt > DateTime.MinValue.AddDays(1))
                {
                    var utcCreated = vehicle.CreatedAt.Kind == DateTimeKind.Local
                        ? vehicle.CreatedAt.ToUniversalTime()
                        : DateTime.SpecifyKind(vehicle.CreatedAt, DateTimeKind.Utc);
                    var vehicleInceptionDate = BusinessTime.ToBusinessDateEat(utcCreated);
                    if (targetDate < vehicleInceptionDate && activeAssignments.Count == 0)
                    {
                        continue;
                    }
                }

                var newRemittance = new DailyRemittance
                {
                    VehicleId = vehicle.Id,
                    Vehicle = vehicle,
                    DriverId = activeAssignments.Count > 0 ? activeAssignments[0].DriverId : null,
                    Driver = activeAssignments.Count > 0 ? activeAssignments[0].Driver : null,
                    RemittanceDate = targetDate,
                    OriginalTarget = isExempt ? 0m : baseTarget,
                    ExpectedAmount = isExempt ? 0m : baseTarget,
                    DayStatus = dayStatus,
                    Status = initialStatus,
                    Notes = remittanceNotes,
                    CachedAllocatedAmount = 0m
                };

                // Populate driver shifts with intelligent routine day off and vehicle occurrence detection
                foreach (var a in activeAssignments)
                {
                    bool isRoutineDayOff = a.Driver?.RoutineDayOff.HasValue == true && a.Driver.RoutineDayOff.Value == targetDate.DayOfWeek;
                    var shiftStatus = isRoutineDayOff ? ScheduleStatus.DayOff : (vehicleOffRoadReason != null ? ScheduleStatus.Cancelled : ScheduleStatus.Scheduled);
                    var shiftType = isRoutineDayOff ? ShiftType.DayOff : a.ShiftType;
                    var notes = isRoutineDayOff ? $"Routine rest day ({targetDate.DayOfWeek})" : vehicleOffRoadReason;

                    newRemittance.DriverShifts.Add(new DailyRemittanceDriverShift
                    {
                        DailyRemittanceId = newRemittance.Id,
                        DriverId = a.DriverId,
                        Driver = a.Driver!,
                        ShiftType = shiftType,
                        ScheduleStatus = shiftStatus,
                        IndicativeTarget = (isRoutineDayOff || isExempt) ? 0m : baseTarget,
                        IsDayOff = isRoutineDayOff,
                        DayOffType = isRoutineDayOff ? "Routine" : null,
                        OccurrenceReason = vehicleOffRoadReason,
                        Notes = notes,
                        IsReplacementDriver = a.IsCoDriver
                    });
                }

                _dbContext.DailyRemittances.Add(newRemittance);
                existingRemittances.Add(newRemittance);
                hasNew = true;
            }
            else
            {
                // Remittance exists, ensure driver shifts are initialized if empty
                if (remittance.DriverShifts.Count == 0 && activeAssignments.Count > 0)
                {
                    foreach (var a in activeAssignments)
                    {
                        bool isRoutineDayOff = a.Driver?.RoutineDayOff.HasValue == true && a.Driver.RoutineDayOff.Value == targetDate.DayOfWeek;
                        var shiftStatus = isRoutineDayOff ? ScheduleStatus.DayOff : (vehicleOffRoadReason != null ? ScheduleStatus.Cancelled : ScheduleStatus.Scheduled);
                        var shiftType = isRoutineDayOff ? ShiftType.DayOff : a.ShiftType;
                        var notes = isRoutineDayOff ? $"Routine rest day ({targetDate.DayOfWeek})" : (vehicleOffRoadReason ?? (isPublicHoliday ? $"Public Holiday: {holidayName}" : null));

                        var shift = new DailyRemittanceDriverShift
                        {
                            DailyRemittanceId = remittance.Id,
                            DriverId = a.DriverId,
                            Driver = a.Driver!,
                            ShiftType = shiftType,
                            ScheduleStatus = shiftStatus,
                            IndicativeTarget = (isRoutineDayOff || isExempt) ? 0m : baseTarget,
                            IsDayOff = isRoutineDayOff,
                            DayOffType = isRoutineDayOff ? "Routine" : null,
                            OccurrenceReason = vehicleOffRoadReason,
                            Notes = notes,
                            IsReplacementDriver = a.IsCoDriver
                        };
                        remittance.DriverShifts.Add(shift);
                        _dbContext.DailyRemittanceDriverShifts.Add(shift);
                    }
                    hasNew = true;
                }

                if (isPublicHoliday && (remittance.Status != DailyRemittanceStatus.Exempted || remittance.ExpectedAmount != 0m))
                {
                    remittance.ExpectedAmount = 0m;
                    remittance.Status = DailyRemittanceStatus.Exempted;
                    remittance.Notes = $"Exempted: Public Holiday ({holidayName})";
                    foreach (var sh in remittance.DriverShifts)
                    {
                        sh.IndicativeTarget = 0m;
                    }
                    hasNew = true;
                }
            }
        }

        if (hasNew)
        {
            try
            {
                await _dbContext.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Concurrently created or updated by another request; detach and reload authoritative entities
                _dbContext.ChangeTracker.Clear();
                existingRemittances = await _dbContext.DailyRemittances
                    .Include(r => r.Vehicle)
                    .Include(r => r.DriverShifts)
                        .ThenInclude(ds => ds.Driver)
                    .Include(r => r.Allocations)
                        .ThenInclude(a => a.Payment)
                    .Include(r => r.Adjustments)
                    .Where(r => r.RemittanceDate == targetDate)
                    .ToListAsync();
            }
        }

        // Fetch allocations made from payments on this date that settled prior arrears
        var priorArrearsAllocations = await _dbContext.PaymentAllocations
            .Include(a => a.Payment)
            .Include(a => a.DailyRemittance)
            .Where(a => a.Status == PaymentAllocationStatus.Active
                     && a.Payment.PaymentDate.Date == targetDate
                     && a.DailyRemittance.RemittanceDate < targetDate)
            .GroupBy(a => a.Payment.VehicleId)
            .Select(g => new { VehicleId = g.Key, Total = g.Sum(a => a.AllocatedAmount) })
            .ToDictionaryAsync(x => x.VehicleId, x => x.Total);

        bool hasStatusChange = false;
        var todayDate = DateTime.UtcNow.Date;
        foreach (var r in existingRemittances)
        {
            bool allShiftsDayOff = r.DriverShifts.Count > 0 && r.DriverShifts.All(s => s.IsDayOff);
            bool allShiftsCancelledByOccurrence = r.DriverShifts.Count > 0 && r.DriverShifts.All(s => s.ScheduleStatus == ScheduleStatus.Cancelled && !string.IsNullOrEmpty(s.OccurrenceReason));
            bool hasVehicleExemptionNote = r.Notes != null && (r.Notes.StartsWith("Exempted:") || r.Notes.Contains("Non-Revenue"));

            if ((allShiftsDayOff || allShiftsCancelledByOccurrence) && (r.Status != DailyRemittanceStatus.Exempted || r.ExpectedAmount != 0m))
            {
                r.Status = DailyRemittanceStatus.Exempted;
                r.ExpectedAmount = 0m;
                if (allShiftsDayOff && (string.IsNullOrWhiteSpace(r.Notes) || !r.Notes.Contains("Day Off")))
                {
                    r.Notes = string.IsNullOrWhiteSpace(r.Notes)
                        ? "Exempted: Driver(s) on Day Off"
                        : $"{r.Notes}; Driver(s) on Day Off";
                }
                hasStatusChange = true;
            }
            else if (!allShiftsDayOff && !allShiftsCancelledByOccurrence && !hasVehicleExemptionNote && r.Status == DailyRemittanceStatus.Exempted && r.DriverShifts.Any(s => !s.IsDayOff && s.ScheduleStatus != ScheduleStatus.Cancelled))
            {
                r.Status = DailyRemittanceStatus.Pending;
                r.RecalculateStatus();
                hasStatusChange = true;
            }

            if (targetDate == todayDate && allShiftsCancelledByOccurrence && r.Vehicle != null && r.Vehicle.Status == VehicleStatus.Active)
            {
                string occReason = r.DriverShifts.FirstOrDefault()?.OccurrenceReason ?? "";
                r.Vehicle.Status = occReason.Contains("Impound", StringComparison.OrdinalIgnoreCase)
                    ? VehicleStatus.Suspended
                    : VehicleStatus.UnderMaintenance;
                hasStatusChange = true;
            }
        }
        if (hasStatusChange)
        {
            await _dbContext.SaveChangesAsync();
        }

        return [.. existingRemittances.Select(r =>
        {
            decimal priorArrearsSettled = priorArrearsAllocations.TryGetValue(r.VehicleId, out var val) ? val : 0m;
            decimal totalAdjustments = r.Adjustments?.Sum(a => a.AmountAdjustment) ?? 0m;
            decimal effectiveTarget = r.GetEffectiveTarget();
            decimal authoritativeReceived = r.GetAuthoritativeAllocatedAmount();
            decimal balance = r.GetAuthoritativeBalance();
            decimal surplus = r.GetAuthoritativeSurplus();

            string? driverDisplay;
            if (r.DriverShifts.Count > 1)
            {
                driverDisplay = string.Join(", ", r.DriverShifts.Select(s => s.Driver != null 
                    ? (s.IsDayOff ? $"{s.Driver.FullName} (Off)" : $"{s.Driver.FullName} ({s.ShiftType})") 
                    : "Driver"));
            }
            else
            {
                driverDisplay = r.DriverShifts.FirstOrDefault()?.Driver?.FullName ?? r.Driver?.FullName;
            }

            var shiftDtos = r.DriverShifts.Select(s => new DriverShiftDto(
                Id: s.Id,
                DailyRemittanceId: s.DailyRemittanceId,
                DriverId: s.DriverId,
                DriverName: s.Driver?.FullName ?? $"Driver {s.DriverId}",
                ShiftType: s.ShiftType,
                StartTime: s.StartTime,
                EndTime: s.EndTime,
                IndicativeTarget: s.IndicativeTarget,
                IsDayOff: s.IsDayOff,
                IsReplacementDriver: s.IsReplacementDriver,
                Notes: s.Notes
            )).ToList();

            return new RemittanceItemDto(
                Id: r.Id,
                VehicleId: r.VehicleId,
                VehicleRegistration: r.Vehicle.RegistrationNumber,
                DriverId: r.DriverId,
                DriverName: driverDisplay,
                RouteName: r.Vehicle.Route?.RouteName,
                RemittanceDate: r.RemittanceDate,
                DayStatus: r.DayStatus,
                OriginalTarget: r.OriginalTarget,
                EffectiveTarget: effectiveTarget,
                TotalAdjustments: totalAdjustments,
                AuthoritativeReceivedAmount: authoritativeReceived,
                OutstandingDeficit: balance,
                DailySurplus: surplus,
                AllocatedToPriorArrears: priorArrearsSettled,
                Status: r.Status,
                Notes: r.Notes,
                DriverShifts: shiftDtos
            );
        }).OrderBy(r => r.VehicleRegistration)];
    }

    /// <summary>
    /// Aggregates fleet KPIs for the date.
    /// Collection rate safely excludes exempt vehicles in the denominator:
    /// Collection Rate = (Total Allocated / Total Effective Target of Non-Exempt) * 100.
    /// </summary>
    public Task<FleetDailySummaryDto> GetFleetDailySummaryAsync(DateTime date)
        => GetFleetDailySummaryAsync(date, respectVehicleInceptionDate: false);

    public async Task<FleetDailySummaryDto> GetFleetDailySummaryAsync(DateTime date, bool respectVehicleInceptionDate)
    {
        var items = await GetOrCreateDailyRemittancesForDateAsync(date, respectVehicleInceptionDate);

        var operatingItems = items.Where(i => i.Status != DailyRemittanceStatus.Exempted).ToList();
        decimal totalEffectiveTarget = operatingItems.Sum(i => i.EffectiveTarget);
        decimal totalAllocated = operatingItems.Sum(i => i.AuthoritativeReceivedAmount);
        decimal totalDeficit = operatingItems.Sum(i => i.OutstandingDeficit);
        decimal totalSurplus = operatingItems.Sum(i => i.DailySurplus);

        decimal collectionRate = totalEffectiveTarget > 0m
            ? Math.Min(100m, (totalAllocated / totalEffectiveTarget) * 100m)
            : (operatingItems.Count != 0 ? 100m : 0m);

        var dayStatus = items.Count > 0
            ? items[0].DayStatus
            : (date.Date >= DateTime.UtcNow.Date ? DailyRemittanceDayStatus.Open : DailyRemittanceDayStatus.Closed);

        return new FleetDailySummaryDto(
            Date: date.Date,
            DayStatus: dayStatus,
            TotalEffectiveTarget: totalEffectiveTarget,
            TotalAllocatedRemittance: totalAllocated,
            TotalDeficit: totalDeficit,
            TotalSurplus: totalSurplus,
            CollectionRatePercent: Math.Round(collectionRate, 2),
            ActiveVehiclesCount: operatingItems.Count,
            FullyPaidCount: items.Count(i => i.Status == DailyRemittanceStatus.FullyPaid),
            UnderpaidCount: items.Count(i => i.Status == DailyRemittanceStatus.Underpaid),
            PendingCount: items.Count(i => i.Status == DailyRemittanceStatus.Pending),
            OverpaidCount: items.Count(i => i.Status == DailyRemittanceStatus.Overpaid),
            ExemptedCount: items.Count(i => i.Status == DailyRemittanceStatus.Exempted)
        );
    }

    public async Task<Result<RemittanceDetailDto>> GetRemittanceDetailAsync(int remittanceId)
    {
        var remittance = await _dbContext.DailyRemittances
            .Include(dr => dr.Vehicle)
                .ThenInclude(v => v.Route)
            .Include(dr => dr.Driver)
            .Include(dr => dr.Adjustments)
            .Include(dr => dr.DriverShifts)
                .ThenInclude(ds => ds.Driver)
            .Include(dr => dr.Allocations)
                .ThenInclude(a => a.Payment)
            .FirstOrDefaultAsync(dr => dr.Id == remittanceId);

        if (remittance == null)
            return Result<RemittanceDetailDto>.Failure("Remittance record not found.");

        var totalAdjustments = remittance.Adjustments.Sum(a => a.AmountAdjustment);
        var effectiveTarget = remittance.GetEffectiveTarget();
        var received = remittance.GetAuthoritativeAllocatedAmount();
        var balance = remittance.GetAuthoritativeBalance();
        var surplus = remittance.GetAuthoritativeSurplus();

        var shiftDtos = remittance.DriverShifts.Select(s => new DriverShiftDto(
            Id: s.Id,
            DailyRemittanceId: s.DailyRemittanceId,
            DriverId: s.DriverId,
            DriverName: s.Driver?.FullName ?? $"Driver {s.DriverId}",
            ShiftType: s.ShiftType,
            StartTime: s.StartTime,
            EndTime: s.EndTime,
            IndicativeTarget: s.IndicativeTarget,
            IsDayOff: s.IsDayOff,
            IsReplacementDriver: s.IsReplacementDriver,
            Notes: s.Notes
        )).ToList();

        string? driverDisplay;
        if (remittance.DriverShifts.Count > 1)
        {
            driverDisplay = string.Join(", ", remittance.DriverShifts.Select(s => s.Driver != null 
                ? (s.IsDayOff ? $"{s.Driver.FullName} (Off)" : $"{s.Driver.FullName} ({s.ShiftType})") 
                : "Driver"));
        }
        else
        {
            driverDisplay = remittance.DriverShifts.FirstOrDefault()?.Driver?.FullName ?? remittance.Driver?.FullName;
        }

        var item = new RemittanceItemDto(
            Id: remittance.Id,
            VehicleId: remittance.VehicleId,
            VehicleRegistration: remittance.Vehicle.RegistrationNumber,
            DriverId: remittance.DriverId,
            DriverName: driverDisplay,
            RouteName: remittance.Vehicle.Route?.RouteName,
            RemittanceDate: remittance.RemittanceDate,
            DayStatus: remittance.DayStatus,
            OriginalTarget: remittance.OriginalTarget,
            EffectiveTarget: effectiveTarget,
            TotalAdjustments: totalAdjustments,
            AuthoritativeReceivedAmount: received,
            OutstandingDeficit: balance,
            DailySurplus: surplus,
            AllocatedToPriorArrears: 0m,
            Status: remittance.Status,
            Notes: remittance.Notes,
            DriverShifts: shiftDtos
        );

        var allocs = remittance.Allocations
            .OrderByDescending(a => a.AllocationDate)
            .Select(a => new RemittanceAllocationItemDto(
                AllocationId: a.Id,
                PaymentId: a.PaymentId,
                PaymentDate: a.Payment?.PaymentDate ?? a.AllocationDate,
                SourceType: PaymentSourceType.BankStatement,
                AllocatedAmount: a.AllocatedAmount,
                Status: a.Status,
                Notes: a.Notes,
                CreatedAt: a.AllocationDate,
                ReversedAt: a.ReversedAt,
                ReversedBy: a.ReversedBy,
                ReversalReason: a.ReversalReason
            )).ToList();

        var adjustments = remittance.Adjustments
            .OrderByDescending(a => a.AdjustedAt)
            .Select(a => new DailyRemittanceAdjustmentDto(
                Id: a.Id,
                AmountAdjustment: a.AmountAdjustment,
                Reason: a.Reason,
                AdjustedBy: a.AdjustedBy,
                AdjustedAt: a.AdjustedAt
            )).ToList();

        return Result<RemittanceDetailDto>.Success(new RemittanceDetailDto(item, allocs, adjustments, shiftDtos));
    }

    public async Task<IReadOnlyList<RemittanceItemDto>> GetVehicleRemittanceHistoryAsync(int vehicleId, DateTime startDate, DateTime endDate)
    {
        var start = startDate.Date;
        var end = endDate.Date;

        var list = await _dbContext.DailyRemittances
            .Include(dr => dr.Vehicle)
                .ThenInclude(v => v.Route)
            .Include(dr => dr.Driver)
            .Include(dr => dr.DriverShifts)
                .ThenInclude(ds => ds.Driver)
            .Include(dr => dr.Allocations)
            .Include(dr => dr.Adjustments)
            .Where(dr => dr.VehicleId == vehicleId && dr.RemittanceDate >= start && dr.RemittanceDate <= end)
            .OrderBy(dr => dr.RemittanceDate)
            .ToListAsync();

        return [.. list.Select(r =>
        {
            string? driverDisplay;
            if (r.DriverShifts.Count > 1)
            {
                driverDisplay = string.Join(", ", r.DriverShifts.Select(s => s.Driver != null 
                    ? (s.IsDayOff ? $"{s.Driver.FullName} (Off)" : $"{s.Driver.FullName} ({s.ShiftType})") 
                    : "Driver"));
            }
            else
            {
                driverDisplay = r.DriverShifts.FirstOrDefault()?.Driver?.FullName ?? r.Driver?.FullName;
            }

            var shiftDtos = r.DriverShifts.Select(s => new DriverShiftDto(
                Id: s.Id,
                DailyRemittanceId: s.DailyRemittanceId,
                DriverId: s.DriverId,
                DriverName: s.Driver?.FullName ?? $"Driver {s.DriverId}",
                ShiftType: s.ShiftType,
                StartTime: s.StartTime,
                EndTime: s.EndTime,
                IndicativeTarget: s.IndicativeTarget,
                IsDayOff: s.IsDayOff,
                IsReplacementDriver: s.IsReplacementDriver,
                Notes: s.Notes
            )).ToList();

            return new RemittanceItemDto(
                Id: r.Id,
                VehicleId: r.VehicleId,
                VehicleRegistration: r.Vehicle.RegistrationNumber,
                DriverId: r.DriverId,
                DriverName: driverDisplay,
                RouteName: r.Vehicle.Route?.RouteName,
                RemittanceDate: r.RemittanceDate,
                DayStatus: r.DayStatus,
                OriginalTarget: r.OriginalTarget,
                EffectiveTarget: r.GetEffectiveTarget(),
                TotalAdjustments: r.Adjustments.Sum(a => a.AmountAdjustment),
                AuthoritativeReceivedAmount: r.GetAuthoritativeAllocatedAmount(),
                OutstandingDeficit: r.GetAuthoritativeBalance(),
                DailySurplus: r.GetAuthoritativeSurplus(),
                AllocatedToPriorArrears: 0m,
                Status: r.Status,
                Notes: r.Notes,
                DriverShifts: shiftDtos
            );
        })];
    }

    /// <summary>
    /// Configures or updates driver shifts for an operating day.
    /// Combined active shift targets cannot exceed the vehicle's effective target.
    /// </summary>
    public async Task<Result<RemittanceDetailDto>> ConfigureDailyShiftsAsync(ConfigureDailyShiftsDto dto)
    {
        if (dto.Shifts == null || dto.Shifts.Count == 0)
            return Result<RemittanceDetailDto>.Failure("At least one shift configuration is required.");

        var remittance = await _dbContext.DailyRemittances
            .Include(dr => dr.Vehicle)
                .ThenInclude(v => v.Route)
            .Include(dr => dr.Driver)
            .Include(dr => dr.Adjustments)
            .Include(dr => dr.DriverShifts)
                .ThenInclude(ds => ds.Driver)
            .Include(dr => dr.Allocations)
                .ThenInclude(a => a.Payment)
            .FirstOrDefaultAsync(dr => dr.Id == dto.RemittanceId);

        if (remittance == null)
            return Result<RemittanceDetailDto>.Failure("Remittance record not found.");

        // Shifts are preserved for operational scheduling, shift times, and payment identification.
        // Invariant: Do not divide the vehicle target among drivers or create individual financial obligations.

        // Validate drivers exist
        var driverIds = dto.Shifts.Select(s => s.DriverId).Distinct().ToList();
        var existingDrivers = await _dbContext.Drivers
            .Where(d => driverIds.Contains(d.Id))
            .ToDictionaryAsync(d => d.Id);

        foreach (var id in driverIds)
        {
            if (!existingDrivers.ContainsKey(id))
            {
                return Result<RemittanceDetailDto>.Failure($"Driver ID {id} does not exist.");
            }
        }

        // Check for duplicate driver in the same list
        if (dto.Shifts.GroupBy(s => s.DriverId).Any(g => g.Count() > 1))
        {
            return Result<RemittanceDetailDto>.Failure("Duplicate driver assignments in shift schedule.");
        }

        var baseVehicleTarget = remittance.OriginalTarget > 0m
            ? remittance.OriginalTarget
            : Math.Max(0m, remittance.Vehicle?.ExpectedDailyRemittance ?? 0m);
        var effectiveVehicleTarget = Math.Max(0m, baseVehicleTarget + (remittance.Adjustments?.Sum(a => a.AmountAdjustment) ?? 0m));

        if (dto.Shifts.Any(s => s.IndicativeTarget < 0m))
        {
            return Result<RemittanceDetailDto>.Failure("Driver shift indicative target cannot be negative.");
        }

        var activeShiftInputs = dto.Shifts.Where(s => !s.IsDayOff).ToList();
        decimal totalExplicitPortions = activeShiftInputs
            .Where(s => s.IndicativeTarget > 0m)
            .Sum(s => s.IndicativeTarget);

        if (totalExplicitPortions > effectiveVehicleTarget)
        {
            return Result<RemittanceDetailDto>.Failure(
                $"Combined driver shift indicative targets (KES {totalExplicitPortions:N2}) exceeds vehicle target (KES {effectiveVehicleTarget:N2}).");
        }

        // Remove old shifts
        if (remittance.DriverShifts.Count > 0)
        {
            _dbContext.DailyRemittanceDriverShifts.RemoveRange(remittance.DriverShifts);
        }

        // Add new shifts — zero indicative portions remain zero; shifts never alter vehicle financial target
        var newShifts = new List<DailyRemittanceDriverShift>();
        foreach (var s in dto.Shifts)
        {
            decimal resolvedIndicative = s.IsDayOff ? 0m : s.IndicativeTarget;

            newShifts.Add(new DailyRemittanceDriverShift
            {
                DailyRemittanceId = remittance.Id,
                DriverId = s.DriverId,
                ShiftType = s.ShiftType,
                ScheduleStatus = s.IsDayOff ? ScheduleStatus.DayOff : ScheduleStatus.Scheduled,
                IndicativeTarget = resolvedIndicative,
                IsDayOff = s.IsDayOff,
                IsReplacementDriver = s.IsReplacementDriver,
                StartTime = s.StartTime,
                EndTime = s.EndTime,
                Notes = s.Notes
            });
        }
        _dbContext.DailyRemittanceDriverShifts.AddRange(newShifts);

        // Update primary driver reference; operational shifts never increase or reduce vehicle's financial obligation
        var activeWorkingShift = activeShiftInputs.FirstOrDefault();
        if (activeWorkingShift != null)
        {
            remittance.DriverId = activeWorkingShift.DriverId;
            if (remittance.Status == DailyRemittanceStatus.Exempted)
            {
                remittance.Status = DailyRemittanceStatus.Pending;
            }
            remittance.ExpectedAmount = baseVehicleTarget;
            remittance.RecalculateStatus();
        }
        else if (dto.Shifts.Count > 0 && dto.Shifts.All(s => s.IsDayOff))
        {
            remittance.Status = DailyRemittanceStatus.Exempted;
            remittance.ExpectedAmount = 0m;
            remittance.Notes = string.IsNullOrWhiteSpace(remittance.Notes)
                ? $"Exempted: Driver(s) on Day Off ({dto.Reason ?? "Vehicle grounded"})"
                : $"{remittance.Notes}; Exempted: Driver(s) on Day Off ({dto.Reason ?? "Vehicle grounded"})";
        }

        if (!string.IsNullOrWhiteSpace(dto.Reason))
        {
            remittance.Notes = string.IsNullOrWhiteSpace(remittance.Notes)
                ? $"Shifts configured: {dto.Reason}"
                : $"{remittance.Notes}; Shifts configured: {dto.Reason}";
        }

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "ShiftsConfigured",
            entity: "DailyRemittance",
            entityId: dto.RemittanceId.ToString(),
            oldValue: null,
            newValue: $"Configured {dto.Shifts.Count} shifts for operational tracking",
            description: $"Configured daily shifts for {remittance.Vehicle?.RegistrationNumber ?? $"Vehicle #{remittance.VehicleId}"} on {remittance.RemittanceDate:yyyy-MM-dd}. Configured by: {dto.ConfiguredBy}");

        return await GetRemittanceDetailAsync(dto.RemittanceId);
    }

    /// <summary>
    /// Adjusts daily target non-destructively: appends DailyRemittanceAdjustment and enforces EffectiveTarget >= 0.
    /// Closed-day adjustments are permitted only through this explicit owner action.
    /// </summary>
    public async Task<Result<RemittanceItemDto>> AdjustDailyTargetAsync(UpdateRemittanceTargetDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Reason))
            return Result<RemittanceItemDto>.Failure("An adjustment reason is mandatory.");

        var remittance = await _dbContext.DailyRemittances
            .Include(dr => dr.Vehicle)
                .ThenInclude(v => v.Route)
            .Include(dr => dr.Driver)
            .Include(dr => dr.Allocations)
            .Include(dr => dr.Adjustments)
            .FirstOrDefaultAsync(dr => dr.Id == dto.RemittanceId);

        if (remittance == null)
            return Result<RemittanceItemDto>.Failure("Remittance record not found.");

        if (remittance.Status == DailyRemittanceStatus.Exempted)
            return Result<RemittanceItemDto>.Failure("Cannot adjust target of an exempted remittance.");

        var currentEffective = remittance.GetEffectiveTarget();
        var potentialNewTarget = currentEffective + dto.AdjustmentAmount;
        if (potentialNewTarget < 0m)
            return Result<RemittanceItemDto>.Failure($"Adjustment would result in negative target (KES {potentialNewTarget:N2}). Effective target cannot be negative.");

        var adj = new DailyRemittanceAdjustment
        {
            DailyRemittanceId = dto.RemittanceId,
            AmountAdjustment = dto.AdjustmentAmount,
            Reason = dto.Reason,
            AdjustedBy = dto.AdjustedBy,
            AdjustedAt = DateTime.UtcNow
        };

        _dbContext.DailyRemittanceAdjustments.Add(adj);

        remittance.RecalculateStatus();
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "TargetAdjusted",
            entity: "DailyRemittance",
            entityId: dto.RemittanceId.ToString(),
            oldValue: $"Target: KES {currentEffective:N2}",
            newValue: $"Adjustment: KES {dto.AdjustmentAmount:N2}, New Target: KES {remittance.GetEffectiveTarget():N2}",
            description: $"Adjusted target for {remittance.Vehicle.RegistrationNumber} on {remittance.RemittanceDate:yyyy-MM-dd}. Reason: {dto.Reason}");

        var updatedItem = new RemittanceItemDto(
            Id: remittance.Id,
            VehicleId: remittance.VehicleId,
            VehicleRegistration: remittance.Vehicle.RegistrationNumber,
            DriverId: remittance.DriverId,
            DriverName: remittance.Driver?.FullName,
            RouteName: remittance.Vehicle.Route?.RouteName,
            RemittanceDate: remittance.RemittanceDate,
            DayStatus: remittance.DayStatus,
            OriginalTarget: remittance.OriginalTarget,
            EffectiveTarget: remittance.GetEffectiveTarget(),
            TotalAdjustments: remittance.Adjustments.Sum(a => a.AmountAdjustment),
            AuthoritativeReceivedAmount: remittance.GetAuthoritativeAllocatedAmount(),
            OutstandingDeficit: remittance.GetAuthoritativeBalance(),
            DailySurplus: remittance.GetAuthoritativeSurplus(),
            AllocatedToPriorArrears: 0m,
            Status: remittance.Status,
            Notes: remittance.Notes
        );

        return Result<RemittanceItemDto>.Success(updatedItem);
    }

    public async Task<Result> SetRemittanceExemptStatusAsync(ExemptRemittanceDto dto)
    {
        var isRelational = _dbContext.Database.IsRelational();
        var shouldManageTx = isRelational && _dbContext.Database.CurrentTransaction == null;
        using var tx = shouldManageTx ? await _dbContext.Database.BeginTransactionAsync() : null;

        try
        {
            var remittance = await _dbContext.DailyRemittances
                .Include(dr => dr.Vehicle)
                .FirstOrDefaultAsync(dr => dr.Id == dto.RemittanceId);

            if (remittance == null)
                return Result.Failure("Remittance record not found.");

            remittance.Status = DailyRemittanceStatus.Exempted;
            remittance.Notes = $"Exempted: {dto.Reason}";
            await _dbContext.SaveChangesAsync();

            var prepSvc = new VehiclePrepaymentService(_dbContext, _auditService);
            var prepRes = await prepSvc.HandleRemittanceExemptionAsync(dto.RemittanceId, dto.Reason, "Owner");
            if (!prepRes.IsSuccess)
            {
                if (tx != null) await tx.RollbackAsync();
                return prepRes;
            }

            if (tx != null)
                await tx.CommitAsync();

            await _auditService.LogAsync(
                action: "RemittanceExempted",
                entity: "DailyRemittance",
                entityId: dto.RemittanceId.ToString(),
                oldValue: null,
                newValue: "Status = Exempted",
                description: $"Exempted {remittance.Vehicle.RegistrationNumber} for {remittance.RemittanceDate:yyyy-MM-dd}. Reason: {dto.Reason}");

            return Result.Success();
        }
        catch (Exception ex)
        {
            if (tx != null) await tx.RollbackAsync();
            return Result.Failure($"Failed to exempt remittance: {ex.Message}");
        }
    }

    public async Task<Result> CloseOperatingDayAsync(DateTime date)
    {
        var targetDate = date.Date;
        var remittances = await _dbContext.DailyRemittances
            .Include(dr => dr.Allocations)
            .Include(dr => dr.Adjustments)
            .Where(dr => dr.RemittanceDate == targetDate)
            .ToListAsync();

        if (remittances.Count == 0)
            return Result.Failure("No remittances found for this date.");

        foreach (var rem in remittances)
        {
            rem.DayStatus = DailyRemittanceDayStatus.Closed;
            rem.RecalculateStatus();
        }

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "OperatingDayClosed",
            entity: "DailyRemittance",
            entityId: targetDate.ToString("yyyy-MM-dd"),
            oldValue: "DayStatus = Open",
            newValue: "DayStatus = Closed",
            description: $"Closed operating day for {targetDate:yyyy-MM-dd}. {remittances.Count} vehicles processed.");

        return Result.Success();
    }

    public async Task<Result> ReopenOperatingDayAsync(DateTime date)
    {
        var targetDate = date.Date;
        var remittances = await _dbContext.DailyRemittances
            .Include(dr => dr.Allocations)
            .Include(dr => dr.Adjustments)
            .Where(dr => dr.RemittanceDate == targetDate)
            .ToListAsync();

        if (remittances.Count == 0)
            return Result.Failure("No remittances found for this date.");

        foreach (var rem in remittances)
        {
            rem.DayStatus = DailyRemittanceDayStatus.Open;
            rem.RecalculateStatus();
        }

        await _dbContext.SaveChangesAsync();
        return Result.Success();
    }

    /// <summary>
    /// Rebuilds cached_allocated_amount across all remittances from active payment_allocations.
    /// Guarantees that the read-cache matches authoritative truth 100%.
    /// </summary>
    public async Task<Result<int>> RebuildAllocationsCacheAsync()
    {
        var remittances = await _dbContext.DailyRemittances
            .Include(dr => dr.Allocations)
            .Include(dr => dr.Adjustments)
            .ToListAsync();

        int updatedCount = 0;
        foreach (var rem in remittances)
        {
            decimal authSum = rem.Allocations
                .Where(a => a.Status == PaymentAllocationStatus.Active)
                .Sum(a => a.AllocatedAmount);

            if (rem.CachedAllocatedAmount != authSum)
            {
                rem.CachedAllocatedAmount = authSum;
                rem.RecalculateStatus();
                updatedCount++;
            }
        }

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "CacheRebuilt",
            entity: "DailyRemittance",
            entityId: "All",
            oldValue: null,
            newValue: $"Updated {updatedCount} remittances",
            description: $"Authoritatively rebuilt CachedAllocatedAmount from active payment_allocations table.");

        return Result<int>.Success(updatedCount);
    }

    public async Task<VehicleFinancialPositionDto> GetVehicleFinancialPositionAsync(int vehicleId, DateTime startDate, DateTime endDate)
    {
        var start = startDate.Date;
        var end = endDate.Date;

        var vehicle = await _dbContext.Vehicles.FindAsync(vehicleId);
        string reg = vehicle?.RegistrationNumber ?? $"Vehicle {vehicleId}";

        var remittances = await _dbContext.DailyRemittances
            .Include(dr => dr.Allocations)
            .Include(dr => dr.Adjustments)
            .Where(dr => dr.VehicleId == vehicleId && dr.RemittanceDate >= start && dr.RemittanceDate <= end)
            .ToListAsync();

        decimal totalAllocated = remittances.Sum(r => r.GetAuthoritativeAllocatedAmount());
        decimal totalExpected = remittances.Where(r => r.Status != DailyRemittanceStatus.Exempted).Sum(r => r.GetEffectiveTarget());
        decimal cumulativeDeficit = remittances.Sum(r => r.GetAuthoritativeBalance());

        // Vehicle-specific active expenses only
        decimal totalExpenses = await _dbContext.Expenses
            .Where(e => e.VehicleId == vehicleId
                     && e.ExpenseScope == ExpenseScope.Vehicle
                     && e.Status == ExpenseStatus.Active
                     && e.ExpenseDate >= start
                     && e.ExpenseDate <= end)
            .SumAsync(e => e.Amount);

        decimal netResult = totalAllocated - totalExpenses;
        decimal targetPct = totalExpected > 0m ? (totalAllocated / totalExpected) * 100m : 0m;

        return new VehicleFinancialPositionDto(
            VehicleId: vehicleId,
            VehicleRegistration: reg,
            PeriodStart: start,
            PeriodEnd: end,
            TotalAllocatedRemittance: totalAllocated,
            TotalVehicleExpenses: totalExpenses,
            VehicleNetOperatingResult: netResult,
            TargetAchievementPercent: Math.Round(targetPct, 2),
            CumulativeOutstandingDeficit: cumulativeDeficit
        );
    }

    public async Task<FleetFinancialPositionDto> GetFleetFinancialPositionAsync(DateTime startDate, DateTime endDate)
    {
        var start = startDate.Date;
        var end = endDate.Date;

        var remittances = await _dbContext.DailyRemittances
            .Include(dr => dr.Allocations)
            .Where(dr => dr.RemittanceDate >= start && dr.RemittanceDate <= end)
            .ToListAsync();

        decimal totalAllocated = remittances.Sum(r => r.GetAuthoritativeAllocatedAmount());

        // Vehicle operating expenses (Active only)
        decimal vehicleExpenses = await _dbContext.Expenses
            .Where(e => e.ExpenseScope == ExpenseScope.Vehicle
                     && e.Status == ExpenseStatus.Active
                     && e.ExpenseDate >= start
                     && e.ExpenseDate <= end)
            .SumAsync(e => e.Amount);

        // Fleet general overhead (Active only)
        decimal fleetGeneralExpenses = await _dbContext.Expenses
            .Where(e => e.ExpenseScope == ExpenseScope.FleetGeneral
                     && e.Status == ExpenseStatus.Active
                     && e.ExpenseDate >= start
                     && e.ExpenseDate <= end)
            .SumAsync(e => e.Amount);

        decimal fleetNetResult = totalAllocated - vehicleExpenses - fleetGeneralExpenses;

        return new FleetFinancialPositionDto(
            PeriodStart: start,
            PeriodEnd: end,
            TotalAllocatedRemittance: totalAllocated,
            TotalVehicleExpenses: vehicleExpenses,
            TotalFleetGeneralExpenses: fleetGeneralExpenses,
            FleetNetOperatingResult: fleetNetResult
        );
    }
}
