using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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
        PublicHolidayOccurrenceDecision? holidayDecision = null;
        if (matchedHoliday != null)
        {
            holidayDecision = await EnsureHolidayOccurrenceDecisionAsync(matchedHoliday.Id, targetDateOnly);
        }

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
            // Never generate new daily targets for Sold/Decommissioned vehicles on or after their exit date
            if ((vehicle.Status == VehicleStatus.Sold || vehicle.Status == VehicleStatus.Decommissioned)
                && !existingMap.ContainsKey(vehicle.Id)
                && (!vehicle.SaleDate.HasValue || targetDate >= vehicle.SaleDate.Value.ToDateTime(TimeOnly.MinValue)))
            {
                continue;
            }

            var nextDay = targetDate.AddDays(1);
            var activeAssignments = await _dbContext.DriverVehicleAssignments
                .Include(a => a.Driver)
                .Where(a => a.VehicleId == vehicle.Id
                         && a.StartDate < nextDay
                         && (a.EndDate == null || a.EndDate >= targetDate)
                         && a.Status == AssignmentStatus.Active)
                .OrderBy(a => a.IsCoDriver)
                .ThenBy(a => a.StartDate)
                .ToListAsync();

            bool isNonRevenue = string.Equals(vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase);
            decimal baseTarget = isNonRevenue ? 0m : Math.Max(0m, vehicle.ExpectedDailyRemittance);

            bool isVehicleOffRoad = vehicle.Status == VehicleStatus.Inactive
                         || vehicle.Status == VehicleStatus.UnderMaintenance
                         || vehicle.Status == VehicleStatus.Impounded
                         || vehicle.Status == VehicleStatus.Suspended
                         || vehicle.Status == VehicleStatus.Decommissioned
                         || vehicle.Status == VehicleStatus.Sold;
            string? vehicleOffRoadReason = isVehicleOffRoad ? $"Vehicle {vehicle.RegistrationNumber} Off-Road ({vehicle.Status})" : null;

            bool allDriversRoutineDayOff = activeAssignments.Count > 0 && activeAssignments.All(a => a.Driver?.RoutineDayOff.HasValue == true && a.Driver.RoutineDayOff.Value == targetDate.DayOfWeek);
            bool isHolidayPending = isPublicHoliday && !isVehicleOffRoad && !isNonRevenue && !allDriversRoutineDayOff
                && (holidayDecision == null || holidayDecision.DecisionStatus == HolidayDecisionStatus.Pending);
            bool isHolidayExempt = isPublicHoliday && holidayDecision?.DecisionStatus == HolidayDecisionStatus.Exempted;
            bool isExempt = isVehicleOffRoad || allDriversRoutineDayOff || isHolidayExempt;

            decimal holidayPct = 100m;
            if (isPublicHoliday && !isHolidayPending && !isExempt && holidayDecision != null)
            {
                holidayPct = holidayDecision.DecisionStatus == HolidayDecisionStatus.Reduced
                    ? Math.Clamp(holidayDecision.TargetPercentage ?? 100m, 0m, 100m)
                    : 100m;
            }
            decimal effectiveInitialTarget = (isExempt || isNonRevenue || isHolidayPending)
                ? 0m
                : Math.Round(baseTarget * (holidayPct / 100m), 2, MidpointRounding.AwayFromZero);

            var dayStatus = targetDate >= BusinessTime.GetCurrentBusinessDateEat() ? DailyRemittanceDayStatus.Open : DailyRemittanceDayStatus.Closed;
            var initialStatus = isHolidayPending
                ? DailyRemittanceStatus.PendingHolidayDecision
                : ((isExempt || isNonRevenue || (isPublicHoliday && effectiveInitialTarget == 0m))
                    ? DailyRemittanceStatus.Exempted
                    : (effectiveInitialTarget == 0m ? DailyRemittanceStatus.FullyPaid : (dayStatus == DailyRemittanceDayStatus.Open ? DailyRemittanceStatus.Pending : DailyRemittanceStatus.Underpaid)));

            string? remittanceNotes = isHolidayPending
                ? $"Pending Holiday Decision: {holidayName}"
                : (isHolidayExempt
                    ? $"Exempted: Public Holiday ({holidayName})"
                    : (vehicleOffRoadReason != null
                        ? $"Exempted: {vehicleOffRoadReason}"
                        : (allDriversRoutineDayOff
                            ? $"Exempted: Driver routine rest day ({targetDate.DayOfWeek})"
                            : (isNonRevenue
                                ? "Personal / Non-Revenue vehicle (No remittance expected)"
                                : (isPublicHoliday && holidayDecision?.DecisionStatus == HolidayDecisionStatus.Reduced
                                    ? $"Holiday Target Reduced {holidayPct:0.##}% ({holidayName})"
                                    : (isPublicHoliday ? $"Holiday Target Enforced ({holidayName})" : null))))));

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
                    OriginalTarget = (isVehicleOffRoad || isNonRevenue || (allDriversRoutineDayOff && !isPublicHoliday)) ? 0m : baseTarget,
                    ExpectedAmount = effectiveInitialTarget,
                    IsHolidayDecisionPending = isHolidayPending,
                    DayStatus = dayStatus,
                    Status = initialStatus,
                    Notes = remittanceNotes,
                    CachedAllocatedAmount = 0m,
                    ActualRemittedAmount = 0m
                };

                // Populate driver shifts with intelligent routine day off and vehicle occurrence detection
                foreach (var a in activeAssignments)
                {
                    bool isRoutineDayOff = a.Driver?.RoutineDayOff.HasValue == true && a.Driver.RoutineDayOff.Value == targetDate.DayOfWeek;
                    var shiftStatus = isRoutineDayOff ? ScheduleStatus.DayOff : (vehicleOffRoadReason != null ? ScheduleStatus.Cancelled : ScheduleStatus.Scheduled);
                    var shiftType = isRoutineDayOff ? ShiftType.DayOff : a.ShiftType;
                    var notes = isRoutineDayOff ? $"Routine rest day ({targetDate.DayOfWeek})" : (vehicleOffRoadReason ?? (isPublicHoliday ? $"Public Holiday: {holidayName}" : null));
                    var workOutcome = HolidayWorkOutcome.NotApplicable;
                    if (isPublicHoliday)
                    {
                        workOutcome = isHolidayPending
                            ? (isRoutineDayOff ? HolidayWorkOutcome.HolidayOff : HolidayWorkOutcome.Pending)
                            : (isExempt || isRoutineDayOff
                                ? HolidayWorkOutcome.HolidayOff
                                : (holidayDecision?.DecisionStatus == HolidayDecisionStatus.Reduced
                                    ? HolidayWorkOutcome.PartialShift
                                    : (a.IsCoDriver ? HolidayWorkOutcome.ReliefWorked : HolidayWorkOutcome.Worked)));
                    }

                    newRemittance.DriverShifts.Add(new DailyRemittanceDriverShift
                    {
                        DailyRemittanceId = newRemittance.Id,
                        DriverId = a.DriverId,
                        Driver = a.Driver!,
                        ShiftType = shiftType,
                        ScheduleStatus = shiftStatus,
                        IndicativeTarget = 0m,
                        IsDayOff = isRoutineDayOff,
                        DayOffType = isRoutineDayOff ? "Routine" : null,
                        OccurrenceReason = vehicleOffRoadReason,
                        Notes = notes,
                        IsReplacementDriver = a.IsCoDriver,
                        HolidayWorkOutcome = workOutcome
                    });
                }

                DistributeTargetAcrossWorkingShifts(
                    newRemittance.DriverShifts,
                    (isExempt || isHolidayPending) ? 0m : effectiveInitialTarget);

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

                        var workOutcome = isPublicHoliday
                            ? (isHolidayPending
                                ? (isRoutineDayOff ? HolidayWorkOutcome.HolidayOff : HolidayWorkOutcome.Pending)
                                : (isExempt || isRoutineDayOff
                                    ? HolidayWorkOutcome.HolidayOff
                                    : (holidayDecision?.DecisionStatus == HolidayDecisionStatus.Reduced
                                        ? HolidayWorkOutcome.PartialShift
                                        : (a.IsCoDriver ? HolidayWorkOutcome.ReliefWorked : HolidayWorkOutcome.Worked))))
                            : HolidayWorkOutcome.NotApplicable;

                        var shift = new DailyRemittanceDriverShift
                        {
                            DailyRemittanceId = remittance.Id,
                            DriverId = a.DriverId,
                            Driver = a.Driver!,
                            ShiftType = shiftType,
                            ScheduleStatus = shiftStatus,
                            IndicativeTarget = 0m,
                            IsDayOff = isRoutineDayOff,
                            DayOffType = isRoutineDayOff ? "Routine" : null,
                            OccurrenceReason = vehicleOffRoadReason,
                            Notes = notes,
                            IsReplacementDriver = a.IsCoDriver,
                            HolidayWorkOutcome = workOutcome
                        };
                        remittance.DriverShifts.Add(shift);
                        _dbContext.DailyRemittanceDriverShifts.Add(shift);
                    }
                    DistributeTargetAcrossWorkingShifts(
                        remittance.DriverShifts,
                        (isExempt || isHolidayPending) ? 0m : effectiveInitialTarget);
                    hasNew = true;
                }

                if (isPublicHoliday && !isVehicleOffRoad && !isNonRevenue && !allDriversRoutineDayOff)
                {
                    if (isHolidayPending && (!remittance.IsHolidayDecisionPending || remittance.Status != DailyRemittanceStatus.PendingHolidayDecision))
                    {
                        if (remittance.OriginalTarget <= 0m) remittance.OriginalTarget = baseTarget;
                        remittance.IsHolidayDecisionPending = true;
                        remittance.ExpectedAmount = 0m;
                        remittance.Status = DailyRemittanceStatus.PendingHolidayDecision;
                        remittance.Notes = $"Pending Holiday Decision: {holidayName}";
                        foreach (var sh in remittance.DriverShifts)
                        {
                            sh.IndicativeTarget = 0m;
                            sh.HolidayWorkOutcome = sh.IsDayOff ? HolidayWorkOutcome.HolidayOff : HolidayWorkOutcome.Pending;
                        }
                        hasNew = true;
                    }
                    else if (isHolidayExempt && (remittance.Status != DailyRemittanceStatus.Exempted || remittance.ExpectedAmount != 0m || remittance.IsHolidayDecisionPending))
                    {
                        remittance.IsHolidayDecisionPending = false;
                        remittance.ExpectedAmount = 0m;
                        remittance.Status = DailyRemittanceStatus.Exempted;
                        remittance.Notes = $"Exempted: Public Holiday ({holidayName})";
                        foreach (var sh in remittance.DriverShifts)
                        {
                            sh.IndicativeTarget = 0m;
                            if (sh.HolidayWorkOutcome == HolidayWorkOutcome.NotApplicable || sh.HolidayWorkOutcome == HolidayWorkOutcome.Pending)
                                sh.HolidayWorkOutcome = HolidayWorkOutcome.HolidayOff;
                        }
                        hasNew = true;
                    }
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
        bool isDateHolidayExempt = isPublicHoliday && holidayDecision?.DecisionStatus == HolidayDecisionStatus.Exempted;
        var todayDate = BusinessTime.GetCurrentBusinessDateEat();
        foreach (var r in existingRemittances)
        {
            bool allShiftsDayOff = r.DriverShifts.Count > 0 && r.DriverShifts.All(s => s.IsDayOff);
            bool allShiftsCancelledByOccurrence = r.DriverShifts.Count > 0 && r.DriverShifts.All(s => (s.ScheduleStatus == ScheduleStatus.Cancelled || s.ScheduleStatus == ScheduleStatus.VehicleOffRoad) && !string.IsNullOrEmpty(s.OccurrenceReason));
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
            else if (!allShiftsDayOff && !allShiftsCancelledByOccurrence && !hasVehicleExemptionNote && !r.IsHolidayDecisionPending && !isDateHolidayExempt && r.Status == DailyRemittanceStatus.Exempted && r.DriverShifts.Any(s => !s.IsDayOff && s.ScheduleStatus != ScheduleStatus.Cancelled && s.ScheduleStatus != ScheduleStatus.VehicleOffRoad))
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
                Notes: s.Notes,
                HolidayWorkOutcome: s.HolidayWorkOutcome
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
                DriverShifts: shiftDtos,
                IsHolidayDecisionPending: r.IsHolidayDecisionPending,
                ActualRemittedAmount: r.ActualRemittedAmount,
                PublicHolidayName: holidayName,
                PublicHolidayId: matchedHoliday?.Id,
                HolidayDecisionStatus: holidayDecision?.DecisionStatus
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

        var operatingItems = items.Where(i => i.Status != DailyRemittanceStatus.Exempted && i.Status != DailyRemittanceStatus.PendingHolidayDecision && !i.IsHolidayDecisionPending).ToList();
        decimal totalEffectiveTarget = operatingItems.Sum(i => i.EffectiveTarget);
        decimal totalAllocated = operatingItems.Sum(i => i.AuthoritativeReceivedAmount);
        decimal totalDeficit = operatingItems.Sum(i => i.OutstandingDeficit);
        decimal totalSurplus = operatingItems.Sum(i => i.DailySurplus);

        decimal collectionRate = totalEffectiveTarget > 0m
            ? Math.Min(100m, (totalAllocated / totalEffectiveTarget) * 100m)
            : (operatingItems.Count != 0 ? 100m : 0m);

        var dayStatus = items.Count > 0
            ? items[0].DayStatus
            : (date.Date >= BusinessTime.GetCurrentBusinessDateEat() ? DailyRemittanceDayStatus.Open : DailyRemittanceDayStatus.Closed);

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

        if (await IsDateInClosedPeriodAsync(remittance.RemittanceDate))
            return Result<RemittanceDetailDto>.Failure($"Cannot configure daily shifts for {remittance.RemittanceDate:yyyy-MM-dd} because its accounting period is closed.");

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
            Notes: s.Notes,
            HolidayWorkOutcome: s.HolidayWorkOutcome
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
            DriverShifts: shiftDtos,
            IsHolidayDecisionPending: remittance.IsHolidayDecisionPending,
            ActualRemittedAmount: remittance.ActualRemittedAmount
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

        if (await IsDateInClosedPeriodAsync(remittance.RemittanceDate))
            return Result<RemittanceDetailDto>.Failure($"Cannot configure daily shifts for {remittance.RemittanceDate:yyyy-MM-dd} because its accounting period is closed.");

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

        if (await IsDateInClosedPeriodAsync(remittance.RemittanceDate))
            return Result<RemittanceItemDto>.Failure($"Cannot adjust target for {remittance.RemittanceDate:yyyy-MM-dd} because its accounting period is closed.");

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

            if (await IsDateInClosedPeriodAsync(remittance.RemittanceDate))
                return Result.Failure($"Cannot exempt remittance for {remittance.RemittanceDate:yyyy-MM-dd} because its accounting period is closed.");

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
        if (await IsDateInClosedPeriodAsync(targetDate))
            return Result.Failure($"Cannot close operating day {targetDate:yyyy-MM-dd} because its accounting period is already closed.");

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
        if (await IsDateInClosedPeriodAsync(targetDate))
            return Result.Failure($"Cannot reopen operating day {targetDate:yyyy-MM-dd} because its accounting period is closed.");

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

    private async Task<bool> IsDateInClosedPeriodAsync(DateTime date)
    {
        var targetDt = date.Date;
        return await _dbContext.AccountingPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed
                        && targetDt >= p.StartDate.Date
                        && targetDt <= p.EndDate.Date);
    }

    public static void DistributeTargetAcrossWorkingShifts(
        ICollection<DailyRemittanceDriverShift> shifts,
        decimal authoritativeTarget)
    {
        var working = shifts
            .Where(s => !s.IsDayOff && s.ScheduleStatus != ScheduleStatus.Cancelled)
            .OrderBy(s => s.IsReplacementDriver)
            .ThenBy(s => s.Id)
            .ToList();

        foreach (var s in shifts)
        {
            s.IndicativeTarget = 0m;
        }

        if (working.Count == 0 || authoritativeTarget <= 0m)
            return;

        decimal baseShare = Math.Floor((authoritativeTarget / working.Count) * 100m) / 100m;
        decimal remainder = Math.Round(authoritativeTarget - (baseShare * working.Count), 2, MidpointRounding.AwayFromZero);

        for (int i = 0; i < working.Count; i++)
        {
            working[i].IndicativeTarget = i == 0 ? baseShare + remainder : baseShare;
        }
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
        decimal totalExpected = remittances.Where(r => r.Status != DailyRemittanceStatus.Exempted && r.Status != DailyRemittanceStatus.PendingHolidayDecision && !r.IsHolidayDecisionPending).Sum(r => r.GetEffectiveTarget());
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

    public async Task<PublicHolidayOccurrenceDecision> EnsureHolidayOccurrenceDecisionAsync(int holidayId, DateOnly holidayDate)
    {
        var existing = await _dbContext.PublicHolidayOccurrenceDecisions
            .FirstOrDefaultAsync(d => d.PublicHolidayId == holidayId && d.HolidayDate == holidayDate);
        if (existing != null)
            return existing;

        var created = new PublicHolidayOccurrenceDecision
        {
            PublicHolidayId = holidayId,
            HolidayDate = holidayDate,
            DecisionStatus = HolidayDecisionStatus.Pending
        };
        _dbContext.PublicHolidayOccurrenceDecisions.Add(created);
        try
        {
            await _dbContext.SaveChangesAsync();
            return created;
        }
        catch (DbUpdateException)
        {
            _dbContext.Entry(created).State = EntityState.Detached;
            return await _dbContext.PublicHolidayOccurrenceDecisions
                .FirstAsync(d => d.PublicHolidayId == holidayId && d.HolidayDate == holidayDate);
        }
    }

    private async Task<AccountingPeriod?> GetClosedAccountingPeriodAsync(DateOnly date)
    {
        var targetDt = date.ToDateTime(TimeOnly.MinValue);
        return await _dbContext.AccountingPeriods
            .AsNoTracking()
            .Where(p => p.Status == AccountingPeriodStatus.Closed && targetDt >= p.StartDate.Date && targetDt <= p.EndDate.Date)
            .OrderByDescending(p => p.EndDate)
            .FirstOrDefaultAsync();
    }

    public async Task<Result<PendingHolidayDecisionSummaryDto>> ApplyHolidayDecisionAsync(
        int holidayId,
        DateOnly date,
        HolidayDecisionRequestDto request,
        string userId)
        => await ApplyHolidayDecisionInternalAsync(holidayId, date, request, userId, fallbackApplied: false);

    public async Task<Result<PendingHolidayDecisionSummaryDto>> ApplyHolidayDecisionInternalAsync(
        int holidayId,
        DateOnly date,
        HolidayDecisionRequestDto request,
        string userId,
        bool fallbackApplied)
    {
        var holiday = await _dbContext.PublicHolidays.FirstOrDefaultAsync(h => h.Id == holidayId);
        if (holiday == null)
            return Result<PendingHolidayDecisionSummaryDto>.Failure("Public holiday not found.");

        bool dateMatches = holiday.Date == date
            || (holiday.IsRecurringAnnual && holiday.Date.Month == date.Month && holiday.Date.Day == date.Day);
        if (!dateMatches)
            return Result<PendingHolidayDecisionSummaryDto>.Failure($"Date {date:yyyy-MM-dd} does not match public holiday '{holiday.Name}'.");

        var closedPeriod = await GetClosedAccountingPeriodAsync(date);
        if (closedPeriod != null)
            return Result<PendingHolidayDecisionSummaryDto>.Failure($"Cannot modify holiday targets or shift outcomes for a closed accounting period ({date:MMM yyyy}).");

        if (request.DecisionStatus == HolidayDecisionStatus.Pending)
            return Result<PendingHolidayDecisionSummaryDto>.Failure("Select Exempted, Enforced, Reduced, or PerDriver.");

        decimal? normalizedPct = null;
        if (request.DecisionStatus == HolidayDecisionStatus.Exempted)
        {
            normalizedPct = 0m;
        }
        else if (request.DecisionStatus == HolidayDecisionStatus.Enforced)
        {
            normalizedPct = 100m;
        }
        else if (request.DecisionStatus == HolidayDecisionStatus.Reduced)
        {
            if (!request.TargetPercentage.HasValue || request.TargetPercentage.Value < 0m || request.TargetPercentage.Value > 100m)
                return Result<PendingHolidayDecisionSummaryDto>.Failure("Reduced percentage must be between 0 and 100.");
            normalizedPct = decimal.Round(request.TargetPercentage.Value, 2);
        }

        var existingDecisionCheck = await _dbContext.PublicHolidayOccurrenceDecisions
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.PublicHolidayId == holidayId && d.HolidayDate == date);
        bool isOverride = !fallbackApplied
            && existingDecisionCheck != null
            && existingDecisionCheck.DecisionStatus != HolidayDecisionStatus.Pending;

        if (isOverride && (string.IsNullOrWhiteSpace(request.OverrideReason) || request.OverrideReason.Trim().Length < 10))
        {
            return Result<PendingHolidayDecisionSummaryDto>.Failure("An Override Reason of at least 10 characters is required when modifying a confirmed or fallback-applied holiday decision.");
        }

        var targetDt = date.ToDateTime(TimeOnly.MinValue);
        await GetOrCreateDailyRemittancesForDateAsync(targetDt, respectVehicleInceptionDate: true);

        var decision = await EnsureHolidayOccurrenceDecisionAsync(holidayId, date);
        var decisionStatusBefore = decision.DecisionStatus;
        decimal? targetPctBefore = decision.TargetPercentage;
        string oldSummary = $"{decisionStatusBefore}" + (targetPctBefore.HasValue ? $" ({targetPctBefore:0.##}%)" : "");

        var remittances = await _dbContext.DailyRemittances
            .Include(r => r.Vehicle)
            .Include(r => r.Allocations)
            .Include(r => r.Adjustments)
            .Include(r => r.DriverShifts)
                .ThenInclude(s => s.Driver)
            .Where(r => r.RemittanceDate == targetDt)
            .ToListAsync();

        decimal totalExpectedBefore = remittances.Sum(r =>
            (r.Status == DailyRemittanceStatus.Exempted || r.Status == DailyRemittanceStatus.PendingHolidayDecision || r.IsHolidayDecisionPending)
                ? 0m
                : r.ExpectedAmount);

        decision.DecisionStatus = request.DecisionStatus;
        decision.TargetPercentage = normalizedPct;
        decision.FallbackApplied = fallbackApplied;
        decision.Notes = isOverride
            ? $"{request.OverrideReason!.Trim()}" + (string.IsNullOrWhiteSpace(request.Notes) ? "" : $" | {request.Notes.Trim()}")
            : request.Notes?.Trim();
        decision.DecidedByUserId = fallbackApplied
            ? "System Worker"
            : (string.IsNullOrWhiteSpace(userId) ? "Owner" : userId.Trim());
        decision.DecidedAtUtc = DateTime.UtcNow;
        decision.UpdatedAt = DateTime.UtcNow;

        var overrideByShiftId = (request.DriverOverrides ?? [])
            .Where(o => o.ShiftId.HasValue && o.ShiftId.Value > 0)
            .ToDictionary(o => o.ShiftId!.Value, o => o);
        var overrideByDriverId = (request.DriverOverrides ?? [])
            .GroupBy(o => o.DriverId)
            .ToDictionary(g => g.Key, g => g.First());

        var exemptedRemittanceIds = new List<int>();
        foreach (var rem in remittances)
        {
            bool isVehicleOffRoad = rem.Vehicle != null && (
                rem.Vehicle.Status == VehicleStatus.Inactive ||
                rem.Vehicle.Status == VehicleStatus.UnderMaintenance ||
                rem.Vehicle.Status == VehicleStatus.Suspended ||
                rem.Vehicle.Status == VehicleStatus.Decommissioned ||
                rem.Vehicle.Status == VehicleStatus.Sold);
            bool isNonRevenue = rem.Vehicle != null && string.Equals(rem.Vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase);

            if (isVehicleOffRoad || isNonRevenue)
            {
                rem.IsHolidayDecisionPending = false;
                continue;
            }

            decimal baseOriginal = rem.OriginalTarget > 0m
                ? rem.OriginalTarget
                : (rem.Vehicle != null ? Math.Max(0m, rem.Vehicle.ExpectedDailyRemittance) : 0m);
            rem.OriginalTarget = baseOriginal;
            rem.IsHolidayDecisionPending = false;
            rem.UpdatedAt = DateTime.UtcNow;

            if (request.DecisionStatus == HolidayDecisionStatus.Exempted)
            {
                rem.Status = DailyRemittanceStatus.Exempted;
                rem.ExpectedAmount = 0m;
                rem.Notes = fallbackApplied
                    ? $"Exempted (Auto-Fallback): Public Holiday ({holiday.Name})"
                    : $"Exempted: Public Holiday ({holiday.Name})";
                foreach (var sh in rem.DriverShifts)
                {
                    sh.IndicativeTarget = 0m;
                    sh.HolidayWorkOutcome = HolidayWorkOutcome.HolidayOff;
                    sh.UpdatedAt = DateTime.UtcNow;
                }
                exemptedRemittanceIds.Add(rem.Id);
            }
            else if (request.DecisionStatus == HolidayDecisionStatus.Enforced || request.DecisionStatus == HolidayDecisionStatus.Reduced)
            {
                bool allRoutineOff = rem.DriverShifts.Count > 0 && rem.DriverShifts.All(s => s.IsDayOff);
                decimal pct = normalizedPct ?? 100m;
                decimal newTarget = allRoutineOff ? 0m : Math.Round(baseOriginal * (pct / 100m), 2, MidpointRounding.AwayFromZero);

                if (newTarget <= 0m)
                {
                    rem.Status = DailyRemittanceStatus.Exempted;
                    rem.ExpectedAmount = 0m;
                    rem.Notes = allRoutineOff
                        ? $"Exempted: Driver routine rest day on holiday ({holiday.Name})"
                        : $"Exempted (0%): Public Holiday ({holiday.Name})";
                    foreach (var sh in rem.DriverShifts)
                    {
                        sh.IndicativeTarget = 0m;
                        sh.HolidayWorkOutcome = HolidayWorkOutcome.HolidayOff;
                        sh.UpdatedAt = DateTime.UtcNow;
                    }
                    exemptedRemittanceIds.Add(rem.Id);
                }
                else
                {
                    rem.ExpectedAmount = newTarget;
                    rem.Status = DailyRemittanceStatus.Pending;
                    rem.Notes = request.DecisionStatus == HolidayDecisionStatus.Enforced
                        ? $"Holiday Target Enforced 100% ({holiday.Name})"
                        : $"Holiday Target Reduced {pct:0.##}% ({holiday.Name})";
                    rem.RecalculateStatus();

                    var activeShifts = rem.DriverShifts
                        .Where(s => !s.IsDayOff && s.ScheduleStatus != ScheduleStatus.Cancelled)
                        .ToList();
                    if (activeShifts.Count > 0)
                    {
                        decimal perShift = Math.Round(newTarget / activeShifts.Count, 2, MidpointRounding.AwayFromZero);
                        decimal assigned = 0m;
                        for (int idx = 0; idx < activeShifts.Count; idx++)
                        {
                            var sh = activeShifts[idx];
                            decimal portion = idx == activeShifts.Count - 1 ? Math.Max(0m, newTarget - assigned) : perShift;
                            assigned += portion;
                            sh.IndicativeTarget = portion;
                            sh.HolidayWorkOutcome = pct < 100m
                                ? HolidayWorkOutcome.PartialShift
                                : (sh.IsReplacementDriver ? HolidayWorkOutcome.ReliefWorked : HolidayWorkOutcome.Worked);
                            sh.UpdatedAt = DateTime.UtcNow;
                        }
                    }
                    foreach (var offSh in rem.DriverShifts.Where(s => s.IsDayOff || s.ScheduleStatus == ScheduleStatus.Cancelled))
                    {
                        offSh.IndicativeTarget = 0m;
                        offSh.HolidayWorkOutcome = HolidayWorkOutcome.HolidayOff;
                        offSh.UpdatedAt = DateTime.UtcNow;
                    }
                }
            }
            else if (request.DecisionStatus == HolidayDecisionStatus.PerDriver)
            {
                decimal vehicleWorkingSum = 0m;
                foreach (var sh in rem.DriverShifts)
                {
                    HolidayPerDriverDecisionItemDto? ov = null;
                    if (!overrideByShiftId.TryGetValue(sh.Id, out ov))
                        overrideByDriverId.TryGetValue(sh.DriverId, out ov);

                    if (ov != null)
                    {
                        if (ov.IsWorking)
                        {
                            sh.IsDayOff = false;
                            sh.ScheduleStatus = ScheduleStatus.Scheduled;
                            decimal custom = Math.Max(0m, ov.CustomTarget ?? baseOriginal);
                            sh.IndicativeTarget = custom;
                            sh.HolidayWorkOutcome = ov.WorkOutcome ?? (custom < baseOriginal
                                ? HolidayWorkOutcome.PartialShift
                                : (sh.IsReplacementDriver ? HolidayWorkOutcome.ReliefWorked : HolidayWorkOutcome.Worked));
                            if (!string.IsNullOrWhiteSpace(ov.Notes))
                                sh.Notes = ov.Notes.Trim();
                            vehicleWorkingSum += custom;
                        }
                        else
                        {
                            sh.IndicativeTarget = 0m;
                            sh.HolidayWorkOutcome = HolidayWorkOutcome.HolidayOff;
                            if (!string.IsNullOrWhiteSpace(ov.Notes))
                                sh.Notes = ov.Notes.Trim();
                        }
                    }
                    else
                    {
                        // Drivers not listed in overrides retain current working status or default off on holiday
                        if (sh.HolidayWorkOutcome == HolidayWorkOutcome.Pending || sh.HolidayWorkOutcome == HolidayWorkOutcome.NotApplicable)
                        {
                            sh.IndicativeTarget = 0m;
                            sh.HolidayWorkOutcome = HolidayWorkOutcome.HolidayOff;
                        }
                        else if (sh.HolidayWorkOutcome != HolidayWorkOutcome.HolidayOff && !sh.IsDayOff)
                        {
                            vehicleWorkingSum += sh.IndicativeTarget;
                        }
                    }
                    sh.UpdatedAt = DateTime.UtcNow;
                }

                if (vehicleWorkingSum <= 0m)
                {
                    rem.ExpectedAmount = 0m;
                    rem.Status = DailyRemittanceStatus.Exempted;
                    rem.Notes = $"Exempted (Per-Driver): Public Holiday ({holiday.Name})";
                    exemptedRemittanceIds.Add(rem.Id);
                }
                else
                {
                    rem.ExpectedAmount = vehicleWorkingSum;
                    rem.Status = DailyRemittanceStatus.Pending;
                    rem.Notes = $"Holiday Per-Driver Targets ({holiday.Name})";
                    rem.RecalculateStatus();
                }
            }
        }

        await _dbContext.SaveChangesAsync();

        if (exemptedRemittanceIds.Count > 0)
        {
            var prepSvc = new VehiclePrepaymentService(_dbContext, _auditService);
            foreach (var remId in exemptedRemittanceIds)
            {
                await prepSvc.HandleRemittanceExemptionAsync(remId, $"Public Holiday Exempted ({holiday.Name})", decision.DecidedByUserId ?? "Owner");
            }
        }

        string dedupKey = BuildHolidayNotificationDedupKey(holidayId, date);
        var ownerNotif = await _dbContext.OwnerNotifications
            .FirstOrDefaultAsync(n => n.DeduplicationKey == dedupKey);
        if (ownerNotif != null && ownerNotif.Status != "Resolved")
        {
            ownerNotif.Status = "Resolved";
            ownerNotif.IsRead = true;
            ownerNotif.ResolvedByUserId = decision.DecidedByUserId;
            ownerNotif.ResolvedAtUtc = DateTime.UtcNow;
            ownerNotif.UpdatedAt = DateTime.UtcNow;
        }

        var legacyNotifs = await _dbContext.Notifications
            .Where(n => n.RelatedEntity == "PublicHolidayDecision" && n.RelatedEntityId == holidayId && !n.IsRead)
            .ToListAsync();
        foreach (var ln in legacyNotifs)
        {
            if (ln.DueDate?.Date == targetDt)
            {
                ln.IsRead = true;
                ln.UpdatedAt = DateTime.UtcNow;
            }
        }
        await _dbContext.SaveChangesAsync();

        string newSummary = $"{decision.DecisionStatus}" + (decision.TargetPercentage.HasValue ? $" ({decision.TargetPercentage:0.##}%)" : "");
        var activeAffected = remittances.Where(r => !(r.Vehicle != null && (
            r.Vehicle.Status == VehicleStatus.Inactive ||
            r.Vehicle.Status == VehicleStatus.UnderMaintenance ||
            r.Vehicle.Status == VehicleStatus.Suspended ||
            r.Vehicle.Status == VehicleStatus.Decommissioned ||
            r.Vehicle.Status == VehicleStatus.Sold ||
            string.Equals(r.Vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase)))).ToList();

        decimal totalExpectedAfter = remittances.Sum(r =>
            (r.Status == DailyRemittanceStatus.Exempted || r.Status == DailyRemittanceStatus.PendingHolidayDecision || r.IsHolidayDecisionPending)
                ? 0m
                : r.ExpectedAmount);

        var perDriverMetadata = request.DecisionStatus == HolidayDecisionStatus.PerDriver
            ? activeAffected.SelectMany(r => r.DriverShifts.Select(s => new
            {
                ShiftId = s.Id,
                DriverId = s.DriverId,
                DriverName = s.Driver?.FullName ?? $"Driver {s.DriverId}",
                VehicleRegistration = r.Vehicle?.RegistrationNumber ?? $"Vehicle {r.VehicleId}",
                WorkOutcome = s.HolidayWorkOutcome.ToString(),
                IsWorking = s.HolidayWorkOutcome is HolidayWorkOutcome.Worked or HolidayWorkOutcome.PartialShift or HolidayWorkOutcome.ReliefWorked,
                TargetAmount = s.IndicativeTarget
            })).ToList()
            : null;

        string auditAction = fallbackApplied
            ? "HolidayFallbackExecuted"
            : (isOverride ? "HolidayDecisionOverridden" : "HolidayDecisionApproved");
        string actorName = fallbackApplied
            ? "System Worker"
            : (decision.DecidedByUserId ?? "Owner");

        string metadataJson = JsonSerializer.Serialize(new
        {
            PublicHolidayId = holiday.Id,
            HolidayName = holiday.Name,
            HolidayDate = date.ToString("yyyy-MM-dd"),
            holiday.IsRecurringAnnual,
            DecisionStatusBefore = decisionStatusBefore.ToString(),
            DecisionStatusAfter = decision.DecisionStatus.ToString(),
            TargetPercentageBefore = targetPctBefore,
            TargetPercentageAfter = decision.TargetPercentage,
            AffectedVehiclesCount = activeAffected.Count,
            AffectedShiftsCount = activeAffected.Sum(r => r.DriverShifts.Count),
            TotalExpectedTargetBefore = totalExpectedBefore,
            TotalExpectedTargetAfter = totalExpectedAfter,
            PerDriverOverrides = perDriverMetadata,
            OverrideReason = isOverride ? request.OverrideReason?.Trim() : null,
            FallbackApplied = fallbackApplied,
            ClientIpAddress = request.ClientIpAddress
        });

        string auditDesc = fallbackApplied
            ? $"Fallback auto-applied {decision.DecisionStatus} for holiday '{holiday.Name}' ({date:yyyy-MM-dd}) across {activeAffected.Count} vehicle(s) (KES {totalExpectedBefore:N0} -> KES {totalExpectedAfter:N0})."
            : (isOverride
                ? $"Overrode holiday decision for '{holiday.Name}' ({date:yyyy-MM-dd}) from {oldSummary} to {newSummary} (KES {totalExpectedBefore:N0} -> KES {totalExpectedAfter:N0}). Reason: {request.OverrideReason!.Trim()}"
                : $"Approved holiday decision '{newSummary}' for '{holiday.Name}' ({date:yyyy-MM-dd}) across {activeAffected.Count} vehicle(s) (KES {totalExpectedBefore:N0} -> KES {totalExpectedAfter:N0}).");

        await _auditService.LogAsync(
            action: auditAction,
            entity: "PublicHoliday",
            entityId: holidayId.ToString(),
            oldValue: $"{oldSummary} | KES {totalExpectedBefore:N0}",
            newValue: $"{newSummary} | KES {totalExpectedAfter:N0} | Date={date:yyyy-MM-dd}",
            description: auditDesc,
            performedBy: actorName,
            metadataJson: metadataJson);

        var detail = await GetHolidayDecisionDetailAsync(holidayId, date);
        return Result<PendingHolidayDecisionSummaryDto>.Success(detail!);
    }

    public async Task<Result<PendingHolidayShiftItemDto>> UpdateHolidayShiftOutcomeAsync(
        int shiftId,
        UpdateHolidayShiftOutcomeDto dto,
        string userId)
    {
        if (dto.WorkOutcome is not (HolidayWorkOutcome.Worked or HolidayWorkOutcome.HolidayOff or HolidayWorkOutcome.PartialShift or HolidayWorkOutcome.ReliefWorked))
            return Result<PendingHolidayShiftItemDto>.Failure("Select Worked, HolidayOff, PartialShift, or ReliefWorked.");

        var shift = await _dbContext.DailyRemittanceDriverShifts
            .Include(s => s.Driver)
            .Include(s => s.DailyRemittance)
                .ThenInclude(r => r.Vehicle)
            .FirstOrDefaultAsync(s => s.Id == shiftId);

        if (shift == null || shift.DailyRemittance == null)
            return Result<PendingHolidayShiftItemDto>.Failure("Driver shift record not found.");

        var rem = shift.DailyRemittance;
        var shiftDate = DateOnly.FromDateTime(rem.RemittanceDate.Date);

        var closedPeriod = await GetClosedAccountingPeriodAsync(shiftDate);
        if (closedPeriod != null)
            return Result<PendingHolidayShiftItemDto>.Failure($"Cannot modify holiday targets or shift outcomes for a closed accounting period ({shiftDate:MMM yyyy}).");

        var holidays = await _dbContext.PublicHolidays.AsNoTracking().ToListAsync();
        var holiday = holidays.FirstOrDefault(h =>
            h.Date == shiftDate || (h.IsRecurringAnnual && h.Date.Month == shiftDate.Month && h.Date.Day == shiftDate.Day));
        if (holiday == null)
            return Result<PendingHolidayShiftItemDto>.Failure($"Date {shiftDate:yyyy-MM-dd} is not configured as a public holiday.");

        var prevOutcome = shift.HolidayWorkOutcome;
        decimal preservedRemittanceExpected = rem.ExpectedAmount;

        shift.HolidayWorkOutcome = dto.WorkOutcome;
        if (!string.IsNullOrWhiteSpace(dto.Notes))
            shift.Notes = dto.Notes.Trim();
        shift.UpdatedAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync();

        string actor = string.IsNullOrWhiteSpace(userId) ? "Owner" : userId.Trim();
        string metadataJson = JsonSerializer.Serialize(new
        {
            PublicHolidayId = holiday.Id,
            HolidayName = holiday.Name,
            HolidayDate = shiftDate.ToString("yyyy-MM-dd"),
            holiday.IsRecurringAnnual,
            ShiftId = shift.Id,
            DriverId = shift.DriverId,
            DriverName = shift.Driver?.FullName ?? $"Driver {shift.DriverId}",
            VehicleRegistration = rem.Vehicle?.RegistrationNumber ?? $"Vehicle {rem.VehicleId}",
            WorkOutcomeBefore = prevOutcome.ToString(),
            WorkOutcomeAfter = shift.HolidayWorkOutcome.ToString(),
            RemittanceExpectedAmount = preservedRemittanceExpected,
            ClientIpAddress = dto.ClientIpAddress
        });

        await _auditService.LogAsync(
            action: "HolidayShiftOutcomeUpdated",
            entity: "Shift",
            entityId: shift.Id.ToString(),
            oldValue: prevOutcome.ToString(),
            newValue: shift.HolidayWorkOutcome.ToString(),
            description: $"Updated holiday attendance outcome for {shift.Driver?.FullName ?? $"Driver #{shift.DriverId}"} ({rem.Vehicle?.RegistrationNumber}) on '{holiday.Name}' ({shiftDate:yyyy-MM-dd}): {prevOutcome} -> {shift.HolidayWorkOutcome} (Expected target preserved at KES {preservedRemittanceExpected:N0}).",
            performedBy: actor,
            metadataJson: metadataJson);

        bool working = shift.HolidayWorkOutcome is HolidayWorkOutcome.Worked or HolidayWorkOutcome.PartialShift or HolidayWorkOutcome.ReliefWorked;
        decimal stdTarget = rem.OriginalTarget > 0m ? rem.OriginalTarget : (rem.Vehicle?.ExpectedDailyRemittance ?? 0m);

        return Result<PendingHolidayShiftItemDto>.Success(new PendingHolidayShiftItemDto(
            ShiftId: shift.Id,
            RemittanceId: rem.Id,
            VehicleId: rem.VehicleId,
            VehicleRegistration: rem.Vehicle?.RegistrationNumber ?? $"Vehicle {rem.VehicleId}",
            DriverId: shift.DriverId,
            DriverName: shift.Driver?.FullName ?? $"Driver {shift.DriverId}",
            ShiftType: shift.ShiftType,
            IsDayOff: shift.IsDayOff,
            StandardTarget: stdTarget,
            CurrentTarget: shift.IndicativeTarget,
            WorkOutcome: shift.HolidayWorkOutcome,
            IsWorking: working
        ));
    }

    private async Task<int> GetHolidayLeadNotificationDaysAsync()
    {
        var setting = await _dbContext.SystemSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.SettingKey == "HolidayLeadNotificationDays");
        return int.TryParse(setting?.SettingValue, out int parsed) ? Math.Clamp(parsed, 0, 30) : 1;
    }

    public async Task<IReadOnlyList<PendingHolidayDecisionSummaryDto>> GetPendingHolidayDecisionsAsync(
        bool includeDecided = false,
        bool withinLeadWindowOnly = false)
    {
        var todayEat = DateOnly.FromDateTime(BusinessTime.GetCurrentBusinessDateEat());
        int leadDays = await GetHolidayLeadNotificationDaysAsync();
        var leadCutoff = todayEat.AddDays(leadDays);
        var holidays = await _dbContext.PublicHolidays.AsNoTracking().OrderBy(h => h.Date).ToListAsync();
        var decisions = await _dbContext.PublicHolidayOccurrenceDecisions
            .Include(d => d.PublicHoliday)
            .AsNoTracking()
            .ToListAsync();

        var existingKeys = decisions.Select(d => (d.PublicHolidayId, d.HolidayDate)).ToHashSet();
        var lookaheadEnd = withinLeadWindowOnly ? leadCutoff : todayEat.AddDays(365);

        // Include today's and upcoming holiday occurrences (e.g., recurring annual holidays for current/next year)
        foreach (var hol in holidays)
        {
            if (!hol.IsRecurringAnnual)
            {
                if (hol.Date <= lookaheadEnd && hol.Date >= todayEat.AddDays(-30) && !existingKeys.Contains((hol.Id, hol.Date)))
                {
                    var ensured = await EnsureHolidayOccurrenceDecisionAsync(hol.Id, hol.Date);
                    decisions.Add(ensured);
                    existingKeys.Add((hol.Id, hol.Date));
                }
            }
            else
            {
                foreach (int year in new[] { todayEat.Year - 1, todayEat.Year, todayEat.Year + 1 }.Distinct())
                {
                    if (DateTime.DaysInMonth(year, hol.Date.Month) < hol.Date.Day) continue;
                    var occDate = new DateOnly(year, hol.Date.Month, hol.Date.Day);
                    if (occDate >= todayEat.AddDays(-30) && occDate <= lookaheadEnd && !existingKeys.Contains((hol.Id, occDate)))
                    {
                        var ensured = await EnsureHolidayOccurrenceDecisionAsync(hol.Id, occDate);
                        decisions.Add(ensured);
                        existingKeys.Add((hol.Id, occDate));
                    }
                }
            }
        }

        var filtered = includeDecided
            ? decisions.AsEnumerable()
            : decisions.Where(d => d.DecisionStatus == HolidayDecisionStatus.Pending);

        if (withinLeadWindowOnly)
        {
            filtered = filtered.Where(d => d.HolidayDate <= leadCutoff);
        }

        var results = new List<PendingHolidayDecisionSummaryDto>();
        foreach (var d in filtered.OrderBy(x => x.HolidayDate))
        {
            var item = await GetHolidayDecisionDetailAsync(d.PublicHolidayId, d.HolidayDate);
            if (item != null) results.Add(item);
        }

        return results;
    }

    public async Task<PendingHolidayDecisionSummaryDto?> GetHolidayDecisionDetailAsync(int holidayId, DateOnly date)
    {
        var holiday = await _dbContext.PublicHolidays.AsNoTracking().FirstOrDefaultAsync(h => h.Id == holidayId);
        if (holiday == null) return null;

        var decision = await _dbContext.PublicHolidayOccurrenceDecisions
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.PublicHolidayId == holidayId && d.HolidayDate == date);

        var targetDt = date.ToDateTime(TimeOnly.MinValue);
        await GetOrCreateDailyRemittancesForDateAsync(targetDt, respectVehicleInceptionDate: true);

        var remittances = await _dbContext.DailyRemittances
            .AsNoTracking()
            .Include(r => r.Vehicle)
            .Include(r => r.Driver)
            .Include(r => r.DriverShifts)
                .ThenInclude(s => s.Driver)
            .Where(r => r.RemittanceDate == targetDt)
            .OrderBy(r => r.Vehicle.RegistrationNumber)
            .ToListAsync();

        var shiftItems = new List<PendingHolidayShiftItemDto>();
        decimal totalStd = 0m;
        decimal totalCurrent = 0m;
        foreach (var rem in remittances)
        {
            decimal stdVehTarget = rem.OriginalTarget > 0m ? rem.OriginalTarget : (rem.Vehicle?.ExpectedDailyRemittance ?? 0m);
            bool offRoad = rem.Vehicle != null && rem.Vehicle.Status != VehicleStatus.Active;
            if (!offRoad)
            {
                totalStd += stdVehTarget;
                totalCurrent += rem.Status == DailyRemittanceStatus.Exempted || rem.IsHolidayDecisionPending ? 0m : rem.ExpectedAmount;
            }

            if (rem.DriverShifts.Count > 0)
            {
                foreach (var sh in rem.DriverShifts)
                {
                    bool working = sh.HolidayWorkOutcome is HolidayWorkOutcome.Worked or HolidayWorkOutcome.PartialShift or HolidayWorkOutcome.ReliefWorked
                        || (sh.HolidayWorkOutcome == HolidayWorkOutcome.NotApplicable && !sh.IsDayOff && !rem.IsHolidayDecisionPending && rem.Status != DailyRemittanceStatus.Exempted);
                    shiftItems.Add(new PendingHolidayShiftItemDto(
                        ShiftId: sh.Id,
                        RemittanceId: rem.Id,
                        VehicleId: rem.VehicleId,
                        VehicleRegistration: rem.Vehicle?.RegistrationNumber ?? $"Vehicle {rem.VehicleId}",
                        DriverId: sh.DriverId,
                        DriverName: sh.Driver?.FullName ?? $"Driver {sh.DriverId}",
                        ShiftType: sh.ShiftType,
                        IsDayOff: sh.IsDayOff,
                        StandardTarget: offRoad ? 0m : stdVehTarget,
                        CurrentTarget: sh.IndicativeTarget,
                        WorkOutcome: sh.HolidayWorkOutcome,
                        IsWorking: working
                    ));
                }
            }
            else if (rem.DriverId.HasValue)
            {
                shiftItems.Add(new PendingHolidayShiftItemDto(
                    ShiftId: null,
                    RemittanceId: rem.Id,
                    VehicleId: rem.VehicleId,
                    VehicleRegistration: rem.Vehicle?.RegistrationNumber ?? $"Vehicle {rem.VehicleId}",
                    DriverId: rem.DriverId.Value,
                    DriverName: rem.Driver?.FullName ?? $"Driver {rem.DriverId}",
                    ShiftType: ShiftType.FullDay,
                    IsDayOff: false,
                    StandardTarget: offRoad ? 0m : stdVehTarget,
                    CurrentTarget: rem.ExpectedAmount,
                    WorkOutcome: rem.IsHolidayDecisionPending ? HolidayWorkOutcome.Pending : HolidayWorkOutcome.HolidayOff,
                    IsWorking: false
                ));
            }
        }

        var closedPeriod = await GetClosedAccountingPeriodAsync(date);
        bool isPeriodLocked = closedPeriod != null;
        string? lockedMsg = isPeriodLocked
            ? $"Cannot modify holiday targets or shift outcomes for a closed accounting period ({date:MMM yyyy})."
            : null;
        var todayEat = DateOnly.FromDateTime(BusinessTime.GetCurrentBusinessDateEat());
        int leadDays = await GetHolidayLeadNotificationDaysAsync();
        int daysUntil = date.DayNumber - todayEat.DayNumber;
        bool isWithinLeadWindow = date <= todayEat.AddDays(leadDays);

        return new PendingHolidayDecisionSummaryDto(
            PublicHolidayId: holiday.Id,
            HolidayName: holiday.Name,
            HolidayDate: date,
            IsRecurringAnnual: holiday.IsRecurringAnnual,
            DecisionStatus: decision?.DecisionStatus ?? HolidayDecisionStatus.Pending,
            TargetPercentage: decision?.TargetPercentage,
            FallbackApplied: decision?.FallbackApplied ?? false,
            TotalRemittancesCount: remittances.Count,
            TotalShiftsCount: shiftItems.Count,
            TotalStandardExpectedTarget: totalStd,
            TotalCurrentTarget: totalCurrent,
            Notes: decision?.Notes ?? holiday.Notes,
            DecidedByUserId: decision?.DecidedByUserId,
            DecidedAtUtc: decision?.DecidedAtUtc,
            Shifts: shiftItems,
            IsPeriodLocked: isPeriodLocked,
            LockedPeriodMessage: lockedMsg,
            DaysUntilHoliday: daysUntil,
            IsWithinLeadWindow: isWithinLeadWindow,
            LeadNotificationDays: leadDays
        );
    }

    public async Task<Result<RemittanceItemDto>> RecordVoluntaryHolidayCollectionAsync(int remittanceId, decimal amount, string? notes, string recordedBy)
    {
        if (amount <= 0m)
            return Result<RemittanceItemDto>.Failure("Collection amount must be greater than zero.");

        var rem = await _dbContext.DailyRemittances
            .Include(r => r.Vehicle)
                .ThenInclude(v => v.Route)
            .Include(r => r.Driver)
            .Include(r => r.Adjustments)
            .Include(r => r.Allocations)
            .Include(r => r.DriverShifts)
                .ThenInclude(s => s.Driver)
            .FirstOrDefaultAsync(r => r.Id == remittanceId);

        if (rem == null)
            return Result<RemittanceItemDto>.Failure("Daily remittance record not found.");

        var closedPeriod = await GetClosedAccountingPeriodAsync(DateOnly.FromDateTime(rem.RemittanceDate));
        if (closedPeriod != null)
        {
            return Result<RemittanceItemDto>.Failure(
                $"Cannot record holiday collections for a closed accounting period ({closedPeriod.PeriodCode}).");
        }

        decimal oldActual = rem.ActualRemittedAmount;
        rem.ActualRemittedAmount += amount;
        rem.CachedAllocatedAmount = Math.Max(rem.CachedAllocatedAmount, rem.ActualRemittedAmount);
        rem.UpdatedAt = DateTime.UtcNow;

        if (!string.IsNullOrWhiteSpace(notes))
        {
            rem.Notes = string.IsNullOrWhiteSpace(rem.Notes) ? notes.Trim() : $"{rem.Notes} | {notes.Trim()}";
        }

        if (rem.Status != DailyRemittanceStatus.Exempted && rem.Status != DailyRemittanceStatus.PendingHolidayDecision && !rem.IsHolidayDecisionPending)
        {
            rem.RecalculateStatus();
        }
        else if (rem.Status == DailyRemittanceStatus.Exempted)
        {
            // Explicitly ensure ExpectedAmount remains 0 and status remains Exempted without corrupting arrears or overpayment balance
            rem.ExpectedAmount = 0m;
        }

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "VoluntaryHolidayCollectionRecorded",
            entity: "DailyRemittance",
            entityId: rem.Id.ToString(),
            oldValue: System.Text.Json.JsonSerializer.Serialize(new
            {
                rem.ExpectedAmount,
                ActualRemittedAmount = oldActual,
                Status = rem.Status.ToString()
            }),
            newValue: System.Text.Json.JsonSerializer.Serialize(new
            {
                rem.ExpectedAmount,
                ActualRemittedAmount = rem.ActualRemittedAmount,
                AddedAmount = amount,
                Status = rem.Status.ToString()
            }),
            description: $"Recorded voluntary holiday collection of KES {amount:N2} on {rem.Vehicle?.RegistrationNumber} ({rem.RemittanceDate:yyyy-MM-dd}, Status={rem.Status}).",
            performedBy: recordedBy);

        var detail = await GetRemittanceDetailAsync(rem.Id);
        return detail.IsSuccess
            ? Result<RemittanceItemDto>.Success(detail.Value!.Remittance)
            : Result<RemittanceItemDto>.Failure(detail.ErrorMessage ?? "Failed to load updated remittance.");
    }

    public static string BuildHolidayNotificationDedupKey(int holidayId, DateOnly date)
        => $"HOL_DECISION:{holidayId}:{date:yyyy-MM-dd}";
}
