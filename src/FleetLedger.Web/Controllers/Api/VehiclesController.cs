using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[RequirePermission("fleet.view", "fleet.manage")]
[Route("api/[controller]")]
public class VehiclesController(
    IVehicleService vehicleService,
    FleetLedgerDbContext dbContext,
    IFleetPushService? pushService = null) : ControllerBase
{
    private readonly IVehicleService _vehicleService = vehicleService;
    private readonly FleetLedgerDbContext _dbContext = dbContext;
    private readonly IFleetPushService? _pushService = pushService;

    [HttpGet("compliance-alerts")]
    public async Task<IActionResult> GetComplianceAlerts([FromQuery] int withinDays = 30)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3));
        var vehicles = await _dbContext.Vehicles
            .AsNoTracking()
            .Where(v => v.Status == VehicleStatus.Active || v.Status == VehicleStatus.UnderMaintenance)
            .OrderBy(v => v.RegistrationNumber)
            .ToListAsync();

        var alerts = new List<object>();
        foreach (var v in vehicles)
        {
            var checks = new (string DocType, DateOnly? Expiry)[]
            {
                ("Insurance", v.InsuranceExpiry),
                ("NTSA Inspection", v.NtsaInspectionExpiry),
                ("PSV License", v.PsvLicenseExpiry),
                ("Speed Governor", v.SpeedGovernorExpiry)
            };

            foreach (var (docType, expiry) in checks)
            {
                if (!expiry.HasValue) continue;
                int daysLeft = expiry.Value.DayNumber - today.DayNumber;
                if (daysLeft <= withinDays)
                {
                    string severity = daysLeft < 0 ? "Expired" : (daysLeft <= 7 ? "Critical7" : (daysLeft <= 14 ? "Warning14" : "Notice30"));
                    alerts.Add(new
                    {
                        vehicleId = v.Id,
                        registrationNumber = v.RegistrationNumber,
                        documentType = docType,
                        expiryDate = expiry.Value.ToString("yyyy-MM-dd"),
                        daysRemaining = daysLeft,
                        severity
                    });
                }
            }
        }

        return Ok(alerts.OrderBy(a => ((dynamic)a).daysRemaining).ToList());
    }

    [HttpGet]
    public async Task<IActionResult> GetVehicles([FromQuery] string? searchTerm = null, [FromQuery] VehicleStatus? status = null, [FromQuery] int? routeId = null)
    {
        var list = await _vehicleService.GetVehiclesAsync(searchTerm, status, routeId);
        return Ok(list);
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetVehicle(int id)
    {
        var detail = await _vehicleService.GetVehicleDetailAsync(id);
        if (detail == null) return NotFound();
        return Ok(detail);
    }

    [HttpPost]
    [RequirePermission("fleet.manage")]
    public async Task<IActionResult> CreateVehicle([FromBody] CreateVehicleDto dto)
    {
        var result = await _vehicleService.CreateVehicleAsync(dto);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpPut("{id}")]
    [RequirePermission("fleet.manage")]
    public async Task<IActionResult> UpdateVehicle(int id, [FromBody] UpdateVehicleDto dto)
    {
        if (id != dto.Id) return BadRequest(new { message = "Vehicle ID mismatch." });
        var result = await _vehicleService.UpdateVehicleAsync(dto);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpGet("{id}/details-comprehensive")]
    public async Task<IActionResult> GetVehicleComprehensive(int id)
    {
        var detail = await _vehicleService.GetVehicleComprehensiveDetailAsync(id);
        if (detail == null) 
            return NotFound(new { message = "Vehicle not found." });
        return Ok(detail);
    }

    [HttpPost("{id}/status")]
    [RequirePermission("fleet.manage")]
    public async Task<IActionResult> ChangeStatus(int id, [FromBody] VehicleStatusChangeDto dto)
    {
        if (id != dto.VehicleId) return BadRequest(new { message = "Vehicle ID mismatch." });

        bool isOwner = User?.IsInRole("Owner") == true;
        if (dto.NewStatus is VehicleStatus.Sold or VehicleStatus.Decommissioned && !isOwner)
        {
            return StatusCode(403, new { success = false, message = "Only the Owner can mark a vehicle as Sold or Decommissioned." });
        }

        string actor = User?.Identity?.Name ?? dto.ChangedBy ?? "Owner";
        var effectiveDto = dto with { ChangedBy = actor, IsOwnerCaller = isOwner };

        var result = await _vehicleService.ChangeVehicleStatusAsync(effectiveDto);
        if (!result.IsSuccess)
        {
            if (result.ErrorMessage?.Contains("closed accounting period", StringComparison.OrdinalIgnoreCase) == true)
                return Conflict(new { success = false, message = result.ErrorMessage });
            return BadRequest(new { success = false, message = result.ErrorMessage });
        }

        if (_pushService != null)
        {
            await _pushService.PushDashboardUpdateAsync();
            await _pushService.PushRemittanceUpdateAsync();
            await _pushService.PushMaintenanceUpdateAsync();
        }

        return Ok(new { success = true });
    }

    [HttpGet("{id:int}/disposal-impact")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> GetDisposalImpact(int id, [FromQuery] DateOnly? saleDate = null)
    {
        var result = await _vehicleService.GetVehicleDisposalImpactAsync(id, saleDate);
        if (!result.IsSuccess) return NotFound(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpPost("{id:int}/dispose")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> DisposeVehicle(int id, [FromBody] DisposeVehicleRequestDto dto)
    {
        string actorUserId = User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
            ?? User?.Identity?.Name
            ?? "Owner";
        string actorUserName = User?.Identity?.Name ?? "Owner";

        var result = await _vehicleService.DisposeVehicleAsync(id, dto, actorUserId, actorUserName);
        if (!result.IsSuccess)
        {
            if (result.ErrorMessage?.Contains("closed accounting period", StringComparison.OrdinalIgnoreCase) == true)
                return Conflict(new { message = result.ErrorMessage });
            return BadRequest(new { message = result.ErrorMessage });
        }

        if (_pushService != null)
        {
            await _pushService.PushDashboardUpdateAsync();
            await _pushService.PushRemittanceUpdateAsync();
            await _pushService.PushMaintenanceUpdateAsync();
        }

        return Ok(result.Value);
    }

    [HttpPost("{id:int}/reverse-disposal")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> ReverseDisposal(int id, [FromBody] ReverseVehicleDisposalRequestDto dto)
    {
        string actorUserId = User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
            ?? User?.Identity?.Name
            ?? "Owner";
        string actorUserName = User?.Identity?.Name ?? "Owner";

        var result = await _vehicleService.ReverseVehicleDisposalAsync(id, dto, actorUserId, actorUserName);
        if (!result.IsSuccess)
        {
            if (result.ErrorMessage?.Contains("closed accounting period", StringComparison.OrdinalIgnoreCase) == true)
                return Conflict(new { success = false, message = result.ErrorMessage });
            return BadRequest(new { success = false, message = result.ErrorMessage });
        }

        if (_pushService != null)
        {
            await _pushService.PushDashboardUpdateAsync();
            await _pushService.PushRemittanceUpdateAsync();
            await _pushService.PushMaintenanceUpdateAsync();
        }

        return Ok(result.Value);
    }

    [HttpPost("downtime/{downtimeId:int}/reverse")]
    [Authorize(Roles = "Owner")]
    public async Task<IActionResult> ReverseDowntime(int downtimeId, [FromBody] ReverseVehicleDowntimeRequestDto dto)
    {
        string actorUserName = User?.Identity?.Name ?? "Owner";

        var result = await _vehicleService.ReverseVehicleDowntimeAsync(downtimeId, dto, actorUserName);
        if (!result.IsSuccess)
        {
            if (result.ErrorMessage?.Contains("not found", StringComparison.OrdinalIgnoreCase) == true)
                return NotFound(new { success = false, message = result.ErrorMessage });
            return BadRequest(new { success = false, message = result.ErrorMessage });
        }

        if (_pushService != null)
        {
            await _pushService.PushDashboardUpdateAsync();
            await _pushService.PushRemittanceUpdateAsync();
            await _pushService.PushMaintenanceUpdateAsync();
        }

        return Ok(result.Value);
    }

    [HttpDelete("{id}")]
    [RequirePermission("fleet.manage")]
    public async Task<IActionResult> DeleteVehicle(int id)
    {
        var result = await _vehicleService.DeleteVehicleAsync(id);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(new { success = true });
    }

    [HttpGet("{id}/mileage-logs")]
    public async Task<IActionResult> GetMileageLogs(int id)
    {
        var logs = await _dbContext.VehicleMileageLogs
            .AsNoTracking()
            .Include(m => m.PrimaryDriver)
            .Where(m => m.VehicleId == id)
            .OrderByDescending(m => m.WeekEndDate)
            .Select(m => new
            {
                m.Id,
                m.VehicleId,
                weekStartDate = m.WeekStartDate.ToString("yyyy-MM-dd"),
                weekEndDate = m.WeekEndDate.ToString("yyyy-MM-dd"),
                m.OpeningOdometerKm,
                m.ClosingOdometerKm,
                m.DistanceCoveredKm,
                m.PrimaryDriverId,
                primaryDriverName = m.PrimaryDriver != null ? m.PrimaryDriver.FullName : null,
                m.Notes,
                m.RecordedBy,
                m.CreatedAt
            })
            .ToListAsync();
        return Ok(logs);
    }

    [HttpPost("{id}/mileage-logs")]
    [RequirePermission("fleet.manage", "fleet.shifts")]
    public async Task<IActionResult> CreateMileageLog(int id, [FromBody] CreateVehicleMileageLogRequest request)
    {
        var vehicle = await _dbContext.Vehicles.FirstOrDefaultAsync(v => v.Id == id);
        if (vehicle == null) return NotFound(new { message = "Vehicle not found." });
        if (request.WeekEndDate < request.WeekStartDate)
            return BadRequest(new { message = "WeekEndDate must be on or after WeekStartDate." });
        if (request.ClosingOdometerKm < request.OpeningOdometerKm)
            return BadRequest(new { message = "ClosingOdometerKm must be >= OpeningOdometerKm." });

        bool overlaps = await _dbContext.VehicleMileageLogs
            .AsNoTracking()
            .AnyAsync(m => m.VehicleId == id && m.WeekStartDate <= request.WeekEndDate && m.WeekEndDate >= request.WeekStartDate);
        if (overlaps)
            return BadRequest(new { message = "A mileage log already exists overlapping this weekly date range." });

        decimal distance = request.ClosingOdometerKm - request.OpeningOdometerKm;
        var log = new FleetLedger.Domain.Entities.VehicleMileageLog
        {
            VehicleId = id,
            WeekStartDate = request.WeekStartDate,
            WeekEndDate = request.WeekEndDate,
            OpeningOdometerKm = request.OpeningOdometerKm,
            ClosingOdometerKm = request.ClosingOdometerKm,
            DistanceCoveredKm = distance,
            PrimaryDriverId = request.PrimaryDriverId,
            Notes = request.Notes?.Trim(),
            RecordedBy = User?.Identity?.Name ?? "Owner"
        };
        _dbContext.VehicleMileageLogs.Add(log);

        if (request.ClosingOdometerKm > vehicle.CurrentOdometerKm)
        {
            vehicle.CurrentOdometerKm = request.ClosingOdometerKm;
            vehicle.CurrentMileage = (int)Math.Round(request.ClosingOdometerKm);
        }

        await _dbContext.SaveChangesAsync();

        // Evaluate service interval threshold (default 5,000 km if no next service mileage configured)
        var lastService = await _dbContext.MaintenanceRecords
            .AsNoTracking()
            .Where(m => m.VehicleId == id && m.Status == MaintenanceStatus.Completed)
            .OrderByDescending(m => m.ServiceDate)
            .FirstOrDefaultAsync();
        decimal nextServiceKm = lastService?.NextServiceMileage ?? ((Math.Floor(vehicle.CurrentOdometerKm / 5000m) + 1m) * 5000m);
        decimal kmRemaining = nextServiceKm - vehicle.CurrentOdometerKm;

        if (kmRemaining <= 500m)
        {
            string title = kmRemaining <= 0m
                ? $"Service Overdue: {vehicle.RegistrationNumber}"
                : $"Service Due Soon: {vehicle.RegistrationNumber}";
            string msg = kmRemaining <= 0m
                ? $"Vehicle {vehicle.RegistrationNumber} has reached {vehicle.CurrentOdometerKm:N0} km (overdue by {Math.Abs(kmRemaining):N0} km past {nextServiceKm:N0} km target)."
                : $"Vehicle {vehicle.RegistrationNumber} is at {vehicle.CurrentOdometerKm:N0} km ({kmRemaining:N0} km remaining until {nextServiceKm:N0} km service).";

            _dbContext.Notifications.Add(new FleetLedger.Domain.Entities.Notification
            {
                NotificationType = NotificationType.MaintenanceDue,
                Severity = kmRemaining <= 0m ? NotificationSeverity.Danger : NotificationSeverity.Warning,
                Title = title,
                Message = msg,
                RelatedEntity = "Vehicle",
                RelatedEntityId = vehicle.Id,
                IsRead = false,
                CreatedAt = DateTime.UtcNow
            });
            await _dbContext.SaveChangesAsync();
        }

        return Ok(new
        {
            log.Id,
            log.VehicleId,
            weekStartDate = log.WeekStartDate.ToString("yyyy-MM-dd"),
            weekEndDate = log.WeekEndDate.ToString("yyyy-MM-dd"),
            log.OpeningOdometerKm,
            log.ClosingOdometerKm,
            log.DistanceCoveredKm,
            currentOdometerKm = vehicle.CurrentOdometerKm,
            nextServiceDueKm = nextServiceKm,
            kmUntilNextService = kmRemaining,
            serviceAlert = kmRemaining <= 500m
        });
    }

    [HttpGet("{id}/overview")]
    public async Task<IActionResult> GetVehicleOverview(int id, [FromServices] IDriverService driverService)
    {
        var v = await _dbContext.Vehicles
            .AsNoTracking()
            .Include(x => x.Route)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (v == null) return NotFound(new { message = "Vehicle not found." });

        var mileageLogs = await _dbContext.VehicleMileageLogs
            .AsNoTracking()
            .Where(m => m.VehicleId == id)
            .OrderByDescending(m => m.WeekEndDate)
            .Take(12)
            .ToListAsync();
        decimal totalKm = await _dbContext.VehicleMileageLogs.AsNoTracking().Where(m => m.VehicleId == id).SumAsync(m => m.DistanceCoveredKm);

        var lastService = await _dbContext.MaintenanceRecords
            .AsNoTracking()
            .Where(m => m.VehicleId == id && m.Status == MaintenanceStatus.Completed)
            .OrderByDescending(m => m.ServiceDate)
            .FirstOrDefaultAsync();
        decimal nextServiceKm = lastService?.NextServiceMileage ?? ((Math.Floor(v.CurrentOdometerKm / 5000m) + 1m) * 5000m);
        decimal kmRemaining = nextServiceKm - v.CurrentOdometerKm;

        var todayEat = BusinessTime.GetCurrentBusinessDateEat();
        var rems = await _dbContext.DailyRemittances.AsNoTracking()
            .Where(r => r.VehicleId == id && r.RemittanceDate <= todayEat)
            .ToListAsync();
        int activeDays = rems.Count(r => r.Status != DailyRemittanceStatus.Exempted);
        int exemptedDays = rems.Count(r => r.Status == DailyRemittanceStatus.Exempted);

        decimal revenue4010 = await _dbContext.PaymentAllocations
            .AsNoTracking()
            .Where(a => a.Status == PaymentAllocationStatus.Active && a.IsRevenueRecognized && a.DailyRemittance.VehicleId == id)
            .SumAsync(a => a.AllocatedAmount);

        var expenses = await _dbContext.Expenses.AsNoTracking().Where(e => e.VehicleId == id && e.Status == ExpenseStatus.Active).ToListAsync();
        decimal fuel5010 = expenses.Where(e => e.Category == ExpenseCategory.Fuel).Sum(e => e.Amount);
        decimal maint5020 = expenses.Where(e => e.Category == ExpenseCategory.Maintenance || e.Category == ExpenseCategory.Repairs || e.Category == ExpenseCategory.Tyres).Sum(e => e.Amount);
        decimal totalOpsCost = expenses.Sum(e => e.Amount);
        decimal loan2210 = await _dbContext.BusinessLoans.AsNoTracking().Where(b => b.VehicleId == id && b.Status == LoanStatus.Active).SumAsync(b => b.OutstandingPrincipal);
        decimal netProfit = revenue4010 - totalOpsCost;
        decimal revPerKm = totalKm > 0m ? Math.Round(revenue4010 / totalKm, 2) : 0m;
        decimal costPerKm = totalKm > 0m ? Math.Round(totalOpsCost / totalKm, 2) : 0m;

        var activeAssigns = await _dbContext.DriverVehicleAssignments
            .AsNoTracking()
            .Include(a => a.Driver)
                .ThenInclude(d => d.PrimaryRoute)
            .Where(a => a.VehicleId == id && a.Status == AssignmentStatus.Active)
            .ToListAsync();

        var crew = new List<object>();
        foreach (var a in activeAssigns)
        {
            var perf = await driverService.GetDriverPerformanceAsync(a.DriverId);
            crew.Add(new
            {
                driverId = a.DriverId,
                fullName = a.Driver.FullName,
                driverType = a.Driver.DriverType.ToString(),
                totalExperienceYears = a.Driver.TotalExperienceYears,
                routeName = a.Driver.PrimaryRoute?.RouteName ?? v.Route?.RouteName,
                performanceScore = perf?.OverallScore ?? 100m,
                performanceTier = perf?.RatingTier ?? "Top Performer"
            });
        }

        return Ok(new
        {
            vehicleId = v.Id,
            registrationNumber = v.RegistrationNumber,
            makeModel = $"{v.Make} {v.Model}".Trim(),
            status = v.Status.ToString(),
            routeName = v.Route?.RouteName,
            currentOdometerKm = v.CurrentOdometerKm,
            totalDistanceKm = totalKm,
            nextServiceDueKm = nextServiceKm,
            kmUntilNextService = kmRemaining,
            activeDays,
            exemptedDays,
            weeklyTrend = mileageLogs.OrderBy(m => m.WeekStartDate).Select(m => new
            {
                week = $"{m.WeekStartDate:yyyy-MM-dd}..{m.WeekEndDate:yyyy-MM-dd}",
                distanceKm = m.DistanceCoveredKm,
                closingOdometerKm = m.ClosingOdometerKm
            }),
            financials = new
            {
                revenue4010,
                fuel5010,
                maintenance5020 = maint5020,
                totalExpenses = totalOpsCost,
                businessLoan2210 = loan2210,
                netProfit,
                revenuePerKm = revPerKm,
                costPerKm
            },
            crew,
            compliance = new
            {
                insuranceExpiry = v.InsuranceExpiry?.ToString("yyyy-MM-dd"),
                ntsaInspectionExpiry = v.NtsaInspectionExpiry?.ToString("yyyy-MM-dd"),
                psvLicenseExpiry = v.PsvLicenseExpiry?.ToString("yyyy-MM-dd"),
                speedGovernorExpiry = v.SpeedGovernorExpiry?.ToString("yyyy-MM-dd"),
                insuranceProvider = v.InsuranceProvider,
                policyNumber = v.PolicyNumber
            }
        });
    }
}

public record CreateVehicleMileageLogRequest(
    DateOnly WeekStartDate,
    DateOnly WeekEndDate,
    decimal OpeningOdometerKm,
    decimal ClosingOdometerKm,
    int? PrimaryDriverId = null,
    string? Notes = null
);
