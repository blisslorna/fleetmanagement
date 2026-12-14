using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Common;
using FleetLedger.Domain.Entities;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[RequirePermission("fleet.view", "drivers.view", "fleet.shifts", "Shifts.Holiday.View", "Shifts.Holiday.MarkAttendance", "Shifts.Holiday.ApproveDecision", "Shifts.Holiday.OverrideDecision")]
[Route("api/[controller]")]
public class ShiftsController(
    FleetLedgerDbContext dbContext,
    IDailyRemittanceService remittanceService,
    IAuditService auditService,
    HolidayDecisionProcessor? holidayProcessor = null) : ControllerBase
{
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IDailyRemittanceService _remittanceService = remittanceService;
    private readonly IAuditService _auditService = auditService;
    private readonly HolidayDecisionProcessor? _holidayProcessor = holidayProcessor;

    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary([FromQuery] string? date = null)
    {
        var targetDate = ParseDateOrDefault(date);

        // Ensure remittances exist for vehicles on target date
        await _remittanceService.GetOrCreateDailyRemittancesForDateAsync(targetDate, respectVehicleInceptionDate: true);

        var remittances = await _dbContext.DailyRemittances
            .Include(r => r.Vehicle)
            .Include(r => r.DriverShifts)
                .ThenInclude(ds => ds.Driver)
            .Where(r => r.RemittanceDate == targetDate)
            .ToListAsync();

        var activeVehicles = await _dbContext.Vehicles
            .Where(v => v.Status == VehicleStatus.Active)
            .ToListAsync();

        int vehiclesScheduled = remittances
            .Count(r => r.DriverShifts.Any(s => !s.IsDayOff && s.ScheduleStatus != ScheduleStatus.Cancelled));

        var workingDriverIds = remittances
            .SelectMany(r => r.DriverShifts)
            .Where(s => !s.IsDayOff && s.ScheduleStatus != ScheduleStatus.Cancelled)
            .Select(s => s.DriverId)
            .Distinct()
            .ToList();

        int driversScheduled = workingDriverIds.Count;

        // Attention needed: active vehicles with no scheduled drivers + any driver double-booked across vehicles
        int unassignedVehicles = activeVehicles
            .Count(v => !remittances.Any(r => r.VehicleId == v.Id && r.DriverShifts.Any(s => !s.IsDayOff && s.ScheduleStatus != ScheduleStatus.Cancelled)));

        var multiAssignedDrivers = remittances
            .SelectMany(r => r.DriverShifts.Where(s => !s.IsDayOff && s.ScheduleStatus != ScheduleStatus.Cancelled).Select(s => new { s.DriverId, r.VehicleId }))
            .GroupBy(x => x.DriverId)
            .Count(g => g.Select(x => x.VehicleId).Distinct().Count() > 1);

        int shiftsRequiringAttention = unassignedVehicles + multiAssignedDrivers;

        return Ok(new ShiftsSummaryDto(
            VehiclesScheduled: vehiclesScheduled,
            DriversScheduled: driversScheduled,
            ShiftsRequiringAttention: shiftsRequiringAttention
        ));
    }

    [HttpGet("daily")]
    public async Task<IActionResult> GetDailySchedule(
        [FromQuery] string? date = null,
        [FromQuery] int? vehicleId = null,
        [FromQuery] string? searchTerm = null)
    {
        var targetDate = ParseDateOrDefault(date);

        // Ensure remittances exist
        await _remittanceService.GetOrCreateDailyRemittancesForDateAsync(targetDate, respectVehicleInceptionDate: true);

        var query = _dbContext.DailyRemittances
            .Include(r => r.Vehicle)
            .Include(r => r.DriverShifts)
                .ThenInclude(ds => ds.Driver)
            .Include(r => r.Allocations)
            .Include(r => r.Adjustments)
            .Where(r => r.RemittanceDate == targetDate)
            .AsQueryable();

        if (vehicleId.HasValue && vehicleId.Value > 0)
        {
            query = query.Where(r => r.VehicleId == vehicleId.Value);
        }

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var term = searchTerm.Trim();
            query = query.Where(r =>
                r.Vehicle.RegistrationNumber.Contains(term) ||
                r.DriverShifts.Any(s => s.Driver.FullName.Contains(term)));
        }

        var remittances = await query
            .OrderBy(r => r.Vehicle.RegistrationNumber)
            .ToListAsync();

        var holidays = await _dbContext.PublicHolidays.AsNoTracking().ToListAsync();
        var matchedHoliday = MatchHoliday(holidays, targetDate);
        bool isHoliday = matchedHoliday != null;
        string? holidayName = matchedHoliday?.Name;
        PublicHolidayOccurrenceDecision? holidayDecision = null;
        if (matchedHoliday != null)
        {
            var dateOnly = DateOnly.FromDateTime(targetDate);
            holidayDecision = await _dbContext.PublicHolidayOccurrenceDecisions
                .AsNoTracking()
                .FirstOrDefaultAsync(d => d.PublicHolidayId == matchedHoliday.Id && d.HolidayDate == dateOnly);
        }
        bool isPendingHolidayDecision = isHoliday && (holidayDecision == null || holidayDecision.DecisionStatus == HolidayDecisionStatus.Pending);
        bool isHolidayExempt = isHoliday && holidayDecision?.DecisionStatus == HolidayDecisionStatus.Exempted;

        var result = remittances.Select(r =>
        {
            bool effectivePending = isPendingHolidayDecision || r.IsHolidayDecisionPending || r.Status == DailyRemittanceStatus.PendingHolidayDecision;
            bool effectiveExempt = isHolidayExempt || r.Status == DailyRemittanceStatus.Exempted;

            var shifts = r.DriverShifts
                .OrderBy(s => s.StartTime ?? TimeSpan.Zero)
                .Select(s => new ShiftScheduleItemDto(
                    Id: s.Id,
                    DailyRemittanceId: r.Id,
                    VehicleId: r.VehicleId,
                    VehicleRegistration: r.Vehicle.RegistrationNumber,
                    DriverId: s.DriverId,
                    DriverName: s.Driver?.FullName ?? $"Driver {s.DriverId}",
                    DriverPhoneNumber: s.Driver?.PhoneNumber,
                    ShiftType: s.ShiftType,
                    ScheduleStatus: s.ScheduleStatus,
                    StartTime: s.StartTime,
                    EndTime: s.EndTime,
                    IsDayOff: s.IsDayOff,
                    IsReplacementDriver: s.IsReplacementDriver,
                    Notes: s.Notes,
                    OperatingDate: r.RemittanceDate,
                    IsPublicHoliday: isHoliday,
                    PublicHolidayName: holidayName,
                    IndicativeTarget: (effectivePending || effectiveExempt) ? 0m : s.IndicativeTarget,
                    HolidayWorkOutcome: s.HolidayWorkOutcome,
                    HolidayDecisionStatus: holidayDecision?.DecisionStatus,
                    IsHolidayDecisionPending: effectivePending
                )).ToList();

            return new VehicleDailyScheduleDto(
                VehicleId: r.VehicleId,
                VehicleRegistration: r.Vehicle.RegistrationNumber,
                VehicleMakeModel: $"{r.Vehicle.Make} {r.Vehicle.Model}",
                VehicleStatus: r.Vehicle.Status,
                EffectiveDailyTarget: (effectivePending || effectiveExempt) ? 0m : r.GetEffectiveTarget(),
                DailyRemittanceId: r.Id,
                RemittanceStatus: r.Status,
                AllocatedAmount: r.GetAuthoritativeAllocatedAmount(),
                OutstandingBalance: (effectivePending || effectiveExempt) ? 0m : r.GetAuthoritativeBalance(),
                Shifts: shifts,
                IsPublicHoliday: isHoliday,
                PublicHolidayName: holidayName,
                PublicHolidayId: matchedHoliday?.Id,
                HolidayDecisionStatus: holidayDecision?.DecisionStatus,
                IsHolidayDecisionPending: effectivePending,
                HolidayTargetPercentage: holidayDecision?.TargetPercentage,
                HolidayFallbackApplied: holidayDecision?.FallbackApplied ?? false,
                ActualRemittedAmount: r.ActualRemittedAmount
            );
        }).ToList();

        return Ok(result);
    }

    [HttpGet("weekly")]
    public async Task<IActionResult> GetWeeklySchedule(
        [FromQuery] string? startDate = null,
        [FromQuery] int? vehicleId = null,
        [FromQuery] int? driverId = null)
    {
        var start = ParseDateOrDefault(startDate);
        // Align to Monday of that week
        int diff = (7 + (start.DayOfWeek - DayOfWeek.Monday)) % 7;
        var monday = start.AddDays(-1 * diff).Date;
        var sunday = monday.AddDays(6).Date;

        // Ensure remittances exist across all 7 days
        for (var d = monday; d <= sunday; d = d.AddDays(1))
        {
            await _remittanceService.GetOrCreateDailyRemittancesForDateAsync(d, respectVehicleInceptionDate: true);
        }

        var driversQuery = _dbContext.Drivers
            .Where(d => d.Status == DriverStatus.Active)
            .AsQueryable();

        if (driverId.HasValue && driverId.Value > 0)
        {
            driversQuery = driversQuery.Where(d => d.Id == driverId.Value);
        }

        var drivers = await driversQuery.OrderBy(d => d.FullName).ToListAsync();

        var shifts = await _dbContext.DailyRemittanceDriverShifts
            .Include(s => s.Driver)
            .Include(s => s.DailyRemittance)
                .ThenInclude(r => r.Vehicle)
            .Where(s => s.DailyRemittance.RemittanceDate >= monday && s.DailyRemittance.RemittanceDate <= sunday)
            .ToListAsync();

        if (vehicleId.HasValue && vehicleId.Value > 0)
        {
            shifts = [.. shifts.Where(s => s.DailyRemittance.VehicleId == vehicleId.Value)];
        }

        var holidays = await _dbContext.PublicHolidays.AsNoTracking().ToListAsync();
        var driverRows = new List<WeeklyDriverScheduleDto>();
        int totalShifts = 0;

        foreach (var drv in drivers)
        {
            var dayCells = new List<WeeklyShiftCellDto>();
            for (int i = 0; i < 7; i++)
            {
                var curDay = monday.AddDays(i);
                var matchedHoliday = MatchHoliday(holidays, curDay);
                var matchingShifts = shifts.Where(s => s.DriverId == drv.Id && s.DailyRemittance.RemittanceDate == curDay).ToList();
                var primaryShift = matchingShifts.FirstOrDefault();
                bool hasConflict = matchingShifts.Count > 1;

                if (primaryShift != null)
                {
                    totalShifts++;
                    dayCells.Add(new WeeklyShiftCellDto(
                        Date: curDay,
                        ShiftId: primaryShift.Id,
                        VehicleId: primaryShift.DailyRemittance?.VehicleId ?? 0,
                        VehicleRegistration: primaryShift.DailyRemittance?.Vehicle?.RegistrationNumber,
                        ShiftType: primaryShift.ShiftType,
                        ScheduleStatus: primaryShift.ScheduleStatus,
                        StartTime: primaryShift.StartTime,
                        EndTime: primaryShift.EndTime,
                        IsDayOff: primaryShift.IsDayOff,
                        HasConflict: hasConflict,
                        IsPublicHoliday: matchedHoliday != null,
                        PublicHolidayName: matchedHoliday?.Name
                    ));
                }
                else
                {
                    dayCells.Add(new WeeklyShiftCellDto(
                        Date: curDay,
                        ShiftId: null,
                        VehicleId: null,
                        VehicleRegistration: null,
                        ShiftType: null,
                        ScheduleStatus: null,
                        StartTime: null,
                        EndTime: null,
                        IsDayOff: false,
                        HasConflict: false,
                        IsPublicHoliday: matchedHoliday != null,
                        PublicHolidayName: matchedHoliday?.Name
                    ));
                }
            }

            driverRows.Add(new WeeklyDriverScheduleDto(
                DriverId: drv.Id,
                DriverName: drv.FullName,
                DriverPhoneNumber: drv.PhoneNumber,
                Days: dayCells
            ));
        }

        // Count unassigned vehicles across the week
        var activeVehicles = await _dbContext.Vehicles.Where(v => v.Status == VehicleStatus.Active).ToListAsync();
        int unassignedVehiclesCount = activeVehicles.Count(v => !shifts.Any(s => s.DailyRemittance.VehicleId == v.Id && !s.IsDayOff));

        return Ok(new WeeklyScheduleResultDto(
            StartDate: monday,
            EndDate: sunday,
            Drivers: driverRows,
            TotalShiftsInWeek: totalShifts,
            UnassignedVehiclesCount: unassignedVehiclesCount
        ));
    }

    [HttpPost]
    [RequirePermission("fleet.shifts")]
    public async Task<IActionResult> CreateShift([FromBody] CreateOrUpdateShiftDto dto)
    {
        var targetDate = dto.OperatingDate.Date;
        if (await IsDateInClosedPeriodAsync(targetDate))
            return Conflict(new { message = $"Cannot schedule shift on {targetDate:yyyy-MM-dd} because its accounting period is closed." });

        // Validation
        var vehicle = await _dbContext.Vehicles.FindAsync(dto.VehicleId);
        if (vehicle == null) return BadRequest(new { message = "Vehicle not found." });
        if (vehicle.Status != VehicleStatus.Active && vehicle.Status != VehicleStatus.UnderMaintenance)
        {
            return BadRequest(new { message = $"Cannot schedule vehicle with status '{vehicle.Status}'." });
        }

        var driver = await _dbContext.Drivers.FindAsync(dto.DriverId);
        if (driver == null) return BadRequest(new { message = "Driver not found." });
        if (driver.Status != DriverStatus.Active)
        {
            return BadRequest(new { message = $"Cannot schedule driver with status '{driver.Status}'. Only Active drivers can be scheduled." });
        }

        var (complianceMode, complianceWarnings) = await EvaluateShiftComplianceGuardrailsAsync(vehicle, driver);
        if (string.Equals(complianceMode, "Block", StringComparison.OrdinalIgnoreCase) && complianceWarnings.Count > 0)
        {
            return BadRequest(new { message = $"Shift blocked by compliance policy: {string.Join(" | ", complianceWarnings)}", warnings = complianceWarnings });
        }

        // Check for conflicting active shifts for this driver on the same date (on OTHER vehicles)
        var conflictingShifts = await _dbContext.DailyRemittanceDriverShifts
            .Include(s => s.DailyRemittance)
                .ThenInclude(r => r.Vehicle)
            .Where(s => s.DriverId == dto.DriverId
                     && s.DailyRemittance.RemittanceDate == targetDate
                     && s.DailyRemittance.VehicleId != dto.VehicleId
                     && s.ScheduleStatus != ScheduleStatus.Cancelled)
            .ToListAsync();

        if (conflictingShifts.Count > 0 && !dto.OverrideConflicts)
        {
            var conflictVeh = conflictingShifts[0].DailyRemittance?.Vehicle?.RegistrationNumber ?? "another vehicle";
            return Conflict(new ShiftValidationResultDto(
                IsValid: false,
                HasConflict: true,
                ConflictMessage: $"{driver.FullName} is already scheduled on {conflictVeh} for {targetDate:dd/MM/yyyy} ({conflictingShifts[0].ShiftType}). Confirm override if this is an approved handover or secondary shift.",
                CanOverride: true
            ));
        }

        // Ensure remittance exists for vehicle/date
        await _remittanceService.GetOrCreateDailyRemittancesForDateAsync(targetDate, respectVehicleInceptionDate: true);
        var remittance = await _dbContext.DailyRemittances
            .Include(r => r.Vehicle)
            .Include(r => r.DriverShifts)
            .FirstOrDefaultAsync(r => r.VehicleId == dto.VehicleId && r.RemittanceDate == targetDate);

        if (remittance == null)
        {
            return BadRequest(new { message = "Failed to locate or create daily remittance for vehicle." });
        }

        decimal baseVehicleTarget = remittance.OriginalTarget > 0m
            ? remittance.OriginalTarget
            : (remittance.Vehicle?.ExpectedDailyRemittance ?? remittance.ExpectedAmount);
        decimal shiftRatio = dto.IsDayOff ? 0m : await ResolveShiftTargetRatioAsync(dto.ShiftType.ToString(), dto.Notes);
        decimal indicativeTarget = dto.IsDayOff ? 0m : Math.Round(baseVehicleTarget * shiftRatio, 2);

        // If GetOrCreateDailyRemittancesForDateAsync auto-created a default shift for this same driver on this remittance, update it in-place
        var existingSameDriverShift = remittance.DriverShifts
            .FirstOrDefault(s => s.DriverId == dto.DriverId && s.ScheduleStatus != ScheduleStatus.Cancelled);

        DailyRemittanceDriverShift shift;
        if (existingSameDriverShift != null)
        {
            shift = existingSameDriverShift;
            shift.ShiftType = dto.ShiftType;
            shift.ScheduleStatus = dto.IsDayOff ? ScheduleStatus.DayOff : (dto.ScheduleStatus ?? ScheduleStatus.Scheduled);
            shift.StartTime = dto.StartTime;
            shift.EndTime = dto.EndTime;
            shift.IndicativeTarget = indicativeTarget;
            shift.IsDayOff = dto.IsDayOff;
            shift.Notes = dto.Notes;
        }
        else
        {
            shift = new DailyRemittanceDriverShift
            {
                DailyRemittanceId = remittance.Id,
                DriverId = dto.DriverId,
                ShiftType = dto.ShiftType,
                ScheduleStatus = dto.IsDayOff ? ScheduleStatus.DayOff : (dto.ScheduleStatus ?? ScheduleStatus.Scheduled),
                StartTime = dto.StartTime,
                EndTime = dto.EndTime,
                IndicativeTarget = indicativeTarget,
                IsDayOff = dto.IsDayOff,
                IsReplacementDriver = false,
                Notes = dto.Notes
            };
            _dbContext.DailyRemittanceDriverShifts.Add(shift);
            remittance.DriverShifts.Add(shift);
        }

        var activeWorkingShifts = remittance.DriverShifts
            .Where(s => !s.IsDayOff && s.ScheduleStatus != ScheduleStatus.Cancelled)
            .ToList();

        if (dto.IsDayOff && (dto.ExemptVehicleTarget || activeWorkingShifts.Count == 0))
        {
            remittance.Status = DailyRemittanceStatus.Exempted;
            remittance.ExpectedAmount = 0m;
            remittance.Notes = string.IsNullOrWhiteSpace(remittance.Notes)
                ? $"Exempted: Driver day off ({dto.Reason ?? "Vehicle grounded"})"
                : $"{remittance.Notes}; Exempted: Driver day off ({dto.Reason ?? "Vehicle grounded"})";
        }
        else if (activeWorkingShifts.Count > 0)
        {
            if (remittance.Status == DailyRemittanceStatus.Exempted)
                remittance.Status = DailyRemittanceStatus.Pending;

            decimal anchoredTarget = remittance.ExpectedAmount > 0m && remittance.ExpectedAmount < baseVehicleTarget
                ? remittance.ExpectedAmount
                : baseVehicleTarget;
            remittance.ExpectedAmount = anchoredTarget;
            DailyRemittanceService.DistributeTargetAcrossWorkingShifts(remittance.DriverShifts, anchoredTarget);
            remittance.RecalculateStatus();
        }

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "ShiftCreated",
            entity: "DailyRemittanceDriverShift",
            entityId: shift.Id.ToString(),
            oldValue: null,
            newValue: $"Driver: {driver.FullName}, Vehicle: {vehicle.RegistrationNumber}, Shift: {dto.ShiftType}, Date: {targetDate:yyyy-MM-dd}, Exempted: {dto.ExemptVehicleTarget}",
            description: $"Created shift for {driver.FullName} on {vehicle.RegistrationNumber}. Notes: {dto.Notes ?? "None"}. Reason: {dto.Reason ?? "Initial assignment"}"
        );

        return Ok(new { success = true, shiftId = shift.Id, warnings = complianceWarnings });
    }

    [HttpPut("{id}")]
    [RequirePermission("fleet.shifts")]
    public async Task<IActionResult> UpdateShift(int id, [FromBody] CreateOrUpdateShiftDto dto)
    {
        var shift = await _dbContext.DailyRemittanceDriverShifts
            .Include(s => s.Driver)
            .Include(s => s.DailyRemittance)
                .ThenInclude(r => r.Vehicle)
            .FirstOrDefaultAsync(s => s.Id == id);

        if (shift == null) return NotFound(new { message = "Shift not found." });

        if (shift.DailyRemittance != null && await IsDateInClosedPeriodAsync(shift.DailyRemittance.RemittanceDate))
            return Conflict(new { message = $"Cannot update shift on {shift.DailyRemittance.RemittanceDate:yyyy-MM-dd} because its accounting period is closed." });

        var oldSummary = $"Driver: {shift.Driver?.FullName}, Shift: {shift.ShiftType}, Times: {shift.StartTime}-{shift.EndTime}, Status: {shift.ScheduleStatus}, DayOff: {shift.IsDayOff}";

        shift.ShiftType = dto.ShiftType;
        shift.ScheduleStatus = dto.IsDayOff ? ScheduleStatus.DayOff : (dto.ScheduleStatus ?? ScheduleStatus.Scheduled);
        shift.StartTime = dto.StartTime;
        shift.EndTime = dto.EndTime;
        shift.IsDayOff = dto.IsDayOff;
        shift.Notes = dto.Notes;

        if (shift.DailyRemittance != null)
        {
            decimal baseVehicleTarget = shift.DailyRemittance.OriginalTarget > 0m
                ? shift.DailyRemittance.OriginalTarget
                : (shift.DailyRemittance.Vehicle?.ExpectedDailyRemittance ?? shift.DailyRemittance.ExpectedAmount);
            decimal shiftRatio = dto.IsDayOff ? 0m : await ResolveShiftTargetRatioAsync(dto.ShiftType.ToString(), dto.Notes);
            shift.IndicativeTarget = dto.IsDayOff ? 0m : Math.Round(baseVehicleTarget * shiftRatio, 2);

            var otherShifts = await _dbContext.DailyRemittanceDriverShifts
                .Where(s => s.DailyRemittanceId == shift.DailyRemittanceId && s.Id != shift.Id)
                .ToListAsync();
            var activeWorkingShifts = otherShifts
                .Append(shift)
                .Where(s => !s.IsDayOff && s.ScheduleStatus != ScheduleStatus.Cancelled)
                .ToList();

            if (dto.IsDayOff && (dto.ExemptVehicleTarget || activeWorkingShifts.Count == 0))
            {
                shift.DailyRemittance.Status = DailyRemittanceStatus.Exempted;
                shift.DailyRemittance.ExpectedAmount = 0m;
                shift.DailyRemittance.Notes = string.IsNullOrWhiteSpace(shift.DailyRemittance.Notes)
                    ? $"Exempted: Driver day off ({dto.Reason ?? "Vehicle grounded"})"
                    : $"{shift.DailyRemittance.Notes}; Exempted: Driver day off ({dto.Reason ?? "Vehicle grounded"})";
            }
            else if (activeWorkingShifts.Count > 0)
            {
                if (shift.DailyRemittance.Status == DailyRemittanceStatus.Exempted)
                {
                    shift.DailyRemittance.Status = DailyRemittanceStatus.Pending;
                }
                decimal anchoredTarget = shift.DailyRemittance.ExpectedAmount > 0m && shift.DailyRemittance.ExpectedAmount < baseVehicleTarget
                    ? shift.DailyRemittance.ExpectedAmount
                    : baseVehicleTarget;
                shift.DailyRemittance.ExpectedAmount = anchoredTarget;
                DailyRemittanceService.DistributeTargetAcrossWorkingShifts(otherShifts.Append(shift).ToList(), anchoredTarget);
                shift.DailyRemittance.RecalculateStatus();
            }
        }

        await _dbContext.SaveChangesAsync();

        var newSummary = $"Driver: {shift.Driver?.FullName}, Shift: {shift.ShiftType}, Times: {shift.StartTime}-{shift.EndTime}, Status: {shift.ScheduleStatus}, DayOff: {shift.IsDayOff}, Exempted: {dto.ExemptVehicleTarget}";

        await _auditService.LogAsync(
            action: "ShiftUpdated",
            entity: "DailyRemittanceDriverShift",
            entityId: shift.Id.ToString(),
            oldValue: oldSummary,
            newValue: newSummary,
            description: $"Updated shift for {shift.Driver?.FullName ?? "driver"} on {shift.DailyRemittance?.Vehicle?.RegistrationNumber ?? "assigned vehicle"}. Reason: {dto.Reason ?? "Shift adjustment"}"
        );

        return Ok(new { success = true });
    }

    [HttpPost("{id}/day-off")]
    [RequirePermission("fleet.shifts")]
    public async Task<IActionResult> MarkDayOff(int id, [FromBody] DayOffRequestDto? req)
    {
        var shift = await _dbContext.DailyRemittanceDriverShifts
            .Include(s => s.Driver)
            .Include(s => s.DailyRemittance)
                .ThenInclude(r => r.Vehicle)
            .FirstOrDefaultAsync(s => s.Id == id);

        if (shift == null) return NotFound(new { message = "Shift not found." });

        if (shift.DailyRemittance != null && await IsDateInClosedPeriodAsync(shift.DailyRemittance.RemittanceDate))
            return Conflict(new { message = $"Cannot mark day off on {shift.DailyRemittance.RemittanceDate:yyyy-MM-dd} because its accounting period is closed." });

        shift.IsDayOff = true;
        shift.ScheduleStatus = ScheduleStatus.DayOff;
        shift.ShiftType = ShiftType.DayOff;
        if (!string.IsNullOrWhiteSpace(req?.Reason))
        {
            shift.Notes = string.IsNullOrWhiteSpace(shift.Notes) ? $"Day off: {req.Reason}" : $"{shift.Notes}; Day off: {req.Reason}";
        }

        if (shift.DailyRemittance != null)
        {
            var otherShifts = await _dbContext.DailyRemittanceDriverShifts
                .Where(s => s.DailyRemittanceId == shift.DailyRemittanceId && s.Id != shift.Id)
                .ToListAsync();
            bool allDayOff = otherShifts.All(s => s.IsDayOff);

            if (req?.ExemptVehicleTarget == true || allDayOff)
            {
                shift.DailyRemittance.Status = DailyRemittanceStatus.Exempted;
                shift.DailyRemittance.ExpectedAmount = 0m;
                shift.DailyRemittance.Notes = string.IsNullOrWhiteSpace(shift.DailyRemittance.Notes)
                    ? $"Exempted: Driver day off ({req?.Reason ?? "Vehicle grounded"})"
                    : $"{shift.DailyRemittance.Notes}; Exempted: Driver day off ({req?.Reason ?? "Vehicle grounded"})";
            }
        }

        await _dbContext.SaveChangesAsync();

        var shiftDate = shift.DailyRemittance != null ? shift.DailyRemittance.RemittanceDate.ToString("yyyy-MM-dd") : "scheduled date";
        await _auditService.LogAsync(
            action: "ShiftDayOffRecorded",
            entity: "DailyRemittanceDriverShift",
            entityId: shift.Id.ToString(),
            oldValue: "IsDayOff: false",
            newValue: $"IsDayOff: true, VehicleExempted: {req?.ExemptVehicleTarget == true}",
            description: $"Driver {shift.Driver?.FullName ?? "driver"} marked as off duty for {shiftDate}. Vehicle target exempted: {req?.ExemptVehicleTarget == true}. Reason: {req?.Reason ?? "Day off request"}"
        );

        return Ok(new { success = true });
    }

    [HttpPost("{id}/cancel")]
    [HttpDelete("{id}")]
    [RequirePermission("fleet.shifts")]
    public async Task<IActionResult> CancelShift(int id, [FromBody] CancelShiftRequestDto? req)
    {
        var shift = await _dbContext.DailyRemittanceDriverShifts
            .Include(s => s.Driver)
            .Include(s => s.DailyRemittance)
                .ThenInclude(r => r.Vehicle)
            .FirstOrDefaultAsync(s => s.Id == id);

        if (shift == null) return NotFound(new { message = "Shift not found." });

        if (shift.DailyRemittance != null && await IsDateInClosedPeriodAsync(shift.DailyRemittance.RemittanceDate))
            return Conflict(new { message = $"Cannot cancel shift on {shift.DailyRemittance.RemittanceDate:yyyy-MM-dd} because its accounting period is closed." });

        // Non-destructive cancellation: mark as Cancelled
        shift.ScheduleStatus = ScheduleStatus.Cancelled;
        if (!string.IsNullOrWhiteSpace(req?.Reason))
        {
            shift.Notes = string.IsNullOrWhiteSpace(shift.Notes) ? $"Cancelled: {req.Reason}" : $"{shift.Notes}; Cancelled: {req.Reason}";
        }

        await _dbContext.SaveChangesAsync();

        var cancelDate = shift.DailyRemittance != null ? shift.DailyRemittance.RemittanceDate.ToString("yyyy-MM-dd") : "scheduled date";
        await _auditService.LogAsync(
            action: "ShiftCancelled",
            entity: "DailyRemittanceDriverShift",
            entityId: shift.Id.ToString(),
            oldValue: "Status: Scheduled",
            newValue: "Status: Cancelled",
            description: $"Cancelled shift for {shift.Driver?.FullName ?? "driver"} on {shift.DailyRemittance?.Vehicle?.RegistrationNumber ?? "vehicle"} ({cancelDate}). Reason: {req?.Reason ?? "Shift cancelled"}"
        );

        return Ok(new { success = true });
    }

    [HttpPost("validate")]
    public async Task<IActionResult> ValidateShift([FromBody] CreateOrUpdateShiftDto dto)
    {
        var targetDate = dto.OperatingDate.Date;
        if (await IsDateInClosedPeriodAsync(targetDate))
            return Conflict(new { message = $"Cannot schedule shift on {targetDate:yyyy-MM-dd} because its accounting period is closed." });
        var driver = await _dbContext.Drivers.FindAsync(dto.DriverId);
        if (driver == null) return BadRequest(new { message = "Driver not found." });

        if (driver.Status != DriverStatus.Active)
        {
            return Ok(new ShiftValidationResultDto(
                IsValid: false,
                HasConflict: true,
                ConflictMessage: $"Driver status is {driver.Status}. Only Active drivers can be assigned.",
                CanOverride: false
            ));
        }

        var vehicle = await _dbContext.Vehicles.FindAsync(dto.VehicleId);
        if (vehicle == null) return BadRequest(new { message = "Vehicle not found." });
        if (vehicle.Status == VehicleStatus.Sold || vehicle.Status == VehicleStatus.Decommissioned)
        {
            return Ok(new ShiftValidationResultDto(
                IsValid: false,
                HasConflict: true,
                ConflictMessage: $"Vehicle status is {vehicle.Status}. Cannot assign shifts to sold or decommissioned vehicles.",
                CanOverride: false
            ));
        }

        var conflictingShifts = await _dbContext.DailyRemittanceDriverShifts
            .Include(s => s.DailyRemittance)
                .ThenInclude(r => r.Vehicle)
            .Where(s => s.DriverId == dto.DriverId
                     && s.DailyRemittance.RemittanceDate == targetDate
                     && s.ScheduleStatus != ScheduleStatus.Cancelled
                     && (!dto.Id.HasValue || s.Id != dto.Id.Value))
            .ToListAsync();

        if (conflictingShifts.Count > 0)
        {
            var conflictVeh = conflictingShifts[0].DailyRemittance.Vehicle?.RegistrationNumber ?? "another vehicle";
            return Ok(new ShiftValidationResultDto(
                IsValid: false,
                HasConflict: true,
                ConflictMessage: $"{driver.FullName} is already scheduled on {conflictVeh} for {targetDate:dd/MM/yyyy} ({conflictingShifts[0].ShiftType}). Confirm override to proceed.",
                CanOverride: true
            ));
        }

        return Ok(new ShiftValidationResultDto(
            IsValid: true,
            HasConflict: false,
            ConflictMessage: null,
            CanOverride: false
        ));
    }

    [HttpGet("driver/{driverId}/history")]
    public async Task<IActionResult> GetDriverShiftHistory(
        int driverId,
        [FromQuery] int? year = null,
        [FromQuery] int? month = null,
        [FromQuery] string? fromDate = null,
        [FromQuery] string? toDate = null,
        [FromQuery] string? filterType = null,
        [FromQuery] string? search = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25)
    {
        var driver = await _dbContext.Drivers
            .Include(d => d.Assignments)
                .ThenInclude(a => a.Vehicle)
            .FirstOrDefaultAsync(d => d.Id == driverId);

        if (driver == null) return NotFound(new { message = "Driver not found." });

        var activeAssignment = driver.Assignments
            .Where(a => a.Status == AssignmentStatus.Active && (!a.EndDate.HasValue || a.EndDate.Value.Date >= DateTime.UtcNow.Date))
            .OrderByDescending(a => a.StartDate)
            .FirstOrDefault();

        // Date range filtering
        DateTime? parsedFrom = null;
        DateTime? parsedTo = null;

        if (!string.IsNullOrWhiteSpace(fromDate) && DateTime.TryParse(fromDate, out var f))
        {
            parsedFrom = f.Date;
        }
        if (!string.IsNullOrWhiteSpace(toDate) && DateTime.TryParse(toDate, out var t))
        {
            parsedTo = t.Date;
        }

        // Target month for visual calendar grid
        int calYear = year ?? (parsedFrom?.Year ?? DateTime.UtcNow.Year);
        int calMonth = month ?? (parsedFrom?.Month ?? DateTime.UtcNow.Month);
        if (calMonth < 1 || calMonth > 12) calMonth = DateTime.UtcNow.Month;

        var monthStartDate = new DateTime(calYear, calMonth, 1);
        var monthEndDate = new DateTime(calYear, calMonth, DateTime.DaysInMonth(calYear, calMonth));

        // Ensure daily remittances & driver shifts are materialized for any past/current dates in the target month
        // where the driver had an active assignment, so non-rest days never show "No Shift" due to unvisited dates.
        var today = BusinessTime.GetCurrentBusinessDateEat();
        var backfillEnd = monthEndDate < today ? monthEndDate : today;
        if (monthStartDate <= backfillEnd && driver.Assignments.Count > 0)
        {
            var existingShiftDates = await _dbContext.DailyRemittanceDriverShifts
                .Where(s => s.DriverId == driverId
                         && s.DailyRemittance.RemittanceDate >= monthStartDate
                         && s.DailyRemittance.RemittanceDate <= backfillEnd)
                .Select(s => s.DailyRemittance.RemittanceDate.Date)
                .Distinct()
                .ToListAsync();
            var existingDateSet = existingShiftDates.ToHashSet();

            for (var d = monthStartDate; d <= backfillEnd; d = d.AddDays(1))
            {
                if (!existingDateSet.Contains(d))
                {
                    bool wasAssignedOnDay = driver.Assignments.Any(a =>
                        a.Status == AssignmentStatus.Active &&
                        a.StartDate.Date <= d &&
                        (!a.EndDate.HasValue || a.EndDate.Value.Date >= d));

                    if (wasAssignedOnDay)
                    {
                        await _remittanceService.GetOrCreateDailyRemittancesForDateAsync(d, respectVehicleInceptionDate: true);
                    }
                }
            }
        }

        // Heal any shifts that were auto-stamped with generic "Vehicle ... Off-Road (UnderMaintenance)" outside explicit occurrence logs
        var autoStampedShifts = await _dbContext.DailyRemittanceDriverShifts
            .Include(s => s.DailyRemittance)
                .ThenInclude(r => r.Vehicle)
                    .ThenInclude(v => v.Route)
            .Where(s => s.DriverId == driverId
                     && s.OccurrenceReason != null
                     && s.OccurrenceReason.StartsWith("Vehicle ")
                     && s.OccurrenceReason.Contains(" Off-Road ("))
            .ToListAsync();

        if (autoStampedShifts.Count > 0)
        {
            foreach (var s in autoStampedShifts)
            {
                var r = s.DailyRemittance;
                var dVal = r?.RemittanceDate.Date ?? today;
                bool isRoutineOff = driver.RoutineDayOff.HasValue && driver.RoutineDayOff.Value == dVal.DayOfWeek;

                s.OccurrenceReason = null;
                s.IsDayOff = isRoutineOff;
                s.DayOffType = isRoutineOff ? "Routine" : null;
                s.ScheduleStatus = isRoutineOff ? ScheduleStatus.DayOff : ScheduleStatus.Scheduled;
                s.ShiftType = isRoutineOff ? ShiftType.DayOff : ShiftType.FullDay;
                s.Notes = isRoutineOff ? $"Routine rest day ({dVal.DayOfWeek})" : null;

                if (r != null)
                {
                    bool isNonRev = r.Vehicle != null && string.Equals(r.Vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase);
                    decimal stdTarget = r.OriginalTarget > 0m
                        ? r.OriginalTarget
                        : (isNonRev ? 0m : Math.Max(0m, r.Vehicle?.ExpectedDailyRemittance ?? 0m));
                    r.OriginalTarget = isRoutineOff ? 0m : stdTarget;
                    r.ExpectedAmount = isRoutineOff ? 0m : stdTarget;
                    r.Status = isRoutineOff
                        ? DailyRemittanceStatus.Exempted
                        : (stdTarget == 0m || r.CachedAllocatedAmount >= stdTarget
                            ? DailyRemittanceStatus.FullyPaid
                            : (r.CachedAllocatedAmount > 0m ? DailyRemittanceStatus.Underpaid : (dVal >= today ? DailyRemittanceStatus.Pending : DailyRemittanceStatus.Underpaid)));
                    r.Notes = isRoutineOff ? $"Exempted: Driver routine rest day ({dVal.DayOfWeek})" : null;
                }
            }
            await _dbContext.SaveChangesAsync();
        }

        // Historical available years for this driver
        var availableYears = await _dbContext.DailyRemittanceDriverShifts
            .Where(s => s.DriverId == driverId)
            .Select(s => s.DailyRemittance.RemittanceDate.Year)
            .Distinct()
            .OrderByDescending(y => y)
            .ToListAsync();

        if (availableYears.Count == 0)
        {
            availableYears.Add(DateTime.UtcNow.Year);
        }

        var baseQuery = _dbContext.DailyRemittanceDriverShifts
            .Include(s => s.DailyRemittance)
                .ThenInclude(r => r.Vehicle)
            .Where(s => s.DriverId == driverId);

        // If year and month specified (and no explicit custom fromDate/toDate range)
        if (parsedFrom == null && parsedTo == null && year.HasValue)
        {
            int y = year.Value;
            if (month.HasValue && month.Value >= 1 && month.Value <= 12)
            {
                int m = month.Value;
                parsedFrom = new DateTime(y, m, 1);
                parsedTo = new DateTime(y, m, DateTime.DaysInMonth(y, m));
            }
            else
            {
                parsedFrom = new DateTime(y, 1, 1);
                parsedTo = new DateTime(y, 12, 31);
            }
        }

        var query = baseQuery.AsQueryable();

        if (parsedFrom.HasValue)
        {
            query = query.Where(s => s.DailyRemittance.RemittanceDate >= parsedFrom.Value);
        }
        if (parsedTo.HasValue)
        {
            query = query.Where(s => s.DailyRemittance.RemittanceDate <= parsedTo.Value);
        }

        // Status/Type filter: "all", "working", "daysoff", "downtime"
        if (!string.IsNullOrWhiteSpace(filterType))
        {
            var ft = filterType.Trim().ToLowerInvariant();
            if (ft == "working")
            {
                query = query.Where(s => !s.IsDayOff && string.IsNullOrEmpty(s.OccurrenceReason) && s.ScheduleStatus != ScheduleStatus.Cancelled);
            }
            else if (ft == "daysoff")
            {
                query = query.Where(s => s.IsDayOff);
            }
            else if (ft == "downtime")
            {
                query = query.Where(s => !string.IsNullOrEmpty(s.OccurrenceReason));
            }
        }

        // Text search
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(s =>
                (s.Notes != null && s.Notes.Contains(term)) ||
                (s.OccurrenceReason != null && s.OccurrenceReason.Contains(term)) ||
                (s.DailyRemittance.Vehicle != null && s.DailyRemittance.Vehicle.RegistrationNumber.Contains(term)));
        }

        var totalItems = await query.CountAsync();
        int safePageSize = pageSize > 0 ? pageSize : 25;
        int safePage = page > 0 ? page : 1;

        var rawShifts = await query
            .OrderByDescending(s => s.DailyRemittance.RemittanceDate)
            .Skip((safePage - 1) * safePageSize)
            .Take(safePageSize)
            .ToListAsync();

        var totalShiftsWorked = await _dbContext.DailyRemittanceDriverShifts
            .CountAsync(s => s.DriverId == driverId && !s.IsDayOff && s.ScheduleStatus != ScheduleStatus.Cancelled);

        var totalDaysOff = await _dbContext.DailyRemittanceDriverShifts
            .CountAsync(s => s.DriverId == driverId && s.IsDayOff);

        var totalOffRoadDays = await _dbContext.DailyRemittanceDriverShifts
            .CountAsync(s => s.DriverId == driverId && !string.IsNullOrEmpty(s.OccurrenceReason));

        var holidays = await _dbContext.PublicHolidays.AsNoTracking().ToListAsync();
        var holidayDecisions = await _dbContext.PublicHolidayOccurrenceDecisions
            .AsNoTracking()
            .ToDictionaryAsync(d => d.HolidayDate);

        var historyItems = rawShifts.Select(s =>
        {
            var r = s.DailyRemittance;
            var v = r?.Vehicle;

            bool isOffRoad = !string.IsNullOrEmpty(s.OccurrenceReason);
            var hMatch = r != null ? MatchHoliday(holidays, r.RemittanceDate) : null;
            bool isHol = hMatch != null;
            decimal shiftTargetAmount;
            if (isHol && r != null)
            {
                var hDateOnly = DateOnly.FromDateTime(r.RemittanceDate.Date);
                if (holidayDecisions.TryGetValue(hDateOnly, out var hDec))
                {
                    shiftTargetAmount = hDec.DecisionStatus is HolidayDecisionStatus.Exempted or HolidayDecisionStatus.Pending
                        ? 0m
                        : ((!s.IsDayOff && s.IndicativeTarget > 0m) ? s.IndicativeTarget : r.ExpectedAmount);
                }
                else
                {
                    shiftTargetAmount = r.Status is DailyRemittanceStatus.Exempted or DailyRemittanceStatus.PendingHolidayDecision
                        ? 0m
                        : ((!s.IsDayOff && s.IndicativeTarget > 0m) ? s.IndicativeTarget : r.ExpectedAmount);
                }
            }
            else
            {
                shiftTargetAmount = (!s.IsDayOff && s.IndicativeTarget > 0m)
                    ? s.IndicativeTarget
                    : (r?.ExpectedAmount ?? 0m);
            }
            return new DriverShiftHistoryItemDto(
                ShiftId: s.Id,
                Date: r?.RemittanceDate ?? DateTime.MinValue,
                DayOfWeek: (r?.RemittanceDate ?? DateTime.MinValue).DayOfWeek.ToString(),
                VehicleId: v?.Id,
                VehicleRegistration: v?.RegistrationNumber ?? "Unassigned",
                ShiftType: s.ShiftType.ToString(),
                ScheduleStatus: s.ScheduleStatus.ToString(),
                IsDayOff: s.IsDayOff,
                DayOffType: s.DayOffType ?? (s.IsDayOff ? "AdHoc" : null),
                OccurrenceReason: s.OccurrenceReason,
                IsVehicleOffRoad: isOffRoad,
                VehicleStatus: v?.Status.ToString(),
                RemittanceStatus: r?.Status.ToString(),
                RemittanceExpectedAmount: shiftTargetAmount,
                Notes: s.Notes,
                IsPublicHoliday: isHol,
                PublicHolidayName: hMatch?.Name
            );
        }).ToList();

        var monthShifts = await _dbContext.DailyRemittanceDriverShifts
            .Include(s => s.DailyRemittance)
                .ThenInclude(r => r.Vehicle)
            .Where(s => s.DriverId == driverId
                     && s.DailyRemittance.RemittanceDate >= monthStartDate
                     && s.DailyRemittance.RemittanceDate <= monthEndDate)
            .ToListAsync();

        var monthShiftsMap = monthShifts
            .GroupBy(s => s.DailyRemittance.RemittanceDate.Date)
            .ToDictionary(g => g.Key, g => g.First());

        var calendarDays = new List<CalendarDayDto>();
        for (int d = 1; d <= DateTime.DaysInMonth(calYear, calMonth); d++)
        {
            var dateVal = new DateTime(calYear, calMonth, d);
            monthShiftsMap.TryGetValue(dateVal, out var shiftForDay);

            var assignmentOnDay = driver.Assignments
                .Where(a => a.Status == AssignmentStatus.Active
                         && a.StartDate.Date <= dateVal
                         && (!a.EndDate.HasValue || a.EndDate.Value.Date >= dateVal))
                .OrderByDescending(a => a.StartDate)
                .FirstOrDefault();

            string status = "NoShift";
            string? vehicleReg = shiftForDay?.DailyRemittance?.Vehicle?.RegistrationNumber;
            decimal expectedRemittance = (shiftForDay != null && !shiftForDay.IsDayOff && shiftForDay.IndicativeTarget > 0m)
                ? shiftForDay.IndicativeTarget
                : (shiftForDay?.DailyRemittance?.ExpectedAmount ?? 0m);

            if (shiftForDay != null)
            {
                if (!string.IsNullOrEmpty(shiftForDay.OccurrenceReason))
                    status = "VehicleDowntime";
                else if (shiftForDay.IsDayOff)
                    status = shiftForDay.DayOffType switch
                    {
                        "Routine" => "RoutineDayOff",
                        "Swapped" => "SwappedDayOff",

                        _ => "AdHocDayOff"
                    };
                else
                    status = dateVal > today ? "Scheduled" : "Worked";
            }
            else if (driver.RoutineDayOff.HasValue && driver.RoutineDayOff.Value == dateVal.DayOfWeek)
            {
                status = "RoutineDayOff";
            }
            else if (assignmentOnDay != null)
            {
                vehicleReg = assignmentOnDay.Vehicle?.RegistrationNumber;
                bool isNonRev = assignmentOnDay.Vehicle != null && string.Equals(assignmentOnDay.Vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase);
                expectedRemittance = isNonRev ? 0m : Math.Max(0m, assignmentOnDay.Vehicle?.ExpectedDailyRemittance ?? 0m);

                status = dateVal > today ? "Scheduled" : "Worked";
            }

            var hCalMatch = MatchHoliday(holidays, dateVal);
            bool isCalHol = hCalMatch != null;
            if (isCalHol)
            {
                var calDateOnly = DateOnly.FromDateTime(dateVal.Date);
                if (holidayDecisions.TryGetValue(calDateOnly, out var calDec))
                {
                    if (calDec.DecisionStatus is HolidayDecisionStatus.Exempted or HolidayDecisionStatus.Pending)
                        expectedRemittance = 0m;
                    else if (calDec.DecisionStatus == HolidayDecisionStatus.Reduced && calDec.TargetPercentage.HasValue)
                        expectedRemittance = Math.Round(expectedRemittance * (Math.Clamp(calDec.TargetPercentage.Value, 0m, 100m) / 100m), 2, MidpointRounding.AwayFromZero);
                }
                else if (shiftForDay?.DailyRemittance?.Status is DailyRemittanceStatus.Exempted or DailyRemittanceStatus.PendingHolidayDecision)
                {
                    expectedRemittance = 0m;
                }
            }

            calendarDays.Add(new CalendarDayDto(
                Day: d,
                Date: dateVal.ToString("yyyy-MM-dd"),
                DayOfWeek: dateVal.DayOfWeek.ToString(),
                HasShift: shiftForDay != null || assignmentOnDay != null,
                ShiftId: shiftForDay?.Id,
                VehicleId: shiftForDay?.DailyRemittance?.VehicleId ?? assignmentOnDay?.VehicleId,
                VehicleRegistration: vehicleReg,
                ShiftType: shiftForDay != null ? shiftForDay.ShiftType.ToString() : "FullDay",
                Status: status,
                DayOffType: shiftForDay?.DayOffType,
                OccurrenceReason: shiftForDay?.OccurrenceReason,
                ExpectedRemittance: expectedRemittance,
                Notes: shiftForDay?.Notes,
                IsPublicHoliday: isCalHol,
                PublicHolidayName: hCalMatch?.Name
            ));
        }

        string routineName = driver.RoutineDayOff.HasValue ? driver.RoutineDayOff.Value.ToString() : "None";
        int totalPages = (int)Math.Ceiling((double)totalItems / safePageSize);

        return Ok(new DriverShiftHistoryResponseDto(
            DriverId: driver.Id,
            DriverName: driver.FullName,
            DriverPhoneNumber: driver.PhoneNumber,
            DriverPhotoUrl: driver.PhotoUrl,
            DriverStatus: driver.Status.ToString(),
            RoutineDayOff: driver.RoutineDayOff.HasValue ? (int)driver.RoutineDayOff.Value : (int?)null,
            RoutineDayOffName: routineName,
            ActiveVehicleId: activeAssignment?.VehicleId,
            ActiveVehicleRegistration: activeAssignment?.Vehicle?.RegistrationNumber,
            TotalShiftsWorked: totalShiftsWorked,
            TotalDaysOff: totalDaysOff,
            TotalOffRoadDays: totalOffRoadDays,
            TotalCount: totalItems,
            Page: safePage,
            PageSize: safePageSize,
            TotalPages: totalPages,
            SelectedYear: calYear,
            SelectedMonth: calMonth,
            AvailableYears: availableYears,
            MonthCalendar: calendarDays,
            History: historyItems
        ));
    }

    [HttpPut("driver/{driverId}/routine-day-off")]
    [RequirePermission("fleet.shifts")]
    public async Task<IActionResult> UpdateRoutineDayOff(int driverId, [FromBody] UpdateRoutineDayOffDto dto)
    {
        var driver = await _dbContext.Drivers.FindAsync(driverId);
        if (driver == null) return NotFound(new { message = "Driver not found." });

        DayOfWeek? newRoutine = dto.DayOfWeek.HasValue && dto.DayOfWeek.Value >= 0 && dto.DayOfWeek.Value <= 6
            ? (DayOfWeek)dto.DayOfWeek.Value
            : (DayOfWeek?)null;

        var oldRoutine = driver.RoutineDayOff;
        driver.RoutineDayOff = newRoutine;
        await _dbContext.SaveChangesAsync();

        string oldStr = oldRoutine.HasValue ? oldRoutine.Value.ToString() : "None";
        string newStr = newRoutine.HasValue ? newRoutine.Value.ToString() : "None";

        await _auditService.LogAsync(
            action: "DriverRoutineDayOffUpdated",
            entity: "Driver",
            entityId: driver.Id.ToString(),
            oldValue: $"RoutineDayOff: {oldStr}",
            newValue: $"RoutineDayOff: {newStr}",
            description: $"Updated routine rest day for driver {driver.FullName} from {oldStr} to {newStr}. Reason: {dto.Reason ?? "Owner routine update"}"
        );

        return Ok(new { success = true, routineDayOff = (int?)newRoutine, routineDayOffName = newStr });
    }

    [HttpPost("driver/{driverId}/swap-day-off")]
    [RequirePermission("fleet.shifts")]
    public async Task<IActionResult> SwapDayOff(int driverId, [FromBody] SwapDayOffDto dto)
    {
        var driver = await _dbContext.Drivers.FindAsync(driverId);
        if (driver == null) return NotFound(new { message = "Driver not found." });

        if (!DateTime.TryParse(dto.FromDate, out var fromDate) || !DateTime.TryParse(dto.ToDate, out var toDate))
        {
            return BadRequest(new { message = "Invalid fromDate or toDate format." });
        }

        fromDate = fromDate.Date;
        toDate = toDate.Date;

        if (await IsDateInClosedPeriodAsync(fromDate) || await IsDateInClosedPeriodAsync(toDate))
            return Conflict(new { message = $"Cannot swap day off between {fromDate:yyyy-MM-dd} and {toDate:yyyy-MM-dd} because one or both dates fall in a closed accounting period." });

        await _remittanceService.GetOrCreateDailyRemittancesForDateAsync(fromDate, respectVehicleInceptionDate: true);
        await _remittanceService.GetOrCreateDailyRemittancesForDateAsync(toDate, respectVehicleInceptionDate: true);

        // 1. On fromDate: change driver shift from DayOff to Scheduled
        var fromShifts = await _dbContext.DailyRemittanceDriverShifts
            .Include(s => s.DailyRemittance)
                .ThenInclude(r => r.Vehicle)
            .Where(s => s.DriverId == driverId && s.DailyRemittance.RemittanceDate == fromDate)
            .ToListAsync();

        foreach (var s in fromShifts)
        {
            s.IsDayOff = false;
            s.DayOffType = null;
            s.ScheduleStatus = ScheduleStatus.Scheduled;
            s.ShiftType = ShiftType.FullDay;
            s.Notes = $"Working shift (Rest day swapped to {toDate:dd/MM/yyyy}). Reason: {dto.Reason ?? "Day off shift"}";
            if (s.DailyRemittance != null && s.DailyRemittance.Status == DailyRemittanceStatus.Exempted)
            {
                s.DailyRemittance.Status = DailyRemittanceStatus.Pending;
                s.DailyRemittance.ExpectedAmount = s.DailyRemittance.OriginalTarget;
                s.DailyRemittance.Notes = $"Remittance active: Driver working (Day off swapped to {toDate:dd/MM/yyyy})";
                s.DailyRemittance.RecalculateStatus();
            }
        }

        // 2. On toDate: change driver shift to DayOff
        var toShifts = await _dbContext.DailyRemittanceDriverShifts
            .Include(s => s.DailyRemittance)
                .ThenInclude(r => r.Vehicle)
            .Where(s => s.DriverId == driverId && s.DailyRemittance.RemittanceDate == toDate)
            .ToListAsync();

        foreach (var s in toShifts)
        {
            s.IsDayOff = true;
            s.DayOffType = "Swapped";
            s.ScheduleStatus = ScheduleStatus.DayOff;
            s.ShiftType = ShiftType.DayOff;
            s.Notes = $"Rest day swapped from {fromDate:dd/MM/yyyy}. Reason: {dto.Reason ?? "Schedule adjustment"}";
            if (s.DailyRemittance != null)
            {
                var otherActiveShifts = await _dbContext.DailyRemittanceDriverShifts
                    .Where(o => o.DailyRemittanceId == s.DailyRemittanceId && o.Id != s.Id && !o.IsDayOff)
                    .AnyAsync();
                if (!otherActiveShifts)
                {
                    s.DailyRemittance.Status = DailyRemittanceStatus.Exempted;
                    s.DailyRemittance.ExpectedAmount = 0m;
                    s.DailyRemittance.Notes = $"Exempted: Driver rest day swapped from {fromDate:dd/MM/yyyy}";
                }
            }
        }

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "DriverDayOffSwapped",
            entity: "DailyRemittanceDriverShift",
            entityId: driverId.ToString(),
            oldValue: $"Off: {fromDate:yyyy-MM-dd}",
            newValue: $"Off: {toDate:yyyy-MM-dd}",
            description: $"Swapped rest day for {driver.FullName} from {fromDate:dd/MM/yyyy} to {toDate:dd/MM/yyyy}. Reason: {dto.Reason ?? "Temporary weekly swap"}"
        );

        return Ok(new { success = true });
    }

    [HttpPost("driver/{driverId}/adhoc-day-off")]
    [RequirePermission("fleet.shifts")]
    public async Task<IActionResult> GrantAdHocDayOff(int driverId, [FromBody] AdHocDayOffDto dto)
    {
        var driver = await _dbContext.Drivers.FindAsync(driverId);
        if (driver == null) return NotFound(new { message = "Driver not found." });

        if (!DateTime.TryParse(dto.Date, out var targetDate))
        {
            return BadRequest(new { message = "Invalid date format." });
        }
        targetDate = targetDate.Date;
        if (await IsDateInClosedPeriodAsync(targetDate))
            return Conflict(new { message = $"Cannot grant ad-hoc day off on {targetDate:yyyy-MM-dd} because its accounting period is closed." });

        await _remittanceService.GetOrCreateDailyRemittancesForDateAsync(targetDate, respectVehicleInceptionDate: true);

        var shifts = await _dbContext.DailyRemittanceDriverShifts
            .Include(s => s.DailyRemittance)
                .ThenInclude(r => r.Vehicle)
            .Where(s => s.DriverId == driverId && s.DailyRemittance.RemittanceDate == targetDate)
            .ToListAsync();

        if (shifts.Count == 0)
        {
            var assignment = await _dbContext.DriverVehicleAssignments
                .Include(a => a.Vehicle)
                .Where(a => a.DriverId == driverId && a.Status == AssignmentStatus.Active && a.StartDate <= targetDate && (!a.EndDate.HasValue || a.EndDate.Value >= targetDate))
                .FirstOrDefaultAsync();

            if (assignment != null)
            {
                var rem = await _dbContext.DailyRemittances
                    .FirstOrDefaultAsync(r => r.VehicleId == assignment.VehicleId && r.RemittanceDate == targetDate);
                if (rem != null)
                {
                    var newShift = new DailyRemittanceDriverShift
                    {
                        DailyRemittanceId = rem.Id,
                        DriverId = driverId,
                        ShiftType = ShiftType.DayOff,
                        ScheduleStatus = ScheduleStatus.DayOff,
                        IsDayOff = true,
                        DayOffType = "AdHoc",
                        Notes = $"Approved day off: {dto.Reason ?? "Ad-hoc rest day"}"
                    };
                    _dbContext.DailyRemittanceDriverShifts.Add(newShift);
                    shifts.Add(newShift);
                }
            }
        }

        foreach (var s in shifts)
        {
            s.IsDayOff = true;
            s.DayOffType = "AdHoc";
            s.ScheduleStatus = ScheduleStatus.DayOff;
            s.ShiftType = ShiftType.DayOff;
            s.Notes = $"Approved day off: {dto.Reason ?? "Personal leave / Ad-hoc"}";

            if (s.DailyRemittance != null && dto.ExemptVehicleTarget)
            {
                s.DailyRemittance.Status = DailyRemittanceStatus.Exempted;
                s.DailyRemittance.ExpectedAmount = 0m;
                s.DailyRemittance.Notes = $"Exempted: Driver approved day off ({dto.Reason ?? "Personal leave"})";
            }
        }

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "DriverAdHocDayOffGranted",
            entity: "DailyRemittanceDriverShift",
            entityId: driverId.ToString(),
            oldValue: "Scheduled",
            newValue: $"DayOff on {targetDate:yyyy-MM-dd}",
            description: $"Granted day off to {driver.FullName} for {targetDate:dd/MM/yyyy}. Exempt vehicle target: {dto.ExemptVehicleTarget}. Reason: {dto.Reason ?? "Ad-hoc request"}"
        );

        return Ok(new { success = true });
    }

    [HttpPost("driver/{driverId}/cancel-day-off")]
    [RequirePermission("fleet.shifts")]
    public async Task<IActionResult> CancelDayOff(int driverId, [FromBody] CancelDayOffDto dto)
    {
        var driver = await _dbContext.Drivers.FindAsync(driverId);
        if (driver == null) return NotFound(new { message = "Driver not found." });

        if (!DateTime.TryParse(dto.Date, out var targetDate))
        {
            return BadRequest(new { message = "Invalid date format." });
        }
        targetDate = targetDate.Date;
        if (await IsDateInClosedPeriodAsync(targetDate))
            return Conflict(new { message = $"Cannot cancel day off on {targetDate:yyyy-MM-dd} because its accounting period is closed." });

        var shifts = await _dbContext.DailyRemittanceDriverShifts
            .Include(s => s.DailyRemittance)
                .ThenInclude(r => r.Vehicle)
            .Where(s => s.DriverId == driverId && s.DailyRemittance.RemittanceDate == targetDate && s.IsDayOff)
            .ToListAsync();

        foreach (var s in shifts)
        {
            s.IsDayOff = false;
            s.DayOffType = null;
            s.ScheduleStatus = ScheduleStatus.Scheduled;
            s.ShiftType = ShiftType.FullDay;
            s.Notes = $"Day off cancelled: Driver restored to duty ({dto.Reason ?? "Routine restored"}).";

            if (s.DailyRemittance != null && s.DailyRemittance.Status == DailyRemittanceStatus.Exempted)
            {
                s.DailyRemittance.Status = DailyRemittanceStatus.Pending;
                s.DailyRemittance.ExpectedAmount = s.DailyRemittance.OriginalTarget;
                s.DailyRemittance.Notes = $"Remittance active: Driver restored to duty on {targetDate:dd/MM/yyyy}";
                s.DailyRemittance.RecalculateStatus();
            }
        }

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "DriverDayOffCancelled",
            entity: "DailyRemittanceDriverShift",
            entityId: driverId.ToString(),
            oldValue: "DayOff",
            newValue: "Scheduled",
            description: $"Cancelled day off for {driver.FullName} on {targetDate:dd/MM/yyyy}. Reason: {dto.Reason ?? "Restored to duty"}"
        );

        return Ok(new { success = true });
    }

    [HttpGet("vehicle-occurrences")]
    public async Task<IActionResult> GetVehicleOccurrences([FromQuery] int? vehicleId = null, [FromQuery] string? occurrenceType = null)
    {
        var today = BusinessTime.GetCurrentBusinessDateEat();

        var query = _dbContext.DailyRemittances
            .Include(r => r.Vehicle)
                .ThenInclude(v => v.Route)
            .Include(r => r.Driver)
            .Include(r => r.Adjustments)
            .Include(r => r.DriverShifts)
                .ThenInclude(s => s.Driver)
            .Where(r =>
                r.DriverShifts.Any(s => !string.IsNullOrEmpty(s.OccurrenceReason)) ||
                (r.Notes != null && r.Notes.Contains("Vehicle Occurrence")) ||
                (r.Notes != null && r.Notes.Contains("Off-Road")));

        if (vehicleId.HasValue)
        {
            query = query.Where(r => r.VehicleId == vehicleId.Value);
        }

        var rawRemittances = await query
            .OrderByDescending(r => r.RemittanceDate)
            .Take(250)
            .ToListAsync();

        bool healed = false;
        foreach (var r in rawRemittances)
        {
            bool allGrounded = r.DriverShifts.Count > 0 && r.DriverShifts.All(s => (s.ScheduleStatus == ScheduleStatus.Cancelled || s.ScheduleStatus == ScheduleStatus.VehicleOffRoad) && !string.IsNullOrEmpty(s.OccurrenceReason));
            if (allGrounded && (r.Status != DailyRemittanceStatus.Exempted || r.ExpectedAmount != 0m))
            {
                r.Status = DailyRemittanceStatus.Exempted;
                r.ExpectedAmount = 0m;
                healed = true;
            }
            if (allGrounded && r.RemittanceDate.Date == today && r.Vehicle != null && r.Vehicle.Status == VehicleStatus.Active)
            {
                string occReason = r.DriverShifts.FirstOrDefault()?.OccurrenceReason ?? "";
                r.Vehicle.Status = occReason.Contains("Impound", StringComparison.OrdinalIgnoreCase)
                    ? VehicleStatus.Suspended
                    : VehicleStatus.UnderMaintenance;
                healed = true;
            }
        }
        if (healed)
        {
            await _dbContext.SaveChangesAsync();
        }

        var items = rawRemittances.Select(r =>
        {
            var shift = r.DriverShifts.FirstOrDefault(s => !string.IsNullOrEmpty(s.OccurrenceReason))
                     ?? r.DriverShifts.FirstOrDefault();

            string rawOcc = shift?.OccurrenceReason
                ?? (r.Notes != null ? r.Notes.Replace("Exempted: Vehicle Occurrence - ", "").Replace("Partial Target: Vehicle Occurrence - ", "").Replace("Exempted: ", "") : "Vehicle Downtime");

            string occType = "Garage Maintenance";
            string occReason = rawOcc;
            if (rawOcc.Contains(':'))
            {
                var parts = rawOcc.Split(':', 2);
                occType = parts[0].Trim();
                occReason = parts[1].Trim();
            }

            decimal standardTarget = r.OriginalTarget > 0m
                ? r.OriginalTarget
                : Math.Max(0m, r.Vehicle?.ExpectedDailyRemittance ?? 0m);

            decimal adjustedTarget = r.GetEffectiveTarget();
            decimal exemptedAmount = Math.Max(0m, standardTarget - adjustedTarget);
            bool isFullExemption = r.Status == DailyRemittanceStatus.Exempted || adjustedTarget == 0m;

            var driverName = shift?.Driver?.FullName ?? r.Driver?.FullName ?? "Unassigned";
            var driverId = shift?.DriverId ?? r.DriverId;

            return new
            {
                remittanceId = r.Id,
                shiftId = shift?.Id,
                date = r.RemittanceDate.ToString("yyyy-MM-dd"),
                dayOfWeek = r.RemittanceDate.DayOfWeek.ToString(),
                isToday = r.RemittanceDate.Date == today,
                vehicleId = r.VehicleId,
                vehicleRegistration = r.Vehicle?.RegistrationNumber ?? "Vehicle",
                vehicleMakeModel = r.Vehicle != null ? $"{r.Vehicle.Make} {r.Vehicle.Model}".Trim() : "",
                vehicleStatus = r.Vehicle?.Status.ToString() ?? "Active",
                driverId,
                driverName,
                occurrenceType = occType,
                occurrenceReason = occReason,
                fullOccurrenceText = rawOcc,
                standardTarget,
                adjustedTarget,
                exemptedAmount,
                isFullExemption,
                remittanceStatus = r.Status.ToString(),
                shiftStatus = shift != null ? ((shift.ScheduleStatus == ScheduleStatus.Cancelled || shift.ScheduleStatus == ScheduleStatus.VehicleOffRoad) ? "Off-Road (Grounded)" : (shift.ScheduleStatus == ScheduleStatus.PartialShift ? $"Partial Shift ({shift.ShiftType})" : $"Reduced Shift ({shift.ShiftType})")) : "Off-Road"
            };
        }).ToList();

        if (!string.IsNullOrWhiteSpace(occurrenceType))
        {
            items =
            [
                .. items.Where(i => i.occurrenceType.Contains(occurrenceType, StringComparison.OrdinalIgnoreCase)
                                 || i.fullOccurrenceText.Contains(occurrenceType, StringComparison.OrdinalIgnoreCase))
            ];
        }

        int groundedTodayCount = items
            .Where(i => i.isToday)
            .Select(i => i.vehicleId)
            .Distinct()
            .Count();

        int currentlyUnderMaintenanceVehicles = await _dbContext.Vehicles
            .CountAsync(v => v.Status == VehicleStatus.UnderMaintenance || v.Status == VehicleStatus.Suspended);

        return Ok(new
        {
            groundedTodayCount = Math.Max(groundedTodayCount, currentlyUnderMaintenanceVehicles),
            totalDowntimeDays = items.Count,
            totalTargetExempted = items.Sum(i => i.exemptedAmount),
            affectedDriverShiftsCount = items.Count(i => i.driverId != null),
            items
        });
    }

    [HttpPost("vehicle-occurrence")]
    [RequirePermission("fleet.shifts", "fleet.manage")]
    public async Task<IActionResult> LogVehicleOccurrence([FromBody] LogVehicleOccurrenceDto dto)
    {
        var vehicle = await _dbContext.Vehicles
            .Include(v => v.Route)
            .FirstOrDefaultAsync(v => v.Id == dto.VehicleId);
        if (vehicle == null) return NotFound(new { message = "Vehicle not found." });

        if (!DateTime.TryParse(dto.StartDate, out var startDate))
        {
            return BadRequest(new { message = "Invalid start date format." });
        }
        startDate = startDate.Date;

        DateTime endDate = startDate;
        if (!string.IsNullOrWhiteSpace(dto.EndDate) && DateTime.TryParse(dto.EndDate, out var ed))
        {
            endDate = ed.Date;
        }

        if (endDate < startDate)
        {
            return BadRequest(new { message = "End date cannot be earlier than start date." });
        }

        if (await HasClosedPeriodInRangeAsync(startDate, endDate))
            return Conflict(new { message = $"Cannot log vehicle occurrence for {startDate:yyyy-MM-dd} to {endDate:yyyy-MM-dd} because it overlaps a closed accounting period." });

        var today = BusinessTime.GetCurrentBusinessDateEat();
        string occurrenceText = $"{dto.OccurrenceType}: {dto.Reason}";

        bool isNonRev = string.Equals(vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase);
        decimal standardBaseTarget = isNonRev ? 0m : Math.Max(0m, vehicle.ExpectedDailyRemittance);

        for (var dt = startDate; dt <= endDate; dt = dt.AddDays(1))
        {
            await _remittanceService.GetOrCreateDailyRemittancesForDateAsync(dt, respectVehicleInceptionDate: true);

            var rem = await _dbContext.DailyRemittances
                .Include(r => r.Adjustments)
                .Include(r => r.DriverShifts)
                    .ThenInclude(s => s.Driver)
                .FirstOrDefaultAsync(r => r.VehicleId == dto.VehicleId && r.RemittanceDate == dt);

            if (rem != null)
            {
                if (rem.OriginalTarget <= 0m && standardBaseTarget > 0m)
                {
                    rem.OriginalTarget = standardBaseTarget;
                }

                if (dto.ExemptRemittance)
                {
                    rem.Status = DailyRemittanceStatus.Exempted;
                    rem.ExpectedAmount = 0m;
                    rem.Notes = $"Exempted: Vehicle Occurrence - {occurrenceText}";
                }
                else if (dto.CustomExpectedAmount.HasValue && dto.CustomExpectedAmount.Value >= 0m)
                {
                    decimal newExpected = dto.CustomExpectedAmount.Value;
                    if (newExpected == 0m)
                    {
                        rem.Status = DailyRemittanceStatus.Exempted;
                        rem.ExpectedAmount = 0m;
                        rem.Notes = $"Exempted: Vehicle Occurrence - {occurrenceText}";
                    }
                    else
                    {
                        decimal currentEffective = rem.GetEffectiveTarget();
                        decimal delta = newExpected - currentEffective;
                        if (delta != 0m)
                        {
                            var adj = new DailyRemittanceAdjustment
                            {
                                DailyRemittanceId = rem.Id,
                                AmountAdjustment = delta,
                                Reason = $"Vehicle Occurrence: {occurrenceText}",
                                AdjustedBy = "Owner",
                                AdjustedAt = DateTime.UtcNow
                            };
                            rem.Adjustments.Add(adj);
                            _dbContext.DailyRemittanceAdjustments.Add(adj);
                        }
                        if (rem.Status == DailyRemittanceStatus.Exempted)
                        {
                            rem.Status = DailyRemittanceStatus.Pending;
                        }
                        rem.RecalculateStatus();
                        rem.Notes = $"Partial Target: Vehicle Occurrence - {occurrenceText} (Target adjusted to KES {newExpected:N0})";
                    }
                }
                else
                {
                    rem.Notes = $"Vehicle Occurrence - {occurrenceText}";
                }

                foreach (var shift in rem.DriverShifts)
                {
                    shift.OccurrenceReason = occurrenceText;
                    if (dto.ExemptRemittance || (dto.CustomExpectedAmount.HasValue && dto.CustomExpectedAmount.Value == 0m))
                    {
                        shift.ScheduleStatus = ScheduleStatus.Cancelled;
                        shift.IndicativeTarget = 0m;
                        shift.Notes = $"No shift: Vehicle off-road ({occurrenceText})";
                    }
                    else
                    {
                        shift.ScheduleStatus = ScheduleStatus.Scheduled;
                        shift.ShiftType = ShiftType.HalfDay;
                        if (dto.CustomExpectedAmount.HasValue)
                        {
                            shift.IndicativeTarget = dto.CustomExpectedAmount.Value;
                        }
                        shift.Notes = $"Partial shift due to vehicle occurrence ({occurrenceText})";
                    }
                }
            }
        }

        if (dto.UpdateVehicleStatus && startDate <= today && endDate >= today)
        {
            var resolvedStatus = await ResolveOccurrenceVehicleStatusAsync(dto.OccurrenceType, dto.ExemptRemittance);
            if (resolvedStatus.HasValue)
            {
                vehicle.Status = resolvedStatus.Value;
            }
        }

        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "VehicleOccurrenceLogged",
            entity: "Vehicle",
            entityId: dto.VehicleId.ToString(),
            oldValue: null,
            newValue: $"{dto.OccurrenceType} ({startDate:yyyy-MM-dd} to {endDate:yyyy-MM-dd})",
            description: $"Logged occurrence for {vehicle.RegistrationNumber}: {occurrenceText}. Remittances exempted: {dto.ExemptRemittance}"
        );

        return Ok(new { success = true });
    }

    [HttpPost("vehicle-occurrence/restore")]
    [RequirePermission("fleet.shifts", "fleet.manage")]
    public async Task<IActionResult> RestoreVehicleOccurrence([FromBody] RestoreVehicleOccurrenceDto dto)
    {
        var targetIds = new List<int>();
        if (dto.RemittanceIds != null && dto.RemittanceIds.Count > 0)
        {
            targetIds.AddRange(dto.RemittanceIds);
        }
        else if (dto.RemittanceId > 0)
        {
            targetIds.Add(dto.RemittanceId);
        }

        if (targetIds.Count == 0)
        {
            return BadRequest(new { message = "No remittance / downtime record specified." });
        }

        var remittances = await _dbContext.DailyRemittances
            .Include(r => r.Vehicle)
                .ThenInclude(v => v.Route)
            .Include(r => r.DriverShifts)
            .Where(r => targetIds.Contains(r.Id))
            .OrderBy(r => r.RemittanceDate)
            .ToListAsync();

        if (remittances.Count == 0)
        {
            return NotFound(new { message = "Remittance / downtime record not found." });
        }

        foreach (var r in remittances)
        {
            if (await IsDateInClosedPeriodAsync(r.RemittanceDate))
                return Conflict(new { message = $"Cannot restore vehicle occurrence for {r.RemittanceDate:yyyy-MM-dd} because its accounting period is closed." });
        }

        var today = BusinessTime.GetCurrentBusinessDateEat();
        decimal lastRestoredTarget = 0m;

        foreach (var rem in remittances)
        {
            bool isNonRev = rem.Vehicle != null && string.Equals(rem.Vehicle.VehicleType, "Personal / Non-Revenue", StringComparison.OrdinalIgnoreCase);
            decimal restoredTarget = rem.OriginalTarget > 0m
                ? rem.OriginalTarget
                : (isNonRev ? 0m : Math.Max(0m, rem.Vehicle?.ExpectedDailyRemittance ?? 0m));
            lastRestoredTarget = restoredTarget;

            rem.OriginalTarget = restoredTarget;
            rem.ExpectedAmount = restoredTarget;
            rem.Status = restoredTarget == 0m || rem.CachedAllocatedAmount >= restoredTarget
                ? DailyRemittanceStatus.FullyPaid
                : (rem.CachedAllocatedAmount > 0m
                    ? DailyRemittanceStatus.Underpaid
                    : (rem.RemittanceDate.Date >= today ? DailyRemittanceStatus.Pending : DailyRemittanceStatus.Underpaid));
            rem.Notes = "Restored to active service from vehicle downtime";

            foreach (var shift in rem.DriverShifts)
            {
                shift.OccurrenceReason = null;
                shift.IsDayOff = false;
                shift.DayOffType = null;
                shift.ScheduleStatus = ScheduleStatus.Scheduled;
                shift.ShiftType = ShiftType.FullDay;
                shift.IndicativeTarget = restoredTarget;
                shift.Notes = "Restored to normal shift schedule";
            }

            if (rem.Vehicle != null && (rem.Vehicle.Status == VehicleStatus.UnderMaintenance || rem.Vehicle.Status == VehicleStatus.Suspended))
            {
                rem.Vehicle.Status = VehicleStatus.Active;
            }
        }

        await _dbContext.SaveChangesAsync();

        var firstRem = remittances.First();
        var lastRem = remittances.Last();
        string dateDesc = remittances.Count == 1
            ? $"{firstRem.RemittanceDate:yyyy-MM-dd}"
            : $"{firstRem.RemittanceDate:yyyy-MM-dd} to {lastRem.RemittanceDate:yyyy-MM-dd} ({remittances.Count} days)";

        await _auditService.LogAsync(
            action: "VehicleOccurrenceRestored",
            entity: "Vehicle",
            entityId: firstRem.VehicleId.ToString(),
            oldValue: "VehicleDowntime",
            newValue: $"Active (Target KES {lastRestoredTarget:N0})",
            description: $"Restored {firstRem.Vehicle?.RegistrationNumber} to active service for {dateDesc}. Expected target and driver shift(s) restored."
        );

        return Ok(new { success = true, restoredCount = remittances.Count });
    }

    private async Task<decimal> ResolveShiftTargetRatioAsync(string? shiftCode, string? notes = null)
    {
        if (string.IsNullOrWhiteSpace(shiftCode) || shiftCode.Equals("DayOff", StringComparison.OrdinalIgnoreCase))
            return 0m;

        var lookups = await _dbContext.FleetLookupItems
            .AsNoTracking()
            .Where(l => l.Category == "ShiftType" && l.IsActive)
            .ToListAsync();

        var match = lookups.FirstOrDefault(l =>
            l.Code.Equals(shiftCode, StringComparison.OrdinalIgnoreCase) ||
            l.DisplayName.Equals(shiftCode, StringComparison.OrdinalIgnoreCase) ||
            (shiftCode.Equals("Evening", StringComparison.OrdinalIgnoreCase) && l.Code.Equals("Afternoon", StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(notes) && notes.Contains(l.DisplayName, StringComparison.OrdinalIgnoreCase)));

        if (match != null && !string.IsNullOrWhiteSpace(match.MetadataJson))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(match.MetadataJson);
                if (doc.RootElement.TryGetProperty("defaultTargetPercent", out var pctEl) && pctEl.TryGetDecimal(out var pct))
                {
                    return Math.Clamp(pct / 100m, 0m, 1m);
                }
                if (doc.RootElement.TryGetProperty("targetRatio", out var ratioEl) && ratioEl.TryGetDecimal(out var ratio))
                {
                    return ratio > 1m ? Math.Clamp(ratio / 100m, 0m, 1m) : Math.Clamp(ratio, 0m, 1m);
                }
            }
            catch
            {
                // Fallback to built-in ratios
            }
        }

        return shiftCode.ToLowerInvariant() switch
        {
            "morning" => 0.60m,
            "afternoon" or "evening" => 0.40m,
            "halfday" => 0.50m,
            "quarterday" => 0.25m,
            "night" => 0.50m,
            "dayoff" => 0m,
            _ => 1.00m
        };
    }

    private async Task<VehicleStatus?> ResolveOccurrenceVehicleStatusAsync(string? occurrenceType, bool exemptRemittance)
    {
        if (!string.IsNullOrWhiteSpace(occurrenceType))
        {
            var lookups = await _dbContext.FleetLookupItems
                .AsNoTracking()
                .Where(l => l.Category == "VehicleOccurrenceType" && l.IsActive)
                .ToListAsync();

            var match = lookups.FirstOrDefault(l =>
                l.Code.Equals(occurrenceType, StringComparison.OrdinalIgnoreCase) ||
                l.DisplayName.Equals(occurrenceType, StringComparison.OrdinalIgnoreCase));

            if (match != null && !string.IsNullOrWhiteSpace(match.MetadataJson))
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(match.MetadataJson);
                    if (doc.RootElement.TryGetProperty("vehicleStatus", out var statusEl))
                    {
                        var statusStr = statusEl.GetString();
                        if (Enum.TryParse<VehicleStatus>(statusStr, ignoreCase: true, out var parsedStatus))
                        {
                            return parsedStatus;
                        }
                    }
                }
                catch
                {
                    // Fallback below
                }
            }
        }

        if (!exemptRemittance)
            return null;

        return (occurrenceType != null && occurrenceType.Contains("Impound", StringComparison.OrdinalIgnoreCase))
            ? VehicleStatus.Suspended
            : VehicleStatus.UnderMaintenance;
    }

    [HttpGet("public-holidays")]
    public async Task<IActionResult> GetPublicHolidays()
    {
        var items = await _dbContext.PublicHolidays
            .AsNoTracking()
            .OrderBy(h => h.Date)
            .Select(h => new PublicHolidayDto(h.Id, h.Date, h.Name, h.IsRecurringAnnual, h.Notes))
            .ToListAsync();
        return Ok(items);
    }

    [HttpPost("public-holidays")]
    [RequirePermission("fleet.shifts", "fleet.manage")]
    public async Task<IActionResult> CreatePublicHoliday([FromBody] CreatePublicHolidayDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Name))
            return BadRequest(new { message = "Holiday name is required." });

        var targetHolidayDate = ResolveTargetHolidayDate(new PublicHoliday { Date = dto.Date, IsRecurringAnnual = dto.IsRecurringAnnual }).ToDateTime(TimeOnly.MinValue);
        if (await IsDateInClosedPeriodAsync(targetHolidayDate))
            return Conflict(new { message = $"Cannot create public holiday on {targetHolidayDate:yyyy-MM-dd} because its accounting period is closed." });

        var existing = await _dbContext.PublicHolidays
            .FirstOrDefaultAsync(h => h.Date == dto.Date && h.IsRecurringAnnual == dto.IsRecurringAnnual);
        if (existing != null)
            return BadRequest(new { message = $"A public holiday already exists for {dto.Date:yyyy-MM-dd}." });

        var holiday = new PublicHoliday
        {
            Date = dto.Date,
            Name = dto.Name.Trim(),
            IsRecurringAnnual = dto.IsRecurringAnnual,
            Notes = dto.Notes?.Trim()
        };
        _dbContext.PublicHolidays.Add(holiday);
        await _dbContext.SaveChangesAsync();

        int updatedRemittances = await SyncPendingHolidayDecisionAndRemittancesAsync(holiday);
        if (_holidayProcessor != null)
            await _holidayProcessor.ProcessAsync();

        await _auditService.LogAsync(
            action: "PublicHolidayCreated",
            entity: "PublicHoliday",
            entityId: holiday.Id.ToString(),
            oldValue: null,
            newValue: $"{holiday.Date:yyyy-MM-dd} — {holiday.Name} (Recurring: {holiday.IsRecurringAnnual})",
            description: $"Added public holiday '{holiday.Name}' on {holiday.Date:yyyy-MM-dd}. Synced {updatedRemittances} remittance(s) as PendingHolidayDecision.");

        return Ok(new PublicHolidayDto(holiday.Id, holiday.Date, holiday.Name, holiday.IsRecurringAnnual, holiday.Notes));
    }

    [HttpPut("public-holidays/{id:int}")]
    [RequirePermission("fleet.shifts", "fleet.manage")]
    public async Task<IActionResult> UpdatePublicHoliday(int id, [FromBody] CreatePublicHolidayDto dto)
    {
        var holiday = await _dbContext.PublicHolidays.FindAsync(id);
        if (holiday == null)
            return NotFound(new { message = "Public holiday not found." });

        if (string.IsNullOrWhiteSpace(dto.Name))
            return BadRequest(new { message = "Holiday name is required." });

        var oldHolidayDate = ResolveTargetHolidayDate(holiday).ToDateTime(TimeOnly.MinValue);
        var newHolidayDate = ResolveTargetHolidayDate(new PublicHoliday { Date = dto.Date, IsRecurringAnnual = dto.IsRecurringAnnual }).ToDateTime(TimeOnly.MinValue);
        if (await IsDateInClosedPeriodAsync(oldHolidayDate) || await IsDateInClosedPeriodAsync(newHolidayDate))
            return Conflict(new { message = "Cannot update a public holiday affecting a closed accounting period." });

        var duplicate = await _dbContext.PublicHolidays
            .AnyAsync(h => h.Id != id && h.Date == dto.Date && h.IsRecurringAnnual == dto.IsRecurringAnnual);
        if (duplicate)
            return BadRequest(new { message = $"A public holiday already exists for {dto.Date:yyyy-MM-dd}." });

        string oldSummary = $"{holiday.Date:yyyy-MM-dd} — {holiday.Name} (Recurring: {holiday.IsRecurringAnnual})";
        holiday.Date = dto.Date;
        holiday.Name = dto.Name.Trim();
        holiday.IsRecurringAnnual = dto.IsRecurringAnnual;
        holiday.Notes = dto.Notes?.Trim();
        await _dbContext.SaveChangesAsync();

        int updatedRemittances = await SyncPendingHolidayDecisionAndRemittancesAsync(holiday);
        if (_holidayProcessor != null)
            await _holidayProcessor.ProcessAsync();

        await _auditService.LogAsync(
            action: "PublicHolidayUpdated",
            entity: "PublicHoliday",
            entityId: holiday.Id.ToString(),
            oldValue: oldSummary,
            newValue: $"{holiday.Date:yyyy-MM-dd} — {holiday.Name} (Recurring: {holiday.IsRecurringAnnual})",
            description: $"Updated public holiday '{holiday.Name}' on {holiday.Date:yyyy-MM-dd}. Synced {updatedRemittances} remittance(s).");

        return Ok(new PublicHolidayDto(holiday.Id, holiday.Date, holiday.Name, holiday.IsRecurringAnnual, holiday.Notes));
    }

    [HttpGet("holidays/pending-decisions")]
    [RequirePermission("Shifts.Holiday.View")]
    public async Task<IActionResult> GetPendingHolidayDecisions([FromQuery] bool includeDecided = false, [FromQuery] bool withinLeadWindowOnly = true)
    {
        var items = await _remittanceService.GetPendingHolidayDecisionsAsync(includeDecided, withinLeadWindowOnly);
        return Ok(items);
    }

    [HttpGet("holidays/{holidayId:int}/decision")]
    [RequirePermission("Shifts.Holiday.View")]
    public async Task<IActionResult> GetHolidayDecisionDetail(int holidayId, [FromQuery] DateOnly? date = null)
    {
        var holiday = await _dbContext.PublicHolidays.AsNoTracking().FirstOrDefaultAsync(h => h.Id == holidayId);
        if (holiday == null)
            return NotFound(new { message = "Public holiday not found." });

        var resolvedDate = date ?? ResolveTargetHolidayDate(holiday);
        var detail = await _remittanceService.GetHolidayDecisionDetailAsync(holidayId, resolvedDate);
        return detail == null ? NotFound(new { message = "Holiday occurrence not found." }) : Ok(detail);
    }

    [HttpPost("holidays/{holidayId:int}/decision")]
    [RequirePermission("Shifts.Holiday.ApproveDecision", "Shifts.Holiday.OverrideDecision")]
    public async Task<IActionResult> SubmitHolidayDecision(int holidayId, [FromBody] HolidayDecisionRequestDto request)
    {
        var holiday = await _dbContext.PublicHolidays.AsNoTracking().FirstOrDefaultAsync(h => h.Id == holidayId);
        if (holiday == null)
            return NotFound(new { message = "Public holiday not found." });

        var resolvedDate = request.HolidayDate ?? ResolveTargetHolidayDate(holiday);
        string userId = User.Identity?.Name ?? "Owner";
        string? role = User.FindFirstValue(ClaimTypes.Role);

        var existingDecision = await _dbContext.PublicHolidayOccurrenceDecisions
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.PublicHolidayId == holidayId && d.HolidayDate == resolvedDate);
        bool isOverride = existingDecision != null && existingDecision.DecisionStatus != HolidayDecisionStatus.Pending;

        if (isOverride && !RolePermissions.CanOverrideHolidayDecision(role))
        {
            await _auditService.LogAsync(
                "AuthorizationDenied",
                "AccessControl",
                Request.Path.Value,
                null,
                "Shifts.Holiday.OverrideDecision",
                $"User '{userId}' with role '{role}' was denied overriding holiday decision for '{holiday.Name}' ({resolvedDate:yyyy-MM-dd}).",
                userId);
            return StatusCode(403, new { success = false, message = "You do not have permission (Shifts.Holiday.OverrideDecision) to override a confirmed or fallback-applied holiday decision." });
        }

        if (!isOverride && !RolePermissions.CanApproveHolidayDecision(role))
        {
            await _auditService.LogAsync(
                "AuthorizationDenied",
                "AccessControl",
                Request.Path.Value,
                null,
                "Shifts.Holiday.ApproveDecision",
                $"User '{userId}' with role '{role}' was denied approving pending holiday decision for '{holiday.Name}' ({resolvedDate:yyyy-MM-dd}).",
                userId);
            return StatusCode(403, new { success = false, message = "You do not have permission (Shifts.Holiday.ApproveDecision) to approve holiday target decisions." });
        }

        string? clientIp = HttpContext?.Connection?.RemoteIpAddress?.ToString();
        var enrichedRequest = request with { ClientIpAddress = clientIp };
        var result = await _remittanceService.ApplyHolidayDecisionAsync(holidayId, resolvedDate, enrichedRequest, userId);
        if (!result.IsSuccess)
        {
            if (result.ErrorMessage != null && result.ErrorMessage.Contains("closed accounting period", StringComparison.OrdinalIgnoreCase))
                return Conflict(new { message = result.ErrorMessage });
            return BadRequest(new { message = result.ErrorMessage });
        }

        return Ok(result.Value);
    }

    [HttpPost("{shiftId:int}/holiday-outcome")]
    [RequirePermission("Shifts.Holiday.MarkAttendance")]
    public async Task<IActionResult> MarkHolidayShiftOutcome(int shiftId, [FromBody] UpdateHolidayShiftOutcomeDto dto)
    {
        string userId = User.Identity?.Name ?? "Owner";
        string? clientIp = HttpContext?.Connection?.RemoteIpAddress?.ToString();
        var result = await _remittanceService.UpdateHolidayShiftOutcomeAsync(
            shiftId,
            dto with { ClientIpAddress = clientIp },
            userId);

        if (!result.IsSuccess)
        {
            if (result.ErrorMessage != null && result.ErrorMessage.Contains("closed accounting period", StringComparison.OrdinalIgnoreCase))
                return Conflict(new { message = result.ErrorMessage });
            return BadRequest(new { message = result.ErrorMessage });
        }

        return Ok(result.Value);
    }

    [HttpPost("holidays/voluntary-collection")]
    [RequirePermission("fleet.shifts", "fleet.manage", "financial.remittance")]
    public async Task<IActionResult> RecordVoluntaryHolidayCollection([FromBody] VoluntaryHolidayCollectionDto dto)
    {
        string userId = User.Identity?.Name ?? "Owner";
        var res = await _remittanceService.RecordVoluntaryHolidayCollectionAsync(dto.RemittanceId, dto.Amount, dto.Notes, userId);
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { message = res.ErrorMessage });
    }

    private async Task<(string Mode, List<string> Warnings)> EvaluateShiftComplianceGuardrailsAsync(Vehicle vehicle, Driver driver)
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

        return (mode, warnings);
    }

    private async Task<bool> IsDateInClosedPeriodAsync(DateTime date)
    {
        var day = date.Date;
        return await _dbContext.AccountingPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed
                        && day >= p.StartDate.Date
                        && day <= p.EndDate.Date);
    }

    private async Task<bool> HasClosedPeriodInRangeAsync(DateTime startDate, DateTime endDate)
    {
        var start = startDate.Date;
        var end = endDate.Date;
        return await _dbContext.AccountingPeriods
            .AsNoTracking()
            .AnyAsync(p => p.Status == AccountingPeriodStatus.Closed
                        && p.StartDate.Date <= end
                        && p.EndDate.Date >= start);
    }

    private static DateOnly ResolveTargetHolidayDate(PublicHoliday holiday)
    {
        if (!holiday.IsRecurringAnnual)
            return holiday.Date;

        var todayEat = DateOnly.FromDateTime(BusinessTime.GetCurrentBusinessDateEat());
        int day = Math.Min(holiday.Date.Day, DateTime.DaysInMonth(todayEat.Year, holiday.Date.Month));
        var candidate = new DateOnly(todayEat.Year, holiday.Date.Month, day);
        return candidate;
    }

    private async Task<int> SyncPendingHolidayDecisionAndRemittancesAsync(PublicHoliday holiday)
    {
        var targetDt = holiday.Date.ToDateTime(TimeOnly.MinValue);
        var matchingRemittances = await _dbContext.DailyRemittances
            .Include(r => r.Vehicle)
            .Include(r => r.DriverShifts)
            .Where(r => holiday.IsRecurringAnnual
                ? (r.RemittanceDate.Month == holiday.Date.Month && r.RemittanceDate.Day == holiday.Date.Day)
                : r.RemittanceDate == targetDt)
            .ToListAsync();

        var existingDecisions = await _dbContext.PublicHolidayOccurrenceDecisions
            .Where(d => d.PublicHolidayId == holiday.Id)
            .ToDictionaryAsync(d => d.HolidayDate);

        var occurrenceDates = matchingRemittances
            .Select(r => DateOnly.FromDateTime(r.RemittanceDate.Date))
            .Distinct()
            .ToList();
        if (!holiday.IsRecurringAnnual && !occurrenceDates.Contains(holiday.Date))
            occurrenceDates.Add(holiday.Date);

        foreach (var occDate in occurrenceDates)
        {
            if (!existingDecisions.ContainsKey(occDate))
            {
                var dec = new PublicHolidayOccurrenceDecision
                {
                    PublicHolidayId = holiday.Id,
                    HolidayDate = occDate,
                    DecisionStatus = HolidayDecisionStatus.Pending
                };
                _dbContext.PublicHolidayOccurrenceDecisions.Add(dec);
                existingDecisions[occDate] = dec;
            }
        }

        int syncedCount = 0;
        foreach (var rem in matchingRemittances)
        {
            if (await IsDateInClosedPeriodAsync(rem.RemittanceDate))
                continue;

            bool offRoad = rem.Vehicle != null && rem.Vehicle.Status != VehicleStatus.Active;
            if (offRoad) continue;

            var occDate = DateOnly.FromDateTime(rem.RemittanceDate.Date);
            if (!existingDecisions.TryGetValue(occDate, out var dec) || dec.DecisionStatus == HolidayDecisionStatus.Pending)
            {
                if (rem.OriginalTarget <= 0m && rem.Vehicle != null)
                    rem.OriginalTarget = Math.Max(0m, rem.Vehicle.ExpectedDailyRemittance);

                rem.IsHolidayDecisionPending = true;
                rem.ExpectedAmount = 0m;
                rem.Status = DailyRemittanceStatus.PendingHolidayDecision;
                rem.Notes = $"Pending Holiday Decision: {holiday.Name}";
                foreach (var sh in rem.DriverShifts)
                {
                    sh.IndicativeTarget = 0m;
                    sh.HolidayWorkOutcome = sh.IsDayOff ? HolidayWorkOutcome.HolidayOff : HolidayWorkOutcome.Pending;
                }
                syncedCount++;
            }
        }

        await _dbContext.SaveChangesAsync();
        return syncedCount;
    }

    [HttpDelete("public-holidays/{id:int}")]
    [RequirePermission("fleet.shifts", "fleet.manage")]
    public async Task<IActionResult> DeletePublicHoliday(int id)
    {
        var holiday = await _dbContext.PublicHolidays.FindAsync(id);
        if (holiday == null) return NotFound(new { message = "Public holiday not found." });

        var targetDt = ResolveTargetHolidayDate(holiday).ToDateTime(TimeOnly.MinValue);
        if (await IsDateInClosedPeriodAsync(targetDt))
            return Conflict(new { message = $"Cannot delete public holiday on {targetDt:yyyy-MM-dd} because its accounting period is closed." });

        var affectedRemittances = await _dbContext.DailyRemittances
            .Include(r => r.Vehicle)
            .Include(r => r.DriverShifts)
            .Where(r => r.RemittanceDate == targetDt
                     && (r.IsHolidayDecisionPending || r.Status == DailyRemittanceStatus.PendingHolidayDecision ||
                         (r.Status == DailyRemittanceStatus.Exempted && r.Notes != null && r.Notes.Contains(holiday.Name))))
            .ToListAsync();

        foreach (var rem in affectedRemittances)
        {
            decimal restoredTarget = rem.OriginalTarget > 0m
                ? rem.OriginalTarget
                : Math.Max(0m, rem.Vehicle?.ExpectedDailyRemittance ?? 0m);
            rem.IsHolidayDecisionPending = false;
            rem.ExpectedAmount = restoredTarget;
            rem.Status = restoredTarget > 0m ? DailyRemittanceStatus.Pending : DailyRemittanceStatus.FullyPaid;
            rem.Notes = $"Restored after public holiday '{holiday.Name}' was removed.";
            DailyRemittanceService.DistributeTargetAcrossWorkingShifts(rem.DriverShifts, restoredTarget);
            rem.RecalculateStatus();
        }

        var decisionsToRemove = await _dbContext.PublicHolidayOccurrenceDecisions
            .Where(d => d.PublicHolidayId == id && d.HolidayDate == DateOnly.FromDateTime(targetDt))
            .ToListAsync();
        if (decisionsToRemove.Count > 0)
            _dbContext.PublicHolidayOccurrenceDecisions.RemoveRange(decisionsToRemove);

        _dbContext.PublicHolidays.Remove(holiday);
        await _dbContext.SaveChangesAsync();

        await _auditService.LogAsync(
            action: "PublicHolidayDeleted",
            entity: "PublicHoliday",
            entityId: id.ToString(),
            oldValue: $"{holiday.Date:yyyy-MM-dd} — {holiday.Name}",
            newValue: null,
            description: $"Removed public holiday '{holiday.Name}' ({holiday.Date:yyyy-MM-dd}).");

        return Ok(new { success = true });
    }

    private static PublicHoliday? MatchHoliday(List<PublicHoliday> holidays, DateTime date)
    {
        var dOnly = DateOnly.FromDateTime(date.Date);
        return holidays.FirstOrDefault(h => h.Date == dOnly)
            ?? holidays.FirstOrDefault(h => h.IsRecurringAnnual && h.Date.Month == dOnly.Month && h.Date.Day == dOnly.Day);
    }

    private static DateTime ParseDateOrDefault(string? dateStr)
    {
        if (!string.IsNullOrWhiteSpace(dateStr) && DateTime.TryParse(dateStr, out var d))
        {
            return d.Date;
        }
        return DateTime.UtcNow.Date;
    }
}

