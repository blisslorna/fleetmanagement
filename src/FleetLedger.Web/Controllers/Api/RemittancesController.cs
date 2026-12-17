using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[RequirePermission("financial.view", "financial.remittance")]
[Route("api/[controller]")]
public class RemittancesController(
    IDailyRemittanceService remittanceService,
    IPaymentAllocationService allocationService,
    IVehiclePrepaymentService prepaymentService,
    FleetLedgerDbContext dbContext,
    IFleetPushService? pushService = null) : ControllerBase
{
    private readonly IDailyRemittanceService _remittanceService = remittanceService;
    private readonly IPaymentAllocationService _allocationService = allocationService;
    private readonly IVehiclePrepaymentService _prepaymentService = prepaymentService;
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IFleetPushService? _pushService = pushService;

    private async Task NotifyRemittanceChangedAsync()
    {
        if (_pushService == null) return;
        try
        {
            await _pushService.PushRemittanceUpdateAsync();
            await _pushService.PushDashboardUpdateAsync();
        }
        catch { /* Best-effort realtime push */ }
    }

    [HttpGet]
    public async Task<IActionResult> GetRemittances(
        [FromQuery] string? date = null,
        [FromQuery] string? startDate = null,
        [FromQuery] string? endDate = null,
        [FromQuery] int? vehicleId = null,
        [FromQuery] string? status = null,
        [FromQuery] string? searchTerm = null,
        [FromQuery] bool all = false)
    {
        var items = await QueryRemittancesAsync(date, startDate, endDate, vehicleId, status, searchTerm, all);
        return Ok(items);
    }

    [HttpGet("export")]
    public async Task<IActionResult> ExportRemittancesCsv(
        [FromQuery] string? date = null,
        [FromQuery] string? startDate = null,
        [FromQuery] string? endDate = null,
        [FromQuery] int? vehicleId = null,
        [FromQuery] string? status = null,
        [FromQuery] string? searchTerm = null,
        [FromQuery] bool all = false)
    {
        var items = await QueryRemittancesAsync(date, startDate, endDate, vehicleId, status, searchTerm, all);
        var csv = new StringBuilder();
        csv.AppendLine("Remittance Date,Vehicle Registration,Assigned Driver,Route,Expected Target (KES),Allocated Amount (KES),Shortfall (KES),Surplus (KES),Status");
        foreach (var r in items)
        {
            csv.AppendLine($"\"{r.RemittanceDate:yyyy-MM-dd}\",\"{r.VehicleRegistration}\",\"{r.DriverName ?? "Unassigned"}\",\"{r.RouteName ?? "N/A"}\",{r.EffectiveTarget},{r.AuthoritativeReceivedAmount},{r.OutstandingDeficit},{r.DailySurplus},\"{r.Status}\"");
        }
        var bytes = Encoding.UTF8.GetBytes(csv.ToString());
        return File(bytes, "text/csv", $"FleetLedger_Remittances_{DateTime.UtcNow:yyyyMMdd_HHmmss}.csv");
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetDetail(int id)
    {
        var result = await _remittanceService.GetRemittanceDetailAsync(id);
        if (!result.IsSuccess) return NotFound(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpPost("adjust-target")]
    [RequirePermission("financial.remittance")]
    public async Task<IActionResult> AdjustTarget([FromBody] UpdateRemittanceTargetDto dto)
    {
        var result = await _remittanceService.AdjustDailyTargetAsync(dto);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        await NotifyRemittanceChangedAsync();
        return Ok(result.Value);
    }

    [HttpPost("{id}/configure-shifts")]
    [RequirePermission("financial.remittance")]
    public async Task<IActionResult> ConfigureShifts(int id, [FromBody] ConfigureDailyShiftsDto dto)
    {
        var request = dto with { RemittanceId = id };
        var result = await _remittanceService.ConfigureDailyShiftsAsync(request);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        await NotifyRemittanceChangedAsync();
        return Ok(result.Value);
    }

    [HttpPost("configure-shifts")]
    [RequirePermission("financial.remittance")]
    public async Task<IActionResult> ConfigureShiftsDirect([FromBody] ConfigureDailyShiftsDto dto)
    {
        var result = await _remittanceService.ConfigureDailyShiftsAsync(dto);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        await NotifyRemittanceChangedAsync();
        return Ok(result.Value);
    }

    [HttpPost("auto-allocate")]
    [RequirePermission("financial.remittance")]
    public async Task<IActionResult> AutoAllocateAll()
    {
        var result = await _allocationService.AutoAllocateAllUnallocatedPaymentsAsync();
        await NotifyRemittanceChangedAsync();
        return Ok(result);
    }

    [HttpPost("rebuild-cache")]
    [RequirePermission("financial.remittance")]
    public async Task<IActionResult> RebuildAllocationsCache()
    {
        var result = await _remittanceService.RebuildAllocationsCacheAsync();
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(new { updatedCount = result.Value, message = $"Successfully recalculated cache for {result.Value} remittance records." });
    }

    private async Task<IReadOnlyList<RemittanceItemDto>> QueryRemittancesAsync(
        string? date,
        string? startDate,
        string? endDate,
        int? vehicleId,
        string? status,
        string? searchTerm,
        bool all = false)
    {
        // All-Time or Date-Range query
        bool hasRange = !string.IsNullOrWhiteSpace(startDate) && !string.IsNullOrWhiteSpace(endDate)
            && DateTime.TryParse(startDate, out _) && DateTime.TryParse(endDate, out _);

        if (all || hasRange)
        {
            var today = FleetLedger.Application.Common.BusinessTime.GetCurrentBusinessDateEat();
            DateTime? parsedStart = hasRange && DateTime.TryParse(startDate, out var sDt) ? sDt.Date : null;
            DateTime? parsedEnd = hasRange && DateTime.TryParse(endDate, out var eDt) ? eDt.Date : null;

            if (parsedStart.HasValue && parsedEnd.HasValue)
            {
                var backfillEnd = parsedEnd.Value < today ? parsedEnd.Value : today;
                var minBackfillStart = today.AddDays(-90);
                var backfillStart = parsedStart.Value > minBackfillStart ? parsedStart.Value : minBackfillStart;
                if (backfillStart <= backfillEnd)
                {
                    var existingDates = await _dbContext.DailyRemittances
                        .AsNoTracking()
                        .Where(dr => dr.RemittanceDate >= backfillStart && dr.RemittanceDate <= backfillEnd)
                        .Select(dr => dr.RemittanceDate.Date)
                        .Distinct()
                        .ToListAsync();
                    var existingSet = new HashSet<DateTime>(existingDates);
                    for (var d = backfillStart; d <= backfillEnd; d = d.AddDays(1))
                    {
                        if (!existingSet.Contains(d))
                        {
                            await _remittanceService.GetOrCreateDailyRemittancesForDateAsync(d, respectVehicleInceptionDate: true);
                        }
                    }
                }
            }
            else
            {
                // Ensure today's row exists when querying All Time
                await _remittanceService.GetOrCreateDailyRemittancesForDateAsync(today, respectVehicleInceptionDate: true);
            }

            if (!parsedEnd.HasValue || parsedEnd.Value >= today || (parsedStart.HasValue && parsedStart.Value <= today))
            {
                bool needsPrepaymentSync = await _dbContext.VehiclePrepayments
                    .AsNoTracking()
                    .AnyAsync(vp => vp.AvailableAmount > 0m && (!vehicleId.HasValue || vp.VehicleId == vehicleId.Value))
                    || await _dbContext.PaymentAllocations
                    .AsNoTracking()
                    .AnyAsync(a => a.Status == PaymentAllocationStatus.Active
                                && a.VehiclePrepaymentId != null
                                && !a.IsRevenueRecognized
                                && a.DailyRemittance.RemittanceDate <= today
                                && (!vehicleId.HasValue || a.DailyRemittance.VehicleId == vehicleId.Value));

                if (needsPrepaymentSync)
                {
                    await _prepaymentService.AutoApplyAvailablePrepaymentsAsync(today, vehicleId, "System");
                }
            }

            var query = _dbContext.DailyRemittances
                .AsNoTracking()
                .Include(dr => dr.Vehicle)
                    .ThenInclude(v => v.Route)
                .Include(dr => dr.Driver)
                .Include(dr => dr.DriverShifts)
                    .ThenInclude(ds => ds.Driver)
                .Include(dr => dr.Allocations)
                .Include(dr => dr.Adjustments)
                .AsQueryable();

            if (parsedStart.HasValue && parsedEnd.HasValue)
            {
                query = query.Where(dr => dr.RemittanceDate >= parsedStart.Value && dr.RemittanceDate <= parsedEnd.Value);
            }
            else
            {
                // All Time: show all recorded historical remittances up to today EAT (never future unreached days)
                query = query.Where(dr => dr.RemittanceDate <= today);
            }

            if (vehicleId.HasValue && vehicleId.Value > 0)
            {
                query = query.Where(dr => dr.VehicleId == vehicleId.Value);
            }

            if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<DailyRemittanceStatus>(status, true, out var parsedStatus))
            {
                query = query.Where(dr => dr.Status == parsedStatus);
            }

            if (!string.IsNullOrWhiteSpace(searchTerm))
            {
                var term = searchTerm.Trim();
                query = query.Where(dr =>
                    dr.Vehicle.RegistrationNumber.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (dr.Driver != null && dr.Driver.FullName.Contains(term, StringComparison.OrdinalIgnoreCase)));
            }

            var list = await query
                .OrderByDescending(dr => dr.RemittanceDate)
                .ThenBy(dr => dr.Vehicle.RegistrationNumber)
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

        // Single date query
        DateTime targetDate = DateTime.TryParse(date, out var parsedDate) ? parsedDate.Date : DateTime.UtcNow.Date;
        var dayList = await _remittanceService.GetOrCreateDailyRemittancesForDateAsync(targetDate, respectVehicleInceptionDate: true);
        var result = dayList.AsEnumerable();

        if (vehicleId.HasValue && vehicleId.Value > 0)
        {
            result = result.Where(r => r.VehicleId == vehicleId.Value);
        }

        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<DailyRemittanceStatus>(status, true, out var dayParsedStatus))
        {
            result = result.Where(r => r.Status == dayParsedStatus);
        }

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var term = searchTerm.Trim();
            result = result.Where(r =>
                r.VehicleRegistration.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (r.DriverName != null && r.DriverName.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        return [.. result];
    }
}