public class DayOffRequestDto
{
    public string? Reason { get; set; }
    public bool ExemptVehicleTarget { get; set; }
}

public class CancelShiftRequestDto
{
    public string? Reason { get; set; }
}

public record DriverShiftHistoryItemDto(
    int ShiftId,
    DateTime Date,
    string DayOfWeek,
    int? VehicleId,
    string VehicleRegistration,
    string ShiftType,
    string ScheduleStatus,
    bool IsDayOff,
    string? DayOffType,
    string? OccurrenceReason,
    bool IsVehicleOffRoad,
    string? VehicleStatus,
    string? RemittanceStatus,
    decimal RemittanceExpectedAmount,
    string? Notes,
    bool IsPublicHoliday = false,
    string? PublicHolidayName = null
);

public record CalendarDayDto(
    int Day,
    string Date,
    string DayOfWeek,
    bool HasShift,
    int? ShiftId,
    int? VehicleId,
    string? VehicleRegistration,
    string? ShiftType,
    string Status,
    string? DayOffType,
    string? OccurrenceReason,
    decimal ExpectedRemittance,
    string? Notes,
    bool IsPublicHoliday = false,
    string? PublicHolidayName = null
);

public record DriverShiftHistoryResponseDto(
    int DriverId,
    string DriverName,
    string DriverPhoneNumber,
    string? DriverPhotoUrl,
    string DriverStatus,
    int? RoutineDayOff,
    string RoutineDayOffName,
    int? ActiveVehicleId,
    string? ActiveVehicleRegistration,
    int TotalShiftsWorked,
    int TotalDaysOff,
    int TotalOffRoadDays,
    int TotalCount,
    int Page,
    int PageSize,
    int TotalPages,
    int SelectedYear,
    int SelectedMonth,
    List<int> AvailableYears,
    List<CalendarDayDto> MonthCalendar,
    List<DriverShiftHistoryItemDto> History
);

public class UpdateRoutineDayOffDto
{
    public int? DayOfWeek { get; set; }
    public string? Reason { get; set; }
}

public class SwapDayOffDto
{
    public string FromDate { get; set; } = string.Empty;
    public string ToDate { get; set; } = string.Empty;
    public string? Reason { get; set; }
}

public class AdHocDayOffDto
{
    public string Date { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public bool ExemptVehicleTarget { get; set; } = true;
}

public class CancelDayOffDto
{
    public string Date { get; set; } = string.Empty;
    public string? Reason { get; set; }
}

public class LogVehicleOccurrenceDto
{
    public int VehicleId { get; set; }
    public string StartDate { get; set; } = string.Empty;
    public string? EndDate { get; set; }
    public string OccurrenceType { get; set; } = "Maintenance";
    public string Reason { get; set; } = string.Empty;
    public bool ExemptRemittance { get; set; } = true;
    public decimal? CustomExpectedAmount { get; set; }
    public bool UpdateVehicleStatus { get; set; } = true;
}

public class RestoreVehicleOccurrenceDto
{
    public int RemittanceId { get; set; }
    public List<int>? RemittanceIds { get; set; }
}
